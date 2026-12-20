using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Mcp.CodeMode;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Mcp;

public class CodeModeRunCodeWriteTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-run-write-").FullName, name);
		Directory.CreateDirectory(root);
		return root;
	}

	private static JsonNode Text(JsonNode result) => JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!;

	private static ScriptedStores StoresWith(params EntityRecord[] records)
	{
		var stores = new ScriptedStores();
		stores.EntityScript.On(
			nameof(IEntityStore.GetDetailsAsync),
			arguments => records.SingleOrDefault(record => record.Reference == (string?)arguments[2] || record.Id == (string?)arguments[2]) is { } found
				? Fixtures.Details(found)
				: throw new EntityException($"Entity not found: {arguments[2]}"));
		return stores;
	}

	[Test]
	public async Task Run_code_write_executes_multi_step_read_and_write_script_and_returns_diagnostics()
	{
		var initiative = Fixtures.Record("initiative", "Code Mode Initiative", serial: 1, body: "Initiative body.");
		var createdIssue = Fixtures.Record("issue", "Created Issue", status: "todo", serial: 2, body: "Issue body.");
		var updatedIssue = createdIssue with { Status = "in-progress", Revision = 2 };

		var stores = StoresWith(initiative, createdIssue);
		stores.EntityScript.On(nameof(IEntityStore.CreateAsync), _ => createdIssue.ToSummary());
		stores.EntityScript.On(nameof(IEntityStore.LinkAsync), _ => new LinkResult(new RelationRecord(initiative.Id, createdIssue.Id, "tracks", "user-1", Fixtures.Timestamp), true));
		stores.EntityScript.On(nameof(IEntityStore.UpdateStatusAsync), _ => new StatusUpdateResult(updatedIssue.ToSummary(), "todo"));

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("multi-step-write"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			console.log("creating issue under", "{{initiative.Reference}}");
			const created = await logbook.entities.create({
				kind: "issue",
				title: "Created Issue",
				body: "Issue body.",
				parentId: "{{initiative.Reference}}",
			});
			const [linked, movedStatus, shown] = await Promise.all([
				logbook.relations.link({ fromId: "{{initiative.Reference}}", relationType: "tracks", toId: created.entity.reference }),
				logbook.entities.status({ entityId: created.entity.reference, status: "in-progress" }),
				logbook.entities.show({ reference: "{{initiative.Reference}}" }),
			]);
			console.info("updated status", movedStatus.entity.status);
			return {
				createdReference: created.entity.reference,
				linked: linked.created,
				newStatus: movedStatus.entity.status,
				initiativeTitle: shown.entity.title,
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload["value"]!["createdReference"]!.GetValue<string>()).IsEqualTo(createdIssue.Reference);
		await Assert.That(payload["value"]!["linked"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload["value"]!["newStatus"]!.GetValue<string>()).IsEqualTo("in-progress");
		await Assert.That(payload["value"]!["initiativeTitle"]!.GetValue<string>()).IsEqualTo("Code Mode Initiative");

		var calls = payload["calls"]!.AsArray();
		await Assert.That(calls.Count).IsEqualTo(4);
		await Assert.That(calls.All(c => c!["ok"]!.GetValue<bool>() && c["durationMs"]!.GetValue<long>() >= 0)).IsTrue();
		await Assert.That(calls.Select(c => c!["operation"]!.GetValue<string>()).ToArray())
			.Contains("entities.create")
			.And.Contains("relations.link")
			.And.Contains("entities.status")
			.And.Contains("entities.show");

		var console = payload["console"]!.AsArray();
		await Assert.That(console.Count).IsEqualTo(2);
		await Assert.That(console[0]!["message"]!.GetValue<string>()).Contains("creating issue under");
		await Assert.That(console[1]!["message"]!.GetValue<string>()).IsEqualTo("updated status in-progress");

		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.CreateAsync)).Count).IsEqualTo(1);
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.LinkAsync)).Count).IsEqualTo(1);
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.UpdateStatusAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_returns_complete_calls_and_console_diagnostics_on_mid_script_failure()
	{
		var createdIssue = Fixtures.Record("issue", "Created Before Failure", status: "todo", serial: 1);
		var updatedIssue = createdIssue with { Status = "in-progress", Revision = 2 };

		var stores = StoresWith(createdIssue);
		stores.EntityScript.On(nameof(IEntityStore.CreateAsync), _ => createdIssue.ToSummary());
		stores.EntityScript.On(nameof(IEntityStore.UpdateStatusAsync), _ => new StatusUpdateResult(updatedIssue.ToSummary(), "todo"));
		stores.EntityScript.On(nameof(IEntityStore.MoveAsync), _ => throw new EntityException("Target parent not found."));

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("partial-failure"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = """
			console.log("step 1: create");
			const created = await logbook.entities.create({ kind: "issue", title: "Created Before Failure" });
			console.log("step 2: status", created.entity.reference);
			await logbook.entities.status({ entityId: created.entity.reference, status: "in-progress" });
			console.warn("step 3: move to missing parent");
			await logbook.entities.move({ entityId: created.entity.reference, newParentId: "INIT_MISSING" });
			return "unreachable";
			""";

		var raw = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]!.GetValue<bool>()).IsTrue();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(payload["error"]!["message"]!.GetValue<string>()).Contains("Target parent not found.");

		var calls = payload["calls"]!.AsArray();
		await Assert.That(calls.Count).IsEqualTo(3);
		await Assert.That(calls[0]!["operation"]!.GetValue<string>()).IsEqualTo("entities.create");
		await Assert.That(calls[0]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(calls[1]!["operation"]!.GetValue<string>()).IsEqualTo("entities.status");
		await Assert.That(calls[1]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(calls[2]!["operation"]!.GetValue<string>()).IsEqualTo("entities.move");
		await Assert.That(calls[2]!["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(calls[2]!["error"]!.GetValue<string>()).Contains("Target parent not found.");

		var console = payload["console"]!.AsArray();
		await Assert.That(console.Count).IsEqualTo(3);
		await Assert.That(console[0]!["message"]!.GetValue<string>()).IsEqualTo("step 1: create");
		await Assert.That(console[1]!["message"]!.GetValue<string>()).Contains("step 2: status");
		await Assert.That(console[2]!["level"]!.GetValue<string>()).IsEqualTo("warn");
		await Assert.That(console[2]!["message"]!.GetValue<string>()).IsEqualTo("step 3: move to missing parent");

		// Prior mutations ran before the mid-script error.
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.CreateAsync)).Count).IsEqualTo(1);
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.UpdateStatusAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_overflows_large_final_return_value_to_file_without_writing_intermediate_files()
	{
		var workspace = NewWorkspace("write-overflow");
		var largeBody = "BODY_START:" + new string('W', 3000) + ":BODY_END";
		var createdIssue = Fixtures.Record("issue", "Large Write Issue", serial: 1, body: largeBody);

		var stores = StoresWith(createdIssue);
		stores.EntityScript.On(nameof(IEntityStore.CreateAsync), _ => createdIssue.ToSummary());

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = """
			console.log("creating and returning large payload");
			const created = await logbook.entities.create({ kind: "issue", title: "Large Write Issue", body: "ignored" });
			const readBack = await logbook.entities.body({ entityId: created.entity.reference });
			return {
				reference: created.entity.reference,
				bodyLength: readBack.body.length,
				body: readBack.body,
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload.AsObject().ContainsKey("value")).IsFalse();
		await Assert.That(payload["calls"]!.AsArray().Count).IsEqualTo(2);
		await Assert.That(payload["console"]!.AsArray().Count).IsEqualTo(1);

		var filePath = payload["file"]!["path"]!.GetValue<string>();
		await Assert.That(File.Exists(filePath)).IsTrue();
		await Assert.That(filePath).Contains(".agent-logbook");
		var written = JsonNode.Parse(await File.ReadAllTextAsync(filePath))!;
		await Assert.That(written["reference"]!.GetValue<string>()).IsEqualTo(createdIssue.Reference);
		await Assert.That(written["bodyLength"]!.GetValue<int>()).IsEqualTo(largeBody.Length);

		var outDir = Path.Combine(workspace, ".agent-logbook", "out");
		var outputFiles = Directory.GetFiles(outDir).Where(file => !Path.GetFileName(file).StartsWith('.')).ToArray();
		await Assert.That(outputFiles.Length).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_rejects_same_run_confirmation_token_for_entity_delete_and_allows_redemption_in_later_run()
	{
		var doomed = Fixtures.Record("issue", "Doomed Issue", serial: 1);
		var stores = StoresWith(doomed);
		stores.EntityScript.Returns(nameof(IEntityStore.DeleteAsync), new DeleteResult(doomed.ToSummary(), true));

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("delete-guard"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		// Same-run inspect + delete must be rejected BEFORE touching DeleteAsync.
		var sameRunScript = $$"""
			const inspected = await logbook.entities.deleteInspect({ entityId: "{{doomed.Reference}}" });
			console.log("minted", inspected.confirmationToken);
			await logbook.entities.delete({ entityId: "{{doomed.Reference}}", confirmationToken: inspected.confirmationToken });
			return "unreachable";
			""";

		var sameRunRaw = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = sameRunScript });
		await Assert.That(sameRunRaw["isError"]!.GetValue<bool>()).IsTrue();
		var sameRunPayload = Text(sameRunRaw);
		await Assert.That(sameRunPayload["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(sameRunPayload["error"]!["message"]!.GetValue<string>()).Contains("same run");
		await Assert.That(sameRunPayload["calls"]!.AsArray().Count).IsEqualTo(2);
		await Assert.That(sameRunPayload["calls"]![0]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(sameRunPayload["calls"]![1]!["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.DeleteAsync)).Count).IsEqualTo(0);

		// Uppercase token in the same run must also be rejected (case-insensitive guard).
		var sameRunUpperRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				const inspected = await logbook.entities.deleteInspect({ entityId: "{{doomed.Reference}}" });
				return await logbook.entities.delete({ entityId: "{{doomed.Reference}}", confirmationToken: inspected.confirmationToken.toUpperCase() });
				""",
		});
		await Assert.That(sameRunUpperRaw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(sameRunUpperRaw)["error"]!["message"]!.GetValue<string>()).Contains("same run");
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.DeleteAsync)).Count).IsEqualTo(0);

		// Cross-turn redemption: inspect in run 1, redeem in run 2.
		var inspectRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""return await logbook.entities.deleteInspect({ entityId: "{{doomed.Reference}}" });""",
		});
		await Assert.That(inspectRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var token = Text(inspectRaw)["value"]!["confirmationToken"]!.GetValue<string>();

		var deleteRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""return await logbook.entities.delete({ entityId: "{{doomed.Reference}}", confirmationToken: "{{token}}" });""",
		});
		await Assert.That(deleteRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var deletePayload = Text(deleteRaw);
		await Assert.That(deletePayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(deletePayload["value"]!["removed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.DeleteAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_rejects_same_run_confirmation_token_for_entity_restore_and_allows_redemption_in_later_run()
	{
		var issue = Fixtures.Record("issue", "Restorable Issue", serial: 1, body: "Current body.") with { Revision = 2 };
		var rev1 = new MaterializedEntityRevision(issue.Id, 1, 2, "Old Title", "Old body.", "stored", null, null, null, "todo", null, false, "user-1", Fixtures.Timestamp, null);
		var rev2 = new MaterializedEntityRevision(issue.Id, 2, 2, issue.Title, issue.Body, "stored", null, null, null, "todo", null, false, "user-1", Fixtures.Timestamp, null);
		var restored = new MaterializedEntityRevision(issue.Id, 3, 3, "Old Title", "Old body.", "stored", null, null, null, "todo", null, false, "user-1", Fixtures.Timestamp, 1);

		var stores = StoresWith(issue);
		stores.EntityScript.On(
			nameof(IEntityStore.MaterializeAsync),
			arguments => ((MaterializeEntityRevisionRequest)arguments[2]!).Revision == 1 ? rev1 : rev2);
		stores.EntityScript.Returns(nameof(IEntityStore.RestoreAsync), restored);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("restore-guard"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var sameRunRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				const inspected = await logbook.entities.restoreInspect({ entityId: "{{issue.Reference}}", revision: 1 });
				return await logbook.entities.restore({ entityId: "{{issue.Reference}}", revision: 1, confirmationToken: inspected.confirmationToken });
				""",
		});
		await Assert.That(sameRunRaw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(sameRunRaw)["error"]!["message"]!.GetValue<string>()).Contains("same run");
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.RestoreAsync)).Count).IsEqualTo(0);

		// Cross-turn redemption.
		var inspectRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""return await logbook.entities.restoreInspect({ entityId: "{{issue.Reference}}", revision: 1 });""",
		});
		var token = Text(inspectRaw)["value"]!["confirmationToken"]!.GetValue<string>();

		var restoreRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""return await logbook.entities.restore({ entityId: "{{issue.Reference}}", revision: 1, confirmationToken: "{{token}}" });""",
		});
		await Assert.That(restoreRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		await Assert.That(Text(restoreRaw)["value"]!["headRevision"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.RestoreAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_rejects_same_run_confirmation_token_for_body_backfill_and_allows_redemption_in_later_run()
	{
		var emptyIssue = Fixtures.Record("issue", "Empty Issue", serial: 1, body: "");
		var backfilled = emptyIssue with { Body = "## Work Mode\n\nAFK", Revision = 2 };

		var stores = StoresWith(emptyIssue);
		stores.EntityScript.On(nameof(IEntityStore.ListAsync), _ => new[] { emptyIssue.ToSummary() });
		stores.EntityScript.On(nameof(IEntityStore.SetBodyAsync), _ => backfilled);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("backfill-guard"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var sameRunRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """
				const inspected = await logbook.entities.bodyBackfillInspect({ kinds: ["issue"] });
				return await logbook.entities.bodyBackfill({ kinds: ["issue"], confirmationToken: inspected.confirmationToken });
				""",
		});
		await Assert.That(sameRunRaw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(sameRunRaw)["error"]!["message"]!.GetValue<string>()).Contains("same run");
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.SetBodyAsync)).Count).IsEqualTo(0);

		// Cross-turn redemption.
		var inspectRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """return await logbook.entities.bodyBackfillInspect({ kinds: ["issue"] });""",
		});
		var token = Text(inspectRaw)["value"]!["confirmationToken"]!.GetValue<string>();

		var applyRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""return await logbook.entities.bodyBackfill({ kinds: ["issue"], confirmationToken: "{{token}}" });""",
		});
		await Assert.That(applyRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		await Assert.That(Text(applyRaw)["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.SetBodyAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_rejects_same_run_confirmation_token_for_instruction_reset_and_allows_redemption_in_later_run()
	{
		const string Key = "skill/tdd";
		var owner = new InstructionOwner("cloud", "local-tenant", "user-1");
		var currentDoc = new InstructionSourceDocument(
			Key,
			"skill",
			"name: tdd",
			"# Custom TDD",
			new InstructionSource("override", 4, "hash-v4", CliApp.Version),
			CliApp.Version);
		var defaultDoc = new InstructionSourceDocument(
			Key,
			"skill",
			"name: tdd",
			"# Default TDD",
			new InstructionSource("default", 1, "hash-default", CliApp.Version),
			CliApp.Version);
		var resetAllInspection = new InstructionResetAllInspection(
			CliApp.Version,
			owner,
			[new InstructionResetAllOverride(currentDoc, defaultDoc)],
			[],
			[Key],
			[new InstructionExpectedRevision(Key, "override", 4)]);

		var stores = new ScriptedStores();
		stores.InstructionScript
			.Returns(nameof(IInstructionStore.InspectResetAllAsync), resetAllInspection)
			.Returns(nameof(IInstructionStore.InspectResetAsync), new InstructionResetInspection(CliApp.Version, Key, currentDoc, defaultDoc, [], []))
			.Returns(nameof(IInstructionStore.ResetSourceAsync), defaultDoc)
			.Returns(nameof(IInstructionStore.ResetAllAsync), resetAllInspection);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("instruction-reset-guard"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		// Scope one: same-run rejection.
		var sameRunOneRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				const inspected = await logbook.instructions.resetInspect({ scope: "one", key: "{{Key}}" });
				return await logbook.instructions.reset({
					scope: "one",
					key: "{{Key}}",
					expectedRevision: 4,
					confirmationToken: inspected.confirmationToken,
				});
				""",
		});
		await Assert.That(sameRunOneRaw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(sameRunOneRaw)["error"]!["message"]!.GetValue<string>()).Contains("same run");
		await Assert.That(stores.InstructionScript.CallsOf(nameof(IInstructionStore.ResetSourceAsync)).Count).IsEqualTo(0);

		// Scope one: cross-turn redemption.
		var inspectOneRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""return await logbook.instructions.resetInspect({ scope: "one", key: "{{Key}}" });""",
		});
		var oneToken = Text(inspectOneRaw)["value"]!["confirmationToken"]!.GetValue<string>();
		var applyOneRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				return await logbook.instructions.reset({
					scope: "one",
					key: "{{Key}}",
					expectedRevision: 4,
					confirmationToken: "{{oneToken}}",
				});
				""",
		});
		await Assert.That(applyOneRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		await Assert.That(stores.InstructionScript.CallsOf(nameof(IInstructionStore.ResetSourceAsync)).Count).IsEqualTo(1);

		// Scope all: same-run rejection.
		var sameRunAllRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				const inspected = await logbook.instructions.resetInspect({ scope: "all" });
				return await logbook.instructions.reset({
					scope: "all",
					expectedRevisions: [{ key: "{{Key}}", sourceType: "override", expectedRevision: 4 }],
					confirmationToken: inspected.confirmationToken,
				});
				""",
		});
		await Assert.That(sameRunAllRaw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(sameRunAllRaw)["error"]!["message"]!.GetValue<string>()).Contains("same run");
		await Assert.That(stores.InstructionScript.CallsOf(nameof(IInstructionStore.ResetAllAsync)).Count).IsEqualTo(0);

		// Scope all: cross-turn redemption.
		var inspectAllRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """return await logbook.instructions.resetInspect({ scope: "all" });""",
		});
		var allToken = Text(inspectAllRaw)["value"]!["confirmationToken"]!.GetValue<string>();
		var applyAllRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				return await logbook.instructions.reset({
					scope: "all",
					expectedRevisions: [{ key: "{{Key}}", sourceType: "override", expectedRevision: 4 }],
					confirmationToken: "{{allToken}}",
				});
				""",
		});
		await Assert.That(applyAllRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		await Assert.That(stores.InstructionScript.CallsOf(nameof(IInstructionStore.ResetAllAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Run_code_write_rejects_invalid_confirmation_token_before_touching_storage()
	{
		var doomed = Fixtures.Record("issue", "Protected Issue", serial: 1);
		var stores = StoresWith(doomed);
		stores.EntityScript.Returns(nameof(IEntityStore.DeleteAsync), new DeleteResult(doomed.ToSummary(), true));

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("invalid-token"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var raw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = $$"""
				return await logbook.entities.delete({
					entityId: "{{doomed.Reference}}",
					confirmationToken: "00000000-0000-0000-0000-000000000000",
				});
				""",
		});
		await Assert.That(raw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(raw)["error"]!["message"]!.GetValue<string>()).Contains("Invalid confirmation token.");
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.DeleteAsync)).Count).IsEqualTo(0);
	}

	[Test]
	public async Task Run_code_write_dispatches_across_plans_context_relations_instructions_and_orchestration_namespaces()
	{
		var initiative = Fixtures.Record("initiative", "Init", serial: 1);
		var plan = Fixtures.Record("plan", "Plan", serial: 2);
		var planEntry = new PlanEntryRecord(
			Id: "00000000-0000-0000-0000-000000000101",
			Reference: "PLAN_ENTRY_00000000000000000000000101",
			ShortReference: "PLAN_ENTRY_000101",
			PlanId: plan.Id,
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Role: "decision",
			ScopeDirection: null,
			Body: "Use Code Mode.",
			ReferencedEntityIds: [],
			SupersededEntryIds: [],
			Tombstone: false,
			Revision: 1,
			ContentHash: "hash-entry",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp);
		var contextSummary = new ContextSummary(
			Id: "00000000-0000-0000-0000-000000000201",
			Reference: "CTX_00000000000000000000000201",
			ShortReference: "CTX_000201",
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Key: "global",
			ScopeKind: "global",
			ScopeEntityId: null,
			ScopeLabel: "Shared",
			Title: "Shared Glossary",
			Revision: 1,
			ContentHash: "hash-ctx",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp,
			Exists: true);
		var termSummary = new ContextTermSummary(
			Id: "00000000-0000-0000-0000-000000000202",
			Reference: "TERM_00000000000000000000000202",
			ShortReference: "TERM_000202",
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Term: "Code Mode",
			Avoid: [],
			Revision: 1,
			ContentHash: "hash-term",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp);
		var savedInstruction = new InstructionSourceDocument(
			"skill/tdd",
			"skill",
			"name: tdd",
			"# Updated TDD",
			new InstructionSource("override", 2, "hash-v2", CliApp.Version),
			CliApp.Version);
		var orchRun = new OrchestrationRunRecord(
			Id: "00000000-0000-0000-0000-000000000401",
			Reference: "ORUN_00000000000000000000000401",
			InitiativeId: initiative.Id,
			InitiativeReference: initiative.Reference,
			Status: "running",
			Stale: false,
			Phase: "executing",
			CurrentWave: 1,
			Summary: "Running wave 1",
			StopReason: null,
			HostLabel: "test-host",
			WorkspaceLabel: "test-ws",
			StartedBy: "user-1",
			StartedAt: Fixtures.Timestamp,
			LastActivityAt: Fixtures.Timestamp,
			EndedAt: null,
			EndedBy: null,
			StoppedBy: null,
			SubRuns: []);

		var stores = StoresWith(initiative, plan);
		stores.EntityScript.Returns(nameof(IEntityStore.CreatePlanEntryAsync), planEntry.ToSummary());
		stores.EntityScript.Returns(nameof(IEntityStore.LinkPlanEntryEntityAsync), new LinkResult(new RelationRecord(planEntry.Id, initiative.Id, "informs", "user-1", Fixtures.Timestamp), true));
		stores.EntityScript.Returns(nameof(IEntityStore.UpsertContextAsync), new ContextWriteResult(contextSummary));
		stores.EntityScript.Returns(nameof(IEntityStore.DefineContextTermAsync), new DefineContextTermAcknowledgement(contextSummary, termSummary, true));
		stores.InstructionScript.Returns(nameof(IInstructionStore.SaveAsync), savedInstruction);
		stores.OrchestrationScript.Returns(nameof(IOrchestrationStore.StartRunAsync), orchRun);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("all-namespaces"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			const entryRes = await logbook.plans.createEntry({ planId: "{{plan.Reference}}", role: "decision", body: "Use Code Mode." });
			const linkRes = await logbook.plans.linkEntryEntity({ entryId: entryRes.entry.reference, targetId: "{{initiative.Reference}}" });
			const ctxRes = await logbook.context.upsert({ title: "Shared Glossary", summary: "Shared summary." });
			const termRes = await logbook.context.defineTerm({ term: "Code Mode", definition: "Server-side script mode." });
			const instrRes = await logbook.instructions.update({ action: "save", key: "skill/tdd", body: "# Updated TDD", expectedRevision: 1 });
			const runRes = await logbook.orchestration.run({ action: "start", initiativeId: "{{initiative.Reference}}", phase: "executing", currentWave: 1, summary: "Running wave 1" });
			return {
				entryRef: entryRes.entry.reference,
				linked: linkRes.created,
				ctxTitle: ctxRes.context.title,
				term: termRes.term.term,
				instrRev: instrRes.source.revision,
				runRef: runRes.run.reference,
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload["calls"]!.AsArray().Count).IsEqualTo(6);
		var val = payload["value"]!;
		await Assert.That(val["entryRef"]!.GetValue<string>()).IsEqualTo(planEntry.Reference);
		await Assert.That(val["linked"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["ctxTitle"]!.GetValue<string>()).IsEqualTo("Shared Glossary");
		await Assert.That(val["term"]!.GetValue<string>()).IsEqualTo("Code Mode");
		await Assert.That(val["instrRev"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(val["runRef"]!.GetValue<string>()).IsEqualTo(orchRun.Reference);
	}

	[Test]
	public async Task Run_code_write_executes_project_group_create_edit_assign_unassign_delete_and_validates_inputs()
	{
		var parentId = "11111111-1111-4111-8111-111111111111";
		var created = new ProjectGroupRecord(
			"group-1", "Shipyard", "Umbrella", "blue", "ship", 0, [], Fixtures.Timestamp, Fixtures.Timestamp, ParentGroupId: parentId);
		var edited = created with { Name = "Shipyard Core", Description = null, Color = "teal", Icon = "anchor", SortOrder = 2, ParentGroupId = null };
		var assigned = edited with { ProjectIds = ["test-project"] };

		CreateProjectGroupRequest? capturedCreate = null;
		EditProjectGroupRequest? capturedEdit = null;
		string? capturedAssignProject = null;
		string? capturedUnassignProject = null;

		var stores = new ScriptedStores();
		stores.ProjectGroupScript.On(nameof(IProjectGroupStore.CreateAsync), args =>
		{
			capturedCreate = (CreateProjectGroupRequest)args[1]!;
			return created;
		});
		stores.ProjectGroupScript.On(nameof(IProjectGroupStore.EditAsync), args =>
		{
			capturedEdit = (EditProjectGroupRequest)args[2]!;
			return edited;
		});
		stores.ProjectGroupScript.On(nameof(IProjectGroupStore.AssignProjectAsync), args =>
		{
			capturedAssignProject = (string)args[2]!;
			return assigned;
		});
		stores.ProjectGroupScript.On(nameof(IProjectGroupStore.UnassignProjectAsync), args =>
		{
			capturedUnassignProject = (string)args[1]!;
			return true;
		});
		stores.ProjectGroupScript.On(nameof(IProjectGroupStore.DeleteAsync), _ => true);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("project-groups-write"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = """
			const created = await logbook.entities.createProjectGroup({
				name: "Shipyard",
				description: "Umbrella",
				color: "blue",
				icon: "ship",
				sortOrder: 0,
				parentGroupId: "11111111-1111-4111-8111-111111111111",
			});
			const edited = await logbook.entities.editProjectGroup({
				groupId: created.group.id,
				name: "Shipyard Core",
				clearDescription: true,
				clearParentGroup: true,
				color: "teal",
				icon: "anchor",
				sortOrder: 2,
			});
			const assigned = await logbook.entities.assignProjectGroup({ groupId: edited.group.id });
			const unassigned = await logbook.entities.unassignProjectGroup();
			const deleted = await logbook.entities.deleteProjectGroup({ groupId: edited.group.id });
			return { created, edited, assigned, unassigned, deleted };
			""";

		var raw = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		var val = payload["value"]!;
		await Assert.That(val["created"]!["group"]!["name"]!.GetValue<string>()).IsEqualTo("Shipyard");
		await Assert.That(val["edited"]!["group"]!["name"]!.GetValue<string>()).IsEqualTo("Shipyard Core");
		await Assert.That(val["edited"]!["group"]!["description"]).IsNull();
		await Assert.That(val["assigned"]!["group"]!["projectIds"]![0]!.GetValue<string>()).IsEqualTo("test-project");
		await Assert.That(val["unassigned"]!["projectId"]!.GetValue<string>()).IsEqualTo("test-project");
		await Assert.That(val["unassigned"]!["removed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["deleted"]!["groupId"]!.GetValue<string>()).IsEqualTo("group-1");
		await Assert.That(val["deleted"]!["removed"]!.GetValue<bool>()).IsTrue();

		await Assert.That(capturedCreate!.SortOrder).IsEqualTo(0);
		await Assert.That(capturedCreate.ParentGroupId).IsEqualTo(parentId);
		await Assert.That(capturedEdit!.ClearDescription).IsTrue();
		await Assert.That(capturedEdit.ClearParentGroup).IsTrue();
		await Assert.That(capturedEdit.SortOrder).IsEqualTo(2);
		await Assert.That(capturedAssignProject).IsEqualTo("test-project");
		await Assert.That(capturedUnassignProject).IsEqualTo("test-project");

		// Invalid curated color fails before hitting storage.
		var invalidRaw = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """return await logbook.entities.createProjectGroup({ name: "Bad", color: "neon-pink" });""",
		});
		await Assert.That(invalidRaw["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(Text(invalidRaw)["error"]!["message"]!.GetValue<string>()).Contains("Unsupported project group color");
		await Assert.That(stores.ProjectGroupScript.CallsOf(nameof(IProjectGroupStore.CreateAsync)).Count).IsEqualTo(1);
	}
}
