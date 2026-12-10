using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Testing;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The canonical-chain and history-diagnostics methods through real HTTP requests against a real API host and PostgreSQL.</summary>
public class SynchronizeRpcTests
{
	private static int databaseCounter;

	private static async Task<(RunningApiHost Host, NpgsqlDataSource DataSource)> StartAsync()
	{
		var container = await ApiPostgresServer.Container();
		var name = $"synchronize_rpc_{Interlocked.Increment(ref databaseCounter)}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await create.ExecuteNonQueryAsync();
		}

		var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name });
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable("sync-wire"),
			DataSource = dataSource,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});
		return (host, dataSource);
	}

	private static async Task<JsonElement> CallAsync(RunningApiHost host, string method, object? parameters = null)
	{
		using var client = new HttpClient { BaseAddress = host.Url };
		using var response = await client.PostAsJsonAsync(
			RpcWire.Path, new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters });
		return JsonElement.Parse(await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_export_carries_the_reverse_patches_as_base64_and_the_import_reads_them_back()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var created = (await CallAsync(host, "createEntity", new { kind = "initiative", title = "Wire", body = "One" })).GetProperty("result");
		await CallAsync(host, "updateEntity", new
		{
			entityId = created.GetProperty("id").GetString(),
			body = "Two",
			expectedRevision = 1,
			expectedContentHash = created.GetProperty("contentHash").GetString(),
		});

		var exported = (await CallAsync(host, SynchronizeRpc.ExportCanonicalChainsMethod)).GetProperty("result");
		var chain = exported.GetProperty("entities").EnumerateArray().Single(candidate => candidate.GetProperty("head").GetProperty("id").GetString() == created.GetProperty("id").GetString());
		var patch = chain.GetProperty("deltas")[1].GetProperty("reversePatch").GetString()!;
		var imported = (await CallAsync(host, SynchronizeRpc.ImportCanonicalChainsMethod, new { bundle = exported })).GetProperty("result");

		await Assert.That(chain.GetProperty("deltas").GetArrayLength()).IsEqualTo(2);
		await Assert.That(Convert.FromBase64String(patch).Length).IsGreaterThan(0);
		await Assert.That(chain.GetProperty("deltas")[0].TryGetProperty("restoredFromRevision", out _)).IsFalse();
		await Assert.That(imported.GetProperty("entitiesCreated").GetArrayLength()).IsEqualTo(0);
		await Assert.That(imported.GetProperty("entitiesAdvanced").GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task A_conflict_answers_with_the_stored_head_and_a_missing_bundle_is_an_invalid_request()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var created = (await CallAsync(host, "createEntity", new { kind = "issue", title = "Shared" })).GetProperty("result");
		var exported = (await CallAsync(host, SynchronizeRpc.ExportCanonicalChainsMethod)).GetProperty("result");
		var divergent = JsonSerializer.Deserialize<CanonicalChainBundle>(exported.GetRawText(), RpcWire.JsonOptions)!;
		var chain = divergent.Entities.Single(candidate => candidate.Head.Id == created.GetProperty("id").GetString());
		divergent = divergent with { Entities = [.. divergent.Entities.Where(candidate => candidate.Head.Id != chain.Head.Id), chain with { Head = chain.Head with { Title = "Other", ContentHash = new string('a', 64) } }] };

		var conflict = await CallAsync(host, SynchronizeRpc.ImportCanonicalChainsMethod, new { bundle = divergent });
		var missing = await CallAsync(host, SynchronizeRpc.ImportCanonicalChainsMethod, new { });

		var data = conflict.GetProperty("error").GetProperty("data");
		await Assert.That(data.GetProperty("recordKind").GetString()).IsEqualTo("entity");
		await Assert.That(data.GetProperty("recordId").GetString()).IsEqualTo(chain.Head.Id);
		await Assert.That(data.GetProperty("currentRevision").GetInt32()).IsEqualTo(1);
		await Assert.That(missing.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid parameters for importCanonicalChains.");
	}

	[Test]
	public async Task The_diagnostics_name_the_three_record_kinds_with_the_wire_key_of_the_term_kind()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var result = (await CallAsync(host, SynchronizeRpc.GetHistoryDiagnosticsMethod)).GetProperty("result");

		await Assert.That(result.EnumerateObject().Select(property => property.Name).Order().ToArray()).IsEquivalentTo(["context", "context-term", "entity"]);
		await Assert.That(result.GetProperty("entity").GetProperty("maxMaterializationDepth").GetInt32()).IsEqualTo(0);
	}
}
