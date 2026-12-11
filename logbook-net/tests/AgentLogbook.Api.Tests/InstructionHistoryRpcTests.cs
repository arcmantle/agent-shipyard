using System.Text.Json;
using AgentLogbook.Core.Rpc;
using static AgentLogbook.Api.Tests.InstructionFixtures;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The instruction history, restore, reset and Reset All methods through real HTTP requests on fake stores. The tests check the request that the host passes and the error data
/// of a refusal. The order of the history and the writes of a reset are checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class InstructionHistoryRpcTests
{
	private const string Version = InstructionFixtures.Version;

	private const string Owner = "edit-owner";

	private static Task<JsonElement> Call(RunningApiHost host, string method, object parameters) => TestApi.CallAsync(host, method, parameters);

	[Test]
	public async Task The_history_a_revision_read_and_a_restore_pass_their_revision_numbers_and_the_store_answer_keeps_its_order()
	{
		var stores = new FakeStores();
		stores.Instruction
			.Returns("ListHistoryAsync", new InstructionHistory(Version, "fragment/inner", [Document("fragment/inner", "Second.\n", "override", 3), Document("fragment/inner", "First.\n", "override", 2)]))
			.On("ReadRevisionAsync", arguments => (long?)arguments[4] == 2
				? Document("fragment/inner", "First.\n", "override", 2)
				: throw new InstructionRpcException($"Instruction revision not found: fragment/inner@{arguments[4]}"))
			.On("RestoreRevisionAsync", arguments => ((RestoreInstructionRevisionRequest)arguments[2]!).ExpectedRevision == 3
				? Document("fragment/inner", "First.\n", "override", 4)
				: throw new InstructionWriteException("Instruction revision conflict.", "revision-conflict", Document("fragment/inner", "Second.\n", "override", 3)));
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var history = (await Call(host, InstructionRpc.ListHistoryMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var read = (await Call(host, InstructionRpc.ReadRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2 })).GetProperty("result");
		var missing = (await Call(host, InstructionRpc.ReadRevisionMethod, new { version = Version, key = "fragment/inner", revision = 9 })).GetProperty("error");
		var stale = (await Call(host, InstructionRpc.RestoreRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2, expectedRevision = 2 })).GetProperty("error");
		var fraction = await Call(host, InstructionRpc.RestoreRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2, expectedRevision = 3.5 });
		var restored = (await Call(host, InstructionRpc.RestoreRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2, expectedRevision = 3 })).GetProperty("result");

		await Assert.That(history.GetProperty("revisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(history.GetProperty("revisions")[0].GetProperty("body").GetString()).IsEqualTo("Second.\n");
		await Assert.That(history.GetProperty("revisions")[1].GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(read.GetProperty("body").GetString()).IsEqualTo("First.\n");
		await Assert.That(missing.GetProperty("message").GetString()).IsEqualTo("Instruction revision not found: fragment/inner@9");
		await Assert.That(stale.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(fraction.GetProperty("error").GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(restored.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(4);
		var restores = stores.Instruction.CallsTo("RestoreRevisionAsync").Select(call => (RestoreInstructionRevisionRequest)call.Arguments[2]!).ToList();
		await Assert.That(restores.Select(request => request.ExpectedRevision)).IsEquivalentTo(new long?[] { 2, 0, 3 });
		await Assert.That(restores[0].Revision).IsEqualTo(2);
		await Assert.That(stores.Instruction.CallsTo("ListHistoryAsync")[0].Arguments[1]).IsEqualTo(Owner);
	}

	[Test]
	public async Task A_reset_passes_the_expected_revision_and_an_inspection_answers_the_proposed_source()
	{
		var stores = new FakeStores();
		stores.Instruction
			.Returns("InspectResetAsync", new InstructionResetInspection(Version, "fragment/inner", Document("fragment/inner", "Mine.\n", "override", 2), Document("fragment/inner", "Inner text.\n", "default", 3), ["skill/demo"], []))
			.On("ResetSourceAsync", arguments => ((ResetInstructionSourceRequest)arguments[2]!).ExpectedRevision == 2
				? Document("fragment/inner", "Inner text.\n", "default", 3)
				: throw new InstructionWriteException("Instruction revision conflict.", "revision-conflict", Document("fragment/inner", "Mine.\n", "override", 2)));
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var inspection = (await Call(host, InstructionRpc.InspectResetMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var stale = (await Call(host, InstructionRpc.ResetSourceMethod, new { version = Version, key = "fragment/inner", expectedRevision = 1 })).GetProperty("error");
		var reset = (await Call(host, InstructionRpc.ResetSourceMethod, new { version = Version, key = "fragment/inner", expectedRevision = 2 })).GetProperty("result");

		await Assert.That(inspection.GetProperty("currentSource").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(inspection.GetProperty("proposedSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(3);
		await Assert.That(inspection.GetProperty("affectedInstructions")[0].GetString()).IsEqualTo("skill/demo");
		await Assert.That(stale.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(reset.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(reset.GetProperty("body").GetString()).IsEqualTo("Inner text.\n");
	}

	[Test]
	public async Task Reset_All_passes_the_confirmed_revisions_and_a_refusal_keeps_its_flag_reason_and_current_inspection()
	{
		var stores = new FakeStores();
		var current = ResetAllInspection(Owner, new InstructionExpectedRevision("fragment/inner", "override", 2), new InstructionExpectedRevision("fragment/mine", "personal", 1));
		stores.Instruction
			.Returns("InspectResetAllAsync", current)
			.On("ResetAllAsync", arguments => ((ResetInstructionAllRequest)arguments[2]!).ExpectedRevisions![0]!.ExpectedRevision switch
			{
				2 => current,
				0 => throw new InstructionResetAllException("Invalid Reset All revisions.", "invalid-source"),
				_ => throw new InstructionResetAllException("Reset All revisions are stale.", "revision-conflict", current),
			});
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var inspection = (await Call(host, InstructionRpc.InspectResetAllMethod, new { version = Version })).GetProperty("result");
		var conflict = (await Call(host, InstructionRpc.ResetAllMethod, new { version = Version, expectedRevisions = new object[] { new { key = "fragment/inner", sourceType = "override", expectedRevision = 1 } } })).GetProperty("error");
		var invalid = (await Call(host, InstructionRpc.ResetAllMethod, new { version = Version, expectedRevisions = new object[] { new { key = "fragment/inner", sourceType = "override", expectedRevision = 1.5 } } })).GetProperty("error");
		var reset = (await Call(host, InstructionRpc.ResetAllMethod, new { version = Version, expectedRevisions = new object[] { new { key = "fragment/inner", sourceType = "override", expectedRevision = 2 } } })).GetProperty("result");

		await Assert.That(inspection.GetProperty("owner").GetProperty("type").GetString()).IsEqualTo("cloud");
		await Assert.That(inspection.GetProperty("owner").GetProperty("userId").GetString()).IsEqualTo(Owner);
		await Assert.That(inspection.GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(conflict.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(conflict.GetProperty("data").GetProperty("instructionResetAllError").GetBoolean()).IsTrue();
		await Assert.That(conflict.GetProperty("data").GetProperty("currentInspection").GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(invalid.GetProperty("message").GetString()).IsEqualTo("Invalid Reset All revisions.");
		await Assert.That(invalid.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(invalid.GetProperty("data").TryGetProperty("currentInspection", out _)).IsFalse();
		await Assert.That(reset.GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(2);
		var request = (ResetInstructionAllRequest)stores.Instruction.CallsTo("ResetAllAsync")[0].Arguments[2]!;
		await Assert.That(request.ExpectedRevisions![0]!.Key).IsEqualTo("fragment/inner");
		await Assert.That(request.ExpectedRevisions![0]!.SourceType).IsEqualTo("override");
	}
}
