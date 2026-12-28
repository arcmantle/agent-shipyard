using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Mirror;
using AgentLogbook.Api.Tenants;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// End-to-end tests for <see cref="LocalApiHost"/> running on the two-database multi-tenant control architecture
/// (<c>agent_logbook_control</c>, <c>agent_logbook_data</c>, <c>agent_logbook_runtime</c> with forced PostgreSQL RLS,
/// <see cref="HostedTenantRouter"/>, <see cref="LocalLoopbackAuthProvider"/>, automatic legacy migration, loopback-only
/// <c>/direct-query</c>, and <see cref="GitMirrorScheduler"/> backed by the control database).
/// </summary>
public class MultiTenantHostTests
{
	private sealed record TestDatabase(string Name, string Url, string ConnectionString);

	private static Lazy<Task<PostgreSqlContainer>> Server => RealDatabaseServer.Server;

	private static async Task<TestDatabase> NewDatabaseAsync(string prefix)
	{
		var container = await Server.Value;
		var name = $"{prefix}_{Guid.NewGuid():N}"[..24];
		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"CREATE DATABASE {name}").ExecuteNonQueryAsync();
		}

		var port = container.GetMappedPublicPort(5432);
		var url = $"postgres://{PostgreSqlBuilder.DefaultUsername}:{PostgreSqlBuilder.DefaultPassword}@{container.Hostname}:{port}/{name}";
		var connectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name }.ConnectionString;
		return new TestDatabase(name, url, connectionString);
	}

	private static async Task<(HttpStatusCode Status, string Body, JsonElement? Json)> SendJsonAsync(
		HttpClient client,
		HttpMethod method,
		string path,
		object? payload = null,
		string? tenant = null,
		string? devUser = null,
		string? project = null)
	{
		using var request = new HttpRequestMessage(method, path);
		if (payload is not null)
		{
			request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
		}

		if (tenant is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, tenant);
		}

		if (devUser is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.DevUserHeader, devUser);
		}

		if (project is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.ProjectIdentityHeader, project);
		}

		using var response = await client.SendAsync(request);
		var body = await response.Content.ReadAsStringAsync();
		JsonElement? json = null;
		if (!string.IsNullOrWhiteSpace(body) && (body.TrimStart().StartsWith('{') || body.TrimStart().StartsWith('[')))
		{
			json = JsonElement.Parse(body);
		}

		return (response.StatusCode, body, json);
	}

	private static Task<(HttpStatusCode Status, string Body, JsonElement? Json)> RpcAsync(
		HttpClient client,
		string method,
		object? parameters = null,
		string? tenant = null,
		string? devUser = null,
		string? project = null) =>
		SendJsonAsync(
			client,
			HttpMethod.Post,
			RpcWire.Path,
			new { jsonrpc = "2.0", id = 1, method, @params = parameters },
			tenant,
			devUser,
			project);

	[Test]
	public async Task LocalApiHost_runs_two_database_hosted_router_with_forced_rls_api_tenants_and_direct_query()
	{
		var baseDb = await NewDatabaseAsync("loc");
		var home = Directory.CreateTempSubdirectory("local-two-db-").FullName;
		string? Environment(string name) => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => baseDb.Url,
			_ => null,
		};

		try
		{
			await using var host = await LocalApiHost.StartAsync("9.9.9", Environment, "tester");
			using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

			// 1. Discovery and readiness confirm LocalLoopbackAuthProvider and restricted runtime roles on both databases.
			var discovery = await SendJsonAsync(client, HttpMethod.Get, ApiHost.DiscoveryPath);
			await Assert.That(discovery.Status).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(discovery.Json!.Value.GetProperty("auth").GetProperty("provider").GetString()).IsEqualTo(LocalLoopbackAuthProvider.Provider);

			var ready = await SendJsonAsync(client, HttpMethod.Get, ApiHost.ReadyPath);
			await Assert.That(ready.Status).IsEqualTo(HttpStatusCode.OK);

			// 2. /api/tenants exposes the hosted management routes identically to hosted mode.
			var initialTenants = await SendJsonAsync(client, HttpMethod.Get, "/api/tenants");
			await Assert.That(initialTenants.Status).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(initialTenants.Json!.Value.GetProperty("tenants").GetArrayLength()).IsEqualTo(1);
			var personalTenantId = initialTenants.Json!.Value.GetProperty("tenants")[0].GetProperty("id").GetString()!;

			var createShared = await SendJsonAsync(client, HttpMethod.Post, "/api/tenants/create", new { slug = "work", displayName = "Work Team" });
			await Assert.That(createShared.Status).IsEqualTo(HttpStatusCode.OK).Because(createShared.Body);
			var workTenantId = createShared.Json!.Value.GetProperty("id").GetString()!;

			// Dev user alice cannot create shared tenants (non-admin), and can be added as reader.
			var aliceCreate = await SendJsonAsync(client, HttpMethod.Post, "/api/tenants/create", new { slug = "denied", displayName = "Denied" }, devUser: "alice");
			await Assert.That(aliceCreate.Status).IsEqualTo(HttpStatusCode.Forbidden);

			var addAlice = await SendJsonAsync(client, HttpMethod.Post, "/api/tenants/members/add", new
			{
				tenant = workTenantId,
				role = "reader",
				member = new { emailOrUpn = "alice@dev.local.agent-logbook" },
			});
			await Assert.That(addAlice.Status).IsEqualTo(HttpStatusCode.OK).Because(addAlice.Body);

			// 3. Create distinct projects in personal tenant and shared 'work' tenant.
			var personalCreate = await RpcAsync(client, "createProject", new { }, project: "personal-proj");
			var workCreate = await RpcAsync(client, "createProject", new { }, tenant: "work", project: "work-proj");
			await Assert.That(personalCreate.Json!.Value.TryGetProperty("error", out _)).IsFalse();
			await Assert.That(workCreate.Json!.Value.TryGetProperty("error", out _)).IsFalse();

			var aliceReadWork = await RpcAsync(client, "getProjectDiscovery", new { }, tenant: "work", devUser: "alice");
			var aliceWriteWork = await RpcAsync(client, "createProject", new { }, tenant: "work", devUser: "alice", project: "blocked");
			await Assert.That(aliceReadWork.Body).Contains("work-proj");
			await Assert.That(aliceWriteWork.Json!.Value.GetProperty("error").GetProperty("message").GetString()).Contains("writer role");

			// 4. Loopback /direct-query runs strictly as agent_logbook_runtime with forced PostgreSQL RLS per routed tenant.
			var roleQuery = await SendJsonAsync(client, HttpMethod.Post, DirectQuery.Path, new { statement = "SELECT current_user AS role" });
			await Assert.That(roleQuery.Status).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(roleQuery.Json!.Value.GetProperty("rows")[0].GetProperty("role").GetString()).IsEqualTo(LocalApiHost.RuntimeRoleName);

			var personalSql = await SendJsonAsync(client, HttpMethod.Post, DirectQuery.Path, new { statement = "SELECT title FROM entities WHERE kind = 'project'" });
			var workSql = await SendJsonAsync(client, HttpMethod.Post, DirectQuery.Path, new { statement = "SELECT title FROM entities WHERE kind = 'project'" }, tenant: "work");
			var unknownSql = await SendJsonAsync(client, HttpMethod.Post, DirectQuery.Path, new { statement = "SELECT 1" }, tenant: "nonexistent");
			var invalidAuthSql = await SendJsonAsync(client, HttpMethod.Post, DirectQuery.Path, new { statement = "SELECT 1" }, devUser: "   ");

			await Assert.That(personalSql.Status).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(personalSql.Body).Contains("personal-proj").And.DoesNotContain("work-proj");
			await Assert.That(workSql.Status).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(workSql.Body).Contains("work-proj").And.DoesNotContain("personal-proj");
			await Assert.That(unknownSql.Status).IsEqualTo(HttpStatusCode.Forbidden);
			await Assert.That(invalidAuthSql.Status).IsEqualTo(HttpStatusCode.Unauthorized);

			// 5. /site-config.json reports localEditor: true and the routed tenant.
			var siteConfig = await SendJsonAsync(client, HttpMethod.Get, "/site-config.json", tenant: "work");
			await Assert.That(siteConfig.Status).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(siteConfig.Json!.Value.GetProperty("localEditor").GetBoolean()).IsTrue();
			await Assert.That(siteConfig.Json!.Value.GetProperty("currentTenant").GetString()).IsEqualTo(workTenantId);

			// 6. GitMirrorScheduler registered on LocalApiHost runs GitMirrorScheduleOptions.ForLocalHost against
			// agent_logbook_control and agent_logbook_data as agent_logbook_runtime via HostedTenantRouter.EnsureDatabaseAsync.
			var bareDir = Directory.CreateTempSubdirectory("local-mirror-bare-").FullName;
			try
			{
				var bareRepo = Path.Combine(bareDir, "remote.git");
				var gitInit = await new ProcessRunner().RunAsync(
					new ProcessRequest("git", ["init", "--bare", "--quiet", "-b", "main", bareRepo]),
					CancellationToken.None);
				await Assert.That(gitInit.ExitCode).IsEqualTo(0).Because(gitInit.Error);

				var folder = ShipyardLogbookFolder.Resolve(Environment, home);
				var settings = new UserSettings(folder);
				settings.SetBackupGit(bareRepo, "00:00");

				var scheduler = host.Services.GetServices<IHostedService>().OfType<GitMirrorScheduler>().Single();
				await scheduler.CheckAsync(CancellationToken.None);

				var mirrorResult = settings.BackupGitLastResult;
				await Assert.That(mirrorResult).IsNotNull();
				await Assert.That(mirrorResult!.Succeeded).IsTrue().Because(mirrorResult.Message);

				var cloneRoot = Path.Combine(folder.Path, "backup-repo");
				var personalProjectFiles = Directory.GetFiles(Path.Combine(cloneRoot, personalTenantId, "projects"), "*.json", SearchOption.AllDirectories)
					.Select(File.ReadAllText)
					.ToArray();
				var workProjectFiles = Directory.GetFiles(Path.Combine(cloneRoot, workTenantId, "projects"), "*.json", SearchOption.AllDirectories)
					.Select(File.ReadAllText)
					.ToArray();

				await Assert.That(string.Join('\n', personalProjectFiles)).Contains("personal-proj").And.DoesNotContain("work-proj");
				await Assert.That(string.Join('\n', workProjectFiles)).Contains("work-proj").And.DoesNotContain("personal-proj");
			}
			finally
			{
				Directory.Delete(bareDir, recursive: true);
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task LocalApiHost_automatically_migrates_legacy_default_and_extra_tenants_once_and_retires_legacy_registry()
	{
		var legacyDefault = await NewDatabaseAsync("leg");
		var legacyWork = await NewDatabaseAsync("legw");
		var home = Directory.CreateTempSubdirectory("local-legacy-start-").FullName;
		var logbookDir = Path.Combine(home, "logbook");
		Directory.CreateDirectory(logbookDir);

		// Populate legacy default and extra 'work' databases using the legacy schema and legacy tenant IDs.
		await using (var defaultSource = NpgsqlDataSource.Create(legacyDefault.ConnectionString))
		{
			await PostgresSchemaInitializer.InitializeAsync(defaultSource);
			var ws = await WorkspaceInitializer.CreateProjectAsync(defaultSource, "local-tester", "legacy-default-project");
			await EntityStore.CreateAsync(defaultSource, "local-tester", ws.Project.Id, "tester", new CreateEntityRequest
			{
				Kind = "issue",
				Title = "Legacy default issue",
			});
		}

		await using (var workSource = NpgsqlDataSource.Create(legacyWork.ConnectionString))
		{
			await PostgresSchemaInitializer.InitializeAsync(workSource);
			var ws = await WorkspaceInitializer.CreateProjectAsync(workSource, "local-tester", "legacy-work-project");
			await EntityStore.CreateAsync(workSource, "local-tester", ws.Project.Id, "tester", new CreateEntityRequest
			{
				Kind = "issue",
				Title = "Legacy work issue",
			});
		}

		var settingsFile = Path.Combine(logbookDir, "local-api.settings.json");
		await File.WriteAllTextAsync(settingsFile, JsonSerializer.Serialize(new
		{
			tenants = new[] { new { name = "work", database = legacyWork.Name } },
		}));

		string? Environment(string name) => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => legacyDefault.Url,
			_ => null,
		};

		try
		{
			await using (var firstHost = await LocalApiHost.StartAsync("9.9.9", Environment, "tester"))
			{
				using var client = new HttpClient { BaseAddress = new Uri(firstHost.Discovery.Url) };

				var personalDiscovery = await RpcAsync(client, "getProjectDiscovery", new { });
				var workDiscovery = await RpcAsync(client, "getProjectDiscovery", new { }, tenant: "work");

				await Assert.That(personalDiscovery.Body).Contains("legacy-default-project").And.DoesNotContain("legacy-work-project");
				await Assert.That(workDiscovery.Body).Contains("legacy-work-project").And.DoesNotContain("legacy-default-project");

				// Legacy tenant registry was retired after verified migration.
				var remainingSettings = await File.ReadAllTextAsync(settingsFile);
				await Assert.That(remainingSettings).DoesNotContain("\"tenants\"");
			}

			// Restarting the host is idempotent and preserves migrated data.
			await using (var secondHost = await LocalApiHost.StartAsync("9.9.9", Environment, "tester"))
			{
				using var client = new HttpClient { BaseAddress = new Uri(secondHost.Discovery.Url) };
				var personalDiscovery = await RpcAsync(client, "getProjectDiscovery", new { });
				await Assert.That(personalDiscovery.Body).Contains("legacy-default-project");
			}
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}
}
