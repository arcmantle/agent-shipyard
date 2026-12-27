using System.Net;
using System.Text.Json;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>The production login paths against a host with fake stores (no database): Entra v2 validation, the delegated scope, and the app roles.</summary>
public class ProductionAuthTests
{
	private const string Reader = "Logbook.Reader";
	private const string Writer = "Logbook.Writer";
	private const string Admin = "Logbook.Admin";

	private static async Task<(FakeDeployment Deployment, ProductionHost Host)> StartAsync()
	{
		var deployment = new FakeDeployment();
		return (deployment, await deployment.StartAsync());
	}

	private static string? ErrorMessage(string body)
	{
		using var document = JsonDocument.Parse(body);
		return document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object ? error.GetProperty("message").GetString() : null;
	}

	[Test]
	public async Task A_valid_token_with_the_reader_role_reads_and_a_token_without_a_role_also_reads()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		var reader = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", deployment.Signing.Token([Reader]));
		var noRole = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", deployment.Signing.Token());

		await Assert.That(reader.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ErrorMessage(reader.Body)).IsNull();
		await Assert.That(noRole.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ErrorMessage(noRole.Body)).IsNull();
	}

	[Test]
	public async Task A_login_without_the_writer_role_cannot_change_data_and_a_login_without_the_admin_role_cannot_administer()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		var readerWrite = await HttpHelpers.RpcAsync(client, host.Url, "createEntity", deployment.Signing.Token([Reader]));
		var noRoleWrite = await HttpHelpers.RpcAsync(client, host.Url, "createEntity", deployment.Signing.Token());
		var writerAdmin = await HttpHelpers.RpcAsync(client, host.Url, "saveInstructionSource", deployment.Signing.Token([Writer]));
		var writerWrite = await HttpHelpers.RpcAsync(client, host.Url, "createEntity", deployment.Signing.Token([Writer]));
		var adminAdmin = await HttpHelpers.RpcAsync(client, host.Url, "upsertUser", deployment.Signing.Token([Admin]));

		await Assert.That(ErrorMessage(readerWrite.Body)).IsEqualTo("This change requires the Logbook.Writer role.");
		await Assert.That(ErrorMessage(noRoleWrite.Body)).IsEqualTo("This change requires the Logbook.Writer role.");
		await Assert.That(ErrorMessage(writerAdmin.Body)).IsEqualTo("This change requires the Logbook.Admin role.");
		// A role that is enough passes the role check; the request then fails on its own empty parameters, not on a role.
		await Assert.That(ErrorMessage(writerWrite.Body)).DoesNotContain("role");
		await Assert.That(ErrorMessage(adminAdmin.Body)).DoesNotContain("role");
	}

	[Test]
	public async Task The_site_mutation_route_applies_the_same_roles()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(host.Url, "/api/project-mutation"))
		{
			Content = new StringContent("""{"correlationId":"c1","method":"createEntity","params":{}}""", System.Text.Encoding.UTF8, "application/json"),
		};
		request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {deployment.Signing.Token([Reader])}");
		using var response = await client.SendAsync(request);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
		await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("This change requires the Logbook.Writer role.");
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
	public async Task A_login_without_the_writer_role_cannot_upload_or_delete_a_project_group_icon_but_can_read_it()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		foreach (var token in new[] { deployment.Signing.Token([Reader]), deployment.Signing.Token() })
		{
			foreach (var method in new[] { HttpMethod.Post, HttpMethod.Delete })
			{
				var (status, body) = await IconAsync(client, host.Url, method, token);

				await Assert.That(status).IsEqualTo(HttpStatusCode.Forbidden);
				using var document = JsonDocument.Parse(body);
				await Assert.That(document.RootElement.GetProperty("error").GetString()).IsEqualTo("This change requires the Logbook.Writer role.");
			}

			var read = await IconAsync(client, host.Url, HttpMethod.Get, token);
			await Assert.That(read.Status).IsEqualTo(HttpStatusCode.OK);
		}

		await Assert.That(deployment.Stores.IconWrites).IsEmpty();
	}

	[Test]
	public async Task A_writer_or_an_admin_uploads_and_deletes_a_project_group_icon()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();

		foreach (var role in new[] { Writer, Admin })
		{
			foreach (var method in new[] { HttpMethod.Post, HttpMethod.Delete })
			{
				var (status, _) = await IconAsync(client, host.Url, method, deployment.Signing.Token([role]));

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

		var tokens = new Dictionary<string, string?>
		{
			["no token"] = null,
			["garbage"] = "not.a.token",
			["tid of another tenant"] = signing.Token([Admin], tenant: other),
			["issuer of another tenant"] = signing.Token([Admin], issuerTenant: other),
			["audience of another app"] = signing.Token([Admin], audience: other),
			["audience with the api:// prefix"] = signing.Token([Admin], audience: $"api://{TestIds.ClientId}"),
			["no delegated scope"] = signing.Token([Admin], scope: null),
			["another scope"] = signing.Token([Admin], scope: "user_impersonation"),
			["no user claim"] = signing.Token([Admin], user: null),
			["expired"] = signing.Token([Admin], expires: DateTime.UtcNow.AddHours(-1)),
			["another signing key"] = signing.Token([Admin], signWith: TestSigning.OtherKey()),
		};

		foreach (var (name, token) in tokens)
		{
			var (status, _) = await HttpHelpers.RpcAsync(client, host.Url, "listUsers", token);
			await Assert.That(status).IsEqualTo(HttpStatusCode.Unauthorized).Because(name);
		}

		// The same rules hold on a site route.
		using var siteRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Url, "/site-config.json"));
		siteRequest.Headers.TryAddWithoutValidation("Authorization", $"Bearer {signing.Token([Admin], tenant: other)}");
		using var site = await client.SendAsync(siteRequest);
		await Assert.That(site.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
	}

	[Test]
	public async Task A_deployment_has_no_direct_sql_route_and_no_local_stop_route()
	{
		var (deployment, host) = await StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token([Admin]);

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
}
