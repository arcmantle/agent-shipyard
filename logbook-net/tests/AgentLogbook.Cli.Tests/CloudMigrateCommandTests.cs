using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests;

/// <summary>
/// <c>cloud migrate</c> with a fake local host and a fake remote service (both answer JSON-RPC over a loopback socket) and a fake credential tool,
/// so no test reaches a real service, a real database or the real credential store.
/// </summary>
public class CloudMigrateCommandTests
{
	private const string Token = "fake-cloud-token-not-a-secret";

	private static readonly MigrationRecordCounts LocalCounts = new(3, 1, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0);

	/// <summary>A loopback JSON-RPC service. It records each call and answers from <paramref name="answers"/>.</summary>
	private sealed class FakeRpcService : IDisposable
	{
		private readonly HttpListener listener;
		private readonly Func<string, object?> answers;
		private readonly Task loop;

		public FakeRpcService(Func<string, object?> answers)
		{
			this.answers = answers;
			// The port is free when it is picked and another test can take it before the listener binds it, so a taken port gets a new try.
			for (var attempt = 1; ; attempt++)
			{
				int port;
				using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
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

			loop = Task.Run(Serve);
		}

		public string Url { get; }

		public List<(string Method, string? Authorization, string? Tenant)> Calls { get; } = [];

		public MigrationBundle? ImportedBundle { get; private set; }

		private async Task Serve()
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

				using var body = await JsonDocument.ParseAsync(context.Request.InputStream);
				var method = body.RootElement.GetProperty("method").GetString()!;
				var tenant = context.Request.Headers[RpcWire.TenantHeader];
				lock (Calls)
				{
					Calls.Add((method, context.Request.Headers["Authorization"], tenant));
				}

				if (method == MigrationRpc.ImportMigrationBundleMethod)
				{
					ImportedBundle = body.RootElement.GetProperty("params").Deserialize<MigrationBundleRequest>(RpcWire.JsonOptions)!.Bundle;
				}

				string reply;
				try
				{
					reply = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = body.RootElement.GetProperty("id").GetString(), result = answers(method) }, RpcWire.JsonOptions);
				}
				catch (RpcDomainException domain)
				{
					reply = JsonSerializer.Serialize(
						new { jsonrpc = "2.0", id = body.RootElement.GetProperty("id").GetString(), error = new { code = RpcWire.ServerErrorCode, message = domain.Message } },
						RpcWire.JsonOptions);
				}
				var bytes = Encoding.UTF8.GetBytes(reply);
				context.Response.ContentType = "application/json";
				await context.Response.OutputStream.WriteAsync(bytes);
				context.Response.Close();
			}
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
				// On Linux, closing the last prefix binds the port again to find the listener, and a parallel test can hold the port by then. The listener is stopped already.
			}
		}
	}

	private static MigrationBundle SampleBundle() => new(new CanonicalChainBundle([], [], [], [], [], null, []), [], [], [], MigrationInstructions.Empty);

	private static FakeRpcService Local() => new(method => method switch
	{
		MigrationRpc.ExportMigrationBundleMethod => SampleBundle(),
		MigrationRpc.CountMigrationRecordsMethod => LocalCounts,
		_ => throw new InvalidOperationException($"The fake local host has no method {method}."),
	});

	private static FakeRpcService Cloud(MigrationRecordCounts imported) => new(method => method switch
	{
		MigrationRpc.ImportMigrationBundleMethod => imported,
		_ => throw new InvalidOperationException($"The fake cloud has no method {method}."),
	});

	private sealed class Session : IDisposable
	{
		private readonly FakeCredentialTools tools = new();
		private readonly string home = Directory.CreateTempSubdirectory("cloud-migrate-").FullName;
		private readonly string? localUrl;

		public Session(string localUrl) => this.localUrl = localUrl;

		public async Task SaveRemoteLoginAsync(string serviceUrl)
		{
			var environment = Environment;
			var folder = ShipyardLogbookFolder.Resolve(environment, home);
			var store = new SavedLoginStore(folder, new OsCredentialStore(environment));
			await store.SaveAsync(new RemoteSavedLogin("work", serviceUrl, "tenant-7", "user-7", "Ada", Token, "2099-01-01T00:00:00.000Z", null));
		}

		private string? Environment(string name) => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			OsCredentialStore.ToolFolderVariable => tools.BinFolder,
			BackendRouter.ApiUrlVariable => localUrl,
			"AGENT_SHIPYARD_PROJECT_IDENTITY" => "test-project",
			_ => null,
		};

		public (int Exit, string Out, string Err) Run(params string[] args)
		{
			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var exit = CliApp.Run(args, stdout, stderr, home, Environment);
			return (exit, stdout.ToString(), stderr.ToString());
		}

		public void Dispose()
		{
			tools.Dispose();
			Directory.Delete(home, recursive: true);
		}
	}

	private static void RequireFakeTools()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			Skip.Test("The fake credential tools need a Unix shell.");
		}
	}

	[Test]
	public async Task Migrate_pushes_the_local_bundle_to_the_remote_login_and_reports_equal_counts()
	{
		RequireFakeTools();
		using var local = Local();
		using var cloud = Cloud(LocalCounts);
		using var session = new Session(local.Url);
		await session.SaveRemoteLoginAsync(cloud.Url);

		var (exit, output, error) = session.Run("cloud", "migrate", "--json");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(error).IsEqualTo("Checking the saved login\nReading the data of the local tenant\nCounting the local records\nSending the data to the cloud\n");
		using var json = JsonDocument.Parse(output);
		var root = json.RootElement;
		await Assert.That(root.GetProperty("command").GetString()).IsEqualTo("cloud migrate");
		await Assert.That(root.GetProperty("dryRun").GetBoolean()).IsFalse();
		await Assert.That(root.GetProperty("cloudApiUrl").GetString()).IsEqualTo(cloud.Url);
		await Assert.That(root.GetProperty("tenantId").GetString()).IsEqualTo("tenant-7");
		await Assert.That(root.GetProperty("mismatched").GetArrayLength()).IsEqualTo(0);
		await Assert.That(root.GetProperty("cloud").GetProperty("entities").GetInt32()).IsEqualTo(3);
		await Assert.That(root.GetProperty("local").GetProperty("revisionEntries").GetInt32()).IsEqualTo(3);
		// The remote login only reaches the cloud, with its token; the local host never gets the token.
		await Assert.That(cloud.Calls.Select(call => call.Method)).IsEquivalentTo([MigrationRpc.ImportMigrationBundleMethod]);
		await Assert.That(cloud.Calls.Single().Authorization).IsEqualTo($"Bearer {Token}");
		await Assert.That(local.Calls.Select(call => call.Method)).IsEquivalentTo([MigrationRpc.ExportMigrationBundleMethod, MigrationRpc.CountMigrationRecordsMethod]);
		await Assert.That(local.Calls.All(call => call.Authorization is null)).IsTrue();
		await Assert.That(local.Calls.All(call => call.Tenant == "default")).IsTrue();
		await Assert.That(cloud.Calls.Single().Tenant).IsNull();
		await Assert.That(cloud.ImportedBundle).IsNotNull();
		await Assert.That(output).DoesNotContain(Token);
	}

	[Test]
	public async Task Migrate_with_tenant_exports_the_chosen_local_tenant_and_reports_unregistered_tenants()
	{
		RequireFakeTools();
		using var local = Local();
		using var cloud = Cloud(LocalCounts);
		using var session = new Session(local.Url);
		await session.SaveRemoteLoginAsync(cloud.Url);

		var (exit, _, error) = session.Run("cloud", "migrate", "--tenant", "work", "--json");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(error).IsEqualTo("Checking the saved login\nReading the data of the local tenant\nCounting the local records\nSending the data to the cloud\n");
		await Assert.That(local.Calls.All(call => call.Tenant == "work")).IsTrue();
		await Assert.That(cloud.Calls.Single().Tenant).IsNull();

		using var rejectingLocal = new FakeRpcService(_ => throw new AgentLogbook.Core.LocalApi.UnknownLocalTenantException("missing"));
		using var rejectingSession = new Session(rejectingLocal.Url);
		await rejectingSession.SaveRemoteLoginAsync(cloud.Url);

		var (missingExit, _, missingError) = rejectingSession.Run("cloud", "migrate", "--tenant", "missing", "--json");

		await Assert.That(missingExit).IsEqualTo(1);
		await Assert.That(missingError).Contains("Tenant 'missing' is not registered.");
		await Assert.That(cloud.Calls.Count).IsEqualTo(1);
	}

	[Test]
	public async Task Dry_run_reads_the_local_side_and_never_calls_the_cloud()
	{
		RequireFakeTools();
		using var local = Local();
		using var cloud = Cloud(LocalCounts);
		using var session = new Session(local.Url);
		await session.SaveRemoteLoginAsync(cloud.Url);

		var (exit, output, _) = session.Run("cloud", "migrate", "--dry-run");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(cloud.Calls).IsEmpty();
		await Assert.That(output).StartsWith($"Dry run: would migrate 0.0 MB to {cloud.Url} (tenant tenant-7).\n  entities: 3 local\n  relations: 1 local\n");
		await Assert.That(output).DoesNotContain("cloud,");
	}

	[Test]
	public async Task A_count_that_differs_after_the_import_exits_with_one_and_names_the_feature()
	{
		RequireFakeTools();
		using var local = Local();
		using var cloud = Cloud(LocalCounts with { Entities = 2, ContextTerms = 4 });
		using var session = new Session(local.Url);
		await session.SaveRemoteLoginAsync(cloud.Url);

		var (exit, output, _) = session.Run("cloud", "migrate");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).StartsWith($"Migrated 0.0 MB to {cloud.Url} (tenant tenant-7).\n  entities: 3 local, 2 cloud\n");
		await Assert.That(output).EndsWith("Counts differ for: entities, contextTerms.\n");
	}

	[Test]
	public async Task The_source_override_cannot_be_the_destination_service()
	{
		RequireFakeTools();
		using var cloud = Cloud(LocalCounts);
		using var session = new Session(cloud.Url);
		await session.SaveRemoteLoginAsync(cloud.Url);

		var (exit, _, error) = session.Run("cloud", "migrate");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(error).Contains("the same service");
		await Assert.That(cloud.Calls).IsEmpty();
	}

	[Test]
	public async Task The_command_needs_an_active_remote_login_and_calls_no_host_without_one()
	{
		RequireFakeTools();
		using var local = Local();
		using var session = new Session(local.Url);

		var (exit, output, error) = session.Run("cloud", "migrate");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).IsEqualTo(
			"Checking the saved login\nalog cloud migrate: Synchronization requires an active remote saved login. Run \"alog auth switch <name>\" or \"alog auth login\" first.\n");
		await Assert.That(local.Calls).IsEmpty();
	}

	[Test]
	public async Task Migrate_from_a_bound_project_folder_exports_its_bound_tenant_without_tenant_option()
	{
		RequireFakeTools();
		using var local = Local();
		using var cloud = Cloud(LocalCounts);
		using var tools = new FakeCredentialTools();
		var root = Directory.CreateTempSubdirectory("cloud-migrate-bound-").FullName;
		var home = Path.Combine(root, "home");
		var boundFolder = Path.Combine(root, "bound-repo");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(boundFolder);

		Func<string, string?> env = name => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			OsCredentialStore.ToolFolderVariable => tools.BinFolder,
			BackendRouter.ApiUrlVariable => local.Url,
			_ => null,
		};

		try
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			AgentLogbook.Core.LocalApi.LocalTenantRegistry.Add(folder, new("work", "agent_logbook_work"));
			new AgentLogbook.Core.ProjectIdentity.ProjectMap(folder).Add("bound-project", boundFolder, tenant: "work");
			var loginStore = new SavedLoginStore(folder, new OsCredentialStore(env));
			await loginStore.SaveAsync(new RemoteSavedLogin("work", cloud.Url, "tenant-7", "user-7", "Ada", Token, "2099-01-01T00:00:00.000Z", null));

			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var exit = CliApp.Run(["cloud", "migrate", "--json"], stdout, stderr, boundFolder, env);

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(stderr.ToString()).IsEqualTo("Checking the saved login\nReading the data of the local tenant\nCounting the local records\nSending the data to the cloud\n");
			await Assert.That(local.Calls.All(call => call.Tenant == "work")).IsTrue();
			await Assert.That(cloud.Calls.Single().Tenant).IsNull();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
