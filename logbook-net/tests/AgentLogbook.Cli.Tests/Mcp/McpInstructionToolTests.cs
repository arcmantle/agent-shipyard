using System.Text.Json.Nodes;
using AgentLogbook.Cli.Tests.Serve;

namespace AgentLogbook.Cli.Tests.Mcp;

/// <summary>The instruction tools as an MCP host runs them: a real process over a real host and database, with the instruction defaults of this tool version.</summary>
[NotInParallel]
public class McpInstructionToolTests
{
	private const string Key = "skill/tdd";

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-mcp-").FullName, name);
		Directory.CreateDirectory(root);
		return root;
	}

	private static JsonNode Text(JsonNode result) => JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!;

	private static bool IsError(JsonNode result) => result["isError"]?.GetValue<bool>() == true;

	private static JsonObject Request(params (string Name, JsonNode? Value)[] fields)
	{
		var request = new JsonObject();
		foreach (var (name, value) in fields)
		{
			request[name] = value;
		}

		return new JsonObject { ["request"] = request };
	}

	[Test]
	public async Task The_read_tools_retrieve_in_parts_compare_page_the_dependencies_and_preview_pending_changes()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-instruction-reads"), shipyard, []);
		await mcp.InitializeAsync();

		var retrieved = await mcp.CallToolAsync("instruction_retrieve", new JsonObject { ["key"] = Key });
		var metadata = Text(retrieved);
		await Assert.That(metadata["version"]!.GetValue<string>()).IsEqualTo(CliApp.Version);
		await Assert.That(metadata["offset"]!.GetValue<int>()).IsEqualTo(0);
		await Assert.That(retrieved["content"]![1]!["text"]!.GetValue<string>()).Contains("# Test-Driven Development").And.DoesNotContain("<!-- include:");

		var hash = metadata["documentHash"]!.GetValue<string>();
		var changed = await mcp.CallToolAsync("instruction_retrieve", new JsonObject { ["key"] = Key, ["offset"] = 0, ["documentHash"] = new string('0', 64) });
		await Assert.That(IsError(changed)).IsTrue();
		await Assert.That(changed["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Document changed or documentHash belongs to another source.");
		var withoutHash = await mcp.CallToolAsync("instruction_retrieve", new JsonObject { ["key"] = Key, ["offset"] = 5 });
		await Assert.That(withoutHash["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Continuation requires documentHash.");
		var missing = await mcp.CallToolAsync("instruction_retrieve", new JsonObject { ["key"] = "skill/no-such-skill" });
		await Assert.That(IsError(missing)).IsTrue();
		var repeated = Text(await mcp.CallToolAsync("instruction_retrieve", new JsonObject { ["key"] = Key, ["offset"] = 0, ["documentHash"] = hash }));
		await Assert.That(repeated["documentHash"]!.GetValue<string>()).IsEqualTo(hash);

		var compared = await mcp.CallToolAsync("instruction_inspect", Request(("action", "compare"), ("key", Key)));
		var comparedMetadata = Text(compared);
		await Assert.That(comparedMetadata["format"]!.GetValue<string>()).IsEqualTo("json");
		await Assert.That(comparedMetadata["nextOffset"]).IsNull();
		var comparison = JsonNode.Parse(compared["content"]![1]!["text"]!.GetValue<string>())!;
		await Assert.That(comparison["key"]!.GetValue<string>()).IsEqualTo(Key);
		await Assert.That(comparison["currentSource"]!["source"]!["type"]!.GetValue<string>()).IsEqualTo("default");

		var dependencies = await mcp.CallToolAsync("instruction_inspect", Request(("action", "dependencies"), ("key", Key)));
		var page = Text(dependencies);
		await Assert.That(page["nextContinuation"]).IsNull();
		await Assert.That(page["dependencies"]!.AsArray().Select(item => item!["key"]!.GetValue<string>()).ToArray()).Contains("fragment/agent-logbook-language");
		await Assert.That(page["affectedInstructions"]!.AsArray().Count).IsEqualTo(0);
		var badContinuation = await mcp.CallToolAsync("instruction_inspect", Request(("action", "dependencies"), ("key", Key), ("continuation", "not-a-token")));
		await Assert.That(IsError(badContinuation)).IsTrue();
		await Assert.That(badContinuation["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid instruction_inspect continuation or changed request. Restart without continuation.");

		var preview = Text(await mcp.CallToolAsync("instruction_inspect", Request(
			("action", "preview"),
			("key", Key),
			("changes", new JsonArray(new JsonObject { ["key"] = Key, ["body"] = "---\nname: tdd\ndescription: Pending.\n---\nPending text.\n" })))));
		await Assert.That(preview["pending"]!.GetValue<bool>()).IsTrue();
		await Assert.That(preview["body"]!.GetValue<string>()).IsEqualTo("Pending text.\n");
		var unknownAction = await mcp.CallToolAsync("instruction_inspect", Request(("action", "sideways"), ("key", Key)));
		await Assert.That(IsError(unknownAction)).IsTrue();
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
	}

	[Test]
	public async Task The_update_and_reset_tools_write_personal_sources_report_refusals_with_the_stored_source_and_need_the_token_of_their_inspection()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-instruction-writes"), shipyard, []);
		await mcp.InitializeAsync();
		const string Mine = "---\nname: tdd\ndescription: Mine.\n---\n\n# Mine\n";

		var saved = Text(await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", Mine), ("expectedRevision", 1))));
		await Assert.That(saved["source"]!["type"]!.GetValue<string>()).IsEqualTo("override");
		await Assert.That(saved["source"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(saved["body"]!.GetValue<string>()).IsEqualTo("\n# Mine\n");

		var stale = await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", Mine), ("expectedRevision", 1)));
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
		var removed = Text(await mcp.CallToolAsync("instruction_update", Request(("action", "remove_fragment"), ("key", "fragment/mine"), ("expectedRevision", 1))));
		await Assert.That(removed["key"]!.GetValue<string>()).IsEqualTo("fragment/mine");
		var invalid = await mcp.CallToolAsync("instruction_update", Request(("action", "save"), ("key", Key), ("body", Mine), ("expectedRevision", 0)));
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

		await mcp.CallToolAsync("instruction_update", Request(("action", "create_fragment"), ("key", "fragment/two"), ("body", "Two.\n")));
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
}
