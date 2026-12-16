using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// Verifies <c>--tenant</c> routing, <c>default</c> fallback when omitted, and unregistered-tenant errors across
/// <c>alog sql</c>, <c>alog current-tenant</c>, <c>alog export</c>, and <c>alog import</c>.
/// </summary>
public class TenantOptionCommandTests
{
	private sealed class MultiTenantTestServer : IDisposable
	{
		private readonly HttpListener listener;
		private readonly Task loop;
		private readonly Dictionary<string, MigrationBundle> bundlesByTenant;
		private readonly Dictionary<string, string> projectIdsByTenant;

		public MultiTenantTestServer(Dictionary<string, (MigrationBundle Bundle, string ProjectId)> tenants)
		{
			bundlesByTenant = tenants.ToDictionary(pair => pair.Key, pair => pair.Value.Bundle, StringComparer.Ordinal);
			projectIdsByTenant = tenants.ToDictionary(pair => pair.Key, pair => pair.Value.ProjectId, StringComparer.Ordinal);

			for (var attempt = 1; ; attempt++)
			{
				int port;
				using (var probe = new TcpListener(IPAddress.Loopback, 0))
				{
					probe.Start();
					port = ((IPEndPoint)probe.LocalEndpoint).Port;
				}

				var candidate = new HttpListener();
				candidate.Prefixes.Add($"http://127.0.0.1:{port}/");
				try
				{
					candidate.Start();
				}
				catch (HttpListenerException) when (attempt < 10)
				{
					candidate.Close();
					continue;
				}

				listener = candidate;
				Url = $"http://127.0.0.1:{port}";
				break;
			}

			loop = Task.Run(ServeAsync);
		}

		public string Url { get; }

		public List<(string Path, string? TenantHeader, string? Method)> Calls { get; } = [];

		public Dictionary<string, List<MigrationBundle>> RestoredByTenant { get; } = new(StringComparer.Ordinal);

		private async Task ServeAsync()
		{
			while (listener.IsListening)
			{
				HttpListenerContext context;
				try
				{
					context = await listener.GetContextAsync();
				}
				catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
				{
					return;
				}

				var path = context.Request.Url!.AbsolutePath;
				if (path == "/health/live")
				{
					await WriteJsonAsync(context.Response, 200, """{"status":"live"}""");
					continue;
				}

				var rawHeader = context.Request.Headers[RpcWire.TenantHeader];
				var tenant = rawHeader is null ? LocalTenantRegistry.DefaultTenantName : rawHeader.Trim();
				var registered = bundlesByTenant.ContainsKey(tenant);

				if (path == "/direct-query")
				{
					lock (Calls)
					{
						Calls.Add((path, rawHeader, null));
					}

					if (!registered)
					{
						var message = new UnknownLocalTenantException(tenant).Message;
						await WriteJsonAsync(context.Response, 400, JsonSerializer.Serialize(new { error = new { message, sqlState = (string?)null } }, RpcWire.JsonOptions));
						continue;
					}

					await WriteJsonAsync(context.Response, 200, JsonSerializer.Serialize(new { rows = new[] { new { tenant } } }, RpcWire.JsonOptions));
					continue;
				}

				using var body = await JsonDocument.ParseAsync(context.Request.InputStream);
				var id = body.RootElement.GetProperty("id").GetString()!;
				var method = body.RootElement.GetProperty("method").GetString()!;
				lock (Calls)
				{
					Calls.Add((path, rawHeader, method));
				}

				if (!registered)
				{
					var message = new UnknownLocalTenantException(tenant).Message;
					var failure = JsonSerializer.Serialize(
						new { jsonrpc = "2.0", id, error = new { code = RpcWire.ServerErrorCode, message } },
						RpcWire.JsonOptions);
					await WriteJsonAsync(context.Response, 200, failure);
					continue;
				}

				object? result = method switch
				{
					WorkspaceRpc.InitializeMethod => InitializedFor(bundlesByTenant[tenant], projectIdsByTenant[tenant], $"local-{tenant}"),
					MigrationRpc.ExportMigrationBundleMethod => bundlesByTenant[tenant],
					MigrationRpc.RestoreProjectBundleMethod => RecordRestore(tenant, body.RootElement.GetProperty("params").Deserialize<MigrationBundleRequest>(RpcWire.JsonOptions)!.Bundle!),
					MigrationRpc.ImportMigrationBundleMethod => MigrationRecordCounts.Of(body.RootElement.GetProperty("params").Deserialize<MigrationBundleRequest>(RpcWire.JsonOptions)!.Bundle!),
					_ => throw new InvalidOperationException($"Unexpected RPC method {method}."),
				};

				var reply = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, RpcWire.JsonOptions);
				await WriteJsonAsync(context.Response, 200, reply);
			}
		}

		private static InitializedWorkspace InitializedFor(MigrationBundle bundle, string projectId, string tenantId)
		{
			var head = bundle.Chains.Entities.First(chain => chain.Head.Id == projectId).Head;
			var project = new WorkspaceEntity(head.Id, head.Reference, head.ShortReference ?? head.Reference, head.Title);
			return new InitializedWorkspace(tenantId, project, project, false, project, project);
		}

		private MigrationRecordCounts RecordRestore(string tenant, MigrationBundle bundle)
		{
			lock (RestoredByTenant)
			{
				if (!RestoredByTenant.TryGetValue(tenant, out var list))
				{
					list = [];
					RestoredByTenant[tenant] = list;
				}

				list.Add(bundle);
			}

			return ProjectBundle.ExpectedCounts(bundle);
		}

		private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, string json)
		{
			response.StatusCode = statusCode;
			response.ContentType = "application/json";
			var bytes = Encoding.UTF8.GetBytes(json);
			await response.OutputStream.WriteAsync(bytes);
			response.Close();
		}

		public void Dispose()
		{
			listener.Stop();
			loop.GetAwaiter().GetResult();
			try
			{
				listener.Close();
			}
			catch (HttpListenerException)
			{
			}
		}
	}

	private static (MigrationBundle Bundle, string ProjectId) LoadFixtureBundle()
	{
		var archive = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		return (archive.Bundle, archive.Manifest.ProjectId);
	}

	private static (int Exit, string Out, string Err) Run(string workspace, string home, string apiUrl, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		string? Env(string name) => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			BackendRouter.ApiUrlVariable => apiUrl,
			"AGENT_SHIPYARD_PROJECT_IDENTITY" => "test-project",
			_ => null,
		};
		var exit = CliApp.Run(args, stdout, stderr, workspace, Env);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static (string Workspace, string Home) NewEnvironment(string prefix)
	{
		var root = Directory.CreateTempSubdirectory(prefix).FullName;
		var workspace = Path.Combine(root, "ws");
		var home = Path.Combine(root, "home");
		Directory.CreateDirectory(workspace);
		Directory.CreateDirectory(home);
		File.WriteAllText(Path.Combine(workspace, "pnpm-workspace.yaml"), "");
		return (workspace, home);
	}

	[Test]
	public async Task Sql_routes_to_the_selected_tenant_defaults_to_default_and_reports_unregistered_tenants()
	{
		var fixture = LoadFixtureBundle();
		using var server = new MultiTenantTestServer(new Dictionary<string, (MigrationBundle, string)>
		{
			["default"] = fixture,
			["work"] = fixture,
		});
		var (workspace, home) = NewEnvironment("cli-tenant-sql-");

		var defaultRun = Run(workspace, home, server.Url, "sql", "SELECT 1", "--json");
		var workRun = Run(workspace, home, server.Url, "sql", "SELECT 1", "--tenant", "work", "--json");
		var unknownRun = Run(workspace, home, server.Url, "sql", "SELECT 1", "--tenant", "missing", "--json");

		await Assert.That(defaultRun.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(defaultRun.Out).GetProperty("rows")[0].GetProperty("tenant").GetString()).IsEqualTo("default");
		await Assert.That(workRun.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(workRun.Out).GetProperty("rows")[0].GetProperty("tenant").GetString()).IsEqualTo("work");
		await Assert.That(unknownRun.Exit).IsEqualTo(1);
		await Assert.That(unknownRun.Err).Contains("Tenant 'missing' is not registered.");
		await Assert.That(server.Calls.Select(call => call.TenantHeader ?? string.Empty)).IsEquivalentTo(["default", "work", "missing"]);
	}

	[Test]
	public async Task Current_tenant_routes_to_the_selected_tenant_defaults_to_default_and_reports_unregistered_tenants()
	{
		var fixture = LoadFixtureBundle();
		using var server = new MultiTenantTestServer(new Dictionary<string, (MigrationBundle, string)>
		{
			["default"] = fixture,
			["work"] = fixture,
		});
		var (workspace, home) = NewEnvironment("cli-tenant-current-");

		var defaultRun = Run(workspace, home, server.Url, "current-tenant", "--json");
		var workRun = Run(workspace, home, server.Url, "current-tenant", "--tenant", "work", "--json");
		var unknownRun = Run(workspace, home, server.Url, "current-tenant", "--tenant", "missing", "--json");

		await Assert.That(defaultRun.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(defaultRun.Out).GetProperty("tenantId").GetString()).IsEqualTo("local-default");
		await Assert.That(workRun.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(workRun.Out).GetProperty("tenantId").GetString()).IsEqualTo("local-work");
		await Assert.That(unknownRun.Exit).IsEqualTo(1);
		await Assert.That(unknownRun.Err).Contains("Tenant 'missing' is not registered.");
	}

	[Test]
	public async Task Export_and_import_route_to_the_selected_tenant_only_and_report_unregistered_tenants()
	{
		var fixture = LoadFixtureBundle();
		using var server = new MultiTenantTestServer(new Dictionary<string, (MigrationBundle, string)>
		{
			["default"] = fixture,
			["work"] = fixture,
		});
		var (workspace, home) = NewEnvironment("cli-tenant-export-import-");

		var exportWork = Run(workspace, home, server.Url, "export", "project", "--tenant", "work", "--output", "work-archive", "--json");
		var exportDefault = Run(workspace, home, server.Url, "export", "project", "--output", "default-archive", "--json");
		var exportUnknown = Run(workspace, home, server.Url, "export", "project", "--tenant", "missing", "--output", "missing-archive", "--json");

		await Assert.That(exportWork.Exit).IsEqualTo(0);
		await Assert.That(exportDefault.Exit).IsEqualTo(0);
		await Assert.That(exportUnknown.Exit).IsEqualTo(1);
		await Assert.That(exportUnknown.Err).Contains("Tenant 'missing' is not registered.");

		var exportCalls = server.Calls.Where(call => call.Method == MigrationRpc.ExportMigrationBundleMethod).Select(call => call.TenantHeader ?? string.Empty).ToList();
		await Assert.That(exportCalls).IsEquivalentTo(["work", "default"]);

		var archivePath = JsonElement.Parse(exportWork.Out).GetProperty("outputPath").GetString()!;
		var importWork = Run(workspace, home, server.Url, "import", archivePath, "--tenant", "work", "--json");
		var importUnknown = Run(workspace, home, server.Url, "import", archivePath, "--tenant", "missing", "--json");

		await Assert.That(importWork.Exit).IsEqualTo(0);
		await Assert.That(server.RestoredByTenant.ContainsKey("work")).IsTrue();
		await Assert.That(server.RestoredByTenant.ContainsKey("default")).IsFalse();
		await Assert.That(importUnknown.Exit).IsEqualTo(1);
		await Assert.That(importUnknown.Err).Contains("Tenant 'missing' is not registered.");
	}

	[Test]
	public async Task Bound_project_sends_its_tenant_from_every_folder_and_tenant_option_overrides_for_one_command()
	{
		var fixture = LoadFixtureBundle();
		using var server = new MultiTenantTestServer(new Dictionary<string, (MigrationBundle, string)>
		{
			["default"] = fixture,
			["work"] = fixture,
			["other"] = fixture,
		});
		var root = Directory.CreateTempSubdirectory("cli-bound-tenant-").FullName;
		var home = Path.Combine(root, "home");
		var firstFolder = Path.Combine(root, "clone-one");
		var secondFolder = Path.Combine(root, "clone-two");
		var unboundFolder = Path.Combine(root, "unbound");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(firstFolder);
		Directory.CreateDirectory(secondFolder);
		Directory.CreateDirectory(unboundFolder);

		Func<string, string?> env = name => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			BackendRouter.ApiUrlVariable => server.Url,
			_ => null,
		};

		try
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			LocalTenantRegistry.Add(folder, new("work", "agent_logbook_work"));
			LocalTenantRegistry.Add(folder, new("other", "agent_logbook_other"));

			var map = new AgentLogbook.Core.ProjectIdentity.ProjectMap(folder);
			map.Add("bound-project", firstFolder, tenant: "work");
			map.Add("bound-project", secondFolder);
			map.Add("unbound-project", unboundFolder);

			(int Exit, string Out, string Err) RunIn(string dir, params string[] args)
			{
				var stdout = new StringWriter();
				var stderr = new StringWriter();
				var exit = CliApp.Run(args, stdout, stderr, dir, env);
				return (exit, stdout.ToString(), stderr.ToString());
			}

			var fromFirst = RunIn(firstFolder, "sql", "SELECT 1", "--json");
			var fromSecond = RunIn(secondFolder, "current-tenant", "--json");
			var overridden = RunIn(firstFolder, "sql", "SELECT 1", "--tenant", "other", "--json");
			var afterOverride = RunIn(firstFolder, "sql", "SELECT 1", "--json");
			var unbound = RunIn(unboundFolder, "sql", "SELECT 1", "--json");

			await Assert.That(fromFirst.Exit).IsEqualTo(0);
			await Assert.That(JsonElement.Parse(fromFirst.Out).GetProperty("rows")[0].GetProperty("tenant").GetString()).IsEqualTo("work");
			await Assert.That(fromSecond.Exit).IsEqualTo(0);
			await Assert.That(JsonElement.Parse(fromSecond.Out).GetProperty("tenantId").GetString()).IsEqualTo("local-work");
			await Assert.That(overridden.Exit).IsEqualTo(0);
			await Assert.That(JsonElement.Parse(overridden.Out).GetProperty("rows")[0].GetProperty("tenant").GetString()).IsEqualTo("other");
			await Assert.That(afterOverride.Exit).IsEqualTo(0);
			await Assert.That(JsonElement.Parse(afterOverride.Out).GetProperty("rows")[0].GetProperty("tenant").GetString()).IsEqualTo("work");
			await Assert.That(unbound.Exit).IsEqualTo(0);
			await Assert.That(JsonElement.Parse(unbound.Out).GetProperty("rows")[0].GetProperty("tenant").GetString()).IsEqualTo("default");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Import_and_legacy_import_from_a_bound_project_folder_send_its_tenant_without_tenant_option()
	{
		var fixture = LoadFixtureBundle();
		using var server = new MultiTenantTestServer(new Dictionary<string, (MigrationBundle, string)>
		{
			["default"] = fixture,
			["work"] = fixture,
			["other"] = fixture,
		});
		var root = Directory.CreateTempSubdirectory("cli-bound-import-tenant-").FullName;
		var home = Path.Combine(root, "home");
		var boundFolder = Path.Combine(root, "bound-repo");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(boundFolder);
		File.WriteAllText(Path.Combine(boundFolder, "pnpm-workspace.yaml"), "");

		Func<string, string?> env = name => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			BackendRouter.ApiUrlVariable => server.Url,
			_ => null,
		};

		try
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			LocalTenantRegistry.Add(folder, new("work", "agent_logbook_work"));
			LocalTenantRegistry.Add(folder, new("other", "agent_logbook_other"));
			new AgentLogbook.Core.ProjectIdentity.ProjectMap(folder).Add("bound-project", boundFolder, tenant: "work");

			(int Exit, string Out, string Err) RunIn(string dir, params string[] args)
			{
				var stdout = new StringWriter();
				var stderr = new StringWriter();
				var exit = CliApp.Run(args, stdout, stderr, dir, env);
				return (exit, stdout.ToString(), stderr.ToString());
			}

			var archivePath = ProjectArchiveFixture.Unpack();
			var legacyBundleFile = Path.Combine(root, "legacy-bundle.json");
			File.WriteAllBytes(legacyBundleFile, JsonSerializer.SerializeToUtf8Bytes(fixture.Bundle, RpcWire.JsonOptions));

			var importBound = RunIn(boundFolder, "import", archivePath, "--json");
			var importOverride = RunIn(boundFolder, "import", archivePath, "--tenant", "other", "--json");
			var legacyImportBound = RunIn(boundFolder, "import-legacy", legacyBundleFile, "--json");

			await Assert.That(importBound.Exit).IsEqualTo(0);
			await Assert.That(importOverride.Exit).IsEqualTo(0);
			await Assert.That(legacyImportBound.Exit).IsEqualTo(0);
			await Assert.That(server.RestoredByTenant.ContainsKey("work")).IsTrue();
			await Assert.That(server.RestoredByTenant.ContainsKey("other")).IsTrue();
			await Assert.That(server.RestoredByTenant.ContainsKey("default")).IsFalse();
			var legacyCalls = server.Calls.Where(call => call.Method == MigrationRpc.ImportMigrationBundleMethod).Select(call => call.TenantHeader ?? string.Empty).ToList();
			await Assert.That(legacyCalls).IsEquivalentTo(["work"]);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
