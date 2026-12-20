using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Mcp.CodeMode;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Mcp;

public class CodeModeRunCodeReadTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-run-read-").FullName, name);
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
	public async Task Run_code_read_executes_multi_step_async_script_with_await_and_promise_all_and_returns_diagnostics()
	{
		var initiative = Fixtures.Record("initiative", "Code Mode Initiative", serial: 1, body: "Initiative body text.");
		var issueA = Fixtures.Record("issue", "Issue A", status: "todo", serial: 2, body: "Body of issue A.");
		var issueB = Fixtures.Record("issue", "Issue B", status: "in-progress", serial: 3, body: "Body of issue B.");

		var stores = StoresWith(initiative, issueA, issueB);
		stores.EntityScript.On(
			nameof(IEntityStore.QueryAsync),
			_ => new QueryEntitiesResult([issueA.ToSummary(), issueB.ToSummary()], 2));
		stores.EntityScript.On(
			nameof(IEntityStore.QueryRelationsAsync),
			_ => new EntityRelations(initiative.ToSummary(), [], [new EntityRelationLink("tracks", issueA.ToSummary())], []));

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("multi-step"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			console.log("loading initiative", "{{initiative.Reference}}");
			const [shown, listed, relations] = await Promise.all([
				logbook.entities.show({ reference: "{{initiative.Reference}}" }),
				logbook.entities.list({ kind: "issue" }),
				logbook.relations.query({ entityId: "{{initiative.Reference}}" }),
			]);
			const bodies = await Promise.all(
				listed.entities.map(e => logbook.entities.body({ entityId: e.reference }))
			);
			console.info("loaded", bodies.length);
			return {
				initiativeTitle: shown.entity.title,
				issueCount: listed.total,
				outgoingCount: relations.outgoing.length,
				bodies: bodies.map(b => ({ reference: b.reference, body: b.body })),
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload["value"]!["initiativeTitle"]!.GetValue<string>()).IsEqualTo("Code Mode Initiative");
		await Assert.That(payload["value"]!["issueCount"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(payload["value"]!["outgoingCount"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(payload["value"]!["bodies"]!.AsArray().Count).IsEqualTo(2);

		var calls = payload["calls"]!.AsArray();
		await Assert.That(calls.Count).IsEqualTo(5);
		await Assert.That(calls.All(c => c!["ok"]!.GetValue<bool>() && c["durationMs"]!.GetValue<long>() >= 0)).IsTrue();
		await Assert.That(calls.Select(c => c!["operation"]!.GetValue<string>()).ToArray())
			.Contains("entities.show")
			.And.Contains("entities.list")
			.And.Contains("relations.query")
			.And.Contains("entities.body");

		var console = payload["console"]!.AsArray();
		await Assert.That(console.Count).IsEqualTo(2);
		await Assert.That(console[0]!["level"]!.GetValue<string>()).IsEqualTo("log");
		await Assert.That(console[0]!["message"]!.GetValue<string>()).Contains("loading initiative");
		await Assert.That(console[1]!["level"]!.GetValue<string>()).IsEqualTo("info");
		await Assert.That(console[1]!["message"]!.GetValue<string>()).IsEqualTo("loaded 2");
	}

	[Test]
	public async Task Run_code_read_rejects_mutating_operations_before_touching_storage_and_returns_diagnostics()
	{
		var stores = new ScriptedStores();
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("write-reject"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = """
			console.log("attempting write");
			await logbook.entities.create({ kind: "issue", title: "Should not be created" });
			return "unreachable";
			""";

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]!.GetValue<bool>()).IsTrue();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(payload["error"]!["message"]!.GetValue<string>()).IsNotEmpty();
		await Assert.That(payload["calls"]!.AsArray()).IsEmpty();
		await Assert.That(payload["console"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(payload["console"]![0]!["message"]!.GetValue<string>()).IsEqualTo("attempting write");

		// Storage must never have been touched (neither workspace init nor entity creation).
		await Assert.That(stores.EntityScript.CallsOf(nameof(IEntityStore.CreateAsync)).Count).IsEqualTo(0);
		await Assert.That(stores.WorkspaceScript.CallsOf(nameof(IWorkspaceInitializer.InitializeAsync)).Count).IsEqualTo(0);
	}

	[Test]
	public async Task Run_code_read_returns_full_in_memory_bodies_over_2048_bytes_without_creating_intermediate_output_files()
	{
		var workspace = NewWorkspace("in-memory-bodies");
		var largeEntityBody = "ENTITY_START:" + new string('E', 4096) + ":ENTITY_END";
		var largePlanBody = "PLAN_START:" + new string('P', 3500) + ":PLAN_END";
		var largeContextSummary = "CTX_START:" + new string('C', 3200) + ":CTX_END";
		var largeTermDef = "TERM_START:" + new string('T', 3100) + ":TERM_END";
		var largeCommentBody = "COM_START:" + new string('M', 3000) + ":COM_END";
		var largeInstructionBody = "INSTR_START:" + new string('I', 3300) + ":INSTR_END";

		var entity = Fixtures.Record("issue", "Large Body Issue", serial: 1, body: largeEntityBody);
		var planEntry = new PlanEntryRecord(
			Id: "00000000-0000-0000-0000-000000000101",
			Reference: "PLAN_ENTRY_00000000000000000000000101",
			ShortReference: "PLAN_ENTRY_000101",
			PlanId: "00000000-0000-0000-0000-000000000010",
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Role: "decision",
			ScopeDirection: null,
			Body: largePlanBody,
			ReferencedEntityIds: [],
			SupersededEntryIds: [],
			Tombstone: false,
			Revision: 1,
			ContentHash: "hash-plan-entry",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp);
		var contextRecord = new ContextRecord(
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
			Summary: largeContextSummary,
			Revision: 1,
			ContentHash: "hash-ctx",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp,
			Exists: true);
		var contextTerm = new ContextTermRecord(
			Id: "00000000-0000-0000-0000-000000000202",
			Reference: "TERM_00000000000000000000000202",
			ShortReference: "TERM_000202",
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Term: "CodeMode",
			Definition: largeTermDef,
			Avoid: [],
			Revision: 1,
			ContentHash: "hash-term",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp);
		var commentHistory = new IssueCommentHistoryEntry(
			"00000000-0000-0000-0000-000000000301",
			1,
			1,
			largeCommentBody,
			[],
			false,
			"user-1",
			Fixtures.Timestamp,
			null,
			null);

		var stores = StoresWith(entity);
		stores.EntityScript.On(nameof(IEntityStore.GetPlanEntryAsync), _ => planEntry);
		stores.EntityScript.On(nameof(IEntityStore.GetContextDetailsAsync), _ => new ContextDetails(contextRecord, [contextTerm]));
		stores.EntityScript.On(nameof(IEntityStore.ListIssueCommentHistoryAsync), _ => new[] { commentHistory });
		stores.InstructionScript.On(
			nameof(IInstructionStore.RetrieveAsync),
			_ => new RetrievedInstruction(
				"skill/test",
				"skill",
				largeInstructionBody,
				new InstructionSource("default", 1, "hash-instr", "1.0.0"),
				"1.0.0",
				[]));

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			const [eBody, pBody, cBody, tBody, mBody, iBody] = await Promise.all([
				logbook.entities.body({ entityId: "{{entity.Reference}}" }),
				logbook.plans.entryBody({ entryId: "{{planEntry.Reference}}" }),
				logbook.context.body(),
				logbook.context.termBody({ term: "CodeMode" }),
				logbook.entities.commentBody({ commentId: "{{commentHistory.CommentId}}" }),
				logbook.instructions.retrieve({ key: "skill/test" }),
			]);
			return {
				entityLen: eBody.body.length,
				entityMatch: eBody.body.startsWith("ENTITY_START:") && eBody.body.endsWith(":ENTITY_END"),
				planLen: pBody.body.length,
				planMatch: pBody.body.startsWith("PLAN_START:") && pBody.body.endsWith(":PLAN_END"),
				contextLen: cBody.body.length,
				contextMatch: cBody.body.startsWith("CTX_START:") && cBody.body.endsWith(":CTX_END"),
				termLen: tBody.body.length,
				termMatch: tBody.body.startsWith("TERM_START:") && tBody.body.endsWith(":TERM_END"),
				commentLen: mBody.body.length,
				commentMatch: mBody.body.startsWith("COM_START:") && mBody.body.endsWith(":COM_END"),
				instructionLen: iBody.body.length,
				instructionMatch: iBody.body.startsWith("INSTR_START:") && iBody.body.endsWith(":INSTR_END"),
				hadFilePointer: [eBody, pBody, cBody, tBody, mBody, iBody].some(x => x.file !== undefined),
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload.AsObject().ContainsKey("file")).IsFalse();
		var val = payload["value"]!;
		await Assert.That(val["entityLen"]!.GetValue<int>()).IsEqualTo(largeEntityBody.Length);
		await Assert.That(val["entityMatch"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["planLen"]!.GetValue<int>()).IsEqualTo(largePlanBody.Length);
		await Assert.That(val["planMatch"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["contextLen"]!.GetValue<int>()).IsEqualTo(largeContextSummary.Length);
		await Assert.That(val["contextMatch"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["termLen"]!.GetValue<int>()).IsEqualTo(largeTermDef.Length);
		await Assert.That(val["termMatch"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["commentLen"]!.GetValue<int>()).IsEqualTo(largeCommentBody.Length);
		await Assert.That(val["commentMatch"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["instructionLen"]!.GetValue<int>()).IsEqualTo(largeInstructionBody.Length);
		await Assert.That(val["instructionMatch"]!.GetValue<bool>()).IsTrue();
		await Assert.That(val["hadFilePointer"]!.GetValue<bool>()).IsFalse();

		// No intermediate files should have been written to .agent-logbook/out/.
		var outFolder = Path.Combine(workspace, ".agent-logbook", "out");
		var outFiles = Directory.Exists(outFolder)
			? Directory.GetFiles(outFolder).Where(f => !Path.GetFileName(f).StartsWith('.')).ToArray()
			: [];
		await Assert.That(outFiles).IsEmpty();
	}

	[Test]
	public async Task Run_code_read_overflows_only_final_output_above_2048_bytes_to_output_file_while_keeping_diagnostics_inline()
	{
		var workspace = NewWorkspace("final-overflow");
		var entity = Fixtures.Record("issue", "Overflow Test", serial: 1, body: "Short body.");
		var stores = StoresWith(entity);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			console.log("generating large output");
			const shown = await logbook.entities.show({ reference: "{{entity.Reference}}" });
			return {
				reference: shown.entity.reference,
				payload: "X".repeat(3000),
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload.AsObject().ContainsKey("value")).IsFalse();

		var file = payload["file"]!;
		var filePath = file["path"]!.GetValue<string>();
		await Assert.That(file["bytes"]!.GetValue<long>()).IsGreaterThan(2048);
		await Assert.That(file["format"]!.GetValue<string>()).IsEqualTo("json");
		await Assert.That(File.Exists(filePath)).IsTrue();
		await Assert.That(filePath).Contains(Path.Combine(".agent-logbook", "out"));

		var written = JsonNode.Parse(await File.ReadAllTextAsync(filePath))!;
		await Assert.That(written["reference"]!.GetValue<string>()).IsEqualTo(entity.Reference);
		await Assert.That(written["payload"]!.GetValue<string>().Length).IsEqualTo(3000);

		// Diagnostics stay inline alongside the file pointer.
		var calls = payload["calls"]!.AsArray();
		await Assert.That(calls.Count).IsEqualTo(1);
		await Assert.That(calls[0]!["operation"]!.GetValue<string>()).IsEqualTo("entities.show");
		await Assert.That(calls[0]!["ok"]!.GetValue<bool>()).IsTrue();
		var console = payload["console"]!.AsArray();
		await Assert.That(console.Count).IsEqualTo(1);
		await Assert.That(console[0]!["message"]!.GetValue<string>()).IsEqualTo("generating large output");
	}

	[Test]
	public async Task Run_code_read_returns_calls_and_console_diagnostics_when_script_fails_mid_execution()
	{
		var entity = Fixtures.Record("issue", "Existing Issue", serial: 1);
		var stores = StoresWith(entity);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("error-diag"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			console.log("step 1");
			await logbook.entities.show({ reference: "{{entity.Reference}}" });
			console.warn("step 2");
			await logbook.entities.show({ reference: "ISS_MISSING" });
			return "unreachable";
			""";

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]!.GetValue<bool>()).IsTrue();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(payload["error"]!["message"]!.GetValue<string>()).Contains("Entity not found");

		var calls = payload["calls"]!.AsArray();
		await Assert.That(calls.Count).IsEqualTo(2);
		await Assert.That(calls[0]!["operation"]!.GetValue<string>()).IsEqualTo("entities.show");
		await Assert.That(calls[0]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(calls[1]!["operation"]!.GetValue<string>()).IsEqualTo("entities.show");
		await Assert.That(calls[1]!["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(calls[1]!["error"]!.GetValue<string>()).Contains("Entity not found");

		var console = payload["console"]!.AsArray();
		await Assert.That(console.Count).IsEqualTo(2);
		await Assert.That(console[0]!["message"]!.GetValue<string>()).IsEqualTo("step 1");
		await Assert.That(console[1]!["level"]!.GetValue<string>()).IsEqualTo("warn");
		await Assert.That(console[1]!["message"]!.GetValue<string>()).IsEqualTo("step 2");
	}

	[Test]
	public async Task Run_code_read_dispatches_across_plans_context_orchestration_and_project_identity_namespaces()
	{
		var plan = Fixtures.Record("plan", "Code Mode Plan", status: "in-progress", serial: 10, body: "## Goal\nShip Code Mode.");
		var contextRecord = new ContextRecord(
			Id: "00000000-0000-0000-0000-000000000401",
			Reference: "CTX_00000000000000000000000401",
			ShortReference: "CTX_000401",
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Key: "global",
			ScopeKind: "global",
			ScopeEntityId: null,
			ScopeLabel: "Shared",
			Title: "Shared Glossary",
			Summary: "Shared summary.",
			Revision: 1,
			ContentHash: "hash-ctx",
			CreatedAt: Fixtures.Timestamp,
			UpdatedAt: Fixtures.Timestamp,
			Exists: true);
		var run = new OrchestrationRunRecord(
			"run-1", "ORUN_READ1", "init-1", "INIT_READ1", "running", false, "executing", 3, "Running wave 3",
			null, null, null, "roen", Fixtures.Timestamp, Fixtures.Timestamp, null, null, null, []);

		var stores = StoresWith(plan);
		stores.EntityScript.On(nameof(IEntityStore.ListPlanEntriesAsync), _ => Array.Empty<PlanEntryRecord>());
		stores.EntityScript.On(nameof(IEntityStore.GetContextDetailsAsync), _ => new ContextDetails(contextRecord, []));
		stores.OrchestrationScript.Returns(nameof(IOrchestrationStore.GetRunAsync), run);

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("all-namespaces"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var script = $$"""
			const [identity, planPreview, ctx, orch] = await Promise.all([
				logbook.entities.projectIdentity(),
				logbook.plans.preview({ planId: "{{plan.Reference}}" }),
				logbook.context.show(),
				logbook.orchestration.read({ action: "show", runId: "ORUN_READ1" }),
			]);
			return {
				project: identity.projectIdentity,
				planTitle: planPreview.plan.title,
				contextTitle: ctx.context.title,
				runPhase: orch.run.phase,
			};
			""";

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
		await Assert.That(raw["isError"]?.GetValue<bool>() ?? false).IsFalse();

		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(payload["value"]!["project"]!.GetValue<string>()).IsEqualTo("test-project");
		await Assert.That(payload["value"]!["planTitle"]!.GetValue<string>()).IsEqualTo("Code Mode Plan");
		await Assert.That(payload["value"]!["contextTitle"]!.GetValue<string>()).IsEqualTo("Shared Glossary");
		await Assert.That(payload["value"]!["runPhase"]!.GetValue<string>()).IsEqualTo("executing");
		await Assert.That(payload["calls"]!.AsArray().Count).IsEqualTo(4);
	}

	[Test]
	public async Task Run_code_read_resolves_subfolder_projects_by_name_or_path_and_writes_overflow_to_the_target_project()
	{
		var umbrella = NewWorkspace("umbrella");
		var alpha = Path.Combine(umbrella, "alpha");
		var alphaNested = Path.Combine(alpha, "src");
		var beta = Path.Combine(umbrella, "beta");
		Directory.CreateDirectory(alphaNested);
		Directory.CreateDirectory(beta);

		var home = Directory.CreateTempSubdirectory("logbook-codemode-map-").FullName;
		var map = AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver.OpenMap(name => name == "AGENT_SHIPYARD_HOME" ? home : null);
		map.Add("project-alpha", alpha);
		map.Add("project-beta", beta);
		map.Block(umbrella);

		await using var host = await FakeLocalHost.StartAsync(StoresWith(), home);
		await using var mcp = McpProcess.Start(umbrella, host.ShipyardHome, []);
		await mcp.InitializeAsync();

		// 1. By registered project name: resolves project-alpha and writes overflow inside alpha/.agent-logbook/out/.
		var alphaResult = Text(await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = "project-alpha",
			["code"] = """const id = await logbook.entities.projectIdentity(); return { project: id.projectIdentity, pad: "A".repeat(3000) };""",
		}));
		await Assert.That(alphaResult["ok"]!.GetValue<bool>()).IsTrue();
		var alphaFile = alphaResult["file"]!["path"]!.GetValue<string>();
		await Assert.That(Path.GetFullPath(alphaFile).Replace("/private/var/", "/var/", StringComparison.Ordinal))
			.StartsWith(Path.GetFullPath(Path.Combine(alpha, ".agent-logbook", "out")).Replace("/private/var/", "/var/", StringComparison.Ordinal));
		await Assert.That(JsonNode.Parse(await File.ReadAllTextAsync(alphaFile))!["project"]!.GetValue<string>()).IsEqualTo("project-alpha");

		// 2. By relative subfolder path: resolves project-beta and writes overflow inside beta/.agent-logbook/out/.
		var betaResult = Text(await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = "beta",
			["code"] = """const id = await logbook.entities.projectIdentity(); return { project: id.projectIdentity, pad: "B".repeat(3000) };""",
		}));
		await Assert.That(betaResult["ok"]!.GetValue<bool>()).IsTrue();
		var betaFile = betaResult["file"]!["path"]!.GetValue<string>();
		await Assert.That(Path.GetFullPath(betaFile).Replace("/private/var/", "/var/", StringComparison.Ordinal))
			.StartsWith(Path.GetFullPath(Path.Combine(beta, ".agent-logbook", "out")).Replace("/private/var/", "/var/", StringComparison.Ordinal));
		await Assert.That(JsonNode.Parse(await File.ReadAllTextAsync(betaFile))!["project"]!.GetValue<string>()).IsEqualTo("project-beta");

		// 3. By nested absolute path below alpha: resolves project-alpha.
		var nestedResult = Text(await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = alphaNested,
			["code"] = """return (await logbook.entities.projectIdentity()).projectIdentity;""",
		}));
		await Assert.That(nestedResult["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(nestedResult["value"]!.GetValue<string>()).IsEqualTo("project-alpha");

		// Overflow files never leaked into the unregistered umbrella folder.
		await Assert.That(Directory.Exists(Path.Combine(umbrella, ".agent-logbook", "out"))).IsFalse();

		// 4. Unknown project name and blocked umbrella folder both fail with invalid_project and list registered projects.
		var unknownRaw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "no-such-project", ["code"] = "return 1;" });
		await Assert.That(unknownRaw["isError"]!.GetValue<bool>()).IsTrue();
		var unknownPayload = Text(unknownRaw);
		await Assert.That(unknownPayload["error"]!["code"]!.GetValue<string>()).IsEqualTo("invalid_project");
		await Assert.That(unknownPayload["error"]!["message"]!.GetValue<string>()).Contains("project-alpha").And.Contains("project-beta");

		var blockedRaw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = ".", ["code"] = "return 1;" });
		await Assert.That(blockedRaw["isError"]!.GetValue<bool>()).IsTrue();
		var blockedPayload = Text(blockedRaw);
		await Assert.That(blockedPayload["error"]!["code"]!.GetValue<string>()).IsEqualTo("invalid_project");
		await Assert.That(blockedPayload["error"]!["message"]!.GetValue<string>()).Contains("blocked").And.Contains("project-alpha").And.Contains("project-beta");
	}

	[Test]
	public async Task Run_code_read_deduplicates_shared_instruction_fragments_and_honors_includeSharedContract_false()
	{
		const string sharedKey = "fragment/agent-logbook-operating-contract";
		var recordedOmits = new List<(string Key, string[]? Omit)>();
		var stores = StoresWith();
		stores.InstructionScript.On(
			nameof(IInstructionStore.RetrieveAsync),
			arguments =>
			{
				var key = (string)arguments[3]!;
				var omit = arguments.Length > 4 ? (arguments[4] as IReadOnlyCollection<string>)?.ToArray() : null;
				recordedOmits.Add((key, omit));
				var omitted = omit is not null && omit.Contains(sharedKey, StringComparer.Ordinal);
				var body = omitted ? $"# {key}\n(shared contract omitted)" : $"# {key}\n(full shared contract)";
				var fragments = new[]
				{
					new InstructionFragmentSource(sharedKey, new InstructionSource("default", 1, "hash-shared", "1.0.0")),
				};
				return new RetrievedInstruction(
					key,
					"skill",
					body,
					new InstructionSource("default", 1, "hash-skill", "1.0.0"),
					"1.0.0",
					fragments);
			});

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("instr-dedup"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var batchScript = """
			const [first, second] = await Promise.all([
				logbook.instructions.retrieve({ key: "skill/start-work" }),
				logbook.instructions.retrieve({ key: "skill/tdd" }),
			]);
			return { first: first.body, second: second.body };
			""";

		var batchRaw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = batchScript });
		await Assert.That(batchRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var batchPayload = Text(batchRaw);
		await Assert.That(batchPayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(recordedOmits.Count).IsEqualTo(2);
		await Assert.That(recordedOmits[0].Omit).IsNull();
		await Assert.That(recordedOmits[1].Omit).Contains(sharedKey);

		recordedOmits.Clear();
		var compactScript = """
			return await logbook.instructions.retrieve({ key: "skill/retro", includeSharedContract: false });
			""";

		var compactRaw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = compactScript });
		await Assert.That(compactRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var compactPayload = Text(compactRaw);
		await Assert.That(compactPayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(compactPayload["value"]!["body"]!.GetValue<string>()).Contains("shared contract omitted");
		await Assert.That(recordedOmits.Single().Omit).Contains(sharedKey);
	}

	[Test]
	public async Task Run_code_read_appends_matching_repository_guidance_for_single_skill_and_excludes_fragments()
	{
		var workspace = NewWorkspace("instr-guidance-single");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Repo common rule.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "tdd.md"), "Repo TDD rule.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "agent-logbook-language.md"), "Never inject on fragment.\n");

		var stores = StoresWith();
		stores.InstructionScript.On(
			nameof(IInstructionStore.RetrieveAsync),
			arguments =>
			{
				var key = (string)arguments[3]!;
				var kind = key.StartsWith("fragment/", StringComparison.Ordinal) ? "fragment" : "skill";
				return new RetrievedInstruction(
					key,
					kind,
					$"# {key}\nBase body.\n",
					new InstructionSource("default", 1, "hash-instr", "1.0.0"),
					"1.0.0",
					[]);
			});

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var skillRaw = await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """return await logbook.instructions.retrieve({ key: "skill/tdd" });""",
		});
		await Assert.That(skillRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var skillPayload = Text(skillRaw);
		await Assert.That(skillPayload["ok"]!.GetValue<bool>()).IsTrue();
		var skillBody = skillPayload["value"]!["body"]!.GetValue<string>();
		await Assert.That(skillBody).Contains("## Project Guidance");
		await Assert.That(skillBody).Contains(".agent-logbook/guidance/common.md");
		await Assert.That(skillBody).Contains("Repo common rule.");
		await Assert.That(skillBody).Contains(".agent-logbook/guidance/tdd.md");
		await Assert.That(skillBody).Contains("Repo TDD rule.");
		await Assert.That(skillBody.IndexOf(".agent-logbook/guidance/common.md", StringComparison.Ordinal))
			.IsLessThan(skillBody.IndexOf(".agent-logbook/guidance/tdd.md", StringComparison.Ordinal));

		var fragmentRaw = await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """return await logbook.instructions.retrieve({ key: "fragment/agent-logbook-language" });""",
		});
		await Assert.That(fragmentRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var fragmentPayload = Text(fragmentRaw);
		await Assert.That(fragmentPayload["ok"]!.GetValue<bool>()).IsTrue();
		var fragmentBody = fragmentPayload["value"]!["body"]!.GetValue<string>();
		await Assert.That(fragmentBody).DoesNotContain("## Project Guidance");
		await Assert.That(fragmentBody).DoesNotContain("Repo common rule.");
		await Assert.That(fragmentBody).DoesNotContain("Never inject on fragment.");
	}

	[Test]
	public async Task Run_code_read_deduplicates_common_repository_guidance_across_promise_all_skill_retrievals_and_keeps_common_unconsumed_on_failure()
	{
		var workspace = NewWorkspace("instr-guidance-batch");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Shared batch rule.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "start-work.md"), "Start-work rule.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "tdd.md"), "TDD batch rule.\n");

		var stores = StoresWith();
		stores.InstructionScript.On(
			nameof(IInstructionStore.RetrieveAsync),
			arguments =>
			{
				var key = (string)arguments[3]!;
				if (key == "skill/missing")
				{
					throw new InstructionRpcException("Instruction not found: skill/missing");
				}

				return new RetrievedInstruction(
					key,
					"skill",
					$"# {key}\nBody.\n",
					new InstructionSource("default", 1, "hash-instr", "1.0.0"),
					"1.0.0",
					[]);
			});

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var batchScript = """
			const [startWork, tdd] = await Promise.all([
				logbook.instructions.retrieve({ key: "skill/start-work" }),
				logbook.instructions.retrieve({ key: "skill/tdd" }),
			]);
			return { startWork: startWork.body, tdd: tdd.body };
			""";

		var batchRaw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = batchScript });
		await Assert.That(batchRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var batchPayload = Text(batchRaw);
		await Assert.That(batchPayload["ok"]!.GetValue<bool>()).IsTrue();
		var startWorkBody = batchPayload["value"]!["startWork"]!.GetValue<string>();
		var tddBody = batchPayload["value"]!["tdd"]!.GetValue<string>();

		await Assert.That(startWorkBody).Contains(".agent-logbook/guidance/start-work.md").And.Contains("Start-work rule.").And.DoesNotContain("TDD batch rule.");
		await Assert.That(tddBody).Contains(".agent-logbook/guidance/tdd.md").And.Contains("TDD batch rule.").And.DoesNotContain("Start-work rule.");

		var commonMatches = new[] { startWorkBody, tddBody }.Count(body => body.Contains(".agent-logbook/guidance/common.md", StringComparison.Ordinal));
		await Assert.That(commonMatches).IsEqualTo(1);
		var commonContentMatches = new[] { startWorkBody, tddBody }.Count(body => body.Contains("Shared batch rule.", StringComparison.Ordinal));
		await Assert.That(commonContentMatches).IsEqualTo(1);

		var afterFailureScript = """
			try {
				await logbook.instructions.retrieve({ key: "skill/missing" });
			} catch {
				// Expected missing key failure; common.md must remain unconsumed.
			}
			return await logbook.instructions.retrieve({ key: "skill/tdd" });
			""";

		var afterFailureRaw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = afterFailureScript });
		await Assert.That(afterFailureRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var afterFailurePayload = Text(afterFailureRaw);
		await Assert.That(afterFailurePayload["ok"]!.GetValue<bool>()).IsTrue();
		var recoveredBody = afterFailurePayload["value"]!["body"]!.GetValue<string>();
		await Assert.That(recoveredBody).Contains(".agent-logbook/guidance/common.md").And.Contains("Shared batch rule.");
		await Assert.That(recoveredBody).Contains(".agent-logbook/guidance/tdd.md").And.Contains("TDD batch rule.");
	}

	[Test]
	public async Task Run_code_read_lists_project_groups_and_rejects_mutating_project_group_operations_before_touching_storage()
	{
		var group = new ProjectGroupRecord(
			"group-1", "Shipyard", "Umbrella tools", "blue", "ship", 1, ["logbook", "wayfinder"], Fixtures.Timestamp, Fixtures.Timestamp);
		var stores = new ScriptedStores();
		stores.ProjectGroupScript.On(nameof(IProjectGroupStore.ListAsync), _ => new[] { group });

		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("project-groups-read"), host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var listRaw = await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = "test-project",
			["code"] = """return await logbook.entities.listProjectGroups();""",
		});
		await Assert.That(listRaw["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var listPayload = Text(listRaw);
		await Assert.That(listPayload["ok"]!.GetValue<bool>()).IsTrue();
		var listedGroup = listPayload["value"]!["groups"]![0]!;
		await Assert.That(listedGroup["id"]!.GetValue<string>()).IsEqualTo("group-1");
		await Assert.That(listedGroup["name"]!.GetValue<string>()).IsEqualTo("Shipyard");
		await Assert.That(listedGroup["color"]!.GetValue<string>()).IsEqualTo("blue");
		await Assert.That(listedGroup["icon"]!.GetValue<string>()).IsEqualTo("ship");
		await Assert.That(listedGroup["projectIds"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray())
			.IsEquivalentTo(["logbook", "wayfinder"]);

		// Mutating project group operations must be rejected before touching storage.
		var writeStores = new ScriptedStores();
		await using var writeHost = await FakeLocalHost.StartAsync(writeStores);
		await using var writeMcp = McpProcess.Start(NewWorkspace("project-groups-read-reject"), writeHost.ShipyardHome, ["--code-mode"]);
		await writeMcp.InitializeAsync();

		var mutatingScripts = new[]
		{
			"""await logbook.entities.createProjectGroup({ name: "Nope" });""",
			"""await logbook.entities.editProjectGroup({ groupId: "group-1", name: "Nope" });""",
			"""await logbook.entities.deleteProjectGroup({ groupId: "group-1" });""",
			"""await logbook.entities.assignProjectGroup({ groupId: "group-1", projectId: "logbook" });""",
			"""await logbook.entities.unassignProjectGroup({ projectId: "logbook" });""",
		};
		foreach (var script in mutatingScripts)
		{
			var rejectRaw = await writeMcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = script });
			await Assert.That(rejectRaw["isError"]!.GetValue<bool>()).IsTrue();
			var rejectPayload = Text(rejectRaw);
			await Assert.That(rejectPayload["ok"]!.GetValue<bool>()).IsFalse();
			await Assert.That(rejectPayload["calls"]!.AsArray()).IsEmpty();
		}

		await Assert.That(writeStores.ProjectGroupScript.CallsOf(nameof(IProjectGroupStore.CreateAsync)).Count).IsEqualTo(0);
		await Assert.That(writeStores.ProjectGroupScript.CallsOf(nameof(IProjectGroupStore.EditAsync)).Count).IsEqualTo(0);
		await Assert.That(writeStores.ProjectGroupScript.CallsOf(nameof(IProjectGroupStore.DeleteAsync)).Count).IsEqualTo(0);
		await Assert.That(writeStores.ProjectGroupScript.CallsOf(nameof(IProjectGroupStore.AssignProjectAsync)).Count).IsEqualTo(0);
		await Assert.That(writeStores.ProjectGroupScript.CallsOf(nameof(IProjectGroupStore.UnassignProjectAsync)).Count).IsEqualTo(0);
		await Assert.That(writeStores.WorkspaceScript.CallsOf(nameof(IWorkspaceInitializer.InitializeAsync)).Count).IsEqualTo(0);
	}
}
