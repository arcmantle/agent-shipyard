using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLogbook.Api.Setup;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static AgentLogbook.ProductionApi.Tests.Sql;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>Which tenant and data database a hosted request acts on, and with which role.</summary>
public class HostedTenantRouterTests
{
	[Test]
	public async Task A_request_without_the_tenant_header_uses_the_personal_tenant_of_the_user()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var grace = api.User(2);

		await Assert.That((await ada.CreateProjectAsync("alpha")).Error).IsNull();
		await Assert.That((await grace.CreateProjectAsync("beta")).Error).IsNull();

		var personal = await api.PersonalTenantAsync(ada);
		await Assert.That((await ada.ListProjectsAsync()).Body).Contains("alpha").And.DoesNotContain("beta");
		await Assert.That((await grace.ListProjectsAsync()).Body).Contains("beta").And.DoesNotContain("alpha");
		await Assert.That(await ScalarAsync(api.Deployment.Admin, "SELECT string_agg(DISTINCT tenant_id, ',') FROM entities WHERE title = 'alpha'"))
			.IsEqualTo(personal.DataTenantId);
		// The website learns the tenant of the request here, and sends it back as the tenant header.
		var site = await ada.SendAsync(HttpMethod.Get, "/site-config.json");
		await Assert.That(site.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(site.Body).Contains($"\"currentTenant\":\"{personal.DataTenantId}\"");
	}

	[Test]
	public async Task A_user_acts_in_each_shared_tenant_with_the_role_of_that_tenant_and_row_level_security_separates_the_rows()
	{
		await using var api = await HostedApi.StartAsync();
		var carol = api.User(1);
		var bob = api.User(2);
		var a = await api.SharedTenantAsync("team-a", carol);
		var b = await api.SharedTenantAsync("team-b", bob);
		await api.AddMemberAsync(b, carol, TenantRole.Reader);

		var adminWrite = await carol.CreateProjectAsync("alpha", tenant: "team-a");
		await Assert.That((await bob.CreateProjectAsync("beta", tenant: "team-b")).Error).IsNull();
		var readerWrite = await carol.CreateProjectAsync("gamma", tenant: b.DataTenantId);
		var readInB = await carol.ListProjectsAsync(tenant: "team-b");
		var readInA = await carol.ListProjectsAsync(tenant: a.DataTenantId);

		await Assert.That(adminWrite.Error).IsNull();
		await Assert.That(readerWrite.Error).IsEqualTo("This change requires the writer role in this tenant.");
		await Assert.That(readInA.Body).Contains("alpha").And.DoesNotContain("beta");
		await Assert.That(readInB.Body).Contains("beta").And.DoesNotContain("alpha").And.DoesNotContain("gamma");
		// The runtime role sees only the rows of the tenant that its transaction names, even without a filter.
		var environment = api.Deployment.Environment(setup: false);
		var settings = ProductionSettings.Parse(name => environment.GetValueOrDefault(name));
		await using var runtime = HostedDatabase.Create(settings.Database, settings.RuntimeLogin, api.Deployment.Tokens, SslMode.Disable);
		foreach (var (tenant, title) in new[] { (a, "alpha"), (b, "beta") })
		{
			await using var connection = await runtime.OpenConnectionAsync();
			await using var transaction = await connection.BeginTransactionAsync();
			await using var command = new NpgsqlCommand(
				$"SELECT set_config('app.tenant_id', '{tenant.DataTenantId}', true); SELECT string_agg(title, ',') FROM entities WHERE title IN ('alpha', 'beta', 'gamma')",
				connection, transaction);
			await using var reader = await command.ExecuteReaderAsync();
			await reader.NextResultAsync();
			await reader.ReadAsync();
			await Assert.That(reader.GetString(0)).IsEqualTo(title);
		}
	}

	[Test]
	public async Task A_change_of_membership_applies_to_the_next_request_and_the_instance_admin_role_gives_no_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var bob = api.User(2);
		var operatorUser = await api.InstanceAdminAsync(3);
		var team = await api.SharedTenantAsync("team", ada);
		await api.AddMemberAsync(team, bob, TenantRole.Reader);
		var bobId = (await bob.ListProjectsAsync(tenant: "team")).Status == HttpStatusCode.OK
			? (await api.Control.ListUsersAsync()).Single(user => user.Subject == bob.ObjectId).Id
			: Guid.Empty;

		await api.Control.SetMemberRoleAsync(team.Id, bobId, TenantRole.Writer);
		var promoted = await bob.CreateProjectAsync("alpha", tenant: "team");
		await api.Control.RemoveMemberAsync(team.Id, bobId);
		var removed = await bob.ListProjectsAsync(tenant: "team");
		var instanceAdmin = await operatorUser.ListProjectsAsync(tenant: "team");

		await Assert.That(promoted.Error).IsNull();
		await Assert.That(removed.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(instanceAdmin.Status).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task A_pre_assignment_by_user_principal_name_or_email_applies_to_the_login_that_carries_the_claim()
	{
		await using var api = await HostedApi.StartAsync();
		var owner = api.User(1);
		var team = await api.SharedTenantAsync("team", owner);
		await api.Control.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "ada@corp.example"), TenantRole.Writer);
		await api.Control.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "grace@mail.example"), TenantRole.Writer);

		var byUpn = await api.User(2, preferredUsername: "Ada@corp.example").CreateProjectAsync("alpha", tenant: "team");
		var byUnverifiedEmail = await api.User(3, email: "grace@mail.example").CreateProjectAsync("beta", tenant: "team");
		var byUnverifiedFlag = await api.User(4, email: "grace@mail.example", xmsEdov: "0").CreateProjectAsync("beta", tenant: "team");
		var byContradictedEmail = await api.User(5, email: "grace@mail.example", xmsEdov: "1", emailVerified: "false").CreateProjectAsync("beta", tenant: "team");
		var byVerifiedEmail = await api.User(6, email: "grace@mail.example", xmsEdov: "1").CreateProjectAsync("beta", tenant: "team");

		await Assert.That(byUpn.Error).IsNull();
		await Assert.That(byUnverifiedEmail.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(byUnverifiedFlag.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(byContradictedEmail.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(byVerifiedEmail.Error).IsNull();
		var users = await api.Control.ListUsersAsync();
		await Assert.That(users.Single(u => u.Subject == "00000000-0000-4000-8000-000000000003").Email).IsNull();
		await Assert.That(users.Single(u => u.Subject == "00000000-0000-4000-8000-000000000006").Email).IsEqualTo("grace@mail.example");
	}

	[Test]
	public async Task A_tenant_that_the_user_cannot_use_is_refused_on_rpc_and_nothing_goes_to_another_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var grace = api.User(2);
		await Assert.That((await grace.ListProjectsAsync()).Status).IsEqualTo(HttpStatusCode.OK);
		var foreignPersonal = await api.PersonalTenantAsync(grace);
		var foreign = await api.SharedTenantAsync("foreign", grace);
		var archived = await api.SharedTenantAsync("archived", ada);
		await api.Control.ArchiveTenantAsync(archived.Id);

		foreach (var (name, tenant) in new[]
		{
			("unknown slug", "nobody"), ("unknown ID", Guid.NewGuid().ToString("D")), ("blank", " "),
			("personal tenant of another user", foreignPersonal.DataTenantId), ("its slug", foreignPersonal.Slug),
			("tenant without a membership", foreign.Slug), ("archived", archived.Slug), ("archived ID", archived.DataTenantId),
			("Entra tenant of the old single-tenant data", TestIds.EntraTenantId),
		})
		{
			var answer = await ada.CreateProjectAsync("ghost", tenant);

			await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.Forbidden).Because(name);
		}

		using var twice = ada.Request(HttpMethod.Post, "/rpc", tenant: "archived");
		twice.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "nobody");
		using var client = new HttpClient();
		using var repeated = await client.SendAsync(twice);
		await Assert.That(repeated.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(await ScalarAsync(api.Deployment.Admin, "SELECT count(*) FROM entities WHERE title = 'ghost'")).IsEqualTo("0");
	}

	[Test]
	public async Task Every_route_that_needs_a_login_also_needs_a_tenant_that_the_user_can_use()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		using var client = new HttpClient();
		var routes = api.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
			.SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(method => (
				Method: new HttpMethod(method),
				Path: "/" + Regex.Replace(endpoint.RoutePattern.RawText!.TrimStart('/'), @"\{[^}]+\}", "44444444-4444-4444-8444-444444444444"))))
			.ToArray();
		var guarded = 0;

		foreach (var (method, path) in routes)
		{
			using var anonymousRequest = new HttpRequestMessage(method, new Uri(api.Host.Url, path));
			using var anonymous = await client.SendAsync(anonymousRequest, HttpCompletionOption.ResponseHeadersRead);
			if (anonymous.StatusCode != HttpStatusCode.Unauthorized)
			{
				// Only the discovery document, the probes and the files of the website answer without a login.
				await Assert.That(path.StartsWith("/api/", StringComparison.Ordinal) || path is "/rpc" or "/events" or "/site-config.json").IsFalse().Because(path);
				continue;
			}

			guarded++;
			// A route that ignored the tenant would answer this request, or keep its stream open.
			using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			var answer = await ada.SendAsync(method, path, tenant: "nobody", cancellationToken: deadline.Token);
			await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.Forbidden).Because($"{method} {path}");
		}

		// The RPC endpoint, the event stream, the site configuration, and the site, theme and icon routes.
		await Assert.That(guarded).IsGreaterThan(40);
		await Assert.That(routes.Select(route => route.Path)).Contains("/rpc").And.Contains("/events").And.Contains("/api/themes/backgrounds/44444444-4444-4444-8444-444444444444");
	}

	[Test]
	public async Task The_api_neither_renames_nor_deletes_a_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		await Assert.That((await ada.CreateProjectAsync("alpha")).Error).IsNull();
		var personal = await api.PersonalTenantAsync(ada);
		var team = await api.SharedTenantAsync("team", ada);

		var rename = await ada.RpcAsync("renameTenant", $$"""{"previousTenantId":"{{personal.DataTenantId}}","newTenantId":"{{team.DataTenantId}}"}""");
		var delete = await ada.RpcAsync("deleteTenant", $$"""{"tenantId":"{{personal.DataTenantId}}"}""");

		await Assert.That(rename.Error).IsEqualTo("The hosted service does not rename a tenant.");
		await Assert.That(delete.Error).IsEqualTo("The hosted service does not delete a tenant. An instance admin archives it.");
		await Assert.That((await ada.ListProjectsAsync()).Body).Contains("alpha");
	}

	[Test]
	public async Task A_dedicated_tenant_uses_its_own_database_which_the_host_opens_on_the_first_request()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var database = $"acme_{api.Deployment.Number}";
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {database}");
		var tenant = await api.Control.RegisterDedicatedTenantAsync(new NewTenant("acme", "Acme", new MemberSelector(MemberKey.ObjectId, ada.ObjectId)), database);
		await api.RestartAsync();
		ada = api.User(1);
		// The connections of the setup are gone or belong to other roles; the API has not connected yet.
		var runtimeConnections = $"SELECT count(*) FROM pg_stat_activity WHERE datname = '{database}' AND usename = '{api.Deployment.RuntimeRole}'";
		var before = await ScalarAsync(api.Deployment.Admin, runtimeConnections);

		var write = await ada.CreateProjectAsync("vault", tenant: "acme");
		var read = await ada.ListProjectsAsync(tenant: "acme");

		await Assert.That(before).IsEqualTo("0");
		await Assert.That(write.Error).IsNull();
		await Assert.That(read.Body).Contains("vault");
		await Assert.That(await ScalarAsync(api.Deployment.AdminOf(database), "SELECT string_agg(DISTINCT tenant_id, ',') FROM entities WHERE title = 'vault'"))
			.IsEqualTo(tenant.DataTenantId);
		await Assert.That(await ScalarAsync(api.Deployment.Admin, "SELECT count(*) FROM entities WHERE title = 'vault'")).IsEqualTo("0");
		await Assert.That((await ada.ListProjectsAsync()).Body).DoesNotContain("vault");
	}

	[Test]
	public async Task A_dedicated_database_that_cannot_serve_fails_its_own_tenant_only_until_it_is_prepared()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var database = $"late_{api.Deployment.Number}";
		await api.Control.RegisterDedicatedTenantAsync(new NewTenant("late", "Late", new MemberSelector(MemberKey.ObjectId, ada.ObjectId)), database);
		using var client = new HttpClient();

		var missing = await ada.CreateProjectAsync("alpha", tenant: "late");
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {database}");
		var unprepared = await ada.CreateProjectAsync("alpha", tenant: "late");
		var other = await ada.CreateProjectAsync("beta");
		var ready = await client.GetAsync(new Uri(api.Host.Url, "/health/ready"));
		await api.RestartAsync();
		var prepared = await api.User(1).CreateProjectAsync("alpha", tenant: "late");

		await Assert.That(missing.Status).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(missing.Error).IsEqualTo("The database of the tenant 'late' is not available.");
		await Assert.That(unprepared.Status).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(other.Error).IsNull();
		await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(prepared.Error).IsNull();
	}

	[Test]
	public async Task A_dedicated_database_that_stops_serving_gives_503_for_its_own_tenant_and_serves_again_after_the_repair()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var database = $"broken_{api.Deployment.Number}";
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {database}");
		await api.Control.RegisterDedicatedTenantAsync(new NewTenant("broken", "Broken", new MemberSelector(MemberKey.ObjectId, ada.ObjectId)), database);
		await api.RestartAsync();
		ada = api.User(1);
		await Assert.That((await ada.CreateProjectAsync("alpha", tenant: "broken")).Error).IsNull();
		await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/themes", tenant: "broken")).Status).IsEqualTo(HttpStatusCode.OK);

		// The database refuses new connections and loses the open ones, as after a failure of its storage.
		await ExecuteAsync(api.Deployment.Admin, $"ALTER DATABASE {database} ALLOW_CONNECTIONS false");
		await ExecuteAsync(api.Deployment.Admin, $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{database}'");
		var rpc = await ada.ListProjectsAsync(tenant: "broken");
		var themes = await ada.SendAsync(HttpMethod.Get, "/api/themes", tenant: "broken");
		var site = await ada.SendAsync(HttpMethod.Get, "/api/project-groups", tenant: "broken");
		var other = await ada.ListProjectsAsync();
		await ExecuteAsync(api.Deployment.Admin, $"ALTER DATABASE {database} ALLOW_CONNECTIONS true");
		var repaired = await ada.ListProjectsAsync(tenant: "broken");

		await Assert.That(rpc.Status).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(rpc.Error).IsEqualTo("The database of the tenant 'broken' is not available.");
		await Assert.That(themes.Status).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(site.Status).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(other.Error).IsNull();
		await Assert.That(repaired.Body).Contains("alpha");
	}

	[Test]
	public async Task Events_stay_in_their_tenant_and_an_open_stream_ends_when_the_user_loses_the_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var bob = api.User(2);
		var grace = api.User(3);
		var team = await api.SharedTenantAsync("team", ada);
		await api.SharedTenantAsync("other", grace);
		await api.AddMemberAsync(team, bob, TenantRole.Reader);
		using var client = new HttpClient();
		// The website names the tenant of its event stream in the query, because EventSource sends no headers.
		await using var bobEvents = await EventStream.OpenAsync(client, bob.Request(HttpMethod.Get, "/events?tenant=team"));
		await using var graceEvents = await EventStream.OpenAsync(client, grace.Request(HttpMethod.Get, "/events", tenant: "other"));

		var first = await ada.CreateProjectAsync("alpha", tenant: "team");
		var seenByBob = await bobEvents.NextAsync();
		await Assert.That((await grace.CreateProjectAsync("beta", tenant: "other")).Error).IsNull();
		var seenByGrace = await graceEvents.NextAsync();
		var bobId = (await api.Control.ListUsersAsync()).Single(user => user.Subject == bob.ObjectId).Id;
		await api.Control.RemoveMemberAsync(team.Id, bobId);
		await Assert.That((await ada.CreateProjectAsync("gamma", tenant: "team")).Error).IsNull();
		var afterRemoval = await bobEvents.NextAsync();

		await Assert.That(first.Error).IsNull();
		await Assert.That(seenByBob).Contains(ProjectIdOf(first));
		await Assert.That(seenByGrace).IsNotNull().And.DoesNotContain(ProjectIdOf(first));
		await Assert.That(afterRemoval).IsNull();
	}

	[Test]
	public async Task Themes_and_instruction_overrides_belong_to_one_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var team = await api.SharedTenantAsync("team", ada);
		const string theme = """{"name":"Team theme","baseMode":"dark","tokens":{},"backgroundMode":"none","backgroundOpacity":0.85,"backgroundBlurPx":0,"surfaceOpacity":0.88,"surfaceBlurPx":14}""";
		const string instruction = """{"version":"0.0.0-production-test","key":"skill/tdd"}""";

		var created = await ada.SendAsync(HttpMethod.Post, "/api/themes", tenant: "team", HostedUser.Json(theme));
		var original = await ada.RpcAsync("readInstructionSource", instruction);
		using var source = JsonDocument.Parse((await ada.RpcAsync("readInstructionSource", instruction, tenant: "team")).Body);
		var current = source.RootElement.GetProperty("result");
		var saved = await ada.RpcAsync("saveInstructionSource", JsonSerializer.Serialize(new
		{
			version = "0.0.0-production-test",
			key = "skill/tdd",
			frontmatter = current.GetProperty("frontmatter").GetString(),
			body = "Only the team reads this.\n",
			expectedRevision = current.GetProperty("source").GetProperty("revision").GetInt64(),
		}), tenant: "team");

		await Assert.That(created.Status).IsEqualTo(HttpStatusCode.Created);
		await Assert.That(saved.Error).IsNull();
		await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/themes", tenant: "team")).Body).Contains("Team theme");
		await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/themes")).Body).DoesNotContain("Team theme");
		await Assert.That((await ada.RpcAsync("readInstructionSource", instruction, tenant: "team")).Body).Contains("Only the team reads this.");
		await Assert.That((await ada.RpcAsync("readInstructionSource", instruction)).Body).IsEqualTo(original.Body);
		// The purge of a tenant finds its Theme Studio rows by this owner prefix.
		await Assert.That(await ScalarAsync(api.Deployment.Admin, "SELECT owner_id FROM theme_studio_themes WHERE name = 'Team theme'"))
			.IsEqualTo($"{team.DataTenantId}:{ada.ObjectId}");
	}

	[Test]
	public async Task Accessible_tenants_can_be_listed_without_a_tenant_header_when_the_personal_tenant_is_archived_while_data_and_explicit_headers_stay_refused()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var bob = api.User(2);
		await Assert.That((await ada.ListProjectsAsync()).Status).IsEqualTo(HttpStatusCode.OK);
		var personal = await api.PersonalTenantAsync(ada);
		var team = await api.SharedTenantAsync("team", ada);
		var foreign = await api.SharedTenantAsync("foreign", bob);
		await api.Control.ArchiveTenantAsync(personal.Id);

		var siteList = await ada.SendAsync(HttpMethod.Get, "/api/tenants");
		var rpcList = await ada.RpcAsync(HostedTenantRpc.ListAccessibleMethod);

		await Assert.That(siteList.Status).IsEqualTo(HttpStatusCode.OK);
		using (var siteDoc = JsonDocument.Parse(siteList.Body))
		{
			var root = siteDoc.RootElement;
			await Assert.That(root.GetProperty("currentTenantId").GetString()).IsEqualTo(string.Empty);
			await Assert.That(root.GetProperty("personalTenantId").GetString()).IsEqualTo(personal.DataTenantId);
			await Assert.That(root.GetProperty("tenants").EnumerateArray().Select(t => t.GetProperty("id").GetString()!).ToArray())
				.IsEquivalentTo([team.DataTenantId]);
		}

		await Assert.That(rpcList.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(rpcList.Error).IsNull();
		using (var rpcDoc = JsonDocument.Parse(rpcList.Body))
		{
			var result = rpcDoc.RootElement.GetProperty("result");
			await Assert.That(result.GetProperty("currentTenantId").GetString()).IsEqualTo(string.Empty);
			await Assert.That(result.GetProperty("personalTenantId").GetString()).IsEqualTo(personal.DataTenantId);
			await Assert.That(result.GetProperty("tenants").EnumerateArray().Select(t => t.GetProperty("id").GetString()!).ToArray())
				.IsEquivalentTo([team.DataTenantId]);
		}

		// Explicit tenant header naming an archived, unknown, foreign, or blank tenant still returns 403 and never falls back.
		foreach (var badTenant in new[] { personal.DataTenantId, personal.Slug, foreign.Slug, "nobody", " " })
		{
			await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/tenants", tenant: badTenant)).Status)
				.IsEqualTo(HttpStatusCode.Forbidden).Because($"GET /api/tenants with tenant={badTenant}");
			await Assert.That((await ada.RpcAsync(HostedTenantRpc.ListAccessibleMethod, tenant: badTenant)).Status)
				.IsEqualTo(HttpStatusCode.Forbidden).Because($"RPC listAccessibleTenants with tenant={badTenant}");
		}

		// Data endpoints without a tenant header still default to the personal tenant and return 403 when it is archived.
		foreach (var (method, path) in new[]
		{
			(HttpMethod.Get, "/api/projects"),
			(HttpMethod.Get, "/api/themes"),
			(HttpMethod.Get, "/events"),
			(HttpMethod.Get, "/site-config.json"),
		})
		{
			await Assert.That((await ada.SendAsync(method, path)).Status)
				.IsEqualTo(HttpStatusCode.Forbidden).Because($"{method} {path}");
		}
		await Assert.That((await ada.ListProjectsAsync()).Status).IsEqualTo(HttpStatusCode.Forbidden);

		// An oversized POST /rpc without a tenant header is rejected immediately with 403 without buffering or parsing,
		// even when the JSON body names listAccessibleTenants (both with Content-Length and chunked).
		var paddedParams = $$"""{"pad":"{{new string('a', 5000)}}"}""";
		var oversizedWithLength = await ada.RpcAsync(HostedTenantRpc.ListAccessibleMethod, paddedParams);
		await Assert.That(oversizedWithLength.Status).IsEqualTo(HttpStatusCode.Forbidden);

		var oversizedJson = $$"""{"jsonrpc":"2.0","method":"{{HostedTenantRpc.ListAccessibleMethod}}","params":{{paddedParams}},"id":1}""";
		var chunkedContent = new StreamContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(oversizedJson)));
		chunkedContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
		using var chunkedRequest = ada.Request(HttpMethod.Post, "/rpc");
		chunkedRequest.Headers.TransferEncodingChunked = true;
		chunkedRequest.Content = chunkedContent;
		using var chunkedClient = new HttpClient();
		using var chunkedResponse = await chunkedClient.SendAsync(chunkedRequest);
		await Assert.That(chunkedResponse.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

		// When the user has zero active accessible tenants, listing without a header still returns 200 with an empty list.
		await api.Control.ArchiveTenantAsync(team.Id);
		var emptySite = await ada.SendAsync(HttpMethod.Get, "/api/tenants");
		await Assert.That(emptySite.Status).IsEqualTo(HttpStatusCode.OK);
		using (var emptyDoc = JsonDocument.Parse(emptySite.Body))
		{
			await Assert.That(emptyDoc.RootElement.GetProperty("tenants").GetArrayLength()).IsEqualTo(0);
			await Assert.That(emptyDoc.RootElement.GetProperty("currentTenantId").GetString()).IsEqualTo(string.Empty);
		}
	}

	[Test]
	public async Task Pending_and_denied_users_receive_structured_403_on_tenant_routes_and_can_use_self_service_access_request_endpoints()
	{
		await using var api = await HostedApi.StartAsync(
			("ACCESS_APPROVAL_MODE", "required"),
			("BOOTSTRAP_ADMIN_EMAIL", "admin@corp.example"));
		var admin = api.User(1, email: "admin@corp.example", emailVerified: true);
		var pending = api.User(2, email: "newcomer@corp.example", emailVerified: true);
		var denied = api.User(3, email: "blocked@corp.example", emailVerified: true);
		var preassigned = api.User(4, email: "invited@corp.example", emailVerified: true);

		// Bootstrap Instance admin auto-approves on first sign-in and creates a shared tenant with a pre-assignment.
		await Assert.That((await admin.CreateProjectAsync("admin-project")).Error).IsNull();
		var team = await api.SharedTenantAsync("team", admin);
		await api.Control.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "invited@corp.example"), TenantRole.Writer);

		// Pre-assigned verified-email user auto-approves and receives their Personal tenant immediately.
		await Assert.That((await preassigned.CreateProjectAsync("invited-project")).Error).IsNull();
		await Assert.That((await api.PersonalTenantAsync(preassigned)).Kind).IsEqualTo(TenantKind.Personal);

		// Pending user is blocked from all tenant RPC and data routes with structured HTTP 403 and gets no Personal tenant.
		foreach (var answer in new[]
		{
			await pending.CreateProjectAsync("ghost"),
			await pending.ListProjectsAsync(),
			await pending.RpcAsync(HostedTenantRpc.ListAccessibleMethod),
			await pending.SendAsync(HttpMethod.Get, "/api/tenants"),
			await pending.SendAsync(HttpMethod.Get, "/site-config.json"),
			await pending.SendAsync(HttpMethod.Get, "/events"),
			await pending.SendAsync(HttpMethod.Get, "/api/projects"),
		})
		{
			await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.Forbidden).Because(answer.Body);
			using var doc = JsonDocument.Parse(answer.Body);
			await Assert.That(doc.RootElement.GetProperty("code").GetString()).IsEqualTo("access_pending");
			await Assert.That(doc.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo("pending");
			await Assert.That(doc.RootElement.GetProperty("error").GetString()).IsNotEmpty();
		}

		// Pending user can read their status and submit/update their optional request note without creating a Personal tenant.
		var initialStatus = await pending.SendAsync(HttpMethod.Get, "/api/access-request");
		await Assert.That(initialStatus.Status).IsEqualTo(HttpStatusCode.OK).Because(initialStatus.Body);
		using (var doc = JsonDocument.Parse(initialStatus.Body))
		{
			await Assert.That(doc.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo("pending");
			await Assert.That(doc.RootElement.GetProperty("email").GetString()).IsEqualTo("newcomer@corp.example");
			await Assert.That(doc.RootElement.GetProperty("requestNote").ValueKind).IsEqualTo(JsonValueKind.Null);
		}

		var updatedNote = await pending.SendAsync(
			HttpMethod.Post, "/api/access-request/note", content: HostedUser.Json("""{"requestNote":"Need access for Q1 planning"}"""));
		await Assert.That(updatedNote.Status).IsEqualTo(HttpStatusCode.OK).Because(updatedNote.Body);
		using (var doc = JsonDocument.Parse(updatedNote.Body))
		{
			await Assert.That(doc.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo("pending");
			await Assert.That(doc.RootElement.GetProperty("requestNote").GetString()).IsEqualTo("Need access for Q1 planning");
		}

		// Self-service RPC methods also work for Pending users without a tenant header, while explicit tenant headers stay 403.
		var pendingRpcStatus = await pending.RpcAsync(HostedTenantRpc.GetAccessRequestStatusMethod);
		await Assert.That(pendingRpcStatus.Status).IsEqualTo(HttpStatusCode.OK).Because(pendingRpcStatus.Body);
		await Assert.That(pendingRpcStatus.Error).IsNull();
		using (var doc = JsonDocument.Parse(pendingRpcStatus.Body))
		{
			await Assert.That(doc.RootElement.GetProperty("result").GetProperty("approvalStatus").GetString()).IsEqualTo("pending");
			await Assert.That(doc.RootElement.GetProperty("result").GetProperty("requestNote").GetString()).IsEqualTo("Need access for Q1 planning");
		}

		var pendingRpcNote = await pending.RpcAsync(HostedTenantRpc.UpdateAccessRequestNoteMethod, """{"requestNote":"Updated via RPC"}""");
		await Assert.That(pendingRpcNote.Status).IsEqualTo(HttpStatusCode.OK).Because(pendingRpcNote.Body);
		await Assert.That(pendingRpcNote.Error).IsNull();
		using (var doc = JsonDocument.Parse(pendingRpcNote.Body))
		{
			await Assert.That(doc.RootElement.GetProperty("result").GetProperty("requestNote").GetString()).IsEqualTo("Updated via RPC");
		}

		await Assert.That((await pending.RpcAsync(HostedTenantRpc.GetAccessRequestStatusMethod, tenant: "team")).Status)
			.IsEqualTo(HttpStatusCode.Forbidden);

		// Denied user is recorded once, gets structured 403 on tenant routes, and cannot update note or submit duplicate requests.
		await Assert.That((await denied.SendAsync(HttpMethod.Get, "/api/access-request")).Status).IsEqualTo(HttpStatusCode.OK);
		var deniedUser = (await api.Control.ListUsersAsync()).Single(u => u.Subject == denied.ObjectId);
		await api.Control.DenyUserAsync(deniedUser.Id);

		foreach (var answer in new[]
		{
			await denied.CreateProjectAsync("ghost"),
			await denied.ListProjectsAsync(),
			await denied.RpcAsync(HostedTenantRpc.ListAccessibleMethod),
			await denied.SendAsync(HttpMethod.Get, "/api/tenants"),
			await denied.SendAsync(HttpMethod.Get, "/site-config.json"),
		})
		{
			await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.Forbidden).Because(answer.Body);
			using var doc = JsonDocument.Parse(answer.Body);
			await Assert.That(doc.RootElement.GetProperty("code").GetString()).IsEqualTo("access_denied");
			await Assert.That(doc.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo("denied");
		}

		var deniedStatus = await denied.SendAsync(HttpMethod.Get, "/api/access-request");
		await Assert.That(deniedStatus.Status).IsEqualTo(HttpStatusCode.OK);
		using (var doc = JsonDocument.Parse(deniedStatus.Body))
		{
			await Assert.That(doc.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo("denied");
		}

		var deniedRpcStatus = await denied.RpcAsync(HostedTenantRpc.GetAccessRequestStatusMethod);
		await Assert.That(deniedRpcStatus.Status).IsEqualTo(HttpStatusCode.OK).Because(deniedRpcStatus.Body);
		await Assert.That(deniedRpcStatus.Error).IsNull();
		using (var doc = JsonDocument.Parse(deniedRpcStatus.Body))
		{
			await Assert.That(doc.RootElement.GetProperty("result").GetProperty("approvalStatus").GetString()).IsEqualTo("denied");
		}

		var deniedRpcNote = await denied.RpcAsync(HostedTenantRpc.UpdateAccessRequestNoteMethod, """{"requestNote":"Retry via RPC"}""");
		await Assert.That(deniedRpcNote.Error).Contains("pending");

		var deniedNoteAttempt = await denied.SendAsync(
			HttpMethod.Post, "/api/access-request/note", content: HostedUser.Json("""{"requestNote":"Retry request"}"""));
		await Assert.That(deniedNoteAttempt.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity);

		// Neither Pending nor Denied users received a Personal tenant or wrote any data-database rows.
		var pendingUser = (await api.Control.ListUsersAsync()).Single(u => u.Subject == pending.ObjectId);
		await Assert.That(await api.Control.ListTenantsForUserAsync(pendingUser.Id)).IsEmpty();
		await Assert.That(await api.Control.ListTenantsForUserAsync(deniedUser.Id)).IsEmpty();
		await Assert.That((await api.Control.ListUsersAsync()).Count(u => u.Subject == denied.ObjectId)).IsEqualTo(1);
		await Assert.That(await ScalarAsync(api.Deployment.Admin, "SELECT count(*) FROM entities WHERE title = 'ghost'")).IsEqualTo("0");
	}

	private static string ProjectIdOf(Answer created)
	{
		using var document = JsonDocument.Parse(created.Body);
		return document.RootElement.GetProperty("result").GetProperty("project").GetProperty("id").GetString()!;
	}

	/// <summary>An open <c>/events</c> stream.</summary>
	private sealed class EventStream(HttpResponseMessage response, StreamReader reader) : IAsyncDisposable
	{
		public static async Task<EventStream> OpenAsync(HttpClient client, HttpRequestMessage request)
		{
			var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
			var stream = new EventStream(response, new StreamReader(await response.Content.ReadAsStreamAsync()));
			await Assert.That(await stream.NextAsync()).Contains("connected");
			return stream;
		}

		/// <summary>The data of the next event, or null when the server ended the stream.</summary>
		public async Task<string?> NextAsync()
		{
			using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
			while (await reader.ReadLineAsync(deadline.Token) is { } line)
			{
				if (line.StartsWith("data: ", StringComparison.Ordinal))
				{
					return line["data: ".Length..];
				}
			}

			return null;
		}

		public ValueTask DisposeAsync()
		{
			reader.Dispose();
			response.Dispose();
			return ValueTask.CompletedTask;
		}
	}
}
