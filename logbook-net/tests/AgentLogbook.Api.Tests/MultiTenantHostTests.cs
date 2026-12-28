using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// End-to-end host tests for multi-tenant database routing, header validation, per-database theme seeding/caches,
/// and tenant-name-keyed live events against two real PostgreSQL databases.
/// </summary>
public class MultiTenantHostTests
{
	private sealed record TestDatabase(string Name, string Url, string ConnectionString);

	private static Lazy<Task<PostgreSqlContainer>> Server => RealDatabaseServer.Server;

	private static async Task<TestDatabase> NewDatabaseAsync(string prefix)
	{
		var container = await Server.Value;
		var name = $"{prefix}_{Guid.NewGuid():N}";
		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"CREATE DATABASE {name}").ExecuteNonQueryAsync();
		}

		var url = $"postgres://{PostgreSqlBuilder.DefaultUsername}:{PostgreSqlBuilder.DefaultPassword}@{container.Hostname}:{container.GetMappedPublicPort(5432)}/{name}";
		var connectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name }.ConnectionString;
		return new TestDatabase(name, url, connectionString);
	}

	private static async Task<(LocalApiHost Host, string Home, TestDatabase DefaultDb)> StartHostWithTenantsAsync(
		params (string Name, string Database)[] extraTenants)
	{
		var defaultDb = await NewDatabaseAsync("mt_default");
		var home = Directory.CreateTempSubdirectory("mt-host-shipyard-").FullName;
		var logbookDir = Path.Combine(home, "logbook");
		Directory.CreateDirectory(logbookDir);
		var settingsJson = JsonSerializer.Serialize(new
		{
			tenants = extraTenants.Select(t => new { name = t.Name, database = t.Database }).ToArray(),
		});
		await File.WriteAllTextAsync(Path.Combine(logbookDir, "local-api.settings.json"), settingsJson);

		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => defaultDb.Url,
			_ => null,
		};

		var host = await LocalApiHost.StartAsync("9.9.9", Environment, "tester");
		return (host, home, defaultDb);
	}

	private static async Task<(LocalApiHost Host, string Home, TestDatabase DefaultDb, TestDatabase WorkDb)> StartTwoTenantHostAsync()
	{
		var workDb = await NewDatabaseAsync("mt_work");
		var (host, home, defaultDb) = await StartHostWithTenantsAsync(("work", workDb.Name));
		return (host, home, defaultDb, workDb);
	}

	private static async Task<JsonElement> PostRpcAsync(
		HttpClient client,
		string method,
		object? parameters = null,
		string? tenant = null,
		string? projectIdentity = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new Dictionary<string, object?>
			{
				["jsonrpc"] = "2.0",
				["id"] = 1,
				["method"] = method,
				["params"] = parameters,
			}),
		};
		if (tenant is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, tenant);
		}

		if (projectIdentity is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.ProjectIdentityHeader, projectIdentity);
		}

		using var response = await client.SendAsync(request);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		return JsonElement.Parse(await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task Host_routes_requests_by_header_isolates_two_databases_and_keeps_local_tenant_id()
	{
		var (host, home, defaultDb, workDb) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// No header -> default database.
				var defaultInit = await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, projectIdentity: "repo-default");
				await Assert.That(defaultInit.GetProperty("result").GetProperty("tenantId").GetString()).IsEqualTo("local-tester");
				await PostRpcAsync(
					client,
					EntityRpc.CreateMethod,
					new { kind = "issue", title = "Issue in default" },
					projectIdentity: "repo-default");

				// Registered tenant header -> work database, same local-<OS user> tenant id.
				var workInit = await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "work", projectIdentity: "repo-work");
				await Assert.That(workInit.GetProperty("result").GetProperty("tenantId").GetString()).IsEqualTo("local-tester");
				await PostRpcAsync(
					client,
					EntityRpc.CreateMethod,
					new { kind = "issue", title = "Issue in work" },
					tenant: "work",
					projectIdentity: "repo-work");

				// Default sees only default's issue; work sees only work's issue.
				var defaultIssues = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "issue" }, projectIdentity: "repo-default");
				var workIssues = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "issue" }, tenant: "work", projectIdentity: "repo-work");
				var defaultAsWorkProject = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" });
				var workProjects = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "work");

				await Assert.That(defaultIssues.GetProperty("result").EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToArray())
					.IsEquivalentTo(["Issue in default"]);
				await Assert.That(workIssues.GetProperty("result").EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToArray())
					.IsEquivalentTo(["Issue in work"]);
				await Assert.That(defaultAsWorkProject.GetProperty("result").EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToArray())
					.DoesNotContain("repo-work");
				await Assert.That(workProjects.GetProperty("result").EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToArray())
					.DoesNotContain("repo-default");

				// Direct query routes to each database independently.
				using var defaultQuery = await client.PostAsJsonAsync(DirectQuery.Path, new { statement = "SELECT current_database() AS db" });
				using var workQueryRequest = new HttpRequestMessage(HttpMethod.Post, DirectQuery.Path)
				{
					Content = JsonContent.Create(new { statement = "SELECT current_database() AS db" }),
				};
				workQueryRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "work");
				using var workQuery = await client.SendAsync(workQueryRequest);

				await Assert.That(defaultQuery.StatusCode).IsEqualTo(HttpStatusCode.OK);
				await Assert.That(workQuery.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var defaultDbActual = JsonElement.Parse(await defaultQuery.Content.ReadAsStringAsync()).GetProperty("rows")[0].GetProperty("db").GetString();
				var workDbActual = JsonElement.Parse(await workQuery.Content.ReadAsStringAsync()).GetProperty("rows")[0].GetProperty("db").GetString();
				await Assert.That(defaultDbActual).IsEqualTo(defaultDb.Name);
				await Assert.That(workDbActual).IsEqualTo(workDb.Name);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Unregistered_or_blank_tenant_header_returns_error_and_never_falls_back_to_default()
	{
		var (host, home, _, _) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				var missingRpc = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "unknown");
				await Assert.That(missingRpc.TryGetProperty("error", out var missingError)).IsTrue();
				await Assert.That(missingError.GetProperty("message").GetString()).Contains("unknown");

				var blankRpc = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "   ");
				await Assert.That(blankRpc.TryGetProperty("error", out _)).IsTrue();

				using var dqRequest = new HttpRequestMessage(HttpMethod.Post, DirectQuery.Path)
				{
					Content = JsonContent.Create(new { statement = "SELECT 1" }),
				};
				dqRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "unknown");
				using var dqResponse = await client.SendAsync(dqRequest);
				await Assert.That(dqResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

				using var themeRequest = new HttpRequestMessage(HttpMethod.Get, "/api/themes/active");
				themeRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "unknown");
				using var themeResponse = await client.SendAsync(themeRequest);
				await Assert.That(themeResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

				using var eventsRequest = new HttpRequestMessage(HttpMethod.Get, "/events");
				eventsRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "unknown");
				using var eventsResponse = await client.SendAsync(eventsRequest);
				await Assert.That(eventsResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Theme_seeding_and_caches_work_independently_for_each_database()
	{
		var (host, home, _, _) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// Seed default first (populates default's PostgresThemeStore seededOwners cache for local-tester:tester).
				using var defaultActive = await client.GetAsync("/api/themes/active");
				await Assert.That(defaultActive.StatusCode).IsEqualTo(HttpStatusCode.OK);

				// Work must still seed its own database independently for the exact same ownerId.
				using var workActiveRequest = new HttpRequestMessage(HttpMethod.Get, "/api/themes/active");
				workActiveRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "work");
				using var workActive = await client.SendAsync(workActiveRequest);
				await Assert.That(workActive.StatusCode).IsEqualTo(HttpStatusCode.OK);

				// Create a custom theme in work; it must not appear in default.
				using var createWorkThemeRequest = new HttpRequestMessage(HttpMethod.Post, "/api/themes")
				{
					Content = JsonContent.Create(new
					{
						name = "Work Custom Theme",
						baseMode = "dark",
						tokens = new Dictionary<string, string>(),
						backgroundMode = "solid",
						backgroundOpacity = 1.0,
						backgroundBlurPx = 0,
						surfaceOpacity = 1.0,
						surfaceBlurPx = 0,
					}),
				};
				createWorkThemeRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "work");
				using var createdWorkTheme = await client.SendAsync(createWorkThemeRequest);
				await Assert.That(createdWorkTheme.StatusCode).IsEqualTo(HttpStatusCode.Created);

				using var workListRequest = new HttpRequestMessage(HttpMethod.Get, "/api/themes");
				workListRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "work");
				using var workListResponse = await client.SendAsync(workListRequest);
				var workThemes = JsonElement.Parse(await workListResponse.Content.ReadAsStringAsync())
					.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();

				using var defaultListResponse = await client.GetAsync("/api/themes");
				var defaultThemes = JsonElement.Parse(await defaultListResponse.Content.ReadAsStringAsync())
					.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();

				await Assert.That(workThemes).Contains("Work Custom Theme");
				await Assert.That(defaultThemes).DoesNotContain("Work Custom Theme");
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Live_events_are_keyed_by_registered_tenant_name_not_shared_tenant_id()
	{
		var (host, home, _, _) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, projectIdentity: "repo-default");
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "work", projectIdentity: "repo-work");

				using var defaultStreamRequest = new HttpRequestMessage(HttpMethod.Get, "/events");
				using var workStreamRequest = new HttpRequestMessage(HttpMethod.Get, "/events");
				workStreamRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "work");

				using var defaultStreamResponse = await client.SendAsync(defaultStreamRequest, HttpCompletionOption.ResponseHeadersRead);
				using var workStreamResponse = await client.SendAsync(workStreamRequest, HttpCompletionOption.ResponseHeadersRead);

				using var defaultReader = new StreamReader(await defaultStreamResponse.Content.ReadAsStreamAsync(), Encoding.UTF8);
				using var workReader = new StreamReader(await workStreamResponse.Content.ReadAsStreamAsync(), Encoding.UTF8);

				// Drain initial connected events.
				await ReadNextDataLineAsync(defaultReader, TimeSpan.FromSeconds(5));
				await ReadNextDataLineAsync(workReader, TimeSpan.FromSeconds(5));

				// Write in work.
				await PostRpcAsync(
					client,
					EntityRpc.CreateMethod,
					new { kind = "issue", title = "Work event issue" },
					tenant: "work",
					projectIdentity: "repo-work");

				// Work stream receives the event; default stream does not.
				var workEvent = await ReadNextDataLineAsync(workReader, TimeSpan.FromSeconds(5));
				await Assert.That(workEvent).IsNotNull();

				var defaultEvent = await ReadNextDataLineAsync(defaultReader, TimeSpan.FromMilliseconds(350));
				await Assert.That(defaultEvent).IsNull();
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Host_opens_only_default_at_start_and_opens_other_tenant_on_first_request()
	{
		var (host, home, defaultDb, workDb) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// Before any request to work: work's database must still be empty (not opened at host start).
				await using (var workCheck = NpgsqlDataSource.Create(workDb.ConnectionString))
				{
					var tableCount = (long)(await workCheck.CreateCommand(
						"SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'").ExecuteScalarAsync())!;
					await Assert.That(tableCount).IsEqualTo(0L);
				}

				// Host reports default as open and work as unopened.
				using var beforeResponse = await client.GetAsync("/local/tenants");
				await Assert.That(beforeResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var beforeTenants = JsonElement.Parse(await beforeResponse.Content.ReadAsStringAsync())
					.GetProperty("tenants").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
				await Assert.That(beforeTenants["default"].GetProperty("database").GetString()).IsEqualTo(defaultDb.Name);
				await Assert.That(beforeTenants["default"].GetProperty("state").GetString()).IsEqualTo("open");
				await Assert.That(beforeTenants["work"].GetProperty("database").GetString()).IsEqualTo(workDb.Name);
				await Assert.That(beforeTenants["work"].GetProperty("state").GetString()).IsEqualTo("unopened");

				// First request to work opens its pool, applies schema, and serves the request.
				var workInit = await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "work", projectIdentity: "repo-work");
				await Assert.That(workInit.GetProperty("result").GetProperty("tenantId").GetString()).IsEqualTo("local-tester");

				// Host now reports work as open (both via HTTP and in-process API).
				using var afterResponse = await client.GetAsync("/local/tenants");
				await Assert.That(afterResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var afterTenants = JsonElement.Parse(await afterResponse.Content.ReadAsStringAsync())
					.GetProperty("tenants").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
				await Assert.That(afterTenants["work"].GetProperty("state").GetString()).IsEqualTo("open");

				var statuses = host.GetTenantStatuses().ToDictionary(s => s.Name);
				await Assert.That(statuses["default"].State).IsEqualTo(LocalTenantState.Open);
				await Assert.That(statuses["work"].State).IsEqualTo(LocalTenantState.Open);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Missing_unreachable_and_newer_tenant_databases_fail_only_their_own_requests_while_others_keep_working()
	{
		var container = await Server.Value;
		var workDb = await NewDatabaseAsync("mt_work");
		var unreachableDb = await NewDatabaseAsync("mt_unreachable");
		var newerDb = await NewDatabaseAsync("mt_newer");
		var missingDbName = $"mt_missing_{Guid.NewGuid():N}";

		// Make unreachableDb refuse connections.
		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"ALTER DATABASE {unreachableDb.Name} WITH ALLOW_CONNECTIONS false").ExecuteNonQueryAsync();
		}

		// Seed newerDb with an unknown future ledger entry.
		await using (var newerSource = NpgsqlDataSource.Create(newerDb.ConnectionString))
		{
			await newerSource.CreateCommand(
				"CREATE TABLE schema_migrations (id text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now()); "
				+ "INSERT INTO schema_migrations (id) VALUES ('agent-logbook-future-999');")
				.ExecuteNonQueryAsync();
		}

		var (host, home, _) = await StartHostWithTenantsAsync(
			("work", workDb.Name),
			("missing", missingDbName),
			("unreachable", unreachableDb.Name),
			("newer", newerDb.Name));
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// Host started cleanly with only default open.
				var initial = host.GetTenantStatuses().ToDictionary(s => s.Name);
				await Assert.That(initial["default"].State).IsEqualTo(LocalTenantState.Open);
				await Assert.That(initial["work"].State).IsEqualTo(LocalTenantState.Unopened);
				await Assert.That(initial["missing"].State).IsEqualTo(LocalTenantState.Unopened);
				await Assert.That(initial["unreachable"].State).IsEqualTo(LocalTenantState.Unopened);
				await Assert.That(initial["newer"].State).IsEqualTo(LocalTenantState.Unopened);

				// Missing tenant fails across RPC, direct-query, themes, and events.
				var missingRpc = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "missing");
				await Assert.That(missingRpc.TryGetProperty("error", out var missingRpcError)).IsTrue();
				await Assert.That(missingRpcError.GetProperty("message").GetString()).Contains("missing");

				using var missingDqRequest = new HttpRequestMessage(HttpMethod.Post, DirectQuery.Path)
				{
					Content = JsonContent.Create(new { statement = "SELECT 1" }),
				};
				missingDqRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "missing");
				using var missingDqResponse = await client.SendAsync(missingDqRequest);
				await Assert.That(missingDqResponse.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);

				using var missingThemeRequest = new HttpRequestMessage(HttpMethod.Get, "/api/themes/active");
				missingThemeRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "missing");
				using var missingThemeResponse = await client.SendAsync(missingThemeRequest);
				await Assert.That(missingThemeResponse.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);

				using var missingEventsRequest = new HttpRequestMessage(HttpMethod.Get, "/events");
				missingEventsRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "missing");
				using var missingEventsResponse = await client.SendAsync(missingEventsRequest);
				await Assert.That(missingEventsResponse.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);

				// Unreachable tenant fails its own requests.
				var unreachableRpc = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "unreachable");
				await Assert.That(unreachableRpc.TryGetProperty("error", out var unreachableError)).IsTrue();
				await Assert.That(unreachableError.GetProperty("message").GetString()).Contains("unreachable");

				// Newer schema tenant fails its own requests.
				var newerRpc = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "newer");
				await Assert.That(newerRpc.TryGetProperty("error", out var newerError)).IsTrue();
				await Assert.That(newerError.GetProperty("message").GetString()).Contains("agent-logbook-future-999");

				// Default and healthy work tenant keep working.
				var defaultInit = await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, projectIdentity: "repo-default");
				await Assert.That(defaultInit.TryGetProperty("result", out _)).IsTrue();
				var workInit = await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "work", projectIdentity: "repo-work");
				await Assert.That(workInit.TryGetProperty("result", out _)).IsTrue();

				// Host reports exact remembered states with reasons for all broken tenants.
				using var statusResponse = await client.GetAsync("/local/tenants");
				await Assert.That(statusResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var reported = JsonElement.Parse(await statusResponse.Content.ReadAsStringAsync())
					.GetProperty("tenants").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);

				await Assert.That(reported["default"].GetProperty("state").GetString()).IsEqualTo("open");
				await Assert.That(reported["work"].GetProperty("state").GetString()).IsEqualTo("open");
				await Assert.That(reported["missing"].GetProperty("state").GetString()).IsEqualTo("failed");
				await Assert.That(reported["missing"].GetProperty("reason").GetString()).IsNotNull().And.IsNotEmpty();
				await Assert.That(reported["unreachable"].GetProperty("state").GetString()).IsEqualTo("failed");
				await Assert.That(reported["unreachable"].GetProperty("reason").GetString()).IsNotNull().And.IsNotEmpty();
				await Assert.That(reported["newer"].GetProperty("state").GetString()).IsEqualTo("failed");
				await Assert.That(reported["newer"].GetProperty("reason").GetString()).Contains("agent-logbook-future-999");
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Missing_default_database_still_stops_host_start()
	{
		var container = await Server.Value;
		var missingDefaultUrl = $"postgres://{PostgreSqlBuilder.DefaultUsername}:{PostgreSqlBuilder.DefaultPassword}@{container.Hostname}:{container.GetMappedPublicPort(5432)}/mt_missing_default_{Guid.NewGuid():N}";
		var home = Directory.CreateTempSubdirectory("mt-missing-default-shipyard-").FullName;
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => missingDefaultUrl,
			_ => null,
		};

		try
		{
			await Assert.That(async () => await LocalApiHost.StartAsync("9.9.9", Environment, "tester"))
				.Throws<LocalApiStartupException>();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Post_local_tenants_creates_database_registers_live_and_copies_themes_and_instruction_overrides()
	{
		var container = await Server.Value;
		var (host, home, _) = await StartHostWithTenantsAsync();
		var tenantName = $"t-{Guid.NewGuid():N}"[..12];
		var expectedDb = LocalTenantRegistry.DatabaseNameFor(tenantName);
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// Seed default themes and create + activate a custom theme in default.
				using var seedResponse = await client.GetAsync("/api/themes/active");
				await Assert.That(seedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				using var createThemeResponse = await client.PostAsJsonAsync("/api/themes", new
				{
					name = "Copied Custom Theme",
					baseMode = "dark",
					tokens = new Dictionary<string, string> { ["--accent"] = "#123456" },
					backgroundMode = "solid",
					backgroundOpacity = 1.0,
					backgroundBlurPx = 0,
					surfaceOpacity = 1.0,
					surfaceBlurPx = 0,
				});
				await Assert.That(createThemeResponse.StatusCode).IsEqualTo(HttpStatusCode.Created);
				var createdThemeId = JsonElement.Parse(await createThemeResponse.Content.ReadAsStringAsync()).GetProperty("id").GetString()!;
				using var activateResponse = await client.PostAsync($"/api/themes/{createdThemeId}/activate", null);
				await Assert.That(activateResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);

				// Create an instruction override and a personal fragment in default.
				var sourceBefore = await PostRpcAsync(client, InstructionRpc.ReadSourceMethod, new { version = "9.9.9", key = "skill/plan" });
				var originalFrontmatter = sourceBefore.GetProperty("result").GetProperty("frontmatter").GetString()!;
				var originalBody = sourceBefore.GetProperty("result").GetProperty("body").GetString()!;
				var saveResult = await PostRpcAsync(client, InstructionRpc.SaveSourceMethod, new
				{
					version = "9.9.9",
					key = "skill/plan",
					frontmatter = originalFrontmatter,
					body = originalBody + "\nCustom copied note.\n",
					expectedRevision = 1,
				});
				await Assert.That(saveResult.TryGetProperty("result", out _)).IsTrue();

				var fragmentResult = await PostRpcAsync(client, InstructionRpc.CreateFragmentMethod, new
				{
					version = "9.9.9",
					key = "fragment/personal-copied",
					body = "Personal fragment content.\n",
				});
				await Assert.That(fragmentResult.TryGetProperty("result", out _)).IsTrue();

				// Add the new tenant through the running host.
				using var addResponse = await client.PostAsJsonAsync("/local/tenants", new { name = tenantName });
				await Assert.That(addResponse.StatusCode).IsEqualTo(HttpStatusCode.Created);
				var added = JsonElement.Parse(await addResponse.Content.ReadAsStringAsync());
				await Assert.That(added.GetProperty("name").GetString()).IsEqualTo(tenantName);
				await Assert.That(added.GetProperty("database").GetString()).IsEqualTo(expectedDb);
				await Assert.That(added.GetProperty("state").GetString()).IsEqualTo("open");

				// Persisted in local-api.settings.json.
				var folder = AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.Resolve(
					key => key == "AGENT_SHIPYARD_HOME" ? home : null,
					home);
				var persisted = LocalTenantRegistry.Read(folder, "default_db");
				await Assert.That(persisted.TryGet(tenantName, out var entry)).IsTrue();
				await Assert.That(entry!.Database).IsEqualTo(expectedDb);

				// Immediately usable without restarting the host.
				var newTenantInit = await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: tenantName, projectIdentity: "repo-new");
				await Assert.That(newTenantInit.GetProperty("result").GetProperty("tenantId").GetString()).IsEqualTo("local-tester");

				// New tenant has the copied custom theme and active selection from default.
				using var newActiveRequest = new HttpRequestMessage(HttpMethod.Get, "/api/themes/active");
				newActiveRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, tenantName);
				using var newActiveResponse = await client.SendAsync(newActiveRequest);
				await Assert.That(newActiveResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var newActive = JsonElement.Parse(await newActiveResponse.Content.ReadAsStringAsync());
				await Assert.That(newActive.GetProperty("name").GetString()).IsEqualTo("Copied Custom Theme");

				// New tenant has the copied instruction override and personal fragment from default.
				var copiedSource = await PostRpcAsync(client, InstructionRpc.ReadSourceMethod, new { version = "9.9.9", key = "skill/plan" }, tenant: tenantName);
				await Assert.That(copiedSource.GetProperty("result").GetProperty("body").GetString()).Contains("Custom copied note.");
				await Assert.That(copiedSource.GetProperty("result").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");

				var copiedFragment = await PostRpcAsync(client, InstructionRpc.ReadSourceMethod, new { version = "9.9.9", key = "fragment/personal-copied" }, tenant: tenantName);
				await Assert.That(copiedFragment.GetProperty("result").GetProperty("body").GetString()).Contains("Personal fragment content.");

				// Listed as open in GET /local/tenants.
				using var listResponse = await client.GetAsync("/local/tenants");
				var tenants = JsonElement.Parse(await listResponse.Content.ReadAsStringAsync())
					.GetProperty("tenants").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
				await Assert.That(tenants[tenantName].GetProperty("database").GetString()).IsEqualTo(expectedDb);
				await Assert.That(tenants[tenantName].GetProperty("state").GetString()).IsEqualTo("open");

				// Duplicate name is refused with 409 Conflict.
				using var dupResponse = await client.PostAsJsonAsync("/local/tenants", new { name = tenantName });
				await Assert.That(dupResponse.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
			}
		}
		finally
		{
			await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
			{
				await admin.CreateCommand($"DROP DATABASE IF EXISTS \"{expectedDb}\" WITH (FORCE)").ExecuteNonQueryAsync();
			}

			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Post_local_tenants_refuses_bad_names_reserved_default_and_non_json_or_non_loopback_requests()
	{
		var (host, home, _) = await StartHostWithTenantsAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				using var reservedResponse = await client.PostAsJsonAsync("/local/tenants", new { name = "default" });
				await Assert.That(reservedResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
				await Assert.That(await reservedResponse.Content.ReadAsStringAsync()).Contains("reserved");

				using var badCharsResponse = await client.PostAsJsonAsync("/local/tenants", new { name = "Bad_Name" });
				await Assert.That(badCharsResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

				using var tooLongResponse = await client.PostAsJsonAsync("/local/tenants", new { name = new string('a', 33) });
				await Assert.That(tooLongResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

				using var plain = new StringContent("""{"name":"valid"}""", Encoding.UTF8, "text/plain");
				using var plainResponse = await client.PostAsync("/local/tenants", plain);
				await Assert.That(plainResponse.StatusCode).IsEqualTo(HttpStatusCode.UnsupportedMediaType);

				using var rebound = new HttpRequestMessage(HttpMethod.Post, "/local/tenants") { Content = JsonContent.Create(new { name = "valid" }) };
				rebound.Headers.Host = "attacker.example";
				using var reboundResponse = await client.SendAsync(rebound);
				await Assert.That(reboundResponse.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Post_local_tenants_fails_with_clear_message_when_role_lacks_CREATEDB()
	{
		var container = await Server.Value;
		var roleName = $"nocreatedb_{Guid.NewGuid():N}"[..24];
		var defaultDbName = $"mt_nocreatedb_{Guid.NewGuid():N}";
		var home = Directory.CreateTempSubdirectory("mt-nocreatedb-shipyard-").FullName;

		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"CREATE ROLE \"{roleName}\" LOGIN PASSWORD 'pw' NOCREATEDB NOSUPERUSER").ExecuteNonQueryAsync();
			await admin.CreateCommand($"CREATE DATABASE \"{defaultDbName}\" OWNER \"{roleName}\"").ExecuteNonQueryAsync();
		}

		var roleUrl = $"postgres://{roleName}:pw@{container.Hostname}:{container.GetMappedPublicPort(5432)}/{defaultDbName}";
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => roleUrl,
			_ => null,
		};

		try
		{
			await using var host = await LocalApiHost.StartAsync("9.9.9", Environment, "tester");
			using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

			using var response = await client.PostAsJsonAsync("/local/tenants", new { name = "blocked-tenant" });
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
			var body = await response.Content.ReadAsStringAsync();
			await Assert.That(body).Contains("CREATEDB");
		}
		finally
		{
			await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
			{
				await admin.CreateCommand($"DROP DATABASE IF EXISTS \"{defaultDbName}\" WITH (FORCE)").ExecuteNonQueryAsync();
				await admin.CreateCommand($"DROP ROLE IF EXISTS \"{roleName}\"").ExecuteNonQueryAsync();
			}

			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_routed_local_host_offers_the_external_editor()
	{
		var (host, home, _, _) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				var config = JsonElement.Parse(await client.GetStringAsync("/site-config.json"));

				await Assert.That(config.GetProperty("localEditor").GetBoolean()).IsTrue();
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Site_config_lists_registered_tenants_and_site_routes_use_chosen_tenant()
	{
		var (host, home, _, _) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// /site-config.json lists every registered local tenant in registry order.
				using var configResponse = await client.GetAsync("/site-config.json");
				await Assert.That(configResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var config = JsonElement.Parse(await configResponse.Content.ReadAsStringAsync());
				await Assert.That(config.GetProperty("currentTenant").GetString()).IsEqualTo("default");
				var tenantIds = config.GetProperty("availableTenants").EnumerateArray()
					.Select(t => t.GetProperty("id").GetString()!)
					.ToArray();
				await Assert.That(tenantIds).IsEquivalentTo(["default", "work"]);

				// Create distinct projects in default and work.
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, projectIdentity: "repo-default");
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "work", projectIdentity: "repo-work");

				// /api/projects?tenant=work with x-agent-logbook-tenant: work returns only work's project.
				using var workProjectsRequest = new HttpRequestMessage(HttpMethod.Get, "/api/projects?tenant=work");
				workProjectsRequest.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, "work");
				using var workProjectsResponse = await client.SendAsync(workProjectsRequest);
				await Assert.That(workProjectsResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var workDiscovery = JsonElement.Parse(await workProjectsResponse.Content.ReadAsStringAsync());
				await Assert.That(workDiscovery.GetProperty("kind").GetString()).IsEqualTo("available");
				var workProjectTitles = workDiscovery.GetProperty("projects").EnumerateArray()
					.Select(p => p.GetProperty("project").GetProperty("title").GetString()!)
					.ToArray();
				await Assert.That(workProjectTitles).Contains("repo-work");
				await Assert.That(workProjectTitles).DoesNotContain("repo-default");

				// /events?tenant=work (without custom header, as browser EventSource sends) routes to work.
				using var eventsResponse = await client.GetAsync("/events?tenant=work", HttpCompletionOption.ResponseHeadersRead);
				await Assert.That(eventsResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				using var reader = new StreamReader(await eventsResponse.Content.ReadAsStreamAsync(), Encoding.UTF8);
				await ReadNextDataLineAsync(reader, TimeSpan.FromSeconds(5)); // connected

				await PostRpcAsync(
					client,
					EntityRpc.CreateMethod,
					new { kind = "issue", title = "Query-routed work event" },
					tenant: "work",
					projectIdentity: "repo-work");
				var received = await ReadNextDataLineAsync(reader, TimeSpan.FromSeconds(5));
				await Assert.That(received).IsNotNull();

				// /events?tenant=unknown returns HTTP 400 and never falls back to default.
				using var unknownEvents = await client.GetAsync("/events?tenant=unknown");
				await Assert.That(unknownEvents.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Delete_local_tenants_unregisters_keeps_or_drops_database_and_refuses_default_or_unknown()
	{
		var container = await Server.Value;
		var keepDb = await NewDatabaseAsync("mt_keep");
		var dropDb = await NewDatabaseAsync("mt_drop");
		var (host, home, _) = await StartHostWithTenantsAsync(
			("keep", keepDb.Name),
			("dropme", dropDb.Name));
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// Open both tenants first so both have live pools that remove must dispose.
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "keep", projectIdentity: "repo-keep");
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "dropme", projectIdentity: "repo-drop");

				// Default cannot be removed.
				using var defaultResponse = await client.DeleteAsync("/local/tenants/default");
				await Assert.That(defaultResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
				await Assert.That(await defaultResponse.Content.ReadAsStringAsync()).Contains("default");

				// Unknown tenant returns 404.
				using var missingResponse = await client.DeleteAsync("/local/tenants/does-not-exist");
				await Assert.That(missingResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

				// Non-loopback host is forbidden.
				using var rebound = new HttpRequestMessage(HttpMethod.Delete, "/local/tenants/keep");
				rebound.Headers.Host = "attacker.example";
				using var reboundResponse = await client.SendAsync(rebound);
				await Assert.That(reboundResponse.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

				// Remove without drop: unregisters live and in settings, keeps database intact.
				using var keepRemoveResponse = await client.DeleteAsync("/local/tenants/keep");
				await Assert.That(keepRemoveResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var keepRemoveBody = JsonElement.Parse(await keepRemoveResponse.Content.ReadAsStringAsync());
				await Assert.That(keepRemoveBody.GetProperty("name").GetString()).IsEqualTo("keep");
				await Assert.That(keepRemoveBody.GetProperty("database").GetString()).IsEqualTo(keepDb.Name);
				await Assert.That(keepRemoveBody.GetProperty("dropped").GetBoolean()).IsFalse();

				var keepAfterRpc = await PostRpcAsync(client, EntityRpc.ListMethod, new { kind = "project" }, tenant: "keep");
				await Assert.That(keepAfterRpc.TryGetProperty("error", out _)).IsTrue();

				// Remove with drop=true: unregisters and drops the PostgreSQL database.
				using var dropRemoveResponse = await client.DeleteAsync("/local/tenants/dropme?drop=true");
				await Assert.That(dropRemoveResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				var dropRemoveBody = JsonElement.Parse(await dropRemoveResponse.Content.ReadAsStringAsync());
				await Assert.That(dropRemoveBody.GetProperty("name").GetString()).IsEqualTo("dropme");
				await Assert.That(dropRemoveBody.GetProperty("database").GetString()).IsEqualTo(dropDb.Name);
				await Assert.That(dropRemoveBody.GetProperty("dropped").GetBoolean()).IsTrue();

				// Verify persisted settings and live tenant list only contain default.
				var folder = AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.Resolve(
					key => key == "AGENT_SHIPYARD_HOME" ? home : null,
					home);
				var persisted = LocalTenantRegistry.Read(folder, "default_db");
				await Assert.That(persisted.Tenants.Select(t => t.Name).ToArray()).IsEquivalentTo(["default"]);
				await Assert.That(host.GetTenantStatuses().Select(t => t.Name).ToArray()).IsEquivalentTo(["default"]);

				// Verify keepDb still exists and dropDb was dropped in PostgreSQL.
				await using var admin = NpgsqlDataSource.Create(container.GetConnectionString());
				var keepExists = (bool)(await admin.CreateCommand($"SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = '{keepDb.Name}')").ExecuteScalarAsync())!;
				var dropExists = (bool)(await admin.CreateCommand($"SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = '{dropDb.Name}')").ExecuteScalarAsync())!;
				await Assert.That(keepExists).IsTrue();
				await Assert.That(dropExists).IsFalse();
			}
		}
		finally
		{
			await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
			{
				await admin.CreateCommand($"DROP DATABASE IF EXISTS \"{keepDb.Name}\" WITH (FORCE)").ExecuteNonQueryAsync();
				await admin.CreateCommand($"DROP DATABASE IF EXISTS \"{dropDb.Name}\" WITH (FORCE)").ExecuteNonQueryAsync();
			}

			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Project_delete_isolates_confirmation_tokens_and_deletes_only_from_target_tenant_database()
	{
		var (host, home, _, _) = await StartTwoTenantHostAsync();
		try
		{
			await using (host)
			{
				using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

				// Create the same project name in both default and work.
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, projectIdentity: "shared-proj");
				await PostRpcAsync(client, WorkspaceRpc.CreateProjectMethod, tenant: "work", projectIdentity: "shared-proj");
				await PostRpcAsync(client, EntityRpc.CreateMethod, new { kind = "issue", title = "Default issue" }, projectIdentity: "shared-proj");
				await PostRpcAsync(client, EntityRpc.CreateMethod, new { kind = "issue", title = "Work issue" }, tenant: "work", projectIdentity: "shared-proj");

				// Inspect on work returns a token scoped to work.
				var inspectWork = await PostRpcAsync(client, TenantAdminRpc.InspectProjectDeleteMethod, new { project = "shared-proj" }, tenant: "work");
				var workToken = inspectWork.GetProperty("result").GetProperty("confirmationToken").GetString()!;

				// Using work's token against default is refused and changes nothing.
				var crossTenant = await PostRpcAsync(client, TenantAdminRpc.DeleteProjectMethod, new { project = "shared-proj", confirmationToken = workToken });
				await Assert.That(crossTenant.TryGetProperty("error", out var crossError)).IsTrue();
				await Assert.That(crossError.GetProperty("message").GetString()).Contains("does not authorize");

				// Fresh inspect + apply on work deletes shared-proj from work only.
				var inspectWork2 = await PostRpcAsync(client, TenantAdminRpc.InspectProjectDeleteMethod, new { project = "shared-proj" }, tenant: "work");
				var workToken2 = inspectWork2.GetProperty("result").GetProperty("confirmationToken").GetString()!;
				var deleted = await PostRpcAsync(client, TenantAdminRpc.DeleteProjectMethod, new { project = "shared-proj", confirmationToken = workToken2 }, tenant: "work");
				await Assert.That(deleted.GetProperty("result").GetProperty("removed").GetBoolean()).IsTrue();

				// shared-proj is gone from work, but still intact in default.
				var workInspectAfter = await PostRpcAsync(client, TenantAdminRpc.InspectProjectDeleteMethod, new { project = "shared-proj" }, tenant: "work");
				await Assert.That(workInspectAfter.TryGetProperty("error", out _)).IsTrue();

				var defaultInspectAfter = await PostRpcAsync(client, TenantAdminRpc.InspectProjectDeleteMethod, new { project = "shared-proj" });
				await Assert.That(defaultInspectAfter.GetProperty("result").GetProperty("counts").GetProperty("entities").GetInt32()).IsGreaterThanOrEqualTo(2);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	private static async Task<string?> ReadNextDataLineAsync(StreamReader reader, TimeSpan timeout)
	{
		using var cts = new CancellationTokenSource(timeout);
		try
		{
			while (true)
			{
				var line = await reader.ReadLineAsync(cts.Token);
				if (line is null)
				{
					return null;
				}

				if (line.StartsWith("data: ", StringComparison.Ordinal))
				{
					return line["data: ".Length..];
				}
			}
		}
		catch (OperationCanceledException)
		{
			return null;
		}
	}
}
