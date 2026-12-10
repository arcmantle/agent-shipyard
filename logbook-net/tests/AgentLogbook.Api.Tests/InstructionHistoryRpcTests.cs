using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>The instruction history, restore and reset methods through real HTTP requests against a real API host and PostgreSQL.</summary>
public class InstructionHistoryRpcTests
{
	private const string Version = InstructionEditRpcTests.Version;

	private static Task<JsonElement> Call(RunningApiHost host, string method, object parameters) => InstructionEditRpcTests.CallAsync(host, method, parameters);

	[Test]
	public async Task The_history_lists_saved_revisions_newest_first_and_a_restore_saves_an_older_text_as_the_next_revision()
	{
		var (host, dataSource) = await InstructionEditRpcTests.StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var empty = (await Call(host, InstructionRpc.ListHistoryMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		await Call(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "First.\n", expectedRevision = 1 });
		await Call(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Second.\n", expectedRevision = 2 });

		var history = (await Call(host, InstructionRpc.ListHistoryMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var read = (await Call(host, InstructionRpc.ReadRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2 })).GetProperty("result");
		var missing = (await Call(host, InstructionRpc.ReadRevisionMethod, new { version = Version, key = "fragment/inner", revision = 9 })).GetProperty("error");
		var stale = (await Call(host, InstructionRpc.RestoreRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2, expectedRevision = 2 })).GetProperty("error");
		var fraction = (await Call(host, InstructionRpc.RestoreRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2, expectedRevision = 3.5 })).GetProperty("error");
		var restored = (await Call(host, InstructionRpc.RestoreRevisionMethod, new { version = Version, key = "fragment/inner", revision = 2, expectedRevision = 3 })).GetProperty("result");

		await Assert.That(empty.GetProperty("revisions").GetArrayLength()).IsEqualTo(0);
		await Assert.That(history.GetProperty("revisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(history.GetProperty("revisions")[0].GetProperty("body").GetString()).IsEqualTo("Second.\n");
		await Assert.That(history.GetProperty("revisions")[1].GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(read.GetProperty("body").GetString()).IsEqualTo("First.\n");
		await Assert.That(missing.GetProperty("message").GetString()).IsEqualTo("Instruction revision not found: fragment/inner@9");
		await Assert.That(stale.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(fraction.GetProperty("message").GetString()).IsEqualTo("Invalid instruction save.");
		await Assert.That(restored.GetProperty("body").GetString()).IsEqualTo("First.\n");
		await Assert.That(restored.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(4);
	}

	[Test]
	public async Task A_reset_writes_the_default_as_the_next_revision_and_never_changes_the_release()
	{
		var (host, dataSource) = await InstructionEditRpcTests.StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await Call(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Mine.\n", expectedRevision = 1 });
		await Call(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine only.\n" });

		var inspection = (await Call(host, InstructionRpc.InspectResetMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var stale = (await Call(host, InstructionRpc.ResetSourceMethod, new { version = Version, key = "fragment/inner", expectedRevision = 1 })).GetProperty("error");
		var reset = (await Call(host, InstructionRpc.ResetSourceMethod, new { version = Version, key = "fragment/inner", expectedRevision = 2 })).GetProperty("result");
		var history = (await Call(host, InstructionRpc.ListHistoryMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var personal = (await Call(host, InstructionRpc.ResetSourceMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1 })).GetProperty("error");
		await using var defaults = dataSource.CreateCommand("SELECT count(*) FROM instruction_defaults WHERE version = '2.0.0' AND item_key = 'fragment/inner' AND body = 'Inner text.' || chr(10)");
		await using var overrides = dataSource.CreateCommand("SELECT count(*) FROM instruction_overrides");

		await Assert.That(inspection.GetProperty("currentSource").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(inspection.GetProperty("proposedSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(3);
		await Assert.That(inspection.GetProperty("affectedInstructions")[0].GetString()).IsEqualTo("skill/demo");
		await Assert.That(stale.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(reset.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(reset.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(3);
		await Assert.That(reset.GetProperty("body").GetString()).IsEqualTo("Inner text.\n");
		await Assert.That(history.GetProperty("revisions")[0].GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(history.GetProperty("revisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(personal.GetProperty("message").GetString()).IsEqualTo("Instruction default not found: fragment/mine");
		await Assert.That(await defaults.ExecuteScalarAsync()).IsEqualTo(1L);
		await Assert.That(await overrides.ExecuteScalarAsync()).IsEqualTo(0L);
	}

	[Test]
	public async Task Reset_All_checks_the_complete_set_resets_it_and_leaves_the_rows_of_another_owner()
	{
		var (host, dataSource) = await InstructionEditRpcTests.StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await using var other = await InstructionEditRpcTests.StartHostAsync(dataSource, "other-owner");
		await Call(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Mine.\n", expectedRevision = 1 });
		await Call(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine only.\n" });
		await Call(other, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Theirs.\n", expectedRevision = 1 });
		object[] confirmed =
		[
			new { key = "fragment/inner", sourceType = "override", expectedRevision = 2 },
			new { key = "fragment/mine", sourceType = "personal", expectedRevision = 1 },
		];

		var inspection = (await Call(host, InstructionRpc.InspectResetAllMethod, new { version = Version })).GetProperty("result");
		var conflict = (await Call(host, InstructionRpc.ResetAllMethod, new { version = Version, expectedRevisions = new object[] { new { key = "fragment/inner", sourceType = "override", expectedRevision = 1 } } })).GetProperty("error");
		var invalid = (await Call(host, InstructionRpc.ResetAllMethod, new { version = Version, expectedRevisions = new object[] { new { key = "fragment/inner", sourceType = "override", expectedRevision = 1.5 } } })).GetProperty("error");
		var reset = (await Call(host, InstructionRpc.ResetAllMethod, new { version = Version, expectedRevisions = confirmed })).GetProperty("result");
		var after = (await Call(host, InstructionRpc.InspectResetAllMethod, new { version = Version })).GetProperty("result");
		var theirs = (await Call(other, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");

		await Assert.That(inspection.GetProperty("owner").GetProperty("type").GetString()).IsEqualTo("cloud");
		await Assert.That(inspection.GetProperty("owner").GetProperty("userId").GetString()).IsEqualTo("edit-owner");
		await Assert.That(inspection.GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(inspection.GetProperty("overrides")[0].GetProperty("proposedSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(3);
		await Assert.That(conflict.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(conflict.GetProperty("data").GetProperty("instructionResetAllError").GetBoolean()).IsTrue();
		await Assert.That(conflict.GetProperty("data").GetProperty("currentInspection").GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(invalid.GetProperty("message").GetString()).IsEqualTo("Invalid Reset All revisions.");
		await Assert.That(invalid.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(reset.GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(2);
		await Assert.That(after.GetProperty("expectedRevisions").GetArrayLength()).IsEqualTo(0);
		await Assert.That(theirs.GetProperty("body").GetString()).IsEqualTo("Theirs.\n");
	}

	[Test]
	public async Task Reset_All_that_fails_after_its_first_write_changes_nothing()
	{
		var (host, dataSource) = await InstructionEditRpcTests.StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await Call(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Mine.\n", expectedRevision = 1 });
		// An override of a key that no release has: its default cannot be read, so the write of the second override fails after the first one.
		await using (var insert = dataSource.CreateCommand(
			"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) SELECT tenant_id, user_id, 'fragment/zzz', 'fragment', 'Gone.' || chr(10), 2, 'h', '2.0.0' FROM instruction_overrides LIMIT 1"))
		{
			await insert.ExecuteNonQueryAsync();
		}

		var inspection = (await Call(host, InstructionRpc.InspectResetAllMethod, new { version = Version })).GetProperty("result");
		var failed = (await Call(host, InstructionRpc.ResetAllMethod, new
		{
			version = Version,
			expectedRevisions = new object[]
			{
				new { key = "fragment/inner", sourceType = "override", expectedRevision = 2 },
				new { key = "fragment/zzz", sourceType = "override", expectedRevision = 2 },
			},
		})).GetProperty("error");
		var inner = (await Call(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");

		await Assert.That(inspection.GetProperty("overrides")[1].GetProperty("proposedSource").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(failed.GetProperty("message").GetString()).IsEqualTo("Instruction default not found: fragment/zzz");
		await Assert.That(inner.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(inner.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
	}
}
