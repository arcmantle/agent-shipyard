using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client.Tests;

public class InstructionMethodTests
{
	private const string SourceJson = """{"type":"override","revision":3,"contentHash":"h3","defaultVersion":"1.0.0"}""";

	private const string Changes = """{"defaultVersion":"2.0.0","newerDefaultAvailable":true,"defaultChanged":false,"dependencies":{"added":["fragment/a"],"removed":[],"changed":[]}}""";

	private static string Fill(string template) => template.Replace("@SRC@", SourceJson, StringComparison.Ordinal).Replace("@CHG@", Changes, StringComparison.Ordinal);

	private static HttpStore Store(RpcTestServer server) => new(new HttpStoreOptions { BaseUrl = server.Url });

	private static string Reply(string result) => "{\"jsonrpc\":\"2.0\",\"id\":\"x\",\"result\":" + result + "}";

	private static async Task<(string Method, JsonElement Params)> RequestOfAsync(RpcTestServer server)
	{
		using var body = JsonDocument.Parse(server.Requests.Single().Body);
		return (body.RootElement.GetProperty("method").GetString()!, body.RootElement.GetProperty("params").Clone());
	}

	[Test]
	public async Task Retrieve_sends_the_release_and_the_key_and_reads_the_expanded_instruction()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = _ => (200, Reply(Fill("""{"key":"skill/demo","kind":"skill","body":"Text","source":@SRC@,"version":"2.0.0","fragments":[{"key":"fragment/a","source":{"type":"default","revision":1,"contentHash":"h"}}]}""")));
		using var store = Store(server);

		var result = await store.RetrieveInstructionAsync("2.0.0", "skill/demo");

		var (method, parameters) = await RequestOfAsync(server);
		await Assert.That(method).IsEqualTo("retrieveInstruction");
		await Assert.That(parameters.GetRawText()).IsEqualTo("""{"version":"2.0.0","key":"skill/demo"}""");
		await Assert.That(result.Body).IsEqualTo("Text");
		await Assert.That(result.Source.DefaultVersion).IsEqualTo("1.0.0");
		await Assert.That(result.Fragments.Single().Source.DefaultVersion).IsNull();
	}

	[Test]
	public async Task Preview_sends_the_pending_changes_and_reads_the_split_result()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = _ => (200, Reply(Fill("""{"key":"skill/demo","kind":"skill","frontmatter":"---\na\n---\n","body":"B","source":@SRC@,"version":"2.0.0","fragments":[],"pending":true,"pendingKeys":["skill/demo"]}""")));
		using var store = Store(server);

		var result = await store.PreviewInstructionAsync("2.0.0", "skill/demo", [new PreviewInstructionChange { Key = "skill/demo", Frontmatter = "---\na\n---\n", Body = "B" }]);

		var (method, parameters) = await RequestOfAsync(server);
		await Assert.That(method).IsEqualTo("previewInstruction");
		await Assert.That(parameters.GetRawText()).IsEqualTo("""{"version":"2.0.0","key":"skill/demo","changes":[{"key":"skill/demo","frontmatter":"---\na\n---\n","body":"B"}]}""");
		await Assert.That(result.Frontmatter).IsEqualTo("---\na\n---\n");
		await Assert.That(result.Pending).IsTrue();
		await Assert.That(result.PendingKeys.Single()).IsEqualTo("skill/demo");
	}

	[Test]
	public async Task The_catalog_and_the_source_read_the_release_changes_of_an_override()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request => (200, request.Body.Contains("listInstructionSources", StringComparison.Ordinal)
			? Reply(Fill("""{"version":"2.0.0","items":[{"key":"fragment/a","kind":"fragment","body":"A","source":@SRC@,"releaseChanges":@CHG@}]}"""))
			: Reply(Fill("""{"key":"fragment/a","kind":"fragment","frontmatter":"","body":"A","source":@SRC@,"version":"2.0.0","releaseChanges":@CHG@}""")));
		using var store = Store(server);

		var catalog = await store.ListInstructionSourcesAsync("2.0.0");
		var source = await store.ReadInstructionSourceAsync("2.0.0", "fragment/a");

		await Assert.That(catalog.Items.Single().ReleaseChanges!.Dependencies.Added.Single()).IsEqualTo("fragment/a");
		await Assert.That(catalog.Items.Single().ReleaseChanges!.NewerDefaultAvailable).IsTrue();
		await Assert.That(source.ReleaseChanges!.DefaultChanged).IsFalse();
		await Assert.That(source.Frontmatter).IsEqualTo("");
	}

	[Test]
	public async Task A_failed_instruction_read_becomes_an_rpc_exception_with_the_structured_data()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = _ => (200, """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Instruction fragment not found: fragment/x","data":{"instructionError":true,"reason":"invalid-source","key":"skill/demo"}}}""");
		using var store = Store(server);

		var failure = await Assert.That(async () => await store.RetrieveInstructionAsync("2.0.0", "skill/demo")).Throws<RpcException>();

		await Assert.That(failure!.Message).IsEqualTo("Instruction fragment not found: fragment/x");
		await Assert.That(failure.ErrorData!.Value.GetProperty("reason").GetString()).IsEqualTo(InstructionRpc.InvalidSourceReason);
	}

	[Test]
	public async Task Save_sends_the_two_text_fields_and_reads_the_split_result()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = _ => (200, Reply(Fill("""{"key":"skill/demo","kind":"skill","frontmatter":"---\na\n---\n","body":"B","source":@SRC@,"version":"2.0.0"}""")));
		using var store = Store(server);

		var result = await store.SaveInstructionSourceAsync("2.0.0", "skill/demo", "---\na\n---\n", "B", 2);

		var (method, parameters) = await RequestOfAsync(server);
		await Assert.That(method).IsEqualTo("saveInstructionSource");
		await Assert.That(parameters.GetRawText()).IsEqualTo("""{"version":"2.0.0","key":"skill/demo","frontmatter":"---\na\n---\n","body":"B","expectedRevision":2}""");
		await Assert.That(result.Frontmatter).IsEqualTo("---\na\n---\n");
		await Assert.That(result.Body).IsEqualTo("B");
	}

	[Test]
	public async Task A_refused_save_and_a_refused_fragment_request_become_typed_exceptions()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request => (200, request.Body.Contains("saveInstructionSource", StringComparison.Ordinal)
			? """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Instruction revision conflict","data":{"instructionWriteError":true,"reason":"revision-conflict","currentSource":{}}}}"""
			: """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Instruction fragment is referenced by: skill/demo","data":{"instructionFragmentError":true,"reason":"referenced","affectedReferences":["skill/demo"]}}}""");
		using var store = Store(server);

		var write = await Assert.That(async () => await store.SaveInstructionSourceAsync("2.0.0", "skill/demo", null, "B", 1)).Throws<InstructionWriteRpcException>();
		var fragment = await Assert.That(async () => await store.RemoveInstructionFragmentAsync("2.0.0", "fragment/a", 1)).Throws<InstructionFragmentRpcException>();

		await Assert.That(write!.Reason).IsEqualTo("revision-conflict");
		await Assert.That(fragment!.Reason).IsEqualTo("referenced");
		await Assert.That(fragment.AffectedReferences.Single()).IsEqualTo("skill/demo");
	}

	[Test]
	public async Task Reset_All_sends_the_confirmed_revisions_and_a_refusal_becomes_a_typed_exception()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = _ => (200, """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Instruction Reset All revision conflict.","data":{"instructionResetAllError":true,"reason":"revision-conflict","currentInspection":{}}}}""");
		using var store = Store(server);

		var failure = await Assert.That(async () => await store.ResetInstructionAllAsync("2.0.0", [new InstructionExpectedRevision("fragment/a", "personal", 2)])).Throws<InstructionResetAllRpcException>();

		var (method, parameters) = await RequestOfAsync(server);
		await Assert.That(method).IsEqualTo("resetInstructionAll");
		await Assert.That(parameters.GetRawText()).IsEqualTo("""{"version":"2.0.0","expectedRevisions":[{"key":"fragment/a","sourceType":"personal","expectedRevision":2}]}""");
		await Assert.That(failure!.Reason).IsEqualTo("revision-conflict");
	}
}
