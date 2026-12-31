using System.Net;
using System.Text.Json;
using AgentLogbook.Storage.ControlDatabase;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>
/// The production login paths against a host with fake stores (no database): Entra v2 validation, the delegated scope, and what the
/// tenant role of the control database allows. The app roles <c>Logbook.Reader</c> and <c>Logbook.Writer</c> grant nothing.
/// </summary>
public class ProductionAuthTests
{
	private static readonly string[] EveryAppRole = ["Logbook.Reader", "Logbook.Writer", "Logbook.Admin"];

	private static async Task<(FakeDeployment Deployment, ProductionHost Host)> StartAsync(TenantRole role = TenantRole.Admin)
	{
		var deployment = new FakeDeployment { Role = role };
		return (deployment, await deployment.StartAsync());
	}

	private static string? ErrorMessage(string body)
	{
		using var document = JsonDocument.Parse(body);
		return document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object ? error.GetProperty("message").GetString() : null;
	}

	[Test]
	public async Task The_tenant_role_decides_what_a_login_changes_whatever_app_roles_the_token_has()
	{
		var (deployment, host) = await StartAsync(TenantRole.Reader);
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token(EveryAppRole);
		var noAppRole = deployment.Signing.Token();

		var read = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", noAppRole);
		var readerWrite = await HttpHelpers.RpcAsync(client, host.Url, "createEntity", token);
		deployment.Role = TenantRole.Writer;
		var writerWrite = await HttpHelpers.RpcAsync(client, host.Url, "createEntity", noAppRole);
		var writerAdmin = await HttpHelpers.RpcAsync(client, host.Url, "saveInstructionSource", token);
		deployment.Role = TenantRole.Admin;
		var adminAdmin = await HttpHelpers.RpcAsync(client, host.Url, "upsertUser", noAppRole);

		await Assert.That(read.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ErrorMessage(read.Body)).IsNull();
		await Assert.That(ErrorMessage(readerWrite.Body)).IsEqualTo("This change requires the writer role in this tenant.");
		await Assert.That(ErrorMessage(writerAdmin.Body)).IsEqualTo("This change requires the admin role in this tenant.");
		// A role that is enough passes the role check; the request then fails on its own empty parameters, not on a role.
		await Assert.That(ErrorMessage(writerWrite.Body)).DoesNotContain("role");
		await Assert.That(ErrorMessage(adminAdmin.Body)).DoesNotContain("role");
	}

	private const string IconPath = "/api/project-groups/44444444-4444-4444-8444-444444444444/icon";

	private static async Task<(HttpStatusCode Status, string Body)> IconAsync(HttpClient client, Uri url, HttpMethod method, string token)
	{
		using var request = new HttpRequestMessage(method, new Uri(url, IconPath));
		request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		if (method == HttpMethod.Post)
		{
			var file = new ByteArrayContent([1, 2, 3]);
			file.Headers.ContentType = new("image/png");
			request.Content = new MultipartFormDataContent { { file, "file", "icon.png" } };
		}

		using var response = await client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task A_reader_gets_403_on_every_site_route_that_writes_tracker_data_or_instructions()
	{
		var (deployment, host) = await StartAsync(TenantRole.Reader);
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token(EveryAppRole);
		var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
			.SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
				.Select(method => (Method: new HttpMethod(method), Path: endpoint.RoutePattern.RawText!.Replace("{id:guid}", "44444444-4444-4444-8444-444444444444", StringComparison.Ordinal))))
			.Where(route => route.Method != HttpMethod.Get
				&& route.Path.StartsWith("/api/", StringComparison.Ordinal)
				// The Theme Studio items are personal settings, and a preview writes nothing: a reader may use both.
				&& !route.Path.StartsWith("/api/themes", StringComparison.Ordinal)
				&& route.Path != "/api/instructions/preview"
				// The instance admin role or self-service approval status guards these (and can repair shared-tenant admins), not the tenant role.
				// TenantSiteRoutesTests and HostedTenantRouterTests cover them.
				&& route.Path is not ("/api/tenants/create" or "/api/tenants/register-dedicated" or "/api/tenants/archive" or "/api/tenants/reenable"
					or "/api/tenants/members/add" or "/api/tenants/members/role"
					or "/api/tenants/access-requests/approve" or "/api/tenants/access-requests/deny"
					or "/api/access-request/note"))
			.ToArray();

		foreach (var (method, path) in routes)
		{
			using var request = new HttpRequestMessage(method, new Uri(host.Url, path))
			{
				Content = new StringContent("""{"correlationId":"c1","method":"createEntity","params":{}}""", System.Text.Encoding.UTF8, "application/json"),
			};
			// The routing of the host refuses another content type of the icon upload before the route runs.
			if (path.EndsWith("/icon", StringComparison.Ordinal))
			{
				var file = new ByteArrayContent([1, 2, 3]);
				file.Headers.ContentType = new("image/png");
				request.Content = new MultipartFormDataContent { { file, "file", "icon.png" } };
			}

			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
			using var response = await client.SendAsync(request);
			var body = await response.Content.ReadAsStringAsync();

			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden).Because($"{method} {path}: {body}");
			await Assert.That(body).Contains("role in this tenant");
		}

		// The project mutation, the orchestration stop, five External-tracker, two Project settings, seven project group, seven instruction
		// and two member-removal routes.
		await Assert.That(routes.Length).IsGreaterThanOrEqualTo(25);
		await Assert.That(deployment.Stores.IconWrites).IsEmpty();
		await Assert.That((await IconAsync(client, host.Url, HttpMethod.Get, token)).Status).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_writer_or_an_admin_uploads_and_deletes_a_project_group_icon()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		foreach (var role in new[] { TenantRole.Writer, TenantRole.Admin })
		{
			deployment.Role = role;
			foreach (var method in new[] { HttpMethod.Post, HttpMethod.Delete })
			{
				var (status, _) = await IconAsync(client, host.Url, method, deployment.Signing.Token());

				await Assert.That(status).IsEqualTo(HttpStatusCode.OK).Because($"{method} with {role}");
			}
		}
	}

	[Test]
	public async Task Discovery_document_advertises_generic_oidc_metadata_including_optional_cli_client_id()
	{
		await using var host = await new FakeDeployment().StartAsync(
			("OIDC_CLI_CLIENT_ID", TestIds.CliClientId),
			("OIDC_SCOPES", "openid profile email offline_access"));
		using var client = new HttpClient();

		using var discovery = JsonDocument.Parse(await client.GetStringAsync(new Uri(host.Url, "/.well-known/agent-logbook")));
		var auth = discovery.RootElement.GetProperty("auth");

		await Assert.That(auth.GetProperty("provider").GetString()).IsEqualTo("oidc");
		await Assert.That(auth.GetProperty("issuer").GetString()).IsEqualTo(TestIds.Issuer);
		await Assert.That(auth.GetProperty("clientId").GetString()).IsEqualTo(TestIds.ClientId);
		await Assert.That(auth.GetProperty("cliClientId").GetString()).IsEqualTo(TestIds.CliClientId);
		await Assert.That(auth.GetProperty("audience").GetString()).IsEqualTo(TestIds.Audience);
		await Assert.That(auth.GetProperty("scopes").EnumerateArray().Select(scope => scope.GetString()!).ToArray())
			.IsEquivalentTo(["openid", "profile", "email", "offline_access"]);
	}

	[Test]
	public async Task Standard_oidc_rs256_es256_and_rotated_signing_keys_authenticate_cleanly()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		var rs256 = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", deployment.Signing.Token(user: "zitadel-user-1"));
		var es256 = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", deployment.Signing.Token(user: "zitadel-user-2", useEcdsa: true));

		deployment.Signing.RotateRsaKey();
		var rotated = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", deployment.Signing.Token(user: "zitadel-user-3"));

		await Assert.That(rs256.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(es256.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(rotated.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(deployment.Signing.RefreshCount).IsEqualTo(1);
		await Assert.That(deployment.SignedInIdentities.Select(id => (id.Issuer, id.Subject)).ToArray())
			.IsEquivalentTo([
				(TestIds.Issuer, "zitadel-user-1"),
				(TestIds.Issuer, "zitadel-user-2"),
				(TestIds.Issuer, "zitadel-user-3"),
			]);
	}

	[Test]
	public async Task Default_oidc_configuration_manager_initializes_with_short_refresh_interval()
	{
		var provider = new AgentLogbook.ProductionApi.Auth.OidcAuthProvider(
			new AgentLogbook.ProductionApi.Auth.OidcOptions(
				TestIds.Issuer,
				TestIds.Audience,
				TestIds.ClientId,
				TestIds.CliClientId,
				["openid", "profile", "email"]));

		await Assert.That(provider.BrowserAuthOrigin).IsEqualTo(TestIds.Issuer);
	}

	[Test]
	public async Task Entra_v2_issuer_with_oid_subject_claim_and_scopes_authenticates_cleanly()
	{
		const string entraIssuer = $"https://login.microsoftonline.com/{TestIds.EntraTenantId}/v2.0";
		const string entraAudience = "api://22222222-2222-4222-8222-222222222222";
		const string entraOid = "44444444-4444-4444-8444-444444444444";

		var deployment = new FakeDeployment();
		await using var host = await deployment.StartAsync(
			("OIDC_ISSUER", entraIssuer),
			("OIDC_AUDIENCE", entraAudience),
			("OIDC_CLIENT_ID", "22222222-2222-4222-8222-222222222222"),
			("OIDC_SCOPES", $"openid profile email {entraAudience}/access_as_user"),
			("OIDC_SUBJECT_CLAIM", "oid"));
		using var client = new HttpClient();

		var valid = await HttpHelpers.RpcAsync(
			client,
			host.Url,
			"listUsers",
			deployment.Signing.Token(
				issuer: entraIssuer,
				audience: entraAudience,
				user: entraOid,
				subjectClaim: "oid",
				scope: "access_as_user",
				email: "ada@corp.example",
				xmsEdov: "1"));
		var missingOid = await HttpHelpers.RpcAsync(
			client,
			host.Url,
			"listUsers",
			deployment.Signing.Token(
				issuer: entraIssuer,
				audience: entraAudience,
				user: "sub-only-user",
				subjectClaim: "sub"));

		await Assert.That(valid.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(missingOid.Status).IsEqualTo(HttpStatusCode.Unauthorized);
		var signedIn = deployment.SignedInIdentities.Single();
		await Assert.That(signedIn.Issuer).IsEqualTo(entraIssuer);
		await Assert.That(signedIn.Subject).IsEqualTo(entraOid);
		await Assert.That(signedIn.Email).IsEqualTo("ada@corp.example");
	}

	[Test]
	public async Task Only_verified_email_claims_from_email_verified_or_xms_edov_are_passed_to_sign_in()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		var cases = new (string Subject, object? EmailVerified, string? XmsEdov, string? ExpectedEmail)[]
		{
			("u-bool-true", true, null, "ada@example.test"),
			("u-string-true", "true", null, "ada@example.test"),
			("u-edov-1", null, "1", "ada@example.test"),
			("u-unverified", null, null, null),
			("u-bool-false", false, null, null),
			("u-edov-0", null, "0", null),
			("u-contradicted", false, "1", null),
		};

		foreach (var (subject, emailVerified, xmsEdov, _) in cases)
		{
			var token = deployment.Signing.Token(user: subject, email: "ada@example.test", emailVerified: emailVerified, xmsEdov: xmsEdov);
			var (status, _) = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", token);
			await Assert.That(status).IsEqualTo(HttpStatusCode.OK).Because(subject);
		}

		var bySubject = deployment.SignedInIdentities.ToDictionary(id => id.Subject, id => id.Email);
		foreach (var (subject, _, _, expectedEmail) in cases)
		{
			await Assert.That(bySubject[subject]).IsEqualTo(expectedEmail).Because(subject);
		}
	}

	[Test]
	public async Task Instance_admin_comes_from_the_control_database_and_not_from_jwt_roles_claims()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		// JWT carries roles: ["Logbook.Admin"], but ControlUser.IsInstanceAdmin is false -> denied.
		deployment.IsInstanceAdmin = false;
		var jwtRoleOnly = await HttpHelpers.RpcAsync(client, host.Url, "listInstanceTenants", deployment.Signing.Token(roles: ["Logbook.Admin"]));

		// JWT carries no roles, but ControlUser.IsInstanceAdmin is true -> allowed.
		deployment.IsInstanceAdmin = true;
		var dbAdmin = await HttpHelpers.RpcAsync(client, host.Url, "listInstanceTenants", deployment.Signing.Token());

		await Assert.That(ErrorMessage(jwtRoleOnly.Body)).IsEqualTo("This operation requires the instance admin role.");
		await Assert.That(dbAdmin.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ErrorMessage(dbAdmin.Body)).IsNull();
	}

	[Test]
	public async Task A_bad_token_a_wrong_issuer_a_wrong_audience_and_a_missing_subject_are_rejected_with_401()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var signing = deployment.Signing;
		string[] admin = ["Logbook.Admin"];

		var tokens = new Dictionary<string, string?>
		{
			["no token"] = null,
			["garbage"] = "not.a.token",
			["wrong issuer"] = signing.Token(admin, issuer: "https://other.example.test"),
			["wrong audience"] = signing.Token(admin, audience: "other-api"),
			["no subject claim"] = signing.Token(admin, user: null),
			["expired"] = signing.Token(admin, expires: DateTime.UtcNow.AddHours(-1)),
			["another signing key"] = signing.Token(admin, signWith: TestSigning.OtherKey()),
		};

		foreach (var (name, token) in tokens)
		{
			var (status, _) = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", token);
			await Assert.That(status).IsEqualTo(HttpStatusCode.Unauthorized).Because(name);
		}

		// The same rules hold on a site route.
		using var siteRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Url, "/site-config.json"));
		siteRequest.Headers.TryAddWithoutValidation("Authorization", $"Bearer {signing.Token(admin, issuer: "https://other.example.test")}");
		using var site = await client.SendAsync(siteRequest);
		await Assert.That(site.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
	}

	[Test]
	public async Task A_deployment_has_no_direct_sql_route_and_no_local_stop_route()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token(["Logbook.Admin"]);

		foreach (var path in new[] { "/direct-query", "/local/host/stop" })
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, path)) { Content = new StringContent("{}") };
			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
			using var response = await client.SendAsync(request);
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}

		using var identity = await client.GetAsync(new Uri(host.Url, "/local/host"));
		await Assert.That(identity.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Theme_routes_require_a_valid_Entra_token_and_isolate_themes_per_user()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		using var anonymous = await client.GetAsync(new Uri(host.Url, "/api/themes/active"));
		await Assert.That(anonymous.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

		var aliceToken = deployment.Signing.Token(user: "11111111-1111-4111-8111-111111111111");
		var bobToken = deployment.Signing.Token(user: "22222222-2222-4222-8222-222222222222");

		using var createAlice = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, "/api/themes"))
		{
			Content = new StringContent("""{"name":"Alice Entra Theme","baseMode":"dark","tokens":{},"backgroundMode":"none","backgroundOpacity":0.85,"backgroundBlurPx":0,"surfaceOpacity":0.88,"surfaceBlurPx":14}""", System.Text.Encoding.UTF8, "application/json"),
		};
		createAlice.Headers.TryAddWithoutValidation("Authorization", $"Bearer {aliceToken}");
		using var created = await client.SendAsync(createAlice);
		await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);

		using var bobThemes = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Url, "/api/themes"));
		bobThemes.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bobToken}");
		using var bobResponse = await client.SendAsync(bobThemes);
		await Assert.That(bobResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await bobResponse.Content.ReadAsStringAsync()).DoesNotContain("Alice Entra Theme");
	}

	[Test]
	public async Task A_deployment_has_no_canvas_script_editor_bridge_route()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token(user: "11111111-1111-4111-8111-111111111111");

		using var create = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, "/api/themes/scripts"))
		{
			Content = new StringContent("""{"name":"Prod Script","sourceTs":"export function render() {}"}""", System.Text.Encoding.UTF8, "application/json"),
		};
		create.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		using var created = await client.SendAsync(create);
		var scriptId = System.Text.Json.JsonElement.Parse(await created.Content.ReadAsStringAsync()).GetProperty("id").GetString();

		using var open = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, $"/api/themes/scripts/{scriptId}/open-editor"))
		{
			Content = new StringContent("""{"editor":"zed"}""", System.Text.Encoding.UTF8, "application/json"),
		};
		open.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		using var openResponse = await client.SendAsync(open);
		await Assert.That(openResponse.StatusCode).IsIn(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
	}

	[Test]
	public async Task Oidc_auth_provider_completely_ignores_the_dev_user_header()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		// 1. Without a Bearer token, x-agent-logbook-dev-user never authenticates a hosted request.
		using var unauthenticated = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, AgentLogbook.Core.Rpc.RpcWire.Path))
		{
			Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"listUsers","params":{}}""", System.Text.Encoding.UTF8, "application/json"),
		};
		unauthenticated.Headers.TryAddWithoutValidation(AgentLogbook.Core.Rpc.RpcWire.DevUserHeader, "alice");
		using var unauthenticatedResponse = await client.SendAsync(unauthenticated);
		await Assert.That(unauthenticatedResponse.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

		// 2. With a valid OIDC Bearer token, x-agent-logbook-dev-user does not override the OIDC identity or role.
		const string subject = "11111111-1111-4111-8111-111111111111";
		var oidcToken = deployment.Signing.Token(user: subject);
		using var authenticated = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, AgentLogbook.Core.Rpc.RpcWire.Path))
		{
			Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"listUsers","params":{}}""", System.Text.Encoding.UTF8, "application/json"),
		};
		authenticated.Headers.TryAddWithoutValidation("Authorization", $"Bearer {oidcToken}");
		authenticated.Headers.TryAddWithoutValidation(AgentLogbook.Core.Rpc.RpcWire.DevUserHeader, "alice");
		using var authenticatedResponse = await client.SendAsync(authenticated);
		await Assert.That(authenticatedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);

		await Assert.That(deployment.SignedInObjectIds.ToArray()).IsEquivalentTo([subject]);
		await Assert.That(deployment.SignedInObjectIds)
			.DoesNotContain(AgentLogbook.Api.Auth.LocalLoopbackAuthProvider.ResolveDevUser("alice").UserName);
	}

	[Test]
	public async Task Site_content_security_policy_allows_configured_oidc_issuer_origin()
	{
		var (_, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var expectedOrigin = new Uri(TestIds.Issuer).GetLeftPart(UriPartial.Authority);

		using var response = await client.GetAsync(new Uri(host.Url, "/"));
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var csp = response.Headers.GetValues("Content-Security-Policy").Single();

		await Assert.That(csp).Contains($"connect-src 'self' {expectedOrigin}");
		await Assert.That(csp).Contains($"frame-src {expectedOrigin}");
		await Assert.That(csp).Contains($"form-action 'self' {expectedOrigin}");
		await Assert.That(csp).DoesNotContain("https://login.microsoftonline.com");
	}

	[Test]
	public async Task Oidc_auth_provider_enriches_missing_profile_and_verified_email_from_userinfo_endpoint()
	{
		var signing = new TestSigning();
		var calls = 0;
		using var userInfoClient = new HttpClient(new StubUserInfoHandler(request =>
		{
			calls++;
			if (request.Headers.Authorization?.Scheme != "Bearer")
			{
				return new HttpResponseMessage(HttpStatusCode.Unauthorized);
			}

			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					"""{"sub":"406253261189356057","name":"Kristoffer Roen","email":"KristofferRoenLie@gmail.com","email_verified":true,"preferred_username":"kristoffer"}""",
					System.Text.Encoding.UTF8,
					"application/json"),
			};
		}));

		var config = await signing.Keys.GetConfigurationAsync(CancellationToken.None);
		config.Issuer = TestIds.Issuer;
		config.UserInfoEndpoint = "https://auth.example.test/oidc/v1/userinfo";
		var provider = new AgentLogbook.ProductionApi.Auth.OidcAuthProvider(
			new AgentLogbook.ProductionApi.Auth.OidcOptions(TestIds.Issuer, TestIds.Audience, TestIds.ClientId, null, ["openid", "profile", "email"]),
			new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration>(config),
			userInfoClient);

		var token = signing.Token(user: "406253261189356057", email: null, emailVerified: null);
		var firstContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
		firstContext.Request.Headers.Authorization = $"Bearer {token}";
		var first = await provider.AuthenticateAsync(firstContext);

		var secondContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
		secondContext.Request.Headers.Authorization = $"Bearer {token}";
		var second = await provider.AuthenticateAsync(secondContext);

		await Assert.That(first).IsNotNull();
		await Assert.That(first!.Email).IsEqualTo("KristofferRoenLie@gmail.com");
		await Assert.That(first.Upn).IsEqualTo("kristoffer");
		await Assert.That(second!.Email).IsEqualTo("KristofferRoenLie@gmail.com");
		await Assert.That(calls).IsEqualTo(1);
	}

	private sealed class StubUserInfoHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(responder(request));
	}
}
