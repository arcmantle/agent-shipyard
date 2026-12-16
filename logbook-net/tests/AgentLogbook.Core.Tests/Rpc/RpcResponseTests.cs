using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests.Rpc;

public class RpcResponseTests
{
	private static RpcResponse Read(string json) => JsonSerializer.Deserialize<RpcResponse>(json, RpcWire.JsonOptions);

	private static string Write(RpcResponse response) => JsonSerializer.Serialize(response, RpcWire.JsonOptions);

	[Test]
	[Arguments("""{"jsonrpc":"2.0","id":"x","result":{"id":"1","category":null,"revision":1}}""")]
	[Arguments("""{"jsonrpc":"2.0","id":7,"result":[1,2,3]}""")]
	[Arguments("""{"jsonrpc":"2.0","id":"x","result":{"a":{"b":null},"c":[null,{"d":null}],"e":{}}}""")]
	[Arguments("""{"jsonrpc":"2.0","id":"x","result":null}""")]
	[Arguments("""{"jsonrpc":"2.0","result":"no id"}""")]
	[Arguments("""{"jsonrpc":"2.0","id":null,"result":true}""")]
	[Arguments("""{"jsonrpc":"2.0","id":"x"}""")]
	[Arguments("""{"jsonrpc":"2.0","id":"x","error":{"code":-32601,"message":"Method not found"}}""")]
	[Arguments("""{"jsonrpc":"2.0","id":5,"error":{"code":-32000,"message":"m","data":{"entityId":"e1","currentRevision":3,"currentContentHash":"h"}}}""")]
	[Arguments("""{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"m","data":null}}""")]
	[Arguments("""{"jsonrpc":"2.0","error":{"code":-32000,"message":"no id"}}""")]
	public async Task A_response_that_is_read_and_written_keeps_its_json(string json)
	{
		await Assert.That(Write(Read(json))).IsEqualTo(json);
	}

	[Test]
	public async Task A_response_with_an_error_member_is_a_failure_and_every_other_response_is_a_success()
	{
		await Assert.That(Read("""{"jsonrpc":"2.0","id":"x","result":1,"error":{"code":1,"message":"m"}}""") is RpcFailure).IsTrue();
		await Assert.That(Read("""{"jsonrpc":"2.0","id":"x","result":1}""") is RpcSuccess).IsTrue();
		await Assert.That(Read("""{"jsonrpc":"2.0","id":"x"}""") is RpcSuccess).IsTrue();
	}

	[Test]
	public async Task A_null_result_is_json_null_and_a_missing_result_is_undefined()
	{
		var nullResult = (RpcSuccess)Read("""{"jsonrpc":"2.0","result":null}""").Value!;
		var missing = (RpcSuccess)Read("""{"jsonrpc":"2.0"}""").Value!;

		await Assert.That(((JsonElement)nullResult.Result!).ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(((JsonElement)missing.Result!).ValueKind).IsEqualTo(JsonValueKind.Undefined);
		await Assert.That(Write(new RpcSuccess(null, null))).IsEqualTo("""{"jsonrpc":"2.0","result":null}""");
	}

	[Test]
	public async Task A_typed_result_keeps_a_null_field_as_json_null()
	{
		var json = Write(new RpcSuccess(JsonElement.Parse("\"x\""), new EntitySummary("1", "r", "s", "u", "u", "issue", "t", "todo", null, null, null, 1, "h", "c", "u")));

		await Assert.That(json).Contains("\"category\":null");
		await Assert.That(json).StartsWith("""{"jsonrpc":"2.0","id":"x","result":{"id":"1",""");
	}

	[Test]
	public async Task An_error_that_is_not_an_object_or_misses_fields_still_reads_with_the_defaults()
	{
		var notObject = (RpcFailure)Read("""{"jsonrpc":"2.0","error":"boom"}""").Value!;
		var noFields = (RpcFailure)Read("""{"jsonrpc":"2.0","error":{}}""").Value!;

		await Assert.That(notObject.Error).IsEqualTo(new RpcErrorObject(RpcWire.ServerErrorCode, string.Empty));
		await Assert.That(noFields.Error).IsEqualTo(new RpcErrorObject(RpcWire.ServerErrorCode, string.Empty));
	}

	[Test]
	public async Task An_error_data_of_kind_undefined_is_left_out_like_an_absent_data()
	{
		var json = Write(new RpcFailure(null, new RpcErrorObject(-32000, "m", default(JsonElement))));

		await Assert.That(json).IsEqualTo("""{"jsonrpc":"2.0","error":{"code":-32000,"message":"m"}}""");
	}

	[Test]
	[Arguments("[1]")]
	[Arguments("\"text\"")]
	[Arguments("null")]
	public async Task A_body_that_is_not_an_object_is_refused(string json)
	{
		await Assert.That(() => Read(json)).Throws<JsonException>();
	}

	[Test]
	public async Task Every_error_kind_is_handled_by_a_switch_without_a_default_case()
	{
		// The switch compiles only while RpcException is closed and this list is its complete set of subclasses.
		static string Kind(RpcException exception) => exception switch
		{
			RpcServerException => "server",
			EntityConflictException => "entity-conflict",
			IssueCommentConflictException => "comment-conflict",
			PlanEntryConflictException => "plan-entry-conflict",
			ContextConflictException => "context-conflict",
			ContextTermConflictException => "context-term-conflict",
			EntityRevisionException => "entity-revision",
			ContextRevisionException => "context-revision",
			CompletionObservationConflictException => "observation-conflict",
			SynchronizeConflictException => "synchronize-conflict",
			InstructionWriteRpcException => "instruction-write",
			InstructionFragmentRpcException => "instruction-fragment",
			InstructionResetAllRpcException => "instruction-reset-all",
			OrchestrationConflictRpcException => "orchestration-conflict",
			OrchestrationRunClosedRpcException => "orchestration-run-closed",
		};

		var kind = Kind(RpcErrorMapper.Map(new RpcErrorObject(-32000, "m", JsonElement.Parse("""{"observationId":"o1"}"""))));

		await Assert.That(kind).IsEqualTo("observation-conflict");
	}
}
