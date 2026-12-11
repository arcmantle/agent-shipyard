using System.Text.Json.Nodes;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Mcp;

namespace AgentLogbook.Cli.Tests.Mcp;

/// <summary>The installed <c>agent-logbook --mcp</c> command as an MCP host runs it: a real process on standard input and output.</summary>
[NotInParallel]
public class McpServerTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-mcp-").FullName, name);
		Directory.CreateDirectory(root);
		return root;
	}

	/// <summary>A path without the macOS <c>/private</c> prefix that a process working directory reports for a temporary folder.</summary>
	private static string SamePath(string path) => Path.GetFullPath(path).Replace("/private/var/", "/var/", StringComparison.Ordinal);

	private static JsonNode Text(JsonNode result) => JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!;

	[Test]
	public async Task The_server_reports_its_info_and_lists_only_the_implemented_tools()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("info"), null, []);

		var initialized = await mcp.InitializeAsync();
		var tools = (await mcp.RequestAsync("tools/list", new JsonObject()))["result"]!["tools"]!.AsArray();

		await Assert.That(initialized["serverInfo"]!["name"]!.GetValue<string>()).IsEqualTo("agent-logbook");
		await Assert.That(initialized["serverInfo"]!["version"]!.GetValue<string>()).IsEqualTo(CliApp.Version);
		await Assert.That(tools.Select(tool => tool!["name"]!.GetValue<string>()).ToArray()).IsEquivalentTo(["instruction_retrieve", "instruction_inspect", "instruction_update", "instruction_reset", "project_identity", "resource_show", "resource_list", "resource_create", "resource_body", "resource_edit", "entity_archive", "resource_delete", "entity_move", "entity_status", "resource_history", "entity_restore_inspect", "entity_restore", "entity_next_work", "relation_link", "relation_unlink", "relation_query", "initiative_bundle", "plan_preview", "plan_confirm", "plan_entry_entity_link", "plan_entry_entity_unlink", "context_search", "context_conflicts", "context_term_define", "issue_breakdown_create", "issue_breakdown_preview", "issue_breakdown_approve", "tenant_rename", "body_backfill_inspect", "body_backfill"]);
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "resource_show")!["annotations"]!["readOnlyHint"]!.GetValue<bool>()).IsTrue();
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "project_identity")!["inputSchema"]!["properties"]!.AsObject().Count).IsEqualTo(0);
		await Assert.That(mcp.Error).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task The_server_warns_on_standard_error_when_the_plugin_version_differs_and_does_not_change_the_plugin_folder()
	{
		var home = Directory.CreateTempSubdirectory("logbook-mcp-home-").FullName;
		var plugin = Path.Combine(home, "logbook", "plugin");
		AgentLogbook.Instructions.PluginInstaller.Install(AgentLogbook.Instructions.PluginPackage.Create("0.0.1-old"), plugin);
		var manifest = Path.Combine(plugin, "plugin.json");
		var before = File.ReadAllText(manifest);
		await using var mcp = McpProcess.Start(NewWorkspace("version-warning"), home, []);

		await mcp.InitializeAsync();

		await Assert.That(mcp.Error).Contains("warning:").And.Contains("version 0.0.1-old").And.Contains($"tool has version {CliApp.Version}");
		await Assert.That(File.ReadAllText(manifest)).IsEqualTo(before);
	}

	[Test]
	public async Task Project_identity_uses_the_folder_of_the_process_when_the_host_offers_no_root()
	{
		var workspace = NewWorkspace("fallback-folder");
		await using var mcp = McpProcess.Start(workspace, null, []);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("project_identity", new JsonObject());

		var identity = Text(result);
		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("fallback-folder");
		await Assert.That(SamePath(identity["workspaceRoot"]!.GetValue<string>())).IsEqualTo(SamePath(workspace));
		await Assert.That(result["structuredContent"]!.ToJsonString()).IsEqualTo(identity.ToJsonString());
	}

	[Test]
	public async Task Project_identity_follows_the_first_file_root_of_the_host()
	{
		var other = NewWorkspace("from-the-root");
		await using var mcp = McpProcess.Start(
			NewWorkspace("process-folder"),
			null,
			[],
			method => method == "roots/list"
				? new JsonObject { ["roots"] = new JsonArray(
					new JsonObject { ["uri"] = "https://example.com/not-a-file" },
					new JsonObject { ["uri"] = new Uri(other).AbsoluteUri }) }
				: null);
		await mcp.InitializeAsync(withRoots: true);

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("from-the-root");
		await Assert.That(SamePath(identity["workspaceRoot"]!.GetValue<string>())).IsEqualTo(SamePath(other));
	}

	[Test]
	public async Task The_project_identity_argument_replaces_the_identity_of_the_workspace()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("ignored-name"), null, ["--project-identity", "Chosen Identity"]);
		await mcp.InitializeAsync();

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("Chosen Identity");
	}

	[Test]
	public async Task Resource_show_reads_a_real_postgres_backed_entity_through_http_store_without_its_body()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-shown");
		var created = RunCli(workspace, shipyard, "create", "initiative", "--title", "Shown over MCP", "--json");
		var reference = JsonNode.Parse(created)!["reference"]!.GetValue<string>();

		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();
		var result = await mcp.CallToolAsync("resource_show", new JsonObject { ["request"] = new JsonObject { ["resource"] = "entity", ["reference"] = reference } });

		await Assert.That(result["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var shown = Text(result);
		var entity = shown["entity"]!.AsObject();
		await Assert.That(entity["reference"]!.GetValue<string>()).IsEqualTo(reference);
		await Assert.That(entity["title"]!.GetValue<string>()).IsEqualTo("Shown over MCP");
		await Assert.That(entity["kind"]!.GetValue<string>()).IsEqualTo("initiative");
		await Assert.That(entity["category"] is null).IsTrue();
		await Assert.That(entity.ContainsKey("body")).IsFalse();
		await Assert.That(entity.ContainsKey("bodySource")).IsFalse();
		await Assert.That(shown["reads"]!["details"]!.ToJsonString())
			.IsEqualTo($$"""{"command":"agent-logbook","arguments":["show","{{reference}}","--json"]}""");
		await Assert.That(shown["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(result["structuredContent"]!.ToJsonString()).IsEqualTo(shown.ToJsonString());
	}

	[Test]
	public async Task Resource_show_reports_a_missing_entity_as_a_tool_error()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-missing"), shipyard, []);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_show", new JsonObject { ["request"] = new JsonObject { ["resource"] = "entity", ["reference"] = "ISS_NOSUCHENTITY" } });

		await Assert.That(result["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(result["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Entity not found: ISS_NOSUCHENTITY");
	}

	[Test]
	public async Task Resource_show_reports_a_host_that_cannot_start_and_a_resource_that_is_not_ported()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-no-host"), ServeProcess.NewShipyardHome(), [], postgresUrl: LocalPostgresServer.UnreachableUrl);
		await mcp.InitializeAsync();

		var noHost = await mcp.CallToolAsync("resource_show", new JsonObject { ["request"] = new JsonObject { ["resource"] = "entity", ["reference"] = "ISS_ANY" } });
		var notPorted = await mcp.CallToolAsync("resource_show", new JsonObject { ["request"] = new JsonObject { ["resource"] = "comment" } });

		await Assert.That(noHost["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(noHost["content"]![0]!["text"]!.GetValue<string>()).StartsWith("The Local API host did not start.");
		await Assert.That(notPorted["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task A_session_writes_only_protocol_messages_to_standard_output_and_ends_when_the_host_closes_the_input()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("clean-stdout"), ServeProcess.NewShipyardHome(), []);
		await mcp.InitializeAsync();
		await mcp.CallToolAsync("project_identity", new JsonObject());
		await mcp.CallToolAsync("resource_show", new JsonObject { ["request"] = new JsonObject { ["resource"] = "entity", ["reference"] = "ISS_ANY" } });

		var exitCode = await mcp.CloseInputAndWaitAsync();
		var rest = await mcp.DrainOutputAsync();

		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(rest).IsEmpty();
		await Assert.That(mcp.Error).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task Invalid_arguments_after_mcp_print_the_usage_and_start_no_server()
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();

		var exit = await CliApp.RunAsync(["--mcp", "--bogus"], stdout, stderr, CancellationToken.None);
		var missingValue = await CliApp.RunAsync(["--mcp", "--project-identity"], new StringWriter(), new StringWriter(), CancellationToken.None);

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
		await Assert.That(stderr.ToString()).IsEqualTo("agent-logbook: Usage: --mcp [--project-identity <projectIdentity>]\n".ReplaceLineEndings());
		await Assert.That(missingValue).IsEqualTo(1);
	}

	[Test]
	public async Task The_mcp_flag_is_only_special_as_the_first_argument()
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();

		var exit = await CliApp.RunAsync(["schema", "--mcp"], stdout, stderr, CancellationToken.None);

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
		await Assert.That(stderr.ToString()).IsEqualTo("agent-logbook: unknown option '--mcp' for schema. Use agent-logbook schema --help.\n".ReplaceLineEndings());
	}

	[Test]
	public async Task Launch_arguments_accept_nothing_or_one_project_identity()
	{
		await Assert.That(McpLaunch.TryParse([], out var none, out _)).IsTrue();
		await Assert.That(none).IsNull();
		await Assert.That(McpLaunch.TryParse(["--project-identity", "x"], out var identity, out _)).IsTrue();
		await Assert.That(identity).IsEqualTo("x");
		await Assert.That(McpLaunch.TryParse(["--project-identity", ""], out _, out _)).IsFalse();
		await Assert.That(McpLaunch.TryParse(["x"], out _, out var usage)).IsFalse();
		await Assert.That(usage).IsEqualTo(McpLaunch.Usage);
	}


	private static JsonObject Arguments(params (string Name, JsonNode? Value)[] fields)
	{
		var arguments = new JsonObject();
		foreach (var (name, value) in fields)
		{
			arguments[name] = value;
		}

		return arguments;
	}

	private static JsonObject Request(params (string Name, JsonNode? Value)[] fields) => new() { ["request"] = Arguments(fields) };

	[Test]
	public async Task Resource_show_of_an_entity_and_resource_list_of_a_Plan_reject_fields_that_the_resource_does_not_take()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-stray"), ServeProcess.NewShipyardHome(), []);
		await mcp.InitializeAsync();
		(string Name, JsonNode? Value)[] strays = [("scopeRef", "X"), ("term", "X"), ("entryId", "X"), ("view", "summary"), ("revision", 1), ("offset", 0), ("documentHash", new string('a', 64)), ("action", "show"), ("draftId", "X"), ("targetId", "X")];

		foreach (var stray in strays)
		{
			var show = await mcp.CallToolAsync("resource_show", Request(("resource", "entity"), ("reference", "ISS_ANY"), stray));
			await Assert.That(show["isError"]!.GetValue<bool>()).IsTrue();
			await Assert.That(show["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Invalid resource_show input: an entity needs reference");
		}

		foreach (var stray in new (string Name, JsonNode? Value)[] { ("kind", "issue"), ("view", "list"), ("issueId", "X"), ("before", "X"), ("all", true) })
		{
			var list = await mcp.CallToolAsync("resource_list", Request(("resource", "planEntry"), ("planId", "PLAN_ANY"), stray));
			await Assert.That(list["isError"]!.GetValue<bool>()).IsTrue();
			await Assert.That(list["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Invalid resource_list input: a planEntry needs planId");
		}
	}

	[Test]
	public async Task The_lifecycle_tools_edit_change_status_move_archive_and_read_history_of_a_real_entity()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-lifecycle");
		var first = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "First", "--json"))!;
		var second = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Second", "--json"))!;
		var created = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Lifecycle issue", "--parent", first["reference"]!.GetValue<string>(), "--json"))!;
		var reference = created["reference"]!.GetValue<string>();
		var hash = JsonNode.Parse(RunCli(workspace, shipyard, "show", reference, "--json"))!["entity"]!["contentHash"]!.GetValue<string>();

		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var edited = Text(await mcp.CallToolAsync("resource_edit", Request(
			("resource", "entity"), ("entityId", reference), ("title", "Edited by MCP"), ("body", "body text"), ("expectedRevision", 1), ("expectedContentHash", hash))));
		await Assert.That(edited["entity"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(edited["entity"]!["title"]!.GetValue<string>()).IsEqualTo("Edited by MCP");
		await Assert.That(edited["entity"]!["body"]!.GetValue<string>()).IsEqualTo("body text");

		var stale = await mcp.CallToolAsync("resource_edit", Request(
			("resource", "entity"), ("entityId", reference), ("title", "Again"), ("expectedRevision", 1), ("expectedContentHash", hash)));
		await Assert.That(stale["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stale["content"]![0]!["text"]!.GetValue<string>()).Contains("Stale edit for").And.Contains("current revision is 2");

		var status = Text(await mcp.CallToolAsync("entity_status", Arguments(("entityId", reference), ("status", "in-progress"))));
		await Assert.That(status["previousStatus"]!.GetValue<string>()).IsEqualTo("todo");
		await Assert.That(status["entity"]!["status"]!.GetValue<string>()).IsEqualTo("in-progress");

		var moved = Text(await mcp.CallToolAsync("entity_move", Arguments(("entityId", reference), ("newParentId", second["reference"]!.GetValue<string>()))));
		await Assert.That(moved["previousParentId"]!.GetValue<string>()).IsEqualTo(first["id"]!.GetValue<string>());
		await Assert.That(moved["relationType"]!.GetValue<string>()).IsEqualTo("tracks");

		var history = await mcp.CallToolAsync("resource_history", Request(("resource", "entity"), ("action", "revision"), ("entityId", reference), ("revision", 1)));
		var revision = Text(history);
		await Assert.That(revision["title"]!.GetValue<string>()).IsEqualTo("Lifecycle issue");
		await Assert.That(revision["headRevision"]!.GetValue<int>()).IsEqualTo(4);
		await Assert.That(revision["reference"]!.GetValue<string>()).IsEqualTo(reference);
		await Assert.That(revision.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(revision["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");

		var archived = Text(await mcp.CallToolAsync("entity_archive", Arguments(("entityId", reference))));
		await Assert.That(archived["entity"]!["status"]!.GetValue<string>()).IsEqualTo("done");
		await Assert.That(archived["previousStatus"]!.GetValue<string>()).IsEqualTo("in-progress");
	}

	[Test]
	public async Task The_tenant_rename_tool_moves_the_tenant_of_the_login_and_refuses_another_tenant_and_empty_input()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-tenant-rename");
		RunCli(workspace, shipyard, "create", "initiative", "--title", "Tenant initiative", "--json");
		var tenant = $"local-{Environment.UserName}";
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var other = await mcp.CallToolAsync("tenant_rename", Arguments(("previousTenantId", "someone-else"), ("newTenantId", "renamed")));
		await Assert.That(other["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(other["content"]![0]!["text"]!.GetValue<string>()).Contains("own tenant");

		var renamed = await mcp.CallToolAsync("tenant_rename", Arguments(("previousTenantId", tenant), ("newTenantId", $"{tenant}-renamed")));
		var result = Text(renamed);
		await Assert.That(result["renamed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(result["previousTenantId"]!.GetValue<string>()).IsEqualTo(tenant);
		await Assert.That(result["newTenantId"]!.GetValue<string>()).IsEqualTo($"{tenant}-renamed");
		await Assert.That(result["counts"]!["entities"]!.GetValue<int>()).IsGreaterThan(0);
		await Assert.That(renamed["structuredContent"]!.ToJsonString()).IsEqualTo(result.ToJsonString());

		var empty = await mcp.CallToolAsync("tenant_rename", Arguments(("previousTenantId", ""), ("newTenantId", "x")));
		await Assert.That(empty["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_next_work_tool_lists_the_most_unblocking_available_issue_first_and_bounds_its_input()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-next-work");
		var parent = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		var blocker = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Blocker", "--parent", parent, "--json"))!["reference"]!.GetValue<string>();
		var blocked = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Blocked", "--parent", parent, "--json"))!["reference"]!.GetValue<string>();
		RunCli(workspace, shipyard, "create", "issue", "--title", "Free", "--parent", parent, "--json");
		RunCli(workspace, shipyard, "link", blocker, "blocks", blocked, "--json");
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var work = Text(await mcp.CallToolAsync("entity_next_work", Arguments(("scopeId", blocked))));
		var limited = Text(await mcp.CallToolAsync("entity_next_work", Arguments(("scopeId", parent), ("limit", 1))));

		await Assert.That(work["initiative"]!["reference"]!.GetValue<string>()).IsEqualTo(parent);
		await Assert.That(work["counts"]!["available"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(work["counts"]!["blocked"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(work["available"]![0]!["issue"]!["reference"]!.GetValue<string>()).IsEqualTo(blocker);
		await Assert.That(work["available"]![0]!["unfinishedUnblockCount"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(limited["available"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(limited["hasMore"]!.GetValue<bool>()).IsTrue();
		var tooMany = await mcp.CallToolAsync("entity_next_work", Arguments(("scopeId", parent), ("limit", 21)));
		await Assert.That(tooMany["isError"]!.GetValue<bool>()).IsTrue();
		var unknown = await mcp.CallToolAsync("entity_next_work", Arguments(("scopeId", "ISS99999")));
		await Assert.That(unknown["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Entity not found: ISS99999");
	}

	[Test]
	public async Task The_initiative_bundle_tool_pages_every_section_item_once_and_refuses_bad_input()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-initiative-bundle");
		var parent = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		var longTitle = new string('x', 6000);
		var issues = Enumerable.Range(0, 5)
			.Select(index => JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", $"{index}{longTitle}", "--parent", parent, "--json"))!["reference"]!.GetValue<string>())
			.ToArray();
		RunCli(workspace, shipyard, "link", issues[0], "blocks", issues[1], "--json");
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var seen = new List<string>();
		var links = 0;
		var pages = 0;
		string? continuation = null;
		do
		{
			var page = Text(await mcp.CallToolAsync("initiative_bundle", continuation is null ? Arguments(("initiativeId", parent)) : Arguments(("initiativeId", parent), ("continuation", continuation))));
			await Assert.That(page["initiative"]!["reference"]!.GetValue<string>()).IsEqualTo(parent);
			seen.AddRange(page["issues"]!.AsArray().Select(issue => issue!["reference"]!.GetValue<string>()));
			links += page["blockerLinks"]!.AsArray().Count;
			continuation = page["nextContinuation"]?.GetValue<string>();
			pages++;
		}
		while (continuation is not null);

		await Assert.That(pages).IsGreaterThan(1);
		await Assert.That(seen.Order(StringComparer.Ordinal).ToArray()).IsEquivalentTo(issues.Order(StringComparer.Ordinal).ToArray());
		await Assert.That(links).IsEqualTo(1);
		var badToken = await mcp.CallToolAsync("initiative_bundle", Arguments(("initiativeId", parent), ("continuation", "not-a-token")));
		await Assert.That(badToken["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid initiative_bundle continuation or changed request. Restart without continuation.");
		var empty = await mcp.CallToolAsync("initiative_bundle", Arguments(("initiativeId", "")));
		await Assert.That(empty["isError"]!.GetValue<bool>()).IsTrue();
		var unknown = await mcp.CallToolAsync("initiative_bundle", Arguments(("initiativeId", "INIT99999")));
		await Assert.That(unknown["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_relation_tools_link_page_through_the_relations_and_unlink()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-relations");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!;
		var parent = initiative["reference"]!.GetValue<string>();
		var first = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "First", "--parent", parent, "--json"))!["reference"]!.GetValue<string>();
		var second = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Second", "--parent", parent, "--json"))!["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var linked = Text(await mcp.CallToolAsync("relation_link", Arguments(("fromId", first), ("relationType", "blocks"), ("toId", second))));
		await Assert.That(linked["created"]!.GetValue<bool>()).IsTrue();
		var cycle = await mcp.CallToolAsync("relation_link", Arguments(("fromId", second), ("relationType", "blocks"), ("toId", first)));
		await Assert.That(cycle["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cycle["content"]![0]!["text"]!.GetValue<string>()).Contains("would create a cycle");

		var page = Text(await mcp.CallToolAsync("relation_query", Arguments(("entityId", second))));
		await Assert.That(page["incoming"]!.AsArray().Count).IsEqualTo(2);
		await Assert.That(page["outgoing"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(page["nextContinuation"]).IsNull();
		var filtered = Text(await mcp.CallToolAsync("relation_query", Arguments(("entityId", second), ("direction", "incoming"), ("types", new JsonArray("blocks")))));
		await Assert.That(filtered["incoming"]!.AsArray().Select(link => link!["relationType"]!.GetValue<string>()).ToArray()).IsEquivalentTo(["blocks"]);

		var sideways = await mcp.CallToolAsync("relation_query", Arguments(("entityId", second), ("direction", "sideways")));
		await Assert.That(sideways["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(sideways["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Invalid relation_query input");
		var emptyId = await mcp.CallToolAsync("relation_link", Arguments(("fromId", ""), ("relationType", "blocks"), ("toId", second)));
		await Assert.That(emptyId["isError"]!.GetValue<bool>()).IsTrue();

		var invalid = await mcp.CallToolAsync("relation_query", Arguments(("entityId", second), ("continuation", "not-a-token")));
		await Assert.That(invalid["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(invalid["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid relation_query continuation or changed request. Restart without continuation.");

		var unlinked = Text(await mcp.CallToolAsync("relation_unlink", Arguments(("fromId", first), ("relationType", "blocks"), ("toId", second))));
		await Assert.That(unlinked["removed"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task Delete_and_restore_need_the_token_of_their_own_inspection_once()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-confirmation");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!;
		var issue = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Doomed", "--parent", initiative["reference"]!.GetValue<string>(), "--json"))!;
		var reference = issue["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var withoutToken = await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", reference)));
		await Assert.That(withoutToken["isError"]!.GetValue<bool>()).IsTrue();

		var inspection = Text(await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "inspect"), ("entityId", reference))));
		var token = inspection["confirmationToken"]!.GetValue<string>();
		await Assert.That(inspection["impact"]!["entity"]!["reference"]!.GetValue<string>()).IsEqualTo(reference);
		await Assert.That(inspection["expiresAt"]!.GetValue<string>()).Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$");

		var otherEntity = await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", initiative["reference"]!.GetValue<string>()), ("confirmationToken", token)));
		await Assert.That(otherEntity["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Confirmation token does not authorize this request.");
		// A token is gone after one attempt, also a wrong one.
		var reused = await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", reference), ("confirmationToken", token)));
		await Assert.That(reused["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid confirmation token.");

		var again = Text(await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "inspect"), ("entityId", reference))));
		var deleted = Text(await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", reference), ("confirmationToken", again["confirmationToken"]!.GetValue<string>()))));
		await Assert.That(deleted["removed"]!.GetValue<bool>()).IsTrue();

		var restoreInspection = Text(await mcp.CallToolAsync("entity_restore_inspect", Arguments(("entityId", reference), ("revision", 1))));
		await Assert.That(restoreInspection["impact"]!["targetRevision"]!.GetValue<int>()).IsEqualTo(1);
		var restored = Text(await mcp.CallToolAsync("entity_restore", Arguments(
			("entityId", reference), ("revision", 1), ("confirmationToken", restoreInspection["confirmationToken"]!.GetValue<string>()))));
		await Assert.That(restored["targetRevision"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(restored["restoredFromRevision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(restored["tombstone"]!.GetValue<bool>()).IsFalse();

		var wrongRevision = await mcp.CallToolAsync("entity_restore", Arguments(("entityId", reference), ("revision", 2), ("confirmationToken", restoreInspection["confirmationToken"]!.GetValue<string>())));
		await Assert.That(wrongRevision["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_lifecycle_tools_refuse_the_resources_that_are_not_ported()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-not-ported"), ServeProcess.NewShipyardHome(), []);
		await mcp.InitializeAsync();

		var edit = await mcp.CallToolAsync("resource_edit", Request(("resource", "tenant"), ("entityId", "x"), ("expectedRevision", 1), ("expectedContentHash", "h")));
		var history = await mcp.CallToolAsync("resource_history", Request(("resource", "instructionSource"), ("action", "revision"), ("entityId", "x"), ("revision", 1)));

		await Assert.That(edit["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(history["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_comment_tools_list_in_pages_without_bodies_edit_with_references_read_history_and_delete()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-comments");
		File.WriteAllText(Path.Combine(workspace, "body.md"), "A comment.\n");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		var issue = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Commented", "--parent", initiative, "--json"))!;
		var other = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Mentioned", "--parent", initiative, "--json"))!;
		var issueReference = issue["reference"]!.GetValue<string>();
		var first = JsonNode.Parse(RunCli(workspace, shipyard, "comment", "add", issueReference, "--body-file", "body.md", "--json"))!;
		for (var index = 0; index < 52; index++)
		{
			RunCli(workspace, shipyard, "comment", "add", issueReference, "--body-file", "body.md", "--json");
		}

		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var newest = await mcp.CallToolAsync("resource_list", Request(("resource", "comment"), ("issueId", issueReference)));
		var before = newest["structuredContent"]!["nextBefore"]!.GetValue<string>();
		var pages = new List<JsonNode> { newest };
		var lastBefore = before;
		for (string? next = before; next is not null;)
		{
			lastBefore = next;
			var page = await mcp.CallToolAsync("resource_list", Request(("resource", "comment"), ("issueId", issueReference), ("before", next)));
			pages.Add(page);
			next = page["structuredContent"]!["nextBefore"]?.GetValue<string>();
		}
		var allDoesNotDisablePaging = await mcp.CallToolAsync("resource_list", Request(("resource", "comment"), ("issueId", issueReference), ("all", true)));
		var otherIssue = await mcp.CallToolAsync("resource_list", Request(("resource", "comment"), ("issueId", other["reference"]!.GetValue<string>()), ("before", before)));
		var noIssue = await mcp.CallToolAsync("resource_list", Request(("resource", "comment")));
		var planOnCommentList = await mcp.CallToolAsync("resource_list", Request(("resource", "comment"), ("issueId", issueReference), ("planId", "x")));

		var newestComments = newest["structuredContent"]!["comments"]!.AsArray();
		var oldestPage = pages[^1]["structuredContent"]!["comments"]!.AsArray();
		var references = pages.SelectMany(page => page["structuredContent"]!["comments"]!.AsArray()).Select(comment => comment!["reference"]!.GetValue<string>()).ToList();
		await Assert.That(newest["structuredContent"]!["total"]!.GetValue<int>()).IsEqualTo(53);
		await Assert.That(newestComments.Count).IsBetween(1, 50);
		await Assert.That(pages.Count).IsGreaterThan(1);
		await Assert.That(references.Distinct().Count()).IsEqualTo(53);
		await Assert.That(oldestPage[0]!["reference"]!.GetValue<string>()).IsEqualTo(first["reference"]!.GetValue<string>());
		await Assert.That(newestComments[0]!.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(newestComments[0]!["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(newest["structuredContent"]!["users"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(allDoesNotDisablePaging["structuredContent"]!["nextBefore"]).IsNotNull();
		foreach (var refused in new[] { otherIssue, noIssue, planOnCommentList })
		{
			await Assert.That(refused["isError"]!.GetValue<bool>()).IsTrue();
		}

		var commentReference = first["reference"]!.GetValue<string>();
		var edited = Text(await mcp.CallToolAsync("resource_edit", Request(
			("resource", "comment"), ("commentId", commentReference), ("body", "Edited by MCP."), ("referencedIssueIds", new JsonArray(other["reference"]!.GetValue<string>())),
			("expectedRevision", 1), ("expectedContentHash", first["contentHash"]!.GetValue<string>()))));
		await Assert.That(edited["comment"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(edited["comment"]!["body"]!.GetValue<string>()).IsEqualTo("Edited by MCP.");
		await Assert.That(edited["comment"]!["referencedIssueIds"]!.AsArray().Single()!.GetValue<string>()).IsEqualTo(other["id"]!.GetValue<string>());
		var staleEdit = await mcp.CallToolAsync("resource_edit", Request(
			("resource", "comment"), ("commentId", commentReference), ("body", "Stale."), ("expectedRevision", 1), ("expectedContentHash", first["contentHash"]!.GetValue<string>())));
		var emptyBody = await mcp.CallToolAsync("resource_edit", Request(
			("resource", "comment"), ("commentId", commentReference), ("body", ""), ("expectedRevision", 2), ("expectedContentHash", edited["comment"]!["contentHash"]!.GetValue<string>())));
		var entityIdOnComment = await mcp.CallToolAsync("resource_edit", Request(
			("resource", "comment"), ("commentId", commentReference), ("entityId", issueReference), ("body", "x"), ("expectedRevision", 2), ("expectedContentHash", "h")));
		var commentIdOnEntity = await mcp.CallToolAsync("resource_edit", Request(
			("resource", "entity"), ("entityId", issueReference), ("commentId", commentReference), ("title", "x"), ("expectedRevision", 1), ("expectedContentHash", "h")));
		await Assert.That(staleEdit["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(staleEdit["content"]![0]!["text"]!.GetValue<string>()).Contains("Stale edit for").And.Contains("current revision is 2");
		await Assert.That(emptyBody["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(entityIdOnComment["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(commentIdOnEntity["isError"]!.GetValue<bool>()).IsTrue();

		var history = await mcp.CallToolAsync("resource_history", Request(("resource", "comment"), ("action", "list"), ("commentId", commentReference)));
		var revisions = history["structuredContent"]!["history"]!.AsArray();
		await Assert.That(string.Join(",", revisions.Select(revision => revision!["targetRevision"]!.GetValue<int>()))).IsEqualTo("1,2");
		await Assert.That(revisions[0]!.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(revisions[1]!["reads"]!["body"]!["arguments"]!["request"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		var revisionAction = await mcp.CallToolAsync("resource_history", Request(("resource", "comment"), ("action", "revision"), ("commentId", commentReference), ("revision", 1)));
		var entityIdOnHistory = await mcp.CallToolAsync("resource_history", Request(("resource", "comment"), ("action", "list"), ("commentId", commentReference), ("entityId", issueReference)));
		await Assert.That(revisionAction["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(entityIdOnHistory["isError"]!.GetValue<bool>()).IsTrue();

		var entityFieldsOnDelete = await mcp.CallToolAsync("resource_delete", Request(
			("resource", "comment"), ("action", "delete"), ("commentId", commentReference), ("entityId", issueReference), ("expectedRevision", 2), ("expectedContentHash", "h")));
		var inspect = await mcp.CallToolAsync("resource_delete", Request(("resource", "comment"), ("action", "inspect"), ("commentId", commentReference)));
		var withoutHash = await mcp.CallToolAsync("resource_delete", Request(("resource", "comment"), ("action", "delete"), ("commentId", commentReference), ("expectedRevision", 2)));
		var staleDelete = await mcp.CallToolAsync("resource_delete", Request(
			("resource", "comment"), ("action", "delete"), ("commentId", commentReference), ("expectedRevision", 1), ("expectedContentHash", first["contentHash"]!.GetValue<string>())));
		var deleted = Text(await mcp.CallToolAsync("resource_delete", Request(
			("resource", "comment"), ("action", "delete"), ("commentId", commentReference), ("expectedRevision", 2), ("expectedContentHash", edited["comment"]!["contentHash"]!.GetValue<string>()))));
		foreach (var refused in new[] { entityFieldsOnDelete, inspect, withoutHash, staleDelete })
		{
			await Assert.That(refused["isError"]!.GetValue<bool>()).IsTrue();
		}

		await Assert.That(deleted["comment"]!["tombstone"]!.GetValue<bool>()).IsTrue();
		await Assert.That(deleted["comment"]!["revision"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(deleted["comment"]!.AsObject().ContainsKey("body")).IsFalse();
		var afterDelete = await mcp.CallToolAsync("resource_list", Request(("resource", "comment"), ("issueId", issueReference), ("before", lastBefore)));
		await Assert.That(afterDelete["structuredContent"]!["comments"]![0]!["tombstone"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_context_tools_define_a_term_find_conflicts_and_page_the_directory()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-context");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["id"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var shared = Text(await mcp.CallToolAsync("context_term_define", Arguments(("term", "Order"), ("definition", "A purchase."), ("avoid", new JsonArray("Sale", "order")))));
		var scoped = Text(await mcp.CallToolAsync("context_term_define", Arguments(("scopeRef", initiative), ("term", "order"), ("definition", "A work item."))));
		var conflicts = Text(await mcp.CallToolAsync("context_conflicts", new JsonObject()));
		var narrowed = Text(await mcp.CallToolAsync("context_conflicts", Arguments(("query", "nothing"))));
		var page = Text(await mcp.CallToolAsync("context_search", Arguments(("query", "order"))));
		var global = Text(await mcp.CallToolAsync("context_search", Arguments(("query", "order"), ("view", "global"))));

		await Assert.That(shared["created"]!.GetValue<bool>()).IsTrue();
		await Assert.That(shared["term"]!["avoid"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray()).IsEquivalentTo(["Sale"]);
		await Assert.That(shared["term"]!.AsObject().ContainsKey("definition")).IsFalse();
		await Assert.That(scoped["context"]!["scopeKind"]!.GetValue<string>()).IsEqualTo("initiative");
		await Assert.That(conflicts["duplicateTerms"]!.AsArray().Select(item => item!.GetValue<string>().ToLowerInvariant()).ToArray()).IsEquivalentTo(["order"]);
		await Assert.That(conflicts["conflictsOnly"]!.GetValue<bool>()).IsTrue();
		await Assert.That(narrowed["terms"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(page["terms"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(page["nextContinuation"]).IsNull();
		var source = page["terms"]![0]!["sources"]![0]!;
		await Assert.That(source.AsObject().ContainsKey("definition")).IsFalse();
		await Assert.That(source["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(page["shared"]!["context"]!["scopeKind"]!.GetValue<string>()).IsEqualTo("project");
		await Assert.That(page["shared"]!["reads"]!["details"]!["command"]!.GetValue<string>()).IsEqualTo("agent-logbook");
		await Assert.That(global["initiatives"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(global["terms"]![0]!["sources"]!.AsArray().Count).IsEqualTo(1);

		var invalidToken = await mcp.CallToolAsync("context_search", Arguments(("continuation", "not-a-token")));
		await Assert.That(invalidToken["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(invalidToken["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid context_search continuation or changed request. Restart without continuation.");
		var badView = await mcp.CallToolAsync("context_search", Arguments(("view", "sideways")));
		await Assert.That(badView["isError"]!.GetValue<bool>()).IsTrue();
		var emptyTerm = await mcp.CallToolAsync("context_term_define", Arguments(("term", " "), ("definition", "Definition.")));
		await Assert.That(emptyTerm["isError"]!.GetValue<bool>()).IsTrue();
		var stale = await mcp.CallToolAsync("context_term_define", Arguments(("term", "Order"), ("definition", "Changed.")));
		await Assert.That(stale["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stale["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Stale edit for context term Order");
	}

	[Test]
	public async Task The_context_reads_show_list_and_page_the_glossaries_and_their_revisions_without_summary_text_or_definitions()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-context-reads");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();
		var first = Text(await mcp.CallToolAsync("context_term_define", Arguments(("term", "Order"), ("definition", "A purchase."))));
		await mcp.CallToolAsync("context_term_define", Arguments(
			("term", "Order"), ("definition", "A customer purchase."), ("expectedRevision", first["term"]!["revision"]!.DeepClone()), ("expectedContentHash", first["term"]!["contentHash"]!.DeepClone())));
		await mcp.CallToolAsync("context_term_define", Arguments(("scopeRef", initiative), ("term", "Order"), ("definition", "A work item.")));

		var shown = Text(await mcp.CallToolAsync("resource_show", Request(("resource", "context"))));
		var scopedShown = Text(await mcp.CallToolAsync("resource_show", Request(("resource", "context"), ("scopeRef", initiative))));
		var term = Text(await mcp.CallToolAsync("resource_show", Request(("resource", "contextTerm"), ("term", "Order"))));
		var missingTerm = await mcp.CallToolAsync("resource_show", Request(("resource", "contextTerm"), ("term", "Nothing")));
		var noTerm = await mcp.CallToolAsync("resource_show", Request(("resource", "contextTerm")));
		var termOnContext = await mcp.CallToolAsync("resource_show", Request(("resource", "context"), ("term", "Order")));
		var list = Text(await mcp.CallToolAsync("resource_list", Request(("resource", "context"))));
		var directory = Text(await mcp.CallToolAsync("resource_list", Request(("resource", "context"), ("view", "directory"))));
		var badView = await mcp.CallToolAsync("resource_list", Request(("resource", "context"), ("view", "sideways")));
		var badContinuation = await mcp.CallToolAsync("resource_list", Request(("resource", "context"), ("continuation", "not-a-token")));
		var contextRevision = Text(await mcp.CallToolAsync("resource_history", Request(("resource", "context"), ("action", "revision"), ("revision", 1))));
		var termRevision = Text(await mcp.CallToolAsync("resource_history", Request(("resource", "contextTerm"), ("action", "revision"), ("term", "Order"), ("revision", 1))));
		var missingRevision = await mcp.CallToolAsync("resource_history", Request(("resource", "contextTerm"), ("action", "revision"), ("term", "Order"), ("revision", 9)));
		var listAction = await mcp.CallToolAsync("resource_history", Request(("resource", "context"), ("action", "list")));
		var termWithoutName = await mcp.CallToolAsync("resource_history", Request(("resource", "contextTerm"), ("action", "revision"), ("revision", 1)));

		await Assert.That(shown["context"]!["scopeKind"]!.GetValue<string>()).IsEqualTo("project");
		await Assert.That(shown["context"]!.AsObject().ContainsKey("summary")).IsFalse();
		await Assert.That(shown["terms"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(shown["terms"]![0]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(shown["terms"]![0]!.AsObject().ContainsKey("definition")).IsFalse();
		await Assert.That(shown["terms"]![0]!["reads"]!["body"]!["arguments"]!["request"]!["term"]!.GetValue<string>()).IsEqualTo("Order");
		await Assert.That(shown["reads"]!["details"]!["arguments"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray()).IsEquivalentTo(["context", "show", "--json"]);
		await Assert.That(scopedShown["context"]!["scopeKind"]!.GetValue<string>()).IsEqualTo("initiative");
		await Assert.That(scopedShown["reads"]!["body"]!["arguments"]!["request"]!["scopeRef"]!.GetValue<string>()).IsEqualTo(initiative);
		await Assert.That(scopedShown["reads"]!["details"]!["arguments"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray()).IsEquivalentTo(["context", "show", initiative, "--json"]);
		await Assert.That(term["term"]!["term"]!.GetValue<string>()).IsEqualTo("Order");
		await Assert.That(term["term"]!.AsObject().ContainsKey("definition")).IsFalse();
		await Assert.That(term["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(missingTerm["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Context term not found.");
		await Assert.That(noTerm["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(termOnContext["isError"]!.GetValue<bool>()).IsTrue();

		await Assert.That(list["contexts"]!.AsArray().Count).IsEqualTo(2);
		await Assert.That(list["contexts"]![0]!["context"]!.AsObject().ContainsKey("summary")).IsFalse();
		await Assert.That(list["contexts"]![0]!["termCount"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(list["nextContinuation"]).IsNull();
		await Assert.That(directory["shared"]!["context"]!["scopeKind"]!.GetValue<string>()).IsEqualTo("project");
		await Assert.That(directory["initiatives"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(directory["terms"]![0]!["hasDuplicates"]!.GetValue<bool>()).IsTrue();
		await Assert.That(directory.AsObject().ContainsKey("query")).IsFalse();
		await Assert.That(badView["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(badContinuation["isError"]!.GetValue<bool>()).IsTrue();

		await Assert.That(contextRevision["targetRevision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(contextRevision.AsObject().ContainsKey("summary")).IsFalse();
		await Assert.That(contextRevision["reads"]!["body"]!["arguments"]!["request"]!["revision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(termRevision["targetRevision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(termRevision["headRevision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(termRevision.AsObject().ContainsKey("definition")).IsFalse();
		await Assert.That(termRevision["reference"]!.GetValue<string>()).StartsWith("TERM_");
		await Assert.That(termRevision["reads"]!["body"]!["arguments"]!["request"]!["term"]!.GetValue<string>()).IsEqualTo("Order");
		await Assert.That(missingRevision["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(listAction["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(termWithoutName["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_context_body_create_and_delete_tools_write_and_read_the_summary_text_and_the_definitions_in_parts()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-context-writes");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();
		var longSummary = string.Concat(Enumerable.Repeat("Glossary line with å and \U0001F600.\n", 4000));

		var created = Text(await mcp.CallToolAsync("resource_create", Request(("resource", "context"), ("title", "Shared glossary"), ("summary", "First summary."))));
		var updated = Text(await mcp.CallToolAsync("resource_create", Request(
			("resource", "context"), ("title", "Shared glossary"), ("summary", longSummary), ("expectedRevision", created["context"]!["revision"]!.DeepClone()), ("expectedContentHash", created["context"]!["contentHash"]!.DeepClone()))));
		var scoped = Text(await mcp.CallToolAsync("resource_create", Request(("resource", "context"), ("scopeRef", initiative), ("title", "Owner glossary"), ("summary", "Owner summary."))));
		var stale = await mcp.CallToolAsync("resource_create", Request(("resource", "context"), ("title", "Shared glossary"), ("summary", "Stale."), ("expectedRevision", 1), ("expectedContentHash", created["context"]!["contentHash"]!.DeepClone())));
		var noSummary = await mcp.CallToolAsync("resource_create", Request(("resource", "context"), ("title", "Only a title")));
		var notPorted = await mcp.CallToolAsync("resource_create", Request(("resource", "entity"), ("title", "x")));
		var term = Text(await mcp.CallToolAsync("context_term_define", Arguments(("term", "Order"), ("definition", "A purchase."))));
		var redefined = Text(await mcp.CallToolAsync("context_term_define", Arguments(("term", "Order"), ("definition", "A customer purchase."), ("expectedRevision", term["term"]!["revision"]!.DeepClone()), ("expectedContentHash", term["term"]!["contentHash"]!.DeepClone()))));

		await Assert.That(created["context"]!["revision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(created["context"]!.AsObject().ContainsKey("summary")).IsFalse();
		await Assert.That(updated["context"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(scoped["context"]!["scopeKind"]!.GetValue<string>()).IsEqualTo("initiative");
		await Assert.That(stale["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(noSummary["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(notPorted["isError"]!.GetValue<bool>()).IsTrue();

		var firstRevision = await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("revision", 1)));
		var scopedBody = await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("scopeRef", initiative)));
		await Assert.That(firstRevision["content"]![1]!["text"]!.GetValue<string>()).IsEqualTo("First summary.");
		await Assert.That(JsonNode.Parse(firstRevision["content"]![0]!["text"]!.GetValue<string>())!["revision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(scopedBody["content"]![1]!["text"]!.GetValue<string>()).IsEqualTo("Owner summary.");

		var joined = new System.Text.StringBuilder();
		var offset = 0;
		var parts = 0;
		string? hash = null;
		while (true)
		{
			var part = await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("offset", offset == 0 ? null : offset), ("documentHash", hash)));
			await Assert.That(part["isError"]).IsNull();
			var meta = JsonNode.Parse(part["content"]![0]!["text"]!.GetValue<string>())!;
			joined.Append(part["content"]![1]!["text"]!.GetValue<string>());
			parts++;
			hash = meta["documentHash"]!.GetValue<string>();
			await Assert.That(meta["resource"]!.GetValue<string>()).IsEqualTo("context");
			if (meta["nextOffset"] is not { } next)
			{
				break;
			}

			offset = next.GetValue<int>();
		}

		await Assert.That(parts).IsGreaterThan(1);
		await Assert.That(joined.ToString()).IsEqualTo(longSummary.TrimEnd('\n'));
		var changed = await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("revision", 1), ("offset", 1), ("documentHash", hash)));
		await Assert.That(changed["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(changed["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Document changed or documentHash belongs to another source.");
		var withoutHash = await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("offset", 5)));
		await Assert.That(withoutHash["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Continuation requires documentHash.");

		var definition = await mcp.CallToolAsync("resource_body", Request(("resource", "contextTerm"), ("term", "Order")));
		var definitionMeta = JsonNode.Parse(definition["content"]![0]!["text"]!.GetValue<string>())!;
		var firstDefinition = await mcp.CallToolAsync("resource_body", Request(("resource", "contextTerm"), ("term", "Order"), ("revision", 1)));
		await Assert.That(definition["content"]![1]!["text"]!.GetValue<string>()).IsEqualTo("A customer purchase.");
		await Assert.That(definitionMeta["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(definitionMeta["term"]!.GetValue<string>()).IsEqualTo("Order");
		await Assert.That(definitionMeta["reference"]!.GetValue<string>()).StartsWith("TERM_");
		await Assert.That(firstDefinition["content"]![1]!["text"]!.GetValue<string>()).IsEqualTo("A purchase.");
		foreach (var refused in new[]
		{
			await mcp.CallToolAsync("resource_body", Request(("resource", "contextTerm"), ("term", "Nothing"))),
			await mcp.CallToolAsync("resource_body", Request(("resource", "contextTerm"))),
			await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("term", "Order"))),
			await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("revision", 9))),
			await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("revision", 0))),
			await mcp.CallToolAsync("resource_body", Request(("resource", "context"), ("documentHash", "short"))),
			await mcp.CallToolAsync("resource_body", Request(("resource", "entity"), ("revision", 1))),
		})
		{
			await Assert.That(refused["isError"]!.GetValue<bool>()).IsTrue();
		}

		var staleForget = await mcp.CallToolAsync("resource_delete", Request(("resource", "contextTerm"), ("action", "delete"), ("term", "Order"), ("expectedRevision", 1), ("expectedContentHash", "wrong")));
		var noTerm = await mcp.CallToolAsync("resource_delete", Request(("resource", "contextTerm"), ("action", "delete")));
		var withToken = await mcp.CallToolAsync("resource_delete", Request(("resource", "contextTerm"), ("action", "delete"), ("term", "Order"), ("confirmationToken", "00000000-0000-4000-8000-000000000000")));
		var inspect = await mcp.CallToolAsync("resource_delete", Request(("resource", "contextTerm"), ("action", "inspect"), ("term", "Order")));
		var forgotten = Text(await mcp.CallToolAsync("resource_delete", Request(
			("resource", "contextTerm"), ("action", "delete"), ("term", "Order"), ("expectedRevision", redefined["term"]!["revision"]!.DeepClone()), ("expectedContentHash", redefined["term"]!["contentHash"]!.DeepClone()))));
		var forgottenAgain = Text(await mcp.CallToolAsync("resource_delete", Request(
			("resource", "contextTerm"), ("action", "delete"), ("term", "Order"), ("expectedRevision", forgotten["currentRevision"]!.DeepClone()), ("expectedContentHash", forgotten["currentContentHash"]!.DeepClone()))));
		var afterDelete = Text(await mcp.CallToolAsync("resource_show", Request(("resource", "context"))));
		await Assert.That(staleForget["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(noTerm["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(withToken["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(inspect["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(forgotten["removed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(forgotten["term"]!.GetValue<string>()).IsEqualTo("Order");
		await Assert.That(forgottenAgain["removed"]!.GetValue<bool>()).IsFalse();
		await Assert.That(afterDelete["terms"]!.AsArray().Count).IsEqualTo(0);
		var keptRevision = await mcp.CallToolAsync("resource_body", Request(("resource", "contextTerm"), ("term", "Order"), ("revision", 2)));
		await Assert.That(keptRevision["content"]![1]!["text"]!.GetValue<string>()).IsEqualTo("A customer purchase.");
	}

	[Test]
	public async Task The_context_list_returns_every_glossary_across_pages_in_key_order_and_refuses_one_that_exceeds_the_budget()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-context-pages");
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();
		var title = new string('t', 1500);
		const int count = 40;
		for (var index = 0; index < count; index++)
		{
			var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", $"Owner {index}", "--json"))!["reference"]!.GetValue<string>();
			var created = await mcp.CallToolAsync("resource_create", Request(("resource", "context"), ("scopeRef", initiative), ("title", $"{title} {index}"), ("summary", "Summary.")));
			await Assert.That(created["isError"]).IsNull();
		}

		var pages = new List<JsonNode>();
		string? continuation = null;
		do
		{
			var page = await mcp.CallToolAsync("resource_list", Request(("resource", "context"), ("continuation", continuation)));
			await Assert.That(page["isError"]).IsNull();
			await Assert.That(page["content"]![0]!["text"]!.GetValue<string>().Length).IsLessThanOrEqualTo(65536);
			pages.Add(page["structuredContent"]!);
			continuation = page["structuredContent"]!["nextContinuation"]?.GetValue<string>();
		}
		while (continuation is not null);

		var keys = pages.SelectMany(page => page["contexts"]!.AsArray()).Select(item => item!["context"]!["key"]!.GetValue<string>()).ToList();
		await Assert.That(pages.Count).IsGreaterThan(1);
		// The shared glossary of the project is listed too.
		await Assert.That(keys.Count).IsEqualTo(count + 1);
		await Assert.That(keys.Distinct().Count()).IsEqualTo(count + 1);
		await Assert.That(keys.SequenceEqual(keys.Order(StringComparer.Ordinal))).IsTrue();
		await Assert.That(pages[0]["contexts"]!.AsArray().Count).IsLessThan(count + 1);
		await Assert.That(pages[^1]["nextContinuation"]).IsNull();

		var firstContinuation = pages[0]["nextContinuation"]!.GetValue<string>();
		var changedRequest = await mcp.CallToolAsync("resource_list", Request(("resource", "context"), ("view", "directory"), ("continuation", firstContinuation)));
		await Assert.That(changedRequest["isError"]!.GetValue<bool>()).IsTrue();

		var hugeOwner = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Huge owner", "--json"))!["reference"]!.GetValue<string>();
		await mcp.CallToolAsync("resource_create", Request(("resource", "context"), ("scopeRef", hugeOwner), ("title", new string('h', 70000)), ("summary", "Summary.")));
		string? token = null;
		string? error = null;
		do
		{
			var page = await mcp.CallToolAsync("resource_list", Request(("resource", "context"), ("continuation", token)));
			if (page["isError"]?.GetValue<bool>() == true)
			{
				error = page["content"]![0]!["text"]!.GetValue<string>();
				break;
			}

			token = page["structuredContent"]!["nextContinuation"]?.GetValue<string>();
		}
		while (token is not null);

		await Assert.That(error).IsEqualTo("Context summary exceeds the 65536-byte response budget. No page was returned. Use agent-logbook context list --json for complete details.");
	}

	[Test]
	public async Task The_plan_tools_preview_confirm_only_the_exact_snapshot_and_link_an_entry()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-plans");
		File.WriteAllText(Path.Combine(workspace, "body.md"), "Use PostgreSQL.\n");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		var issue = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Linked", "--parent", initiative, "--json"))!["reference"]!.GetValue<string>();
		var plan = JsonNode.Parse(RunCli(workspace, shipyard, "create", "plan", "--title", "Plan", "--parent", initiative, "--json"))!["reference"]!.GetValue<string>();
		var entry = JsonNode.Parse(RunCli(workspace, shipyard, "plan-entry", "add", plan, "--role", "decision", "--body-file", "body.md", "--json"))!["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var preview = await mcp.CallToolAsync("plan_preview", Arguments(("planId", plan)));
		var digest = preview["structuredContent"]!["plan"]!["snapshotDigest"]!.GetValue<string>();
		await Assert.That(preview["content"]![0]!["text"]!.GetValue<string>()).Contains($"Snapshot digest: {digest}");
		await Assert.That(preview["structuredContent"]!["plan"]!["hasActiveQuestions"]!.GetValue<bool>()).IsFalse();

		var linked = Text(await mcp.CallToolAsync("plan_entry_entity_link", Arguments(("entryId", entry), ("targetId", issue))));
		File.WriteAllText(Path.Combine(workspace, "second.md"), "Use SQLite.\n");
		RunCli(workspace, shipyard, "plan-entry", "edit", plan, entry, "--body-file", "second.md", "--json");
		var stale = await mcp.CallToolAsync("plan_confirm", Arguments(("planId", plan), ("snapshotDigest", digest)));
		var fresh = await mcp.CallToolAsync("plan_preview", Arguments(("planId", plan)));
		var freshDigest = fresh["structuredContent"]!["plan"]!["snapshotDigest"]!.GetValue<string>();
		var confirmed = Text(await mcp.CallToolAsync("plan_confirm", Arguments(("planId", plan), ("snapshotDigest", freshDigest))));
		var unlinked = Text(await mcp.CallToolAsync("plan_entry_entity_unlink", Arguments(("entryId", entry), ("targetId", issue))));
		var badDigest = await mcp.CallToolAsync("plan_confirm", Arguments(("planId", plan), ("snapshotDigest", "NOT-A-DIGEST")));

		await Assert.That(linked["created"]!.GetValue<bool>()).IsTrue();
		await Assert.That(freshDigest).IsNotEqualTo(digest);
		await Assert.That(stale["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stale["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Plan snapshot is stale");
		await Assert.That(confirmed["confirmed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(unlinked["removed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(badDigest["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_issue_breakdown_tools_keep_the_schema_order_approve_the_exact_digest_and_create_the_graph()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-breakdowns");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();
		var issues = new JsonArray(
			new JsonObject
			{
				["title"] = "First",
				["key"] = "first",
				["relationReferences"] = new JsonArray(),
				["acceptanceCriteria"] = new JsonArray("Criterion."),
				["workMode"] = "AFK",
				["scope"] = new JsonArray("Scope."),
				["outcome"] = "Outcome.",
				["ignored"] = "dropped",
			});

		var created = await mcp.CallToolAsync("issue_breakdown_create", Arguments(("targetId", initiative), ("issues", issues)));
		var draft = created["structuredContent"]!["draft"]!;
		var draftId = draft["id"]!.GetValue<string>();
		var digest = draft["snapshotDigest"]!.GetValue<string>();
		var preview = await mcp.CallToolAsync("issue_breakdown_preview", Arguments(("draftId", draftId)));
		var stale = Text(await mcp.CallToolAsync("issue_breakdown_approve", Arguments(("draftId", draftId), ("snapshotDigest", new string('0', 64)))));
		var approved = Text(await mcp.CallToolAsync("issue_breakdown_approve", Arguments(("draftId", draftId), ("snapshotDigest", digest))));
		var bad = await mcp.CallToolAsync("issue_breakdown_approve", Arguments(("draftId", draftId), ("snapshotDigest", "NOT-A-DIGEST")));
		var invalid = await mcp.CallToolAsync("issue_breakdown_create", Arguments(("targetId", initiative), ("issues", new JsonArray(new JsonObject { ["key"] = "x" }))));

		await Assert.That(string.Join(",", draft["issues"]![0]!.AsObject().Select(pair => pair.Key))).IsEqualTo("key,title,outcome,scope,workMode,acceptanceCriteria,relationReferences");
		await Assert.That(preview["content"]![0]!["text"]!.GetValue<string>()).Contains($"Snapshot digest: {digest}").And.Contains("## 1. First");
		await Assert.That(stale["status"]!.GetValue<string>()).IsEqualTo("stale");
		await Assert.That(approved["createdIssueReferences"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(bad["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(invalid["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_issue_breakdown_resource_shows_a_draft_by_ID_or_the_latest_draft_of_a_target_without_the_issue_list()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-breakdown-show");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();
		var issues = new JsonArray(new JsonObject
		{
			["key"] = "first",
			["title"] = "First",
			["outcome"] = "Outcome.",
			["scope"] = new JsonArray("Scope."),
			["workMode"] = "AFK",
			["acceptanceCriteria"] = new JsonArray("Criterion."),
			["relationReferences"] = new JsonArray(),
		});
		var created = await mcp.CallToolAsync("issue_breakdown_create", Arguments(("targetId", initiative), ("issues", issues)));
		var draftId = created["structuredContent"]!["draft"]!["id"]!.GetValue<string>();

		var show = Text(await mcp.CallToolAsync("resource_show", Request(("resource", "issueBreakdown"), ("action", "show"), ("draftId", draftId))));
		var latest = Text(await mcp.CallToolAsync("resource_show", Request(("resource", "issueBreakdown"), ("action", "latest"), ("targetId", initiative))));
		var missingDraft = await mcp.CallToolAsync("resource_show", Request(("resource", "issueBreakdown"), ("action", "show")));
		var wrongField = await mcp.CallToolAsync("resource_show", Request(("resource", "issueBreakdown"), ("action", "latest"), ("draftId", draftId)));
		var noAction = await mcp.CallToolAsync("resource_show", Request(("resource", "issueBreakdown"), ("draftId", draftId)));
		var unknownDraft = await mcp.CallToolAsync("resource_show", Request(("resource", "issueBreakdown"), ("action", "show"), ("draftId", "NOSUCH")));
		var entityWithDraftField = await mcp.CallToolAsync("resource_show", Request(("resource", "entity"), ("reference", initiative), ("draftId", draftId)));
		await Assert.That(entityWithDraftField["isError"]!.GetValue<bool>()).IsTrue();

		await Assert.That(show.ToJsonString()).IsEqualTo(latest.ToJsonString());
		await Assert.That(show["draft"]!["id"]!.GetValue<string>()).IsEqualTo(draftId);
		await Assert.That(show["draft"]!["status"]!.GetValue<string>()).IsEqualTo("active");
		await Assert.That(show["draft"]!.AsObject().ContainsKey("issues")).IsFalse();
		await Assert.That(show["reads"]!["details"]!["arguments"]!.ToJsonString()).IsEqualTo($"[\"issue-breakdown\",\"show\",\"{draftId}\",\"--json\"]");
		await Assert.That(missingDraft["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(wrongField["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(noAction["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(unknownDraft["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_orphan_list_returns_summaries_in_ID_order_filters_by_kind_and_refuses_other_resources_and_a_bad_continuation()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-orphans");
		var first = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Loose one", "--json"))!["id"]!.GetValue<string>();
		var second = JsonNode.Parse(RunCli(workspace, shipyard, "create", "issue", "--title", "Loose two", "--json"))!["id"]!.GetValue<string>();
		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var all = await mcp.CallToolAsync("resource_list", new JsonObject { ["request"] = new JsonObject { ["resource"] = "orphanEntity" } });
		var onlyAdrs = await mcp.CallToolAsync("resource_list", new JsonObject { ["request"] = new JsonObject { ["resource"] = "orphanEntity", ["kind"] = "adr" } });
		var other = await mcp.CallToolAsync("resource_list", new JsonObject { ["request"] = new JsonObject { ["resource"] = "tenant" } });
		var badContinuation = await mcp.CallToolAsync("resource_list", new JsonObject { ["request"] = new JsonObject { ["resource"] = "orphanEntity", ["continuation"] = "not-a-token" } });

		var entities = all["structuredContent"]!["entities"]!.AsArray();
		await Assert.That(string.Join(",", entities.Select(entity => entity!["id"]!.GetValue<string>()))).IsEqualTo(string.Join(",", new[] { first, second }.Order(StringComparer.Ordinal)));
		await Assert.That(entities[0]!["reads"]!["details"]!["command"]!.GetValue<string>()).IsEqualTo("agent-logbook");
		await Assert.That(entities[0]!.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(all["structuredContent"]!["nextContinuation"]).IsNull();
		await Assert.That(onlyAdrs["structuredContent"]!["entities"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(other["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(other["content"]![0]!["text"]!.GetValue<string>()).Contains("orphanEntity");
		await Assert.That(badContinuation["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_plan_entry_reads_show_list_and_page_the_entries_and_their_revisions_without_bodies()
	{
		var shipyard = ServeProcess.NewShipyardHome();
		await using var host = ServeProcess.Start(shipyard, await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await host.WaitForDiscoveryAsync()).IsNotNull();
		var workspace = NewWorkspace("mcp-plan-reads");
		File.WriteAllText(Path.Combine(workspace, "body.md"), "Use PostgreSQL.\n");
		File.WriteAllText(Path.Combine(workspace, "second.md"), "Use SQLite.\n");
		var initiative = JsonNode.Parse(RunCli(workspace, shipyard, "create", "initiative", "--title", "Owner", "--json"))!["reference"]!.GetValue<string>();
		var plan = JsonNode.Parse(RunCli(workspace, shipyard, "create", "plan", "--title", "Plan", "--parent", initiative, "--json"))!["reference"]!.GetValue<string>();
		var entry = JsonNode.Parse(RunCli(workspace, shipyard, "plan-entry", "add", plan, "--role", "decision", "--body-file", "body.md", "--json"))!["reference"]!.GetValue<string>();
		RunCli(workspace, shipyard, "plan-entry", "edit", plan, entry, "--body-file", "second.md", "--json");
		for (var index = 0; index < 90; index++)
		{
			RunCli(workspace, shipyard, "plan-entry", "add", plan, "--role", "consideration", "--body-file", "body.md", "--json");
		}

		await using var mcp = McpProcess.Start(workspace, shipyard, []);
		await mcp.InitializeAsync();

		var summary = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("entryId", entry)));
		var details = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("view", "details"), ("entryId", entry)));
		var firstRevision = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("view", "details"), ("entryId", entry), ("revision", 1)));
		var missingRevision = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("view", "details"), ("entryId", entry), ("revision", 9)));
		var offsetWithoutHash = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("view", "details"), ("entryId", entry), ("offset", 5)));
		var wrongHash = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("view", "details"), ("entryId", entry), ("documentHash", new string('a', 64))));
		var summaryWithOffset = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("entryId", entry), ("offset", 1)));
		var missingEntry = await mcp.CallToolAsync("resource_show", Request(("resource", "planEntry"), ("entryId", "PLAN_ENTRY_NOSUCH")));
		var history = await mcp.CallToolAsync("resource_history", Request(("resource", "planEntry"), ("action", "list"), ("entryId", entry)));
		var historyNeedsList = await mcp.CallToolAsync("resource_history", Request(("resource", "planEntry"), ("action", "revision"), ("entryId", entry)));
		var entityRevisionNeedsId = await mcp.CallToolAsync("resource_history", Request(("resource", "entity"), ("action", "revision"), ("revision", 1)));
		var firstPage = await mcp.CallToolAsync("resource_list", Request(("resource", "planEntry"), ("planId", plan)));
		var continuation = firstPage["structuredContent"]!["nextContinuation"]!.GetValue<string>();
		var pages = new List<JsonNode> { firstPage };
		for (var next = continuation; next is not null;)
		{
			var page = await mcp.CallToolAsync("resource_list", Request(("resource", "planEntry"), ("planId", plan), ("continuation", next)));
			pages.Add(page);
			next = page["structuredContent"]!["nextContinuation"]?.GetValue<string>();
		}

		var otherRequest = await mcp.CallToolAsync("resource_list", Request(("resource", "planEntry"), ("planId", initiative), ("continuation", continuation)));
		var noPlan = await mcp.CallToolAsync("resource_list", Request(("resource", "planEntry")));
		var kindOnPlanList = await mcp.CallToolAsync("resource_list", Request(("resource", "planEntry"), ("planId", plan), ("kind", "issue")));
		var planOnOrphanList = await mcp.CallToolAsync("resource_list", Request(("resource", "orphanEntity"), ("planId", plan)));

		var shown = summary["structuredContent"]!["entry"]!;
		await Assert.That(shown["reference"]!.GetValue<string>()).IsEqualTo(entry);
		await Assert.That(shown["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(shown.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(summary["structuredContent"]!["reads"]!["body"]!["arguments"]!["request"]!["revision"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(summary["structuredContent"]!["reads"]!["details"]!["arguments"]!["request"]!["view"]!.GetValue<string>()).IsEqualTo("details");

		var detailMeta = JsonNode.Parse(details["content"]![0]!["text"]!.GetValue<string>())!;
		var detailText = JsonNode.Parse(details["content"]![1]!["text"]!.GetValue<string>())!;
		await Assert.That(detailMeta["reference"]!.GetValue<string>()).IsEqualTo(entry);
		await Assert.That(detailMeta["format"]!.GetValue<string>()).IsEqualTo("json");
		await Assert.That(detailMeta["nextOffset"]).IsNull();
		await Assert.That(detailMeta["documentHash"]!.GetValue<string>().Length).IsEqualTo(64);
		await Assert.That(detailText["role"]!.GetValue<string>()).IsEqualTo("decision");
		await Assert.That(detailText["referencedEntityIds"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(detailText.AsObject().ContainsKey("body")).IsFalse();
		var firstText = JsonNode.Parse(firstRevision["content"]![1]!["text"]!.GetValue<string>())!;
		await Assert.That(firstText["targetRevision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(firstText["revision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(firstText["planId"]!.GetValue<string>()).IsEqualTo(detailText["planId"]!.GetValue<string>());
		await Assert.That(firstText.AsObject().ContainsKey("headRevision")).IsFalse();
		await Assert.That(firstText.AsObject().ContainsKey("body")).IsFalse();
		foreach (var refused in new[] { missingRevision, offsetWithoutHash, wrongHash, summaryWithOffset, missingEntry, historyNeedsList, entityRevisionNeedsId, noPlan, kindOnPlanList, planOnOrphanList, otherRequest })
		{
			await Assert.That(refused["isError"]!.GetValue<bool>()).IsTrue();
		}

		await Assert.That(missingRevision["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Plan-entry revision 9 is unavailable.");
		await Assert.That(offsetWithoutHash["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Continuation requires documentHash.");
		await Assert.That(wrongHash["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Document changed or documentHash belongs to another source.");

		var revisions = history["structuredContent"]!["history"]!.AsArray();
		await Assert.That(string.Join(",", revisions.Select(revision => revision!["targetRevision"]!.GetValue<int>()))).IsEqualTo("1,2");
		await Assert.That(revisions[0]!.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(revisions[0]!["reads"]!["body"]!["arguments"]!["request"]!["revision"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(history["structuredContent"]!["nextContinuation"]).IsNull();

		var firstEntries = firstPage["structuredContent"]!["entries"]!.AsArray();
		var ids = pages.SelectMany(page => page["structuredContent"]!["entries"]!.AsArray()).Select(item => item!["id"]!.GetValue<string>()).ToList();
		await Assert.That(ids.Count).IsEqualTo(91);
		await Assert.That(ids.SequenceEqual(ids.Order(StringComparer.Ordinal))).IsTrue();
		await Assert.That(ids.Distinct().Count()).IsEqualTo(91);
		await Assert.That(firstEntries.Count).IsLessThan(91);
		await Assert.That(pages.Count).IsGreaterThan(1);
		await Assert.That(firstEntries[0]!.AsObject().ContainsKey("body")).IsFalse();
	}

	[Test]
	public async Task A_text_document_is_cut_into_parts_that_fit_the_budget_and_join_to_the_whole_without_splitting_a_surrogate_pair()
	{
		var body = string.Concat(Enumerable.Repeat("ab\U0001F600å", 40000));
		var metadata = new JsonObject { ["reference"] = "R", ["revision"] = 1, ["format"] = "json" };
		var joined = new System.Text.StringBuilder();
		var offset = 0;
		var parts = 0;
		string? hash = null;
		while (true)
		{
			var part = AgentLogbookTools.FormatMarkdownParts(body, metadata, "h", "resource_show", offset, hash);
			var meta = JsonNode.Parse(((ModelContextProtocol.Protocol.TextContentBlock)part.Content[0]).Text)!;
			joined.Append(((ModelContextProtocol.Protocol.TextContentBlock)part.Content[1]).Text);
			parts++;
			hash = meta["documentHash"]!.GetValue<string>();
			if (meta["nextOffset"] is not { } next)
			{
				break;
			}

			offset = next.GetValue<int>();
		}

		await Assert.That(parts).IsGreaterThan(1);
		await Assert.That(joined.ToString()).IsEqualTo(body);
		await Assert.That(() => AgentLogbookTools.FormatMarkdownParts("a\U0001F600", metadata, "h", "resource_show", 2, "h")).Throws<InvalidOperationException>();
		await Assert.That(() => AgentLogbookTools.FormatMarkdownParts("abc", metadata, "h", "resource_show", 3, "h")).Throws<InvalidOperationException>();
	}

	private static string RunCli(string workspace, string shipyardHome, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, name => name == ShipyardLogbookFolder.HomeVariable ? shipyardHome : null);
		return exit == 0 ? stdout.ToString() : throw new InvalidOperationException($"The command exited with {exit}: {stderr}");
	}
}
