using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Mcp;

/// <summary>
/// The instruction tools as an MCP host runs them: a real process over a host that serves fixed instruction records. The tests check the
/// tool arguments, paging, hashes, tokens and output text. The instruction rules are in the storage tests.
/// </summary>
public class McpInstructionToolTests
{
	private const string Key = "skill/tdd";
	private const string Fragment = "fragment/agent-logbook-language";

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-mcp-").FullName, name);
		Directory.CreateDirectory(root);
		return root;
	}

	private static JsonNode Text(JsonNode result)
	{
		var text = result["content"]![0]!["text"]!.GetValue<string>();
		try
		{
			return JsonNode.Parse(text)!;
		}
		catch (System.Text.Json.JsonException)
		{
			throw new InvalidOperationException($"The tool answered with text that is not JSON: {text}");
		}
	}

	private static bool IsError(JsonNode result) => result["isError"]?.GetValue<bool>() == true;

	/// <summary>A call of a batch read tool with one read.</summary>
	private static JsonObject OneRead(params (string Name, JsonNode? Value)[] fields) => new() { ["request"] = new JsonObject { ["requests"] = new JsonArray((JsonNode)Request(fields)["request"]!.DeepClone()) } };

	private static JsonNode ReadResult(JsonNode result) => Text(result)["results"]![0]!["result"]!;

	private static JsonObject OneKey(string key) => new() { ["request"] = new JsonObject { ["requests"] = new JsonArray(new JsonObject { ["key"] = key }) } };

	private static JsonObject Request(params (string Name, JsonNode? Value)[] fields)
	{
		var request = new JsonObject();
		foreach (var (name, value) in fields)
		{
			request[name] = value;
		}

		return new JsonObject { ["request"] = request };
	}

	private static InstructionSourceDocument Mine(int revision, string? body = null) =>
		InstructionFixtures.Document(Key, body ?? "\n# Mine\n", "---\nname: tdd\ndescription: Mine.\n---\n", CliApp.Version, InstructionFixtures.OverrideSource(revision));

	[Test]
	public async Task The_history_tool_lists_the_revisions_of_an_instruction_source_and_reads_one_without_its_text()
	{
		var stores = new ScriptedStores();
		stores.InstructionScript
			.Returns(nameof(IInstructionStore.ListHistoryAsync), new InstructionHistory(CliApp.Version, Key, [Mine(2, "\n# Two\n"), Mine(1, "\n# One\n")]))
			.Returns(nameof(IInstructionStore.ReadRevisionAsync), Mine(1, "\n# One\n"));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-instruction-history"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var listed = await mcp.CallToolAsync("resource_history", OneRead(("resource", "instructionSource"), ("action", "list"), ("key", Key)));
		var revision = await mcp.CallToolAsync("resource_history", OneRead(("resource", "instructionSource"), ("action", "revision"), ("key", Key), ("revision", 1)));
		var noKey = await mcp.CallToolAsync("resource_history", OneRead(("resource", "instructionSource"), ("action", "list")));
		var noRevision = await mcp.CallToolAsync("resource_history", OneRead(("resource", "instructionSource"), ("action", "revision"), ("key", Key)));

		await Assert.That(IsError(listed)).IsFalse();
		var revisions = ReadResult(listed)["revisions"]!.AsArray();
		await Assert.That(revisions.Select(item => item!["source"]!["revision"]!.GetValue<int>()).ToArray()).IsEquivalentTo([1, 2]);
		await Assert.That(ReadResult(listed).ToJsonString()).DoesNotContain("# One").And.DoesNotContain("# Two");
		await Assert.That(IsError(revision)).IsFalse();
		await Assert.That(ReadResult(revision)["source"]!["revision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(ReadResult(revision)["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(ReadResult(revision).ToJsonString()).DoesNotContain("# One");
		await Assert.That(IsError(noKey)).IsTrue();
		await Assert.That(IsError(noRevision)).IsTrue();
	}

	[Test]
	public async Task Several_keys_in_one_call_give_one_item_each_and_an_unknown_key_does_not_fail_the_others()
	{
		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), arguments => (string)arguments[3]! == Key
			? InstructionFixtures.Retrieved(Key, "# Test-Driven Development\nExpanded.\n", CliApp.Version, Fragment)
			: throw new InstructionRpcException($"Instruction not found: {arguments[3]}"));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-instruction-batch"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("instruction_retrieve", new JsonObject
		{
			["request"] = new JsonObject { ["requests"] = new JsonArray(new JsonObject { ["key"] = Key }, new JsonObject { ["key"] = "skill/no-such-skill" }, new JsonObject { ["key"] = Key }) },
		});

		await Assert.That(IsError(result)).IsFalse();
		var items = Text(result)["results"]!.AsArray();
		await Assert.That(items.Select(item => item!["ok"]!.GetValue<bool>()).ToArray()).IsEquivalentTo([true, false, true]);
		await Assert.That(items[0]!["text"]!.GetValue<string>()).Contains("Expanded.");
		await Assert.That(items[1]!["error"]!.GetValue<string>()).Contains("not found");
	}

	[Test]
	public async Task The_read_tools_retrieve_compare_list_the_dependencies_and_preview_pending_changes()
	{
		var stores = new ScriptedStores();
		var source = InstructionFixtures.Document(Key, "# Test-Driven Development\n", version: CliApp.Version);
		stores.InstructionScript
			.On(nameof(IInstructionStore.RetrieveAsync), arguments => (string)arguments[3]! == Key
				? InstructionFixtures.Retrieved(Key, "# Test-Driven Development\nExpanded.\n", CliApp.Version, Fragment)
				: throw new InstructionRpcException($"Instruction not found: {arguments[3]}"))
			.Returns(nameof(IInstructionStore.CompareAsync), new InstructionComparison(CliApp.Version, Key, source, null, null, []))
			.Returns(nameof(IInstructionStore.InspectResetAllAsync), new InstructionResetAllInspection(CliApp.Version, new InstructionOwner("cloud", "local-tenant", "user-1"), [], [], [], []))
			.Returns(
				nameof(IInstructionStore.InspectDependenciesAsync),
				new InstructionDependencyInspection(CliApp.Version, Key, InstructionFixtures.DefaultSource(), [new InstructionDependency(Fragment, true, InstructionFixtures.DefaultSource())], [], []))
			.Returns(
				nameof(IInstructionStore.PreviewAsync),
				new InstructionPreview(Key, "skill", "---\nname: tdd\ndescription: Pending.\n---\n", "Pending text.\n", InstructionFixtures.DefaultSource(), CliApp.Version, [], true, [Key]));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-instruction-reads"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var retrieved = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
		var metadata = ReadResult(retrieved);
		await Assert.That(metadata["version"]!.GetValue<string>()).IsEqualTo(CliApp.Version);
		await Assert.That(Text(retrieved)["results"]![0]!["text"]!.GetValue<string>()).Contains("# Test-Driven Development").And.DoesNotContain("<!-- include:");

		var missing = await mcp.CallToolAsync("instruction_retrieve", OneKey("skill/no-such-skill"));
		await Assert.That(IsError(missing)).IsTrue();

		var compared = await mcp.CallToolAsync("instruction_inspect", OneRead(("action", "compare"), ("key", Key)));
		var comparedMetadata = ReadResult(compared);
		await Assert.That(comparedMetadata["format"]!.GetValue<string>()).IsEqualTo("json");
		var comparison = JsonNode.Parse(Text(compared)["results"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(comparison["key"]!.GetValue<string>()).IsEqualTo(Key);
		await Assert.That(comparison["currentSource"]!["source"]!["type"]!.GetValue<string>()).IsEqualTo("default");

		var dependencies = await mcp.CallToolAsync("instruction_inspect", OneRead(("action", "dependencies"), ("key", Key)));
		var page = ReadResult(dependencies);
		await Assert.That(page["dependencies"]!.AsArray().Select(item => item!["key"]!.GetValue<string>()).ToArray()).Contains(Fragment);
		await Assert.That(page["affectedInstructions"]!.AsArray().Count).IsEqualTo(0);

		var preview = ReadResult(await mcp.CallToolAsync("instruction_inspect", OneRead(
			("action", "preview"),
			("key", Key),
			("changes", new JsonArray(new JsonObject { ["key"] = Key, ["body"] = "---\nname: tdd\ndescription: Pending.\n---\nPending text.\n" })))));
		await Assert.That(preview["pending"]!.GetValue<bool>()).IsTrue();
		await Assert.That(preview["body"]!.GetValue<string>()).IsEqualTo("Pending text.\n");
		var unknownAction = await mcp.CallToolAsync("instruction_inspect", OneRead(("action", "sideways"), ("key", Key)));
		await Assert.That(IsError(unknownAction)).IsTrue();
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task The_update_and_reset_tools_report_refusals_with_the_stored_source_and_need_the_token_of_their_inspection()
	{
		const string Body = "---\nname: tdd\ndescription: Mine.\n---\n\n# Mine\n";
		var saves = 0;
		var fragments = 0;
		var allReset = false;
		var fragmentSource = InstructionFixtures.Document("fragment/mine", "Mine fragment.\n", source: new InstructionSource("personal", 1, "hash-personal"));
		InstructionResetAllInspection ResetAll()
		{
			allReset = true;
			return AllInspection(0);
		}

		InstructionResetAllInspection AllInspection(int personalFragments) => new(
			CliApp.Version,
			new InstructionOwner("cloud", "local-tenant", "user-1"),
			[],
			[.. Enumerable.Repeat(InstructionFixtures.Document("fragment/two", "Two.\n", source: new InstructionSource("personal", 1, "hash-two")), personalFragments)],
			[],
			[new InstructionExpectedRevision("fragment/two", "personal", 1)]);

		var stores = new ScriptedStores();
		stores.InstructionScript
			.On(nameof(IInstructionStore.SaveAsync), arguments => ((SaveInstructionSourceRequest)arguments[2]!).Body!.Contains("include:fragment/missing", StringComparison.Ordinal)
				? throw new InstructionWriteException("The include fragment/missing does not exist.", "invalid-source", Mine(2))
				: Interlocked.Increment(ref saves) == 1
					? Mine(2)
					: throw new InstructionWriteException("Stale revision.", "revision-conflict", Mine(2)))
			.On(nameof(IInstructionStore.CreateFragmentAsync), _ => Interlocked.Increment(ref fragments) == 1
				? fragmentSource
				: throw new InstructionFragmentException("The fragment exists.", "already-exists", fragmentSource, []))
			.Returns(nameof(IInstructionStore.CommitChangesAsync), new InstructionChangesResult(CliApp.Version, [new InstructionChangeResult("save", Mine(3))]))
			.On(nameof(IInstructionStore.RemoveFragmentAsync), _ => throw new InstructionFragmentException("The fragment is referenced.", "referenced", fragmentSource, [Key]))
			.Returns(nameof(IInstructionStore.RestoreRevisionAsync), Mine(4))
			.Returns(
				nameof(IInstructionStore.InspectResetAsync),
				new InstructionResetInspection(CliApp.Version, Key, Mine(4), InstructionFixtures.Document(Key), [], []))
			.On(nameof(IInstructionStore.ResetSourceAsync), arguments => ((ResetInstructionSourceRequest)arguments[2]!).ExpectedRevision == 4
				? InstructionFixtures.Document(Key, source: InstructionFixtures.DefaultSource(5))
				: throw new InstructionWriteException("Stale revision.", "revision-conflict", Mine(4)))
			.On(nameof(IInstructionStore.InspectResetAllAsync), _ => AllInspection(Volatile.Read(ref allReset) ? 0 : 1))
			.On(nameof(IInstructionStore.ResetAllAsync), arguments => ((ResetInstructionAllRequest)arguments[2]!).ExpectedRevisions!.Count == 0
				? throw new InstructionResetAllException("Stale revisions.", "revision-conflict", AllInspection(1))
				: ResetAll());
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-instruction-writes"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var saved = Text(await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", Body), ("expectedRevision", 1))));
		await Assert.That(saved["source"]!["type"]!.GetValue<string>()).IsEqualTo("override");
		await Assert.That(saved["source"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(saved["body"]!.GetValue<string>()).IsEqualTo("\n# Mine\n");
		var request = (SaveInstructionSourceRequest)stores.InstructionScript.CallsOf(nameof(IInstructionStore.SaveAsync))[0][2]!;
		await Assert.That(request.Frontmatter + request.Body).IsEqualTo(Body);
		await Assert.That(request.ExpectedRevision).IsEqualTo(1);

		var stale = await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", Body), ("expectedRevision", 1)));
		await Assert.That(IsError(stale)).IsTrue();
		await Assert.That(Text(stale)["reason"]!.GetValue<string>()).IsEqualTo("revision-conflict");
		await Assert.That(Text(stale)["currentSource"]!["source"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		var broken = await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", "---\nname: tdd\ndescription: Mine.\n---\n<!-- include:fragment/missing -->\n"), ("expectedRevision", 2)));
		await Assert.That(Text(broken)["reason"]!.GetValue<string>()).IsEqualTo("invalid-source");

		var created = Text(await mcp.CallToolAsync("instruction_update", Request(("action", "create_fragment"), ("key", "fragment/mine"), ("body", "Mine fragment.\n"))));
		await Assert.That(created["source"]!["type"]!.GetValue<string>()).IsEqualTo("personal");
		var again = await mcp.CallToolAsync("instruction_update", Request(("action", "create_fragment"), ("key", "fragment/mine"), ("body", "Again.\n")));
		await Assert.That(Text(again)["reason"]!.GetValue<string>()).IsEqualTo("already-exists");
		await Assert.That(Text(again)["affectedReferences"]!.AsArray().Count).IsEqualTo(0);

		var committed = Text(await mcp.CallToolAsync("instruction_update", Request(
			("action", "commit"),
			("changes", new JsonArray(new JsonObject { ["operation"] = "save", ["key"] = Key, ["body"] = "---\nname: tdd\ndescription: Third.\n---\n<!-- include:fragment/mine -->\n", ["expectedRevision"] = 2 })))));
		await Assert.That(committed["changes"]![0]!["source"]!["source"]!["revision"]!.GetValue<int>()).IsEqualTo(3);
		var referenced = await mcp.CallToolAsync("instruction_update", Request(("action", "remove_fragment"), ("key", "fragment/mine"), ("expectedRevision", 1)));
		await Assert.That(Text(referenced)["reason"]!.GetValue<string>()).IsEqualTo("referenced");
		await Assert.That(Text(referenced)["affectedReferences"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray()).IsEquivalentTo([Key]);

		var restored = Text(await mcp.CallToolAsync("instruction_update", Request(("action", "restore"), ("key", Key), ("revision", 2), ("expectedRevision", 3))));
		await Assert.That(restored["source"]!["revision"]!.GetValue<int>()).IsEqualTo(4);
		await Assert.That(restored["body"]!.GetValue<string>()).IsEqualTo("\n# Mine\n");
		var invalid = await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", Body), ("expectedRevision", 0)));
		await Assert.That(IsError(invalid)).IsTrue();
		await Assert.That(invalid["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Invalid instruction input");

		var inspection = Text(await mcp.CallToolAsync("instruction_reset", Request(("scope", "one"), ("phase", "inspect"), ("key", Key))));
		var token = inspection["confirmationToken"]!.GetValue<string>();
		await Assert.That(inspection["currentSource"]!["source"]!["revision"]!.GetValue<int>()).IsEqualTo(4);
		var conflict = await mcp.CallToolAsync("instruction_reset", Request(("scope", "one"), ("phase", "apply"), ("key", Key), ("expectedRevision", 3), ("confirmationToken", token)));
		await Assert.That(Text(conflict)["reason"]!.GetValue<string>()).IsEqualTo("revision-conflict");
		await Assert.That(Text(conflict)["currentSource"]!["source"]!["revision"]!.GetValue<int>()).IsEqualTo(4);
		var unknownToken = await mcp.CallToolAsync("instruction_reset", Request(("scope", "one"), ("phase", "apply"), ("key", Key), ("expectedRevision", 4), ("confirmationToken", Guid.NewGuid().ToString())));
		await Assert.That(unknownToken["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid confirmation token.");
		var reset = Text(await mcp.CallToolAsync("instruction_reset", Request(("scope", "one"), ("phase", "apply"), ("key", Key), ("expectedRevision", 4), ("confirmationToken", token))));
		await Assert.That(reset["source"]!["type"]!.GetValue<string>()).IsEqualTo("default");
		var reused = await mcp.CallToolAsync("instruction_reset", Request(("scope", "one"), ("phase", "apply"), ("key", Key), ("expectedRevision", 4), ("confirmationToken", token)));
		await Assert.That(IsError(reused)).IsTrue();

		var all = Text(await mcp.CallToolAsync("instruction_reset", Request(("scope", "all"), ("phase", "inspect"))));
		await Assert.That(all["personalFragments"]!.AsArray().Count).IsEqualTo(1);
		var allStale = await mcp.CallToolAsync("instruction_reset", Request(("scope", "all"), ("phase", "apply"), ("expectedRevisions", new JsonArray()), ("confirmationToken", all["confirmationToken"]!.GetValue<string>())));
		await Assert.That(IsError(allStale)).IsTrue();
		await Assert.That(Text(allStale)["reason"]!.GetValue<string>()).IsEqualTo("revision-conflict");
		await Assert.That(Text(allStale)["currentInspection"]!["personalFragments"]!.AsArray().Count).IsEqualTo(1);
		var again2 = Text(await mcp.CallToolAsync("instruction_reset", Request(("scope", "all"), ("phase", "inspect"))));
		var applied = Text(await mcp.CallToolAsync("instruction_reset", Request(
			("scope", "all"), ("phase", "apply"), ("expectedRevisions", again2["expectedRevisions"]!.DeepClone()), ("confirmationToken", again2["confirmationToken"]!.GetValue<string>()))));
		await Assert.That(applied["owner"]!["type"]!.GetValue<string>()).IsEqualTo("cloud");
		var empty = Text(await mcp.CallToolAsync("instruction_reset", Request(("scope", "all"), ("phase", "inspect"))));
		await Assert.That(empty["personalFragments"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task Retrieving_a_skill_appends_common_and_skill_repository_guidance_with_paths_and_precedence_header()
	{
		var workspace = NewWorkspace("mcp-instruction-skill-guidance");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Use repo conventions.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "tdd.md"), "Run focused TUnit filters.\n");

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
			InstructionFixtures.Retrieved(Key, "# Test-Driven Development\nExpanded.\n", CliApp.Version, Fragment));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));

		await Assert.That(IsError(result)).IsFalse();
		var text = Text(result)["results"]![0]!["text"]!.GetValue<string>();
		await Assert.That(text).Contains("## Project Guidance");
		await Assert.That(text).Contains("precedence");
		await Assert.That(text).Contains(".agent-logbook/guidance/common.md");
		await Assert.That(text).Contains("Use repo conventions.");
		await Assert.That(text).Contains(".agent-logbook/guidance/tdd.md");
		await Assert.That(text).Contains("Run focused TUnit filters.");
		await Assert.That(text.IndexOf(".agent-logbook/guidance/common.md", StringComparison.Ordinal))
			.IsLessThan(text.IndexOf(".agent-logbook/guidance/tdd.md", StringComparison.Ordinal));
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task Retrieving_an_agent_appends_common_and_agent_prefixed_repository_guidance()
	{
		const string AgentKey = "agent/agent-logbook";
		var workspace = NewWorkspace("mcp-instruction-agent-guidance");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Shared repo guidance.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "agent-agent-logbook.md"), "Agent-specific repo guidance.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "agent-logbook.md"), "Wrong unprefixed guidance.\n");

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
			InstructionFixtures.Retrieved(AgentKey, "# Agent Logbook\nBody.\n", CliApp.Version, Fragment));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(AgentKey));

		await Assert.That(IsError(result)).IsFalse();
		var text = Text(result)["results"]![0]!["text"]!.GetValue<string>();
		await Assert.That(text).Contains("## Project Guidance");
		await Assert.That(text).Contains("precedence");
		await Assert.That(text).Contains(".agent-logbook/guidance/common.md");
		await Assert.That(text).Contains("Shared repo guidance.");
		await Assert.That(text).Contains(".agent-logbook/guidance/agent-agent-logbook.md");
		await Assert.That(text).Contains("Agent-specific repo guidance.");
		await Assert.That(text).DoesNotContain("Wrong unprefixed guidance.");
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task Retrieving_a_fragment_does_not_append_repository_guidance()
	{
		var workspace = NewWorkspace("mcp-instruction-fragment-guidance");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Shared repo guidance.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "agent-logbook-language.md"), "Should never inject into fragment.\n");

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
			InstructionFixtures.Retrieved(Fragment, "# Language\nUse STE.\n", CliApp.Version));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Fragment));

		await Assert.That(IsError(result)).IsFalse();
		var text = Text(result)["results"]![0]!["text"]!.GetValue<string>();
		await Assert.That(text).IsEqualTo("# Language\nUse STE.\n");
		await Assert.That(text).DoesNotContain("## Project Guidance");
		await Assert.That(text).DoesNotContain("Shared repo guidance.");
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task Batch_instruction_retrieve_includes_common_guidance_once_for_first_applicable_item_and_deduplicates_subsequent_items()
	{
		var workspace = NewWorkspace("mcp-instruction-batch-guidance");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Shared repo rule.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "tdd.md"), "TDD repo rule.\n");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "plan.md"), "Plan repo rule.\n");

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), arguments => (string)arguments[3]! switch
		{
			Fragment => InstructionFixtures.Retrieved(Fragment, "# Language\nBody.\n", CliApp.Version),
			"skill/tdd" => InstructionFixtures.Retrieved("skill/tdd", "# TDD\nBody.\n", CliApp.Version, Fragment),
			"skill/plan" => InstructionFixtures.Retrieved("skill/plan", "# Plan\nBody.\n", CliApp.Version, Fragment),
			"skill/implement" => InstructionFixtures.Retrieved("skill/implement", "# Implement\nBody.\n", CliApp.Version, Fragment),
			var missing => throw new InstructionRpcException($"Instruction not found: {missing}"),
		});
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("instruction_retrieve", new JsonObject
		{
			["request"] = new JsonObject
			{
				["requests"] = new JsonArray(
					new JsonObject { ["key"] = Fragment },
					new JsonObject { ["key"] = "skill/no-such-skill" },
					new JsonObject { ["key"] = "skill/tdd" },
					new JsonObject { ["key"] = "skill/plan" },
					new JsonObject { ["key"] = "skill/implement" }),
			},
		});

		await Assert.That(IsError(result)).IsFalse();
		var items = Text(result)["results"]!.AsArray();
		await Assert.That(items.Select(item => item!["ok"]!.GetValue<bool>()).ToArray()).IsEquivalentTo([true, false, true, true, true]);

		var fragmentText = items[0]!["text"]!.GetValue<string>();
		await Assert.That(fragmentText).DoesNotContain("## Project Guidance");

		var tddText = items[2]!["text"]!.GetValue<string>();
		await Assert.That(tddText).Contains("## Project Guidance");
		await Assert.That(tddText).Contains(".agent-logbook/guidance/common.md");
		await Assert.That(tddText).Contains("Shared repo rule.");
		await Assert.That(tddText).Contains(".agent-logbook/guidance/tdd.md");
		await Assert.That(tddText).Contains("TDD repo rule.");

		var planText = items[3]!["text"]!.GetValue<string>();
		await Assert.That(planText).Contains("## Project Guidance");
		await Assert.That(planText).DoesNotContain(".agent-logbook/guidance/common.md");
		await Assert.That(planText).DoesNotContain("Shared repo rule.");
		await Assert.That(planText).Contains(".agent-logbook/guidance/plan.md");
		await Assert.That(planText).Contains("Plan repo rule.");

		var implementText = items[4]!["text"]!.GetValue<string>();
		await Assert.That(implementText).IsEqualTo("# Implement\nBody.\n");
		await Assert.That(implementText).DoesNotContain("## Project Guidance");
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task Missing_guidance_folder_missing_files_and_whitespace_only_files_are_skipped_silently()
	{
		var missingFolderWorkspace = NewWorkspace("mcp-instruction-missing-folder");
		var emptyFilesWorkspace = NewWorkspace("mcp-instruction-empty-files");
		var guidanceDir = Path.Combine(emptyFilesWorkspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "   \n\t\r\n  ");
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "plan.md"), "Unrelated skill guidance.\n");

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
			InstructionFixtures.Retrieved(Key, "# TDD\nBody.\n", CliApp.Version, Fragment));
		await using var host = await FakeLocalHost.StartAsync(stores);

		await using (var mcp = McpProcess.Start(missingFolderWorkspace, host.ShipyardHome, ["--no-code-mode"]))
		{
			await mcp.InitializeAsync();
			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			await Assert.That(text).IsEqualTo("# TDD\nBody.\n");
			await Assert.That(text).DoesNotContain("## Project Guidance");
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}

		await using (var mcp = McpProcess.Start(emptyFilesWorkspace, host.ShipyardHome, ["--no-code-mode"]))
		{
			await mcp.InitializeAsync();
			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			await Assert.That(text).IsEqualTo("# TDD\nBody.\n");
			await Assert.That(text).DoesNotContain("## Project Guidance");
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}
	}

	[Test]
	public async Task Workspace_escaping_symlink_guidance_file_or_folder_is_not_read_and_emits_warning()
	{
		var externalDir = Directory.CreateTempSubdirectory("logbook-outside-").FullName;
		var externalSecretFile = Path.Combine(externalDir, "secret.md");
		await File.WriteAllTextAsync(externalSecretFile, "OUTSIDE SECRET CONTENT\n");
		var externalGuidanceDir = Path.Combine(externalDir, "guidance");
		Directory.CreateDirectory(externalGuidanceDir);
		await File.WriteAllTextAsync(Path.Combine(externalGuidanceDir, "tdd.md"), "OUTSIDE FOLDER SECRET\n");

		var fileSymlinkWorkspace = NewWorkspace("mcp-instruction-symlink-file");
		var guidanceDir = Path.Combine(fileSymlinkWorkspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Safe local common rule.\n");
		CreateFileSymbolicLinkOrSkip(Path.Combine(guidanceDir, "tdd.md"), externalSecretFile);

		var folderSymlinkWorkspace = NewWorkspace("mcp-instruction-symlink-folder");
		Directory.CreateDirectory(Path.Combine(folderSymlinkWorkspace, ".agent-logbook"));
		CreateDirectorySymbolicLinkOrSkip(Path.Combine(folderSymlinkWorkspace, ".agent-logbook", "guidance"), externalGuidanceDir);

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
			InstructionFixtures.Retrieved(Key, "# TDD\nBody.\n", CliApp.Version, Fragment));
		await using var host = await FakeLocalHost.StartAsync(stores);

		await using (var mcp = McpProcess.Start(fileSymlinkWorkspace, host.ShipyardHome, ["--no-code-mode"]))
		{
			await mcp.InitializeAsync();
			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			await Assert.That(text).Contains("## Project Guidance");
			await Assert.That(text).Contains("Safe local common rule.");
			await Assert.That(text).DoesNotContain("OUTSIDE SECRET CONTENT");
			await Assert.That(text).Contains("Warning:");
			await Assert.That(text).Contains(".agent-logbook/guidance/tdd.md");
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}

		await using (var mcp = McpProcess.Start(folderSymlinkWorkspace, host.ShipyardHome, ["--no-code-mode"]))
		{
			await mcp.InitializeAsync();
			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			await Assert.That(text).Contains("## Project Guidance");
			await Assert.That(text).DoesNotContain("OUTSIDE FOLDER SECRET");
			await Assert.That(text).Contains("Warning:");
			await Assert.That(text).Contains(".agent-logbook/guidance");
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}
	}

	[Test]
	public async Task Unreadable_matching_guidance_file_is_skipped_and_emits_warning_without_failing_retrieval()
	{
		if (!OperatingSystem.IsWindows() && string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
		{
			Skip.Test("Root bypasses chmod 000 file permissions on Unix.");
		}

		var workspace = NewWorkspace("mcp-instruction-unreadable-file");
		var guidanceDir = Path.Combine(workspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(guidanceDir);
		await File.WriteAllTextAsync(Path.Combine(guidanceDir, "common.md"), "Readable common rule.\n");
		var unreadablePath = Path.Combine(guidanceDir, "tdd.md");
		await File.WriteAllTextAsync(unreadablePath, "UNREADABLE SECRET\n");
		FileStream? windowsLock = null;
		if (OperatingSystem.IsWindows())
		{
			windowsLock = new FileStream(unreadablePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		}
		else
		{
			File.SetUnixFileMode(unreadablePath, UnixFileMode.None);
		}

		try
		{
			var stores = new ScriptedStores();
			stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
				InstructionFixtures.Retrieved(Key, "# TDD\nBody.\n", CliApp.Version, Fragment));
			await using var host = await FakeLocalHost.StartAsync(stores);
			await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
			await mcp.InitializeAsync();

			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));

			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			await Assert.That(text).Contains("## Project Guidance");
			await Assert.That(text).Contains("Readable common rule.");
			await Assert.That(text).DoesNotContain("UNREADABLE SECRET");
			await Assert.That(text).Contains("Warning:");
			await Assert.That(text).Contains(".agent-logbook/guidance/tdd.md");
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}
		finally
		{
			windowsLock?.Dispose();
			if (!OperatingSystem.IsWindows() && File.Exists(unreadablePath))
			{
				File.SetUnixFileMode(unreadablePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			}
		}
	}

	[Test]
	public async Task Guidance_exceeding_16kb_returns_full_content_with_non_blocking_header_warning()
	{
		var oversizedWorkspace = NewWorkspace("mcp-instruction-oversized-guidance");
		var oversizedDir = Path.Combine(oversizedWorkspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(oversizedDir);
		await File.WriteAllTextAsync(Path.Combine(oversizedDir, "common.md"), new string('c', 8 * 1024));
		var tailMarker = "END_OF_OVERSIZED_TDD_GUIDANCE";
		await File.WriteAllTextAsync(Path.Combine(oversizedDir, "tdd.md"), new string('t', 9 * 1024) + tailMarker);

		var exactLimitWorkspace = NewWorkspace("mcp-instruction-exact-16kb-guidance");
		var exactLimitDir = Path.Combine(exactLimitWorkspace, ".agent-logbook", "guidance");
		Directory.CreateDirectory(exactLimitDir);
		await File.WriteAllTextAsync(Path.Combine(exactLimitDir, "tdd.md"), new string('e', 16 * 1024));

		var stores = new ScriptedStores();
		stores.InstructionScript.On(nameof(IInstructionStore.RetrieveAsync), _ =>
			InstructionFixtures.Retrieved(Key, "# TDD\nBody.\n", CliApp.Version, Fragment));
		await using var host = await FakeLocalHost.StartAsync(stores);

		await using (var mcp = McpProcess.Start(oversizedWorkspace, host.ShipyardHome, ["--no-code-mode"]))
		{
			await mcp.InitializeAsync();
			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			var guidanceStart = text.IndexOf("## Project Guidance", StringComparison.Ordinal);
			var firstFileStart = text.IndexOf("### .agent-logbook/guidance/common.md", StringComparison.Ordinal);
			await Assert.That(guidanceStart).IsGreaterThan(-1);
			await Assert.That(firstFileStart).IsGreaterThan(guidanceStart);
			var header = text[guidanceStart..firstFileStart];
			await Assert.That(header).Contains("Warning:");
			await Assert.That(header).Contains("16 KB");
			await Assert.That(text).Contains(tailMarker);
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}

		await using (var mcp = McpProcess.Start(exactLimitWorkspace, host.ShipyardHome, ["--no-code-mode"]))
		{
			await mcp.InitializeAsync();
			var result = await mcp.CallToolAsync("instruction_retrieve", OneKey(Key));
			await Assert.That(IsError(result)).IsFalse();
			var text = ReadRetrievedText(Text(result)["results"]![0]!);
			await Assert.That(text).Contains("## Project Guidance");
			await Assert.That(text).DoesNotContain("Warning:");
			await Assert.That(text).DoesNotContain("16 KB");
			await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		}
	}

	private static string ReadRetrievedText(JsonNode item)
	{
		if (item["text"]?.GetValue<string>() is { } inlineText)
		{
			return inlineText;
		}

		var path = item["result"]?["file"]?["path"]?.GetValue<string>()
			?? item["file"]?["path"]?.GetValue<string>()
			?? throw new InvalidOperationException($"No text or file path in item: {item.ToJsonString()}");
		return File.ReadAllText(path);
	}

	private static void CreateFileSymbolicLinkOrSkip(string path, string pathToTarget)
	{
		try
		{
			File.CreateSymbolicLink(path, pathToTarget);
		}
		catch (Exception ex) when (OperatingSystem.IsWindows() && ex is UnauthorizedAccessException or IOException)
		{
			Skip.Test("Symbolic links require Developer Mode or elevated privileges on Windows.");
		}
	}

	private static void CreateDirectorySymbolicLinkOrSkip(string path, string pathToTarget)
	{
		try
		{
			Directory.CreateSymbolicLink(path, pathToTarget);
		}
		catch (Exception ex) when (OperatingSystem.IsWindows() && ex is UnauthorizedAccessException or IOException)
		{
			Skip.Test("Symbolic links require Developer Mode or elevated privileges on Windows.");
		}
	}
}
