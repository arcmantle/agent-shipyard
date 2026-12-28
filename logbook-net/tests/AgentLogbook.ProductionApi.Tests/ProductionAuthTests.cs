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
				// The instance admin role of the token guards these (and can repair shared-tenant admins), not the tenant role.
				// TenantSiteRoutesTests covers them for non-instance-admin users.
				&& route.Path is not ("/api/tenants/create" or "/api/tenants/register-dedicated" or "/api/tenants/archive" or "/api/tenants/reenable"
					or "/api/tenants/members/add" or "/api/tenants/members/role"))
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
	public async Task A_bad_token_a_wrong_tenant_a_wrong_audience_and_a_wrong_scope_are_rejected_with_401()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var other = "99999999-9999-4999-8999-999999999999";
		var signing = deployment.Signing;
		string[] admin = ["Logbook.Admin"];

		var tokens = new Dictionary<string, string?>
		{
			["no token"] = null,
			["garbage"] = "not.a.token",
			["tid of another tenant"] = signing.Token(admin, tenant: other),
			["issuer of another tenant"] = signing.Token(admin, issuerTenant: other),
			["audience of another app"] = signing.Token(admin, audience: other),
			["audience with the api:// prefix"] = signing.Token(admin, audience: $"api://{TestIds.ClientId}"),
			["no delegated scope"] = signing.Token(admin, scope: null),
			["another scope"] = signing.Token(admin, scope: "user_impersonation"),
			["no user claim"] = signing.Token(admin, user: null),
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
		siteRequest.Headers.TryAddWithoutValidation("Authorization", $"Bearer {signing.Token(admin, tenant: other)}");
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
	public async Task Entra_auth_provider_completely_ignores_the_dev_user_header()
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

		// 2. With a valid Entra Bearer token, x-agent-logbook-dev-user does not override the Entra identity or role.
		const string entraOid = "11111111-1111-4111-8111-111111111111";
		var entraToken = deployment.Signing.Token(roles: [EntraAuthProvider.InstanceAdminRole], user: entraOid);
		using var authenticated = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, AgentLogbook.Core.Rpc.RpcWire.Path))
		{
			Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"listUsers","params":{}}""", System.Text.Encoding.UTF8, "application/json"),
		};
		authenticated.Headers.TryAddWithoutValidation("Authorization", $"Bearer {entraToken}");
		authenticated.Headers.TryAddWithoutValidation(AgentLogbook.Core.Rpc.RpcWire.DevUserHeader, "alice");
		using var authenticatedResponse = await client.SendAsync(authenticated);
		await Assert.That(authenticatedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);

		await Assert.That(deployment.SignedInObjectIds.ToArray()).IsEquivalentTo([entraOid]);
		await Assert.That(deployment.SignedInObjectIds)
			.DoesNotContain(AgentLogbook.Api.Auth.LocalLoopbackAuthProvider.ResolveDevUser("alice").UserName);
	}
}
