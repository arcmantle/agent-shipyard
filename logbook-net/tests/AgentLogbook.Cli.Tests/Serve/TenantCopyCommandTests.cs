using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// End-to-end CLI tests for <c>alog tenant copy</c> covering dry run, conflict refusal, project and whole-tenant copy,
/// <c>--include-instructions</c>, count comparison, <c>--bind</c>, and source immutability.
/// </summary>
public class TenantCopyCommandTests
{
	private sealed class FakeMultiTenantRpcServer : IDisposable
	{
		private readonly HttpListener listener;
		private readonly Task loop;
		private readonly Dictionary<string, MigrationBundle> bundlesByTenant;
		private readonly Func<string, MigrationBundle, MigrationRecordCounts>? onCopy;

		public FakeMultiTenantRpcServer(
			Dictionary<string, MigrationBundle> bundlesByTenant,
			Func<string, MigrationBundle, MigrationRecordCounts>? onCopy = null)
		{
			this.bundlesByTenant = new Dictionary<string, MigrationBundle>(bundlesByTenant, StringComparer.Ordinal);
			this.onCopy = onCopy;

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

		public List<(string Tenant, string Method)> Calls { get; } = [];

		public List<(string Tenant, MigrationBundle Bundle)> Copied { get; } = [];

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

				using var body = await JsonDocument.ParseAsync(context.Request.InputStream);
				var id = body.RootElement.GetProperty("id").GetString()!;
				var method = body.RootElement.GetProperty("method").GetString()!;
				var tenant = context.Request.Headers[RpcWire.TenantHeader]?.Trim() ?? RpcWire.DefaultTenantName;
				lock (Calls)
				{
					Calls.Add((tenant, method));
				}

				if (!bundlesByTenant.TryGetValue(tenant, out var tenantBundle))
				{
					var failure = JsonSerializer.Serialize(
						new { jsonrpc = "2.0", id, error = new { code = RpcWire.ServerErrorCode, message = $"Tenant '{tenant}' is not registered." } },
						RpcWire.JsonOptions);
					await WriteJsonAsync(context.Response, failure);
					continue;
				}

				object? result;
				try
				{
					result = method switch
					{
						MigrationRpc.ExportMigrationBundleMethod => tenantBundle,
						MigrationRpc.CopyMigrationBundleMethod => HandleCopy(tenant, body.RootElement.GetProperty("params").Deserialize<MigrationBundleRequest>(RpcWire.JsonOptions)!.Bundle!),
						_ => throw new InvalidOperationException($"Unexpected RPC method {method}."),
					};
				}
				catch (RpcDomainException domain)
				{
					var failure = JsonSerializer.Serialize(
						new { jsonrpc = "2.0", id, error = new { code = RpcWire.ServerErrorCode, message = domain.Message } },
						RpcWire.JsonOptions);
					await WriteJsonAsync(context.Response, failure);
					continue;
				}

				await WriteJsonAsync(context.Response, JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, RpcWire.JsonOptions));
			}
		}

		private MigrationRecordCounts HandleCopy(string tenant, MigrationBundle incoming)
		{
			lock (Copied)
			{
				Copied.Add((tenant, incoming));
			}

			return onCopy is not null ? onCopy(tenant, incoming) : MigrationRecordCounts.Of(incoming);
		}

		private static async Task WriteJsonAsync(HttpListenerResponse response, string json)
		{
			response.StatusCode = 200;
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

	private static MigrationBundle EmptyBundle() =>
		new(new CanonicalChainBundle([], [], [], [], [], [], []), [], [], [], MigrationInstructions.Empty);

	private static MigrationInstructions SampleInstructions()
	{
		static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
		return new MigrationInstructions(
			[new("skill/review", "skill", "Override.\n", 2, Hash("Override.\n"), "1.0.0")],
			[new("fragment/note", 1, "Note.\n", Hash("Note.\n"), false)],
			[new("skill/review", 1, "skill", "Default.\n", Hash("Default.\n"), "1.0.0", true), new("skill/review", 2, "skill", "Override.\n", Hash("Override.\n"), "1.0.0", false)]);
	}

	private static (MigrationBundle Bundle, string ProjectTitle) LoadFixtureProject(bool withInstructions = false)
	{
		var archive = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var bundle = withInstructions ? archive.Bundle with { Instructions = SampleInstructions() } : archive.Bundle;
		var title = bundle.Chains.Entities.Single(chain => chain.Head.Id == archive.Manifest.ProjectId).Head.Title;
		return (bundle, title);
	}

	private static (string Root, string Home, string Repo, Func<string, string?> Env) CreateSession(string apiUrl)
	{
		var root = Directory.CreateTempSubdirectory("cli-tenant-copy-").FullName;
		var home = Path.Combine(root, "home");
		var repo = Path.Combine(root, "repo");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(repo);
		Func<string, string?> env = key => key switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			BackendRouter.ApiUrlVariable => apiUrl,
			_ => null,
		};
		return (root, home, repo, env);
	}

	private static (int Exit, string Out, string Err) Run(string workingDir, Func<string, string?> env, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workingDir, env);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task Dry_run_reports_counts_and_conflicts_and_changes_nothing()
	{
		var (fixtureBundle, projectTitle) = LoadFixtureProject(withInstructions: true);
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = fixtureBundle,
			["empty"] = EmptyBundle(),
			["existing"] = fixtureBundle,
		});
		var (root, home, repo, env) = CreateSession(server.Url);
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			var map = new ProjectMap(folder);
			map.Add(projectTitle, repo, tenant: "default");

			// Clean dry run: reports counts, zero conflicts, never writes or rebinds.
			var clean = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "empty", "--dry-run", "--bind", "--json");
			await Assert.That(clean.Exit).IsEqualTo(0);
			await Assert.That(clean.Err).IsEmpty();
			var cleanDoc = JsonElement.Parse(clean.Out);
			await Assert.That(cleanDoc.GetProperty("command").GetString()).IsEqualTo("tenant copy");
			await Assert.That(cleanDoc.GetProperty("dryRun").GetBoolean()).IsTrue();
			await Assert.That(cleanDoc.GetProperty("source").GetProperty("entities").GetInt32()).IsEqualTo(fixtureBundle.Chains.Entities.Count);
			await Assert.That(cleanDoc.GetProperty("source").GetProperty("instructionOverrides").GetInt32()).IsEqualTo(0);
			await Assert.That(cleanDoc.GetProperty("conflicts").GetArrayLength()).IsEqualTo(0);
			await Assert.That(server.Copied).IsEmpty();
			await Assert.That(map.TenantOf(projectTitle)).IsEqualTo("personal");

			// Conflicting dry run: reports the conflict and still writes nothing.
			var conflict = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "existing", "--dry-run", "--json");
			await Assert.That(conflict.Exit).IsEqualTo(1);
			var conflictDoc = JsonElement.Parse(conflict.Out);
			await Assert.That(conflictDoc.GetProperty("conflicts").GetArrayLength()).IsGreaterThan(0);
			await Assert.That(conflictDoc.GetProperty("conflicts")[0].GetString()!).Contains(projectTitle);
			await Assert.That(server.Copied).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Real_copy_refuses_when_target_project_exists_and_writes_nothing()
	{
		var (fixtureBundle, projectTitle) = LoadFixtureProject();
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = fixtureBundle,
			["work"] = fixtureBundle,
		});
		var (root, _, repo, env) = CreateSession(server.Url);
		try
		{
			var result = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "work");
			await Assert.That(result.Exit).IsEqualTo(1);
			await Assert.That(result.Err).Contains("already exists");
			await Assert.That(server.Copied).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Real_copy_carries_project_data_includes_instructions_only_with_flag_and_leaves_source_unchanged()
	{
		var (fixtureBundle, projectTitle) = LoadFixtureProject(withInstructions: true);
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = fixtureBundle,
			["work"] = EmptyBundle(),
			["work2"] = EmptyBundle(),
		});
		var (root, _, repo, env) = CreateSession(server.Url);
		try
		{
			// Without --include-instructions: instructions are stripped.
			var withoutInstructions = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "work", "--json");
			await Assert.That(withoutInstructions.Exit).IsEqualTo(0);
			await Assert.That(withoutInstructions.Err).IsEmpty();
			var doc1 = JsonElement.Parse(withoutInstructions.Out);
			await Assert.That(doc1.GetProperty("mismatched").GetArrayLength()).IsEqualTo(0);
			await Assert.That(doc1.GetProperty("source").GetProperty("entities").GetInt32()).IsEqualTo(fixtureBundle.Chains.Entities.Count);
			await Assert.That(doc1.GetProperty("source").GetProperty("relations").GetInt32()).IsEqualTo(fixtureBundle.Relations.Count);
			await Assert.That(doc1.GetProperty("source").GetProperty("contexts").GetInt32()).IsEqualTo(fixtureBundle.Chains.Contexts.Count);
			await Assert.That(doc1.GetProperty("source").GetProperty("revisionEntries").GetInt32()).IsGreaterThan(0);
			await Assert.That(doc1.GetProperty("source").GetProperty("instructionOverrides").GetInt32()).IsEqualTo(0);
			await Assert.That(server.Copied.Single(item => item.Tenant == "work").Bundle.Instructions.Count).IsEqualTo(0);

			// With --include-instructions: instructions are included.
			var withInstructions = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "work2", "--include-instructions", "--json");
			await Assert.That(withInstructions.Exit).IsEqualTo(0);
			var doc2 = JsonElement.Parse(withInstructions.Out);
			await Assert.That(doc2.GetProperty("source").GetProperty("instructionOverrides").GetInt32()).IsEqualTo(1);
			await Assert.That(doc2.GetProperty("target").GetProperty("instructionOverrides").GetInt32()).IsEqualTo(1);
			await Assert.That(server.Copied.Single(item => item.Tenant == "work2").Bundle.Instructions.Overrides.Count).IsEqualTo(1);

			// Source tenant received only read calls, never writes.
			await Assert.That(server.Calls.Where(call => call.Tenant == "default").All(call => call.Method == MigrationRpc.ExportMigrationBundleMethod)).IsTrue();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Whole_tenant_copy_with_all_copies_the_source_tenant_bundle()
	{
		var (fixtureBundle, _) = LoadFixtureProject(withInstructions: true);
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = fixtureBundle,
			["staging"] = EmptyBundle(),
		});
		var (root, _, repo, env) = CreateSession(server.Url);
		try
		{
			var result = Run(repo, env, "tenant", "copy", "--all", "--from", "default", "--to", "staging", "--json");
			await Assert.That(result.Exit).IsEqualTo(0);
			var doc = JsonElement.Parse(result.Out);
			await Assert.That(doc.GetProperty("scope").GetString()).IsEqualTo("tenant");
			await Assert.That(doc.GetProperty("mismatched").GetArrayLength()).IsEqualTo(0);
			await Assert.That(server.Copied.Count).IsEqualTo(1);
			await Assert.That(server.Copied[0].Tenant).IsEqualTo("staging");
			await Assert.That(server.Copied[0].Bundle.Instructions.Count).IsEqualTo(0);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Count_difference_after_copy_exits_with_one_names_the_feature_and_skips_bind()
	{
		var (fixtureBundle, projectTitle) = LoadFixtureProject();
		using var server = new FakeMultiTenantRpcServer(
			new Dictionary<string, MigrationBundle>
			{
				["default"] = fixtureBundle,
				["work"] = EmptyBundle(),
			},
			onCopy: (_, incoming) => MigrationRecordCounts.Of(incoming) with { Entities = 0 });
		var (root, home, repo, env) = CreateSession(server.Url);
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			var map = new ProjectMap(folder);
			map.Add(projectTitle, repo, tenant: "default");

			var result = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "work", "--bind");
			await Assert.That(result.Exit).IsEqualTo(1);
			await Assert.That(result.Out).Contains("Counts differ for: entities.");
			await Assert.That(map.TenantOf(projectTitle)).IsEqualTo("personal");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Bind_moves_the_project_binding_to_the_target_tenant_after_verified_copy()
	{
		var (fixtureBundle, projectTitle) = LoadFixtureProject();
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = fixtureBundle,
			["work"] = EmptyBundle(),
		});
		var (root, home, repo, env) = CreateSession(server.Url);
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			var map = new ProjectMap(folder);
			map.Add(projectTitle, repo, tenant: "default");

			var result = Run(repo, env, "tenant", "copy", projectTitle, "--from", "default", "--to", "work", "--bind", "--json");
			await Assert.That(result.Exit).IsEqualTo(0);
			var doc = JsonElement.Parse(result.Out);
			await Assert.That(doc.GetProperty("boundProjects")[0].GetString()).IsEqualTo(projectTitle);
			await Assert.That(map.TenantOf(projectTitle)).IsEqualTo("work");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Whole_tenant_copy_with_all_and_bind_moves_only_copied_source_tenant_project_bindings()
	{
		var (fixtureBundle, projectTitle) = LoadFixtureProject();
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = fixtureBundle,
			["work"] = EmptyBundle(),
		});
		var (root, home, repo, env) = CreateSession(server.Url);
		try
		{
			var otherRepo = Path.Combine(root, "other-repo");
			var unmatchedRepo = Path.Combine(root, "unmatched-repo");
			Directory.CreateDirectory(otherRepo);
			Directory.CreateDirectory(unmatchedRepo);

			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			var map = new ProjectMap(folder);
			map.Add(projectTitle, repo, tenant: "default");
			map.Add("OtherTenantProject", otherRepo, tenant: "other");
			map.Add("UnmatchedDefaultProject", unmatchedRepo, tenant: "default");

			var result = Run(repo, env, "tenant", "copy", "--all", "--from", "default", "--to", "work", "--bind", "--json");
			await Assert.That(result.Exit).IsEqualTo(0);
			await Assert.That(result.Err).IsEmpty();
			var doc = JsonElement.Parse(result.Out);
			await Assert.That(doc.GetProperty("scope").GetString()).IsEqualTo("tenant");
			await Assert.That(doc.GetProperty("boundProjects").GetArrayLength()).IsEqualTo(1);
			await Assert.That(doc.GetProperty("boundProjects")[0].GetString()).IsEqualTo(projectTitle);
			await Assert.That(map.TenantOf(projectTitle)).IsEqualTo("work");
			await Assert.That(map.TenantOf("OtherTenantProject")).IsEqualTo("other");
			await Assert.That(map.TenantOf("UnmatchedDefaultProject")).IsEqualTo("personal");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Input_validation_rejects_missing_tenants_same_tenant_and_ambiguous_scope()
	{
		using var server = new FakeMultiTenantRpcServer(new Dictionary<string, MigrationBundle>
		{
			["default"] = EmptyBundle(),
			["work"] = EmptyBundle(),
		});
		var (root, _, repo, env) = CreateSession(server.Url);
		try
		{
			var missingFrom = Run(repo, env, "tenant", "copy", "my-project", "--to", "work");
			await Assert.That(missingFrom.Exit).IsEqualTo(1);
			await Assert.That(missingFrom.Err).Contains("--from");

			var missingTo = Run(repo, env, "tenant", "copy", "my-project", "--from", "default");
			await Assert.That(missingTo.Exit).IsEqualTo(1);
			await Assert.That(missingTo.Err).Contains("--to");

			var sameTenant = Run(repo, env, "tenant", "copy", "my-project", "--from", "work", "--to", "work");
			await Assert.That(sameTenant.Exit).IsEqualTo(1);
			await Assert.That(sameTenant.Err).Contains("different");

			var missingScope = Run(repo, env, "tenant", "copy", "--from", "default", "--to", "work");
			await Assert.That(missingScope.Exit).IsEqualTo(1);
			await Assert.That(missingScope.Err).Contains("--all");

			var bothScopes = Run(repo, env, "tenant", "copy", "my-project", "--all", "--from", "default", "--to", "work");
			await Assert.That(bothScopes.Exit).IsEqualTo(1);
			await Assert.That(bothScopes.Err).Contains("--all");

			await Assert.That(server.Calls).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Tenant_copy_refuses_non_loopback_host()
	{
		var (root, _, repo, env) = CreateSession("https://logbook.example.com");
		try
		{
			var result = Run(repo, env, "tenant", "copy", "--all", "--from", "default", "--to", "work");
			await Assert.That(result.Exit).IsEqualTo(1);
			await Assert.That(result.Err).Contains("loopback-only");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
