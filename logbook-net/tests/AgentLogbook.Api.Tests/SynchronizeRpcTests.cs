using System.Text.Json;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The canonical-chain and history-diagnostics methods through real HTTP requests on fake stores. The tests check the wire form of the chains, the error data of a conflict
/// and the keys of the diagnostics. The export, the import and the diagnostics of a real database are checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class SynchronizeRpcTests
{
	private const string Empty = "[]";

	private const string Kind = """{"historyBytes":0,"deltaCount":0,"maxChainLength":0,"maxMaterializationDepth":0,"records":[]}""";

	private static CanonicalChainBundle Chains() => Wire.Read<CanonicalChainBundle>($$"""
		{"entities":[{"head":{"id":"e1","reference":"ISS1","kind":"issue","title":"Wire"},
		"deltas":[{"id":"d2","revision":2,"author":"a","createdAt":"t","patchFormat":1,"reversePatch":"AQID","sourceHash":"s","targetHash":"t"},
		{"id":"d1","revision":1,"author":"a","createdAt":"t","patchFormat":1,"reversePatch":"BAU=","sourceHash":"s","targetHash":"t"}]}],
		"contexts":{{Empty}},"contextTerms":{{Empty}},"issueComments":{{Empty}},"planEntries":{{Empty}},"users":{{Empty}}}
		""");

	[Test]
	public async Task The_export_carries_the_reverse_patches_as_base64_and_the_import_reads_them_back()
	{
		var stores = new FakeStores();
		stores.Chains
			.Returns("ExportAsync", Chains())
			.Returns("ImportAsync", Wire.Read<CanonicalChainImportResult>("""{"entitiesCreated":[],"entitiesAdvanced":[]}"""));
		await using var host = await TestApi.StartAsync(stores, "sync-wire");

		var exported = await TestApi.ResultAsync(host, SynchronizeRpc.ExportCanonicalChainsMethod);
		var imported = await TestApi.ResultAsync(host, SynchronizeRpc.ImportCanonicalChainsMethod, new { bundle = exported });

		var deltas = exported.GetProperty("entities")[0].GetProperty("deltas");
		await Assert.That(deltas[0].GetProperty("reversePatch").GetString()).IsEqualTo("AQID");
		await Assert.That(deltas[0].TryGetProperty("restoredFromRevision", out _)).IsFalse();
		await Assert.That(imported.GetProperty("entitiesCreated").GetArrayLength()).IsEqualTo(0);
		var received = (CanonicalChainBundle)stores.Chains.Single("ImportAsync").Arguments[1]!;
		await Assert.That(received.Entities[0].Deltas[0].ReversePatch).IsEquivalentTo(new byte[] { 1, 2, 3 });
		await Assert.That(received.Entities[0].Deltas[1].ReversePatch).IsEquivalentTo(new byte[] { 4, 5 });
		await Assert.That(stores.Chains.Single("ExportAsync").Arguments[0]).IsEqualTo("local-sync-wire");
	}

	[Test]
	public async Task A_conflict_answers_with_the_stored_head_and_a_missing_bundle_is_an_invalid_request()
	{
		var stores = new FakeStores();
		stores.Chains.On("ImportAsync", _ => throw new SynchronizeConflictError("entity", "e1", 1, new string('b', 64)));
		await using var host = await TestApi.StartAsync(stores, "sync-wire");
		var bundle = JsonSerializer.SerializeToElement(Chains(), RpcWire.JsonOptions);

		var conflict = await TestApi.CallAsync(host, SynchronizeRpc.ImportCanonicalChainsMethod, new { bundle });
		var missing = await TestApi.CallAsync(host, SynchronizeRpc.ImportCanonicalChainsMethod, new { });

		var data = conflict.GetProperty("error").GetProperty("data");
		await Assert.That(data.GetProperty("recordKind").GetString()).IsEqualTo("entity");
		await Assert.That(data.GetProperty("recordId").GetString()).IsEqualTo("e1");
		await Assert.That(data.GetProperty("currentRevision").GetInt32()).IsEqualTo(1);
		await Assert.That(data.GetProperty("currentContentHash").GetString()).IsEqualTo(new string('b', 64));
		await Assert.That(missing.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid parameters for importCanonicalChains.");
		await Assert.That(stores.Chains.CallsTo("ImportAsync").Count).IsEqualTo(1);
	}

	[Test]
	public async Task The_diagnostics_name_the_three_record_kinds_with_the_wire_key_of_the_term_kind()
	{
		var stores = new FakeStores();
		stores.Chains.Returns("GetHistoryDiagnosticsAsync", Wire.Read<HistoryDiagnostics>($$"""{"entity":{{Kind}},"context":{{Kind}},"context-term":{{Kind}}}"""));
		await using var host = await TestApi.StartAsync(stores, "sync-wire");

		var result = await TestApi.ResultAsync(host, SynchronizeRpc.GetHistoryDiagnosticsMethod);

		await Assert.That(result.EnumerateObject().Select(property => property.Name).Order().ToArray()).IsEquivalentTo(["context", "context-term", "entity"]);
		await Assert.That(result.GetProperty("entity").GetProperty("maxMaterializationDepth").GetInt32()).IsEqualTo(0);
	}
}
