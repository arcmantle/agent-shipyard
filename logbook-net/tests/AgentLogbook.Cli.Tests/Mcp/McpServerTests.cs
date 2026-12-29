using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Mcp;
using AgentLogbook.Storage;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests.Mcp;

/// <summary>
/// The installed <c>alog --mcp</c> command as an MCP host runs it: a real process on standard input and output, over a host with
/// fixed store answers. The tests check tool arguments, refusals and output text. The data rules are in the storage tests.
/// </summary>
public class McpServerTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-mcp-").FullName, name);
		Directory.CreateDirectory(root);
		return root;
	}

	/// <summary>A new Shipyard home whose project map has the given projects.</summary>
	private static string MapHome(params (string Project, string Folder)[] projects)
	{
		var home = Directory.CreateTempSubdirectory("logbook-mcp-home-").FullName;
		var map = AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver.OpenMap(name => name == "AGENT_SHIPYARD_HOME" ? home : null);
		foreach (var (project, folder) in projects)
		{
			map.Add(project, folder);
		}

		return home;
	}

	/// <summary>A path without the macOS <c>/private</c> prefix that a process working directory reports for a temporary folder.</summary>
	private static string SamePath(string path) => Path.GetFullPath(path).Replace("/private/var/", "/var/", StringComparison.Ordinal);

	private static JsonNode Text(JsonNode result) => JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!;

	[Test]
	public async Task The_server_reports_its_info_and_lists_only_the_implemented_tools()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("info"), ServeProcess.NewShipyardHome(), ["--no-code-mode"]);

		var initialized = await mcp.InitializeAsync();
		var tools = (await mcp.RequestAsync("tools/list", new JsonObject()))["result"]!["tools"]!.AsArray();

		await Assert.That(initialized["serverInfo"]!["name"]!.GetValue<string>()).IsEqualTo("agent-logbook");
		await Assert.That(initialized["serverInfo"]!["version"]!.GetValue<string>()).IsEqualTo(CliApp.Version);
		await Assert.That(tools.Select(tool => tool!["name"]!.GetValue<string>()).ToArray()).IsEquivalentTo(["instruction_retrieve", "instruction_inspect", "instruction_update", "instruction_reset", "project_identity", "resource_show", "resource_list", "resource_create", "resource_body", "resource_edit", "entity_archive", "resource_delete", "entity_move", "entity_status", "resource_history", "entity_restore_inspect", "entity_restore", "entity_next_work", "relation_link", "relation_unlink", "relation_query", "initiative_bundle", "plan_preview", "plan_confirm", "plan_entry_entity_link", "plan_entry_entity_unlink", "context_search", "context_conflicts", "context_term_define", "issue_breakdown_create", "issue_breakdown_preview", "issue_breakdown_approve", "tenant_rename", "body_backfill_inspect", "body_backfill", "orchestration_run", "orchestration_read", "asana_link", "asana_relink", "asana_show", "asana_unlink", "asana_preview", "asana_push", "project_group_list", "project_group_create", "project_group_edit", "project_group_delete", "project_group_assign", "project_group_unassign"]);
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "resource_show")!["annotations"]!["readOnlyHint"]!.GetValue<bool>()).IsTrue();
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "orchestration_read")!["annotations"]!["readOnlyHint"]!.GetValue<bool>()).IsTrue();
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "project_identity")!["inputSchema"]!["properties"]!.AsObject().Count).IsEqualTo(0);
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "plan_preview")!.AsObject().ContainsKey("_meta")).IsFalse();
		await Assert.That(tools.Single(tool => tool!["name"]!.GetValue<string>() == "issue_breakdown_preview")!.AsObject().ContainsKey("_meta")).IsFalse();
		await Assert.That(initialized["capabilities"]!.AsObject().ContainsKey("resources")).IsFalse();
		var statusEnum = tools.Single(tool => tool!["name"]!.GetValue<string>() == "entity_status")!["inputSchema"]!["properties"]!["status"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
		await Assert.That(statusEnum).Contains("in-progress").And.Contains("done").And.Contains("todo");
		await Assert.That(mcp.Error).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task Code_mode_starts_cleanly_and_separates_its_tool_surface_from_classic_tools()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("code-mode"), ServeProcess.NewShipyardHome(), []);

		var initialized = await mcp.InitializeAsync();
		var tools = (await mcp.RequestAsync("tools/list", new JsonObject()))["result"]!["tools"]!.AsArray();

		await Assert.That(initialized["serverInfo"]!["name"]!.GetValue<string>()).IsEqualTo("agent-logbook");
		await Assert.That(initialized["serverInfo"]!["version"]!.GetValue<string>()).IsEqualTo(CliApp.Version);
		await Assert.That(initialized["capabilities"]!.AsObject().ContainsKey("resources")).IsFalse();
		await Assert.That(tools.Select(tool => tool!["name"]!.GetValue<string>()).ToArray()).IsEquivalentTo(["search_api", "run_code_read", "run_code_write"]);
		var searchApi = tools.Single(tool => tool!["name"]!.GetValue<string>() == "search_api")!;
		await Assert.That(searchApi["annotations"]!["readOnlyHint"]!.GetValue<bool>()).IsTrue();
		var properties = searchApi["inputSchema"]!["properties"]!.AsObject();
		await Assert.That(properties.ContainsKey("query")).IsTrue();
		await Assert.That(properties.ContainsKey("namespace")).IsTrue();
		await Assert.That(properties.ContainsKey("mode")).IsTrue();

		var runCodeRead = tools.Single(tool => tool!["name"]!.GetValue<string>() == "run_code_read")!;
		await Assert.That(runCodeRead["annotations"]!["readOnlyHint"]!.GetValue<bool>()).IsTrue();
		await Assert.That(runCodeRead["description"]!.GetValue<string>()).Contains("registered project map alias or folder path");
		var runReadProps = runCodeRead["inputSchema"]!["properties"]!.AsObject();
		await Assert.That(runReadProps.ContainsKey("project")).IsTrue();
		await Assert.That(runReadProps.ContainsKey("code")).IsTrue();
		await Assert.That(runReadProps.ContainsKey("timeoutMs")).IsTrue();
		var runReadRequired = runCodeRead["inputSchema"]!["required"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
		await Assert.That(runReadRequired).Contains("project").And.Contains("code");

		var runCodeWrite = tools.Single(tool => tool!["name"]!.GetValue<string>() == "run_code_write")!;
		await Assert.That(runCodeWrite["annotations"]!["readOnlyHint"]!.GetValue<bool>()).IsFalse();
		await Assert.That(runCodeWrite["description"]!.GetValue<string>()).Contains("registered project map alias or folder path");
		var runWriteProps = runCodeWrite["inputSchema"]!["properties"]!.AsObject();
		await Assert.That(runWriteProps.ContainsKey("project")).IsTrue();
		await Assert.That(runWriteProps.ContainsKey("code")).IsTrue();
		await Assert.That(runWriteProps.ContainsKey("timeoutMs")).IsTrue();
		var runWriteRequired = runCodeWrite["inputSchema"]!["required"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
		await Assert.That(runWriteRequired).Contains("project").And.Contains("code");
		await Assert.That(await mcp.CloseInputAndWaitAsync()).IsEqualTo(0);
		await Assert.That(mcp.Error).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task Code_mode_and_alog_tool_share_identical_JSON_contracts_while_MCP_modes_stay_isolated()
	{
		var issue = Fixtures.Record("issue", "Parity Issue", status: "todo", serial: 1, body: "Parity body.");
		var updatedIssue = issue with { Status = "in-progress", Revision = 2 };
		var stores = StoresWith(issue);
		stores.EntityScript.On(nameof(IEntityStore.UpdateStatusAsync), _ => new StatusUpdateResult(updatedIssue.ToSummary(), "todo"));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("code-mode-parity");
		Func<string, string?> cliEnvironment = name => host.Environment(name) ?? (name is "PATH" or "PATHEXT" ? Environment.GetEnvironmentVariable(name) : null);

		await using var codeModeMcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await codeModeMcp.InitializeAsync();
		await using var classicMcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await classicMcp.InitializeAsync();

		var classicUnderCodeMode = await codeModeMcp.RequestAsync("tools/call", new JsonObject
		{
			["name"] = "resource_show",
			["arguments"] = new JsonObject(),
		});
		var codeModeUnderClassic = await classicMcp.RequestAsync("tools/call", new JsonObject
		{
			["name"] = "search_api",
			["arguments"] = new JsonObject(),
		});

		await Assert.That(classicUnderCodeMode["error"] is not null || classicUnderCodeMode["result"]?["isError"]?.GetValue<bool>() == true).IsTrue();
		await Assert.That(codeModeUnderClassic["error"] is not null || codeModeUnderClassic["result"]?["isError"]?.GetValue<bool>() == true).IsTrue();

		var mcpSearch = Text(await codeModeMcp.CallToolAsync("search_api", new JsonObject { ["namespace"] = "entities", ["mode"] = "read" }));
		var cliSearchOut = new StringWriter();
		var cliSearchExit = await CliApp.RunAsync(
			["tool", "search_api", """{"namespace":"entities","mode":"read"}"""],
			cliSearchOut,
			new StringWriter(),
			CancellationToken.None,
			workspace,
			cliEnvironment,
			new StringReader(""));

		await Assert.That(cliSearchExit).IsEqualTo(0);
		await Assert.That(JsonNode.Parse(cliSearchOut.ToString())!.ToJsonString()).IsEqualTo(mcpSearch.ToJsonString());

		var readCode = $$"""const r = await logbook.entities.show({ reference: "{{issue.Reference}}" }); return { ref: r.entity.reference, title: r.entity.title };""";
		var mcpRead = Text(await codeModeMcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = readCode }));
		var cliReadOut = new StringWriter();
		var cliReadExit = await CliApp.RunAsync(
			["tool", "run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = readCode }.ToJsonString()],
			cliReadOut,
			new StringWriter(),
			CancellationToken.None,
			workspace,
			cliEnvironment,
			new StringReader(""));

		await Assert.That(cliReadExit).IsEqualTo(0);
		var cliRead = JsonNode.Parse(cliReadOut.ToString())!;
		await Assert.That(cliRead["ok"]!.GetValue<bool>()).IsEqualTo(mcpRead["ok"]!.GetValue<bool>());
		await Assert.That(cliRead["value"]!.ToJsonString()).IsEqualTo(mcpRead["value"]!.ToJsonString());
		await Assert.That(cliRead["calls"]![0]!["operation"]!.GetValue<string>())
			.IsEqualTo(mcpRead["calls"]![0]!["operation"]!.GetValue<string>());

		var writeCode = $$"""const u = await logbook.entities.status({ entityId: "{{issue.Reference}}", status: "in-progress" }); return u.entity.status;""";
		var mcpWrite = Text(await codeModeMcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = writeCode }));
		var cliWriteOut = new StringWriter();
		var cliWriteExit = await CliApp.RunAsync(
			["tool", "run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = writeCode }.ToJsonString()],
			cliWriteOut,
			new StringWriter(),
			CancellationToken.None,
			workspace,
			cliEnvironment,
			new StringReader(""));

		await Assert.That(cliWriteExit).IsEqualTo(0);
		var cliWrite = JsonNode.Parse(cliWriteOut.ToString())!;
		await Assert.That(cliWrite["ok"]!.GetValue<bool>()).IsEqualTo(mcpWrite["ok"]!.GetValue<bool>());
		await Assert.That(cliWrite["value"]!.ToJsonString()).IsEqualTo(mcpWrite["value"]!.ToJsonString());
		await Assert.That(cliWrite["calls"]![0]!["operation"]!.GetValue<string>())
			.IsEqualTo(mcpWrite["calls"]![0]!["operation"]!.GetValue<string>());
	}

	[Test]
	public async Task The_server_warns_on_standard_error_when_the_plugin_version_differs_and_does_not_change_the_plugin_folder()
	{
		var home = Directory.CreateTempSubdirectory("logbook-mcp-home-").FullName;
		var plugin = Path.Combine(home, "logbook", "plugin");
		AgentLogbook.Instructions.PluginInstaller.Install(AgentLogbook.Instructions.PluginPackage.Create("0.0.1-old"), plugin);
		var manifest = Path.Combine(plugin, "plugin.json");
		var before = File.ReadAllText(manifest);
		await using var mcp = McpProcess.Start(NewWorkspace("version-warning"), home, ["--no-code-mode"]);

		await mcp.InitializeAsync();

		await Assert.That(mcp.Error).Contains("warning:").And.Contains("version 0.0.1-old").And.Contains($"tool has version {CliApp.Version}");
		await Assert.That(File.ReadAllText(manifest)).IsEqualTo(before);
	}

	[Test]
	public async Task Project_identity_uses_the_folder_of_the_process_when_the_host_offers_no_root()
	{
		var workspace = NewWorkspace("fallback-folder");
		var home = MapHome(("fallback-folder", workspace));
		await using var mcp = McpProcess.Start(workspace, home, ["--no-code-mode"]);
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
		var home = MapHome(("from-the-root", other));
		await using var mcp = McpProcess.Start(
			NewWorkspace("process-folder"),
			home,
			["--no-code-mode"],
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
	[Arguments("CLAUDE_PROJECT_DIR")]
	[Arguments("COPILOT_SESSION_CWD")]
	public async Task A_host_that_sends_no_root_but_names_its_folder_in_the_environment_decides_before_the_process_folder(string variable)
	{
		var sessionFolder = NewWorkspace("session-folder");
		var processFolder = NewWorkspace("plugin-like-folder");
		var home = MapHome(("from-the-host", sessionFolder));
		await using var mcp = McpProcess.Start(processFolder, home, ["--no-code-mode"], null, null, (variable, sessionFolder));
		await mcp.InitializeAsync();

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("from-the-host");
		await Assert.That(SamePath(identity["workspaceRoot"]!.GetValue<string>())).IsEqualTo(SamePath(sessionFolder));
	}

	[Test]
	public async Task The_first_root_that_has_a_project_decides_when_an_earlier_root_has_none()
	{
		// Antigravity started from the home folder lists the home folder first and the added folders after it.
		var home = NewWorkspace("home-like-folder");
		var added = NewWorkspace("added-folder");
		var mapHome = MapHome(("added-project", added));
		await using var mcp = McpProcess.Start(
			home,
			mapHome,
			["--no-code-mode"],
			method => method == "roots/list"
				? new JsonObject { ["roots"] = new JsonArray(
					new JsonObject { ["uri"] = new Uri(home).AbsoluteUri },
					new JsonObject { ["uri"] = new Uri(added).AbsoluteUri }) }
				: null);
		await mcp.InitializeAsync(withRoots: true);

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("added-project");
		await Assert.That(SamePath(identity["workspaceRoot"]!.GetValue<string>())).IsEqualTo(SamePath(added));
	}

	[Test]
	public async Task When_no_root_has_a_project_the_error_lists_every_folder_so_the_user_can_choose()
	{
		var first = NewWorkspace("first-without-project");
		var second = NewWorkspace("second-without-project");
		var third = NewWorkspace("blocked-root");
		var home = MapHome(("elsewhere", NewWorkspace("elsewhere-folder")));
		AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver.OpenMap(name => name == "AGENT_SHIPYARD_HOME" ? home : null).Block(third);
		await using var mcp = McpProcess.Start(
			NewWorkspace("process-folder"),
			home,
			["--no-code-mode"],
			method => method == "roots/list"
				? new JsonObject { ["roots"] = new JsonArray(
					new JsonObject { ["uri"] = new Uri(first).AbsoluteUri },
					new JsonObject { ["uri"] = new Uri(second).AbsoluteUri },
					new JsonObject { ["uri"] = new Uri(third).AbsoluteUri }) }
				: null);
		await mcp.InitializeAsync(withRoots: true);

		var identity = await mcp.CallToolAsync("project_identity", new JsonObject());

		await Assert.That(identity["isError"]!.GetValue<bool>()).IsTrue();
		var message = identity["content"]![0]!["text"]!.GetValue<string>().Replace("/private/var/", "/var/", StringComparison.Ordinal);
		await Assert.That(message).Contains(SamePath(first)).And.Contains(SamePath(second)).And.Contains(SamePath(third) + " (blocked")
			.And.Contains("Ask the user which of these folders belongs to which project").And.DoesNotContain("process-folder");
	}

	[Test]
	public async Task The_tool_command_uses_the_working_folder_and_not_the_session_folder_of_the_host()
	{
		var working = NewWorkspace("working-folder");
		var session = NewWorkspace("session-folder-of-the-host");
		var home = MapHome(("from-working-folder", working), ("from-session-folder", session));
		var stdout = new StringWriter();

		var exit = await CliApp.RunAsync(
			["tool", "project_identity", "{}"], stdout, new StringWriter(), CancellationToken.None, working,
			name => name switch { "AGENT_SHIPYARD_HOME" => home, "CLAUDE_PROJECT_DIR" => session, _ => null }, new StringReader(""));

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(stdout.ToString()).Contains("from-working-folder").And.DoesNotContain("from-session-folder");
	}

	[Test]
	public async Task The_project_argument_names_the_project_without_the_map()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("not-in-a-map"), ServeProcess.NewShipyardHome(), ["--no-code-mode", "--project", "Chosen Project"]);
		await mcp.InitializeAsync();

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("Chosen Project");
	}

	[Test]
	public async Task The_project_identity_argument_replaces_the_identity_of_the_workspace()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("ignored-name"), ServeProcess.NewShipyardHome(), ["--no-code-mode", "--project-identity", "Chosen Identity"]);
		await mcp.InitializeAsync();

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("Chosen Identity");
	}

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
	public async Task Resource_show_reads_an_entity_through_the_host_without_its_body()
	{
		var record = Fixtures.Record("initiative", "Shown over MCP", body: "A body that the summary leaves out.");
		await using var host = await FakeLocalHost.StartAsync(StoresWith(record));
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-shown"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_show", OneRead(("resource", "entity"), ("reference", record.Reference)));

		await Assert.That(result["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var shown = Text(result)["results"]![0]!["result"]!;
		var entity = shown["entity"]!.AsObject();
		await Assert.That(entity["reference"]!.GetValue<string>()).IsEqualTo(record.Reference);
		await Assert.That(entity["title"]!.GetValue<string>()).IsEqualTo("Shown over MCP");
		await Assert.That(entity["kind"]!.GetValue<string>()).IsEqualTo("initiative");
		await Assert.That(entity["category"] is null).IsTrue();
		await Assert.That(entity.ContainsKey("body")).IsFalse();
		await Assert.That(entity.ContainsKey("bodySource")).IsFalse();
		var details = shown["reads"]!["details"]!;
		await Assert.That(details["command"]!.GetValue<string>()).IsEqualTo("alog");
		await Assert.That(details["arguments"]!.AsArray().Select(argument => argument!.GetValue<string>()))
			.IsEquivalentTo(["tool", "resource_show", "{\"request\":{\"requests\":[{\"resource\":\"entity\",\"reference\":\"" + record.Reference + "\"}]}}"]);
		await Assert.That(shown["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(result["structuredContent"]!["results"]![0]!["result"]!.ToJsonString()).IsEqualTo(shown.ToJsonString());
	}

	[Test]
	public async Task A_workspace_that_is_not_in_the_project_map_fails_with_a_message_that_tells_the_agent_to_ask_the_user()
	{
		var known = NewWorkspace("known-folder");
		var unknown = NewWorkspace("unknown-folder");
		var home = MapHome(("shipyard", known));
		await using var host = await FakeLocalHost.StartAsync(StoresWith(), home);
		await using var mcp = McpProcess.Start(unknown, home, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var identity = await mcp.CallToolAsync("project_identity", new JsonObject());
		var shown = await mcp.CallToolAsync("resource_show", OneRead(("resource", "entity"), ("reference", "ISS_NOSUCHENTITY")));

		foreach (var result in new[] { identity, shown })
		{
			await Assert.That(result["isError"]!.GetValue<bool>()).IsTrue();
			var message = result == shown ? ReadError(result) : result["content"]![0]!["text"]!.GetValue<string>();
			await Assert.That(message).Contains("is not in a project").And.Contains("Ask the user").And.Contains("alog project add <project>").And.Contains("Do not switch to the alog command line");
		}
	}

	[Test]
	public async Task A_blocked_workspace_fails_and_tells_the_agent_not_to_switch_to_the_command_line()
	{
		var blocked = NewWorkspace("blocked-folder");
		var home = MapHome(("shipyard", NewWorkspace("known-folder")));
		AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver.OpenMap(name => name == "AGENT_SHIPYARD_HOME" ? home : null).Block(blocked);
		await using var mcp = McpProcess.Start(blocked, home, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var identity = await mcp.CallToolAsync("project_identity", new JsonObject());

		await Assert.That(identity["isError"]!.GetValue<bool>()).IsTrue();
		var message = identity["content"]![0]!["text"]!.GetValue<string>();
		await Assert.That(message).Contains("is blocked").And.Contains("Do not switch to the alog command line").And.DoesNotContain("alog project add");
	}

	[Test]
	public async Task A_host_that_does_not_declare_roots_is_not_asked_for_them_and_the_process_folder_decides()
	{
		var other = NewWorkspace("answered-root");
		var processFolder = NewWorkspace("process-folder");
		var home = MapHome(("answered-root", other), ("process-folder", processFolder));
		await using var mcp = McpProcess.Start(
			processFolder,
			home,
			["--no-code-mode"],
			method => method == "roots/list"
				? new JsonObject { ["roots"] = new JsonArray(new JsonObject { ["uri"] = new Uri(other).AbsoluteUri }) }
				: null);
		await mcp.InitializeAsync(withRoots: false);

		var identity = Text(await mcp.CallToolAsync("project_identity", new JsonObject()));

		await Assert.That(identity["projectIdentity"]!.GetValue<string>()).IsEqualTo("process-folder");
	}

	[Test]
	public async Task Resource_show_reports_a_missing_entity_as_a_tool_error()
	{
		await using var host = await FakeLocalHost.StartAsync(StoresWith());
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-missing"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_show", OneRead(("resource", "entity"), ("reference", "ISS_NOSUCHENTITY")));

		await Assert.That(result["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(ReadError(result)).IsEqualTo("Entity not found: ISS_NOSUCHENTITY");
	}

	[Test]
	public async Task Resource_show_reports_that_no_host_runs_and_a_resource_that_is_not_ported()
	{
		await using var mcp = McpProcess.Start(
			NewWorkspace("mcp-no-host"),
			ServeProcess.NewShipyardHome(),
			["--no-code-mode"]);
		await mcp.InitializeAsync();

		var noHost = await mcp.CallToolAsync("resource_show", OneRead(("resource", "entity"), ("reference", "ISS_ANY")));
		var notPorted = await mcp.CallToolAsync("resource_show", OneRead(("resource", "comment")));

		await Assert.That(noHost["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(ReadError(noHost)).StartsWith("No Local API host is running").And.Contains("alog start");
		await Assert.That(notPorted["isError"]!.GetValue<bool>()).IsTrue();
	}


	[Test]
	public async Task A_session_writes_only_protocol_messages_to_standard_output_and_ends_when_the_host_closes_the_input()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("clean-stdout"), ServeProcess.NewShipyardHome(), ["--no-code-mode"]);
		await mcp.InitializeAsync();
		await mcp.CallToolAsync("project_identity", new JsonObject());
		await mcp.CallToolAsync("resource_show", OneRead(("resource", "entity"), ("reference", "ISS_ANY")));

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
		await Assert.That(stderr.ToString()).IsEqualTo("alog: Usage: --mcp [--project <project>] [--code-mode|--no-code-mode]\n".ReplaceLineEndings());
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
		await Assert.That(stderr.ToString()).IsEqualTo("alog: unknown option '--mcp' for schema. Use alog schema --help.\n".ReplaceLineEndings());
	}

	[Test]
	public async Task Launch_arguments_accept_optional_project_identity_and_code_mode()
	{
		await Assert.That(McpLaunch.TryParse([], out var none, out var noneCodeMode, out _)).IsTrue();
		await Assert.That(none).IsNull();
		await Assert.That(noneCodeMode).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--no-code-mode"], out var noCodeModeProject, out var noCodeMode, out _)).IsTrue();
		await Assert.That(noCodeModeProject).IsNull();
		await Assert.That(noCodeMode).IsFalse();

		await Assert.That(McpLaunch.TryParse(["--code-mode"], out var codeModeOnlyProject, out var codeModeOnly, out _)).IsTrue();
		await Assert.That(codeModeOnlyProject).IsNull();
		await Assert.That(codeModeOnly).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--project", "x"], out var project, out var projectCodeMode, out _)).IsTrue();
		await Assert.That(project).IsEqualTo("x");
		await Assert.That(projectCodeMode).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--project-identity", "x"], out var identity, out var identityCodeMode, out _)).IsTrue();
		await Assert.That(identity).IsEqualTo("x");
		await Assert.That(identityCodeMode).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--code-mode", "--project", "x"], out var codeFirstProject, out var codeFirst, out _)).IsTrue();
		await Assert.That(codeFirstProject).IsEqualTo("x");
		await Assert.That(codeFirst).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--project", "x", "--code-mode"], out var projectFirst, out var projectFirstCodeMode, out _)).IsTrue();
		await Assert.That(projectFirst).IsEqualTo("x");
		await Assert.That(projectFirstCodeMode).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--code-mode", "--project-identity", "x"], out var codeFirstIdentity, out var codeFirstIdentityMode, out _)).IsTrue();
		await Assert.That(codeFirstIdentity).IsEqualTo("x");
		await Assert.That(codeFirstIdentityMode).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--project-identity", "x", "--code-mode"], out var identityFirst, out var identityFirstCodeMode, out _)).IsTrue();
		await Assert.That(identityFirst).IsEqualTo("x");
		await Assert.That(identityFirstCodeMode).IsTrue();

		await Assert.That(McpLaunch.TryParse(["--project-identity", ""], out _, out _, out _)).IsFalse();
		await Assert.That(McpLaunch.TryParse(["--code-mode", "--code-mode"], out _, out _, out _)).IsFalse();
		await Assert.That(McpLaunch.TryParse(["--no-code-mode", "--no-code-mode"], out _, out _, out _)).IsFalse();
		await Assert.That(McpLaunch.TryParse(["--code-mode", "--no-code-mode"], out _, out _, out _)).IsFalse();
		await Assert.That(McpLaunch.TryParse(["--project", "x", "--project-identity", "y"], out _, out _, out _)).IsFalse();
		await Assert.That(McpLaunch.TryParse(["--code-mode", "--project"], out var failedProject, out var failedCodeMode, out var missingProjectUsage)).IsFalse();
		await Assert.That(failedProject).IsNull();
		await Assert.That(failedCodeMode).IsFalse();
		await Assert.That(missingProjectUsage).IsEqualTo(McpLaunch.Usage);
		await Assert.That(McpLaunch.TryParse(["x"], out _, out _, out var usage)).IsFalse();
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

	/// <summary>A call of a batch read tool with one read.</summary>
	private static JsonObject OneRead(params (string Name, JsonNode? Value)[] fields) => new() { ["request"] = new JsonObject { ["requests"] = new JsonArray((JsonNode)Arguments(fields)) } };

	/// <summary>The result of the first item of a batch read result.</summary>
	private static JsonNode ReadResult(JsonNode result) => Text(result)["results"]![0]!["result"]!;

	/// <summary>The error of the first item of a batch read result.</summary>
	private static string ReadError(JsonNode result) => Text(result)["results"]![0]!["error"]!.GetValue<string>();

	[Test]
	public async Task Resource_show_of_an_entity_and_resource_list_of_a_Plan_reject_fields_that_the_resource_does_not_take()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-stray"), ServeProcess.NewShipyardHome(), ["--no-code-mode"]);
		await mcp.InitializeAsync();
		(string Name, JsonNode? Value)[] strays = [("scopeRef", "X"), ("term", "X"), ("entryId", "X"), ("view", "summary"), ("revision", 1), ("action", "show"), ("draftId", "X"), ("targetId", "X")];

		foreach (var stray in strays)
		{
			var show = await mcp.CallToolAsync("resource_show", OneRead(("resource", "entity"), ("reference", "ISS_ANY"), stray));
			await Assert.That(show["isError"]!.GetValue<bool>()).IsTrue();
			await Assert.That(ReadError(show)).StartsWith("Invalid resource_show input: an entity needs reference");
		}

		foreach (var stray in new (string Name, JsonNode? Value)[] { ("kind", "issue"), ("view", "list"), ("issueId", "X") })
		{
			var list = await mcp.CallToolAsync("resource_list", OneRead(("resource", "planEntry"), ("planId", "PLAN_ANY"), stray));
			await Assert.That(list["isError"]!.GetValue<bool>()).IsTrue();
			await Assert.That(ReadError(list)).StartsWith("Invalid resource_list input: a planEntry needs planId");
		}
	}

	[Test]
	public async Task The_lifecycle_tools_change_status_and_archive_an_entity_and_report_a_stale_edit()
	{
		var issue = Fixtures.Record("issue", "Lifecycle issue", serial: 2);
		var stores = StoresWith(issue);
		stores.EntityScript
			.On(nameof(IEntityStore.UpdateStatusAsync), arguments => new StatusUpdateResult(Fixtures.Record("issue", "Lifecycle issue", (string)arguments[4]!, serial: 2).ToSummary(), "todo"))
			.On(nameof(IEntityStore.ArchiveAsync), _ => new StatusUpdateResult(Fixtures.Record("issue", "Lifecycle issue", "done", serial: 2).ToSummary(), "in-progress"))
			.On(nameof(IEntityStore.UpdateAsync), _ => throw new EntityConflictError(issue.Reference, 2, issue.ContentHash));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-lifecycle"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var status = Text(await mcp.CallToolAsync("entity_status", Arguments(("entityId", issue.Reference), ("status", "in-progress"))));
		var archived = Text(await mcp.CallToolAsync("entity_archive", Arguments(("entityId", issue.Reference))));
		var stale = await mcp.CallToolAsync("resource_edit", Request(
			("resource", "entity"), ("entityId", issue.Reference), ("title", "Again"), ("expectedRevision", 1), ("expectedContentHash", issue.ContentHash)));

		await Assert.That(status["previousStatus"]!.GetValue<string>()).IsEqualTo("todo");
		await Assert.That(status["entity"]!["status"]!.GetValue<string>()).IsEqualTo("in-progress");
		await Assert.That(archived["entity"]!["status"]!.GetValue<string>()).IsEqualTo("done");
		await Assert.That(archived["previousStatus"]!.GetValue<string>()).IsEqualTo("in-progress");
		await Assert.That(stale["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stale["content"]![0]!["text"]!.GetValue<string>()).Contains("Stale edit for").And.Contains("current revision is 2");
	}

	[Test]
	public async Task The_tenant_rename_tool_passes_the_tenant_of_the_login_and_the_refusal_of_the_store_and_refuses_empty_input()
	{
		var stores = new ScriptedStores();
		stores.TenantScript.On(
			nameof(ITenantAdmin.RenameAsync),
			arguments => (string?)arguments[1] == (string)arguments[0]!
				? new RenameTenantResult(1, new TenantRecordCounts(2, 0, 3, 0, 0), (string)arguments[2]!, (string)arguments[2]!, (string)arguments[1]!, (string)arguments[1]!, true)
				: throw new TenantAdminException("A user can rename only their own tenant."));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-tenant-rename"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();
		const string tenant = "local";

		var other = await mcp.CallToolAsync("tenant_rename", Arguments(("previousTenantId", "someone-else"), ("newTenantId", "renamed")));
		var renamed = await mcp.CallToolAsync("tenant_rename", Arguments(("previousTenantId", tenant), ("newTenantId", $"{tenant}-renamed")));
		var empty = await mcp.CallToolAsync("tenant_rename", Arguments(("previousTenantId", ""), ("newTenantId", "x")));

		await Assert.That(other["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(other["content"]![0]!["text"]!.GetValue<string>()).Contains("own tenant");
		var result = Text(renamed);
		await Assert.That(result["renamed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(result["previousTenantId"]!.GetValue<string>()).IsEqualTo(tenant);
		await Assert.That(result["newTenantId"]!.GetValue<string>()).IsEqualTo($"{tenant}-renamed");
		await Assert.That(result["counts"]!["entities"]!.GetValue<int>()).IsGreaterThan(0);
		await Assert.That(renamed["structuredContent"]!.ToJsonString()).IsEqualTo(result.ToJsonString());
		await Assert.That(empty["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(empty["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Invalid tenant_rename input");
		await Assert.That(host.Stores.TenantScript.CallsOf(nameof(ITenantAdmin.RenameAsync)).Count).IsEqualTo(2);
	}

	[Test]
	public async Task The_relation_tools_link_query_and_unlink_and_refuse_bad_input()
	{
		var first = Fixtures.Record("issue", "First", serial: 1);
		var second = Fixtures.Record("issue", "Second", serial: 2);
		var stores = StoresWith(first, second);
		var relation = new RelationRecord(first.Id, second.Id, "blocks", "user-1", Fixtures.Timestamp);
		stores.EntityScript
			.On(nameof(IEntityStore.LinkAsync), arguments => (RelationRequest)arguments[3]! is { FromId: var from } && from == second.Reference
				? throw new EntityException("The relation would create a cycle.")
				: new LinkResult(relation, true))
			.Returns(nameof(IEntityStore.UnlinkAsync), new UnlinkResult(relation, true))
			.Returns(
				nameof(IEntityStore.QueryRelationsAsync),
				new EntityRelations(second.ToSummary(), [new EntityRelationLink("blocks", first.ToSummary())], [], []));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-relations"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var linked = Text(await mcp.CallToolAsync("relation_link", Arguments(("fromId", first.Reference), ("relationType", "blocks"), ("toId", second.Reference))));
		var cycle = await mcp.CallToolAsync("relation_link", Arguments(("fromId", second.Reference), ("relationType", "blocks"), ("toId", first.Reference)));
		var page = ReadResult(await mcp.CallToolAsync("relation_query", OneRead(("entityId", second.Reference))));
		var sideways = await mcp.CallToolAsync("relation_query", OneRead(("entityId", second.Reference), ("direction", "sideways")));
		var emptyId = await mcp.CallToolAsync("relation_link", Arguments(("fromId", ""), ("relationType", "blocks"), ("toId", second.Reference)));
		var unlinked = Text(await mcp.CallToolAsync("relation_unlink", Arguments(("fromId", first.Reference), ("relationType", "blocks"), ("toId", second.Reference))));

		await Assert.That(linked["created"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cycle["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cycle["content"]![0]!["text"]!.GetValue<string>()).Contains("would create a cycle");
		await Assert.That(page["incoming"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(page["outgoing"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(sideways["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(ReadError(sideways)).StartsWith("Invalid relation_query input");
		await Assert.That(emptyId["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(unlinked["removed"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task Next_work_returns_the_limited_candidates_and_every_blocked_issue_with_its_blockers_and_unblocks()
	{
		var initiative = Fixtures.Record("initiative", "Work", "draft", serial: 1);
		var blocker = Fixtures.Record("issue", "Blocker", serial: 2);
		var free = Fixtures.Record("issue", "Free", serial: 3);
		var parent = Fixtures.Record("issue", "Parent", serial: 4);
		var child = Fixtures.Record("issue", "Child", serial: 5);
		var stores = new ScriptedStores();
		stores.EntityScript
			.Returns(nameof(IEntityStore.QueryRelationsAsync), new EntityRelations(initiative.ToSummary(), [], [], []))
			.Returns(
				nameof(IEntityStore.GetInitiativeBundleAsync),
				new InitiativeBundle(initiative, [blocker, free, parent, child], [], [], [], [blocker, free, parent, child], [], [new InitiativeSubIssueLink(parent, child)], [], [], []))
			.Returns(
				nameof(IEntityStore.QueryAsync),
				new QueryEntitiesResult([], 0) { OpenBlockers = new Dictionary<string, IReadOnlyList<string>> { [parent.Reference] = [blocker.Reference] } });
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-next-work"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var answer = ReadResult(await mcp.CallToolAsync("entity_next_work", OneRead(("scopeId", initiative.Reference), ("limit", 1))));
		// The result is larger than the inline limit, so it is in a result file.
		var work = answer["file"] is { } file ? JsonNode.Parse(await File.ReadAllTextAsync(file["path"]!.GetValue<string>()))! : answer;

		static string[] References(JsonNode? list) => [.. list!.AsArray().Select(reference => reference!.GetValue<string>())];
		var available = work["available"]!.AsArray();
		await Assert.That(available.Count).IsEqualTo(1);
		await Assert.That(available[0]!["issue"]!["reference"]!.GetValue<string>()).IsEqualTo(blocker.Reference);
		await Assert.That(References(available[0]!["blockers"])).IsEmpty();
		await Assert.That(References(available[0]!["unblocks"])).IsEquivalentTo([parent.Reference]);
		await Assert.That(available[0]!["unfinishedUnblockCount"]!.GetValue<int>()).IsEqualTo(1);
		var blocked = work["blocked"]!.AsArray();
		await Assert.That(blocked.Count).IsEqualTo(1);
		await Assert.That(blocked[0]!["issue"]!["reference"]!.GetValue<string>()).IsEqualTo(parent.Reference);
		await Assert.That(References(blocked[0]!["blockers"])).IsEquivalentTo([blocker.Reference, child.Reference]);
		await Assert.That(References(blocked[0]!["unblocks"])).IsEmpty();
		await Assert.That(work["counts"]!["available"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(work["counts"]!["blocked"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(work["hasMore"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task Next_work_with_waves_orders_every_unfinished_issue_and_lists_the_issues_that_no_wave_can_reach()
	{
		var initiative = Fixtures.Record("initiative", "Work", "draft", serial: 1);
		var blocker = Fixtures.Record("issue", "Blocker", serial: 2);
		var free = Fixtures.Record("issue", "Free", serial: 3);
		var parent = Fixtures.Record("issue", "Parent", serial: 4);
		var child = Fixtures.Record("issue", "Child", serial: 5);
		var stray = Fixtures.Record("issue", "Stray", serial: 6);
		var stores = new ScriptedStores();
		stores.EntityScript
			.Returns(nameof(IEntityStore.QueryRelationsAsync), new EntityRelations(initiative.ToSummary(), [], [], []))
			.Returns(
				nameof(IEntityStore.GetInitiativeBundleAsync),
				new InitiativeBundle(initiative, [blocker, free, parent, child, stray], [], [], [], [blocker, free, parent, child, stray], [], [new InitiativeSubIssueLink(parent, child)], [], [], []))
			.Returns(
				nameof(IEntityStore.QueryAsync),
				new QueryEntitiesResult([], 0)
				{
					OpenBlockers = new Dictionary<string, IReadOnlyList<string>>
					{
						[parent.Reference] = [blocker.Reference],
						[stray.Reference] = ["ISS_OUTSIDE"],
					},
				});
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-next-work-waves"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var answer = ReadResult(await mcp.CallToolAsync("entity_next_work", OneRead(("scopeId", initiative.Reference), ("limit", 1), ("waves", true))));
		var work = answer["file"] is { } file ? JsonNode.Parse(await File.ReadAllTextAsync(file["path"]!.GetValue<string>()))! : answer;
		var without = ReadResult(await mcp.CallToolAsync("entity_next_work", OneRead(("scopeId", initiative.Reference))));
		var withoutWork = without["file"] is { } withoutFile ? JsonNode.Parse(await File.ReadAllTextAsync(withoutFile["path"]!.GetValue<string>()))! : without;

		static string[] References(JsonNode? list) => [.. list!.AsArray().Select(reference => reference!.GetValue<string>())];
		var waves = work["waves"]!.AsArray();
		await Assert.That(waves.Count).IsEqualTo(2);
		// The limit of 1 does not shorten the waves.
		await Assert.That(References(waves[0])).IsEquivalentTo([blocker.Reference, free.Reference, child.Reference]);
		await Assert.That(References(waves[1])).IsEquivalentTo([parent.Reference]);
		await Assert.That(References(work["unplaced"])).IsEquivalentTo([stray.Reference]);
		await Assert.That(withoutWork["waves"]).IsNull();
		await Assert.That(withoutWork["unplaced"]).IsNull();
	}

	[Test]
	public async Task Context_search_with_terms_only_leaves_out_the_glossary_sections()
	{
		static ContextRecord Glossary(string key, string scopeKind, string title) =>
			new(null, null, null, null, null, key, scopeKind, null, title, title, string.Empty, 0, string.Empty, null, null, false);
		var shared = new ContextDetails(Glossary("shared", "shared", "Shared"), []);
		var source = new ContextDirectoryTermSource("shared", "Shared", "shared", null, "Shared", "A purchase request.", [], "2026-01-01T00:00:00Z");
		var stores = new ScriptedStores();
		stores.EntityScript.Returns(
			nameof(IEntityStore.QueryContextDirectoryAsync),
			new QueryContextDirectoryResult(shared, [], [new ContextDirectoryTerm("Order", [source], true, false, false)], [], "order", "all", false));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("mcp-context-terms-only");
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var full = ReadResult(await mcp.CallToolAsync("context_search", OneRead(("query", "order"))));
		var termsOnly = ReadResult(await mcp.CallToolAsync("context_search", OneRead(("query", "order"), ("termsOnly", true))));
		// The tool command runs the same tool code, so it prints the same text as the MCP server.
		var stdout = new StringWriter();
		var exit = await CliApp.RunAsync(["tool", "context_search", """{"request":{"requests":[{"query":"order","termsOnly":true}]}}"""], stdout, new StringWriter(), CancellationToken.None, workspace, host.Environment, new StringReader(""));
		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(JsonNode.Parse(stdout.ToString())!["results"]![0]!["result"]!.ToJsonString()).IsEqualTo(termsOnly.ToJsonString());

		await Assert.That(full.AsObject().Select(property => property.Key).ToArray()).IsEquivalentTo(["query", "view", "conflictsOnly", "shared", "initiatives", "terms", "duplicateTerms"]);
		await Assert.That(termsOnly.AsObject().Select(property => property.Key).ToArray()).IsEquivalentTo(["query", "view", "conflictsOnly", "terms", "duplicateTerms"]);
		await Assert.That(termsOnly["terms"]!.ToJsonString()).IsEqualTo(full["terms"]!.ToJsonString());
	}

	[Test]
	public async Task Delete_needs_the_token_of_its_own_inspection_once()
	{
		var doomed = Fixtures.Record("issue", "Doomed", serial: 2);
		var other = Fixtures.Record("issue", "Other", serial: 3);
		var stores = StoresWith(doomed, other);
		stores.EntityScript.Returns(nameof(IEntityStore.DeleteAsync), new DeleteResult(doomed.ToSummary(), true));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-confirmation"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();
		var reference = doomed.Reference;

		var withoutToken = await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", reference)));
		var inspection = Text(await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "inspect"), ("entityId", reference))));
		var token = inspection["confirmationToken"]!.GetValue<string>();
		var otherEntity = await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", other.Reference), ("confirmationToken", token)));
		// A token is gone after one attempt, also a wrong one.
		var reused = await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", reference), ("confirmationToken", token)));
		var again = Text(await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "inspect"), ("entityId", reference))));
		var deleted = Text(await mcp.CallToolAsync("resource_delete", Request(("resource", "entity"), ("action", "delete"), ("entityId", reference), ("confirmationToken", again["confirmationToken"]!.GetValue<string>()))));

		await Assert.That(withoutToken["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(inspection["impact"]!["entity"]!["reference"]!.GetValue<string>()).IsEqualTo(reference);
		await Assert.That(inspection["expiresAt"]!.GetValue<string>()).Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$");
		await Assert.That(otherEntity["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Confirmation token does not authorize this request.");
		await Assert.That(reused["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid confirmation token.");
		await Assert.That(deleted["removed"]!.GetValue<bool>()).IsTrue();
		await Assert.That(host.Stores.EntityScript.CallsOf(nameof(IEntityStore.DeleteAsync)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task A_large_tool_result_is_written_to_a_file_in_the_workspace_and_the_result_names_the_file()
	{
		var records = Enumerable.Range(1, 80).Select(serial => Fixtures.Record("issue", $"Loose issue number {serial} with a long title", serial: serial)).ToList();
		var stores = new ScriptedStores();
		stores.EntityScript.Returns(nameof(IEntityStore.ListOrphansAsync), (IReadOnlyList<EntityRecord>)records);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("mcp-large");
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_list", OneRead(("resource", "orphanEntity")));

		var file = ReadResult(result)["file"]!;
		var path = file["path"]!.GetValue<string>();
		await Assert.That(SamePath(path)).StartsWith(SamePath(Path.Combine(workspace, ".agent-logbook", "out")));
		await Assert.That(file["format"]!.GetValue<string>()).IsEqualTo("json");
		await Assert.That(result["structuredContent"]!["results"]![0]!["result"]!["file"]!["path"]!.GetValue<string>()).IsEqualTo(path);
		var stored = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
		await Assert.That(stored["entities"]!.AsArray().Count).IsEqualTo(80);
	}

	[Test]
	public async Task The_orphan_list_returns_summaries_filters_by_kind_and_refuses_fields_of_other_resources()
	{
		var first = Fixtures.Record("issue", "Loose one", serial: 1);
		var second = Fixtures.Record("issue", "Loose two", serial: 2);
		var stores = new ScriptedStores();
		stores.EntityScript.On(
			nameof(IEntityStore.ListOrphansAsync),
			arguments => (IReadOnlyList<EntityRecord>)((string?)arguments[2] is null ? [second, first] : []));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-orphans"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var all = await mcp.CallToolAsync("resource_list", OneRead(("resource", "orphanEntity")));
		var onlyAdrs = await mcp.CallToolAsync("resource_list", OneRead(("resource", "orphanEntity"), ("kind", "adr")));
		var other = await mcp.CallToolAsync("resource_list", OneRead(("resource", "tenant"), ("kind", "adr")));

		var entities = all["structuredContent"]!["results"]![0]!["result"]!["entities"]!.AsArray();
		await Assert.That(string.Join(",", entities.Select(entity => entity!["id"]!.GetValue<string>()))).IsEqualTo(string.Join(",", new[] { first.Id, second.Id }.Order(StringComparer.Ordinal)));
		await Assert.That(entities[0]!["reads"]!["details"]!["command"]!.GetValue<string>()).IsEqualTo("alog");
		await Assert.That(entities[0]!.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(onlyAdrs["structuredContent"]!["results"]![0]!["result"]!["entities"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That((string?)host.Stores.EntityScript.CallsOf(nameof(IEntityStore.ListOrphansAsync))[1][2]).IsEqualTo("adr");
		await Assert.That(other["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(ReadError(other)).Contains("tenant takes no other field");
	}

	[Test]
	public async Task The_tools_refuse_a_bad_digest_a_draft_without_fields_an_empty_id_or_a_limit_over_the_bound_before_they_ask_the_store()
	{
		await using var host = await FakeLocalHost.StartAsync(new ScriptedStores());
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-bad-input"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var badPlanDigest = await mcp.CallToolAsync("plan_confirm", Arguments(("planId", "PLAN_ANY"), ("snapshotDigest", "NOT-A-DIGEST")));
		var badDraftDigest = await mcp.CallToolAsync("issue_breakdown_approve", Arguments(("draftId", "DRAFT_ANY"), ("snapshotDigest", "NOT-A-DIGEST")));
		var invalidDraft = await mcp.CallToolAsync("issue_breakdown_create", Arguments(("targetId", "INIT_ANY"), ("issues", new JsonArray(new JsonObject { ["key"] = "x" }))));
		var tooMany = await mcp.CallToolAsync("entity_next_work", OneRead(("scopeId", "INIT_ANY"), ("limit", 21)));
		var emptyBundle = await mcp.CallToolAsync("initiative_bundle", OneRead(("initiativeId", "")));
		var badContextView = await mcp.CallToolAsync("context_search", OneRead(("view", "sideways")));

		foreach (var refused in new[] { badPlanDigest, badDraftDigest, invalidDraft, tooMany, emptyBundle, badContextView })
		{
			await Assert.That(refused["isError"]!.GetValue<bool>()).IsTrue();
			await Assert.That(refused["content"]![0]!["text"]!.GetValue<string>()).IsNotEqualTo("Internal error.");
		}
	}

	[Test]
	public async Task The_lifecycle_tools_refuse_the_resources_that_are_not_ported()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-not-ported"), ServeProcess.NewShipyardHome(), ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var edit = await mcp.CallToolAsync("resource_edit", Request(("resource", "tenant"), ("entityId", "x"), ("expectedRevision", 1), ("expectedContentHash", "h")));
		var history = await mcp.CallToolAsync("resource_history", OneRead(("resource", "tenant"), ("action", "revision"), ("entityId", "x"), ("revision", 1)));

		await Assert.That(edit["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(history["isError"]!.GetValue<bool>()).IsTrue();
	}

	private static JsonObject BodyRequest(params JsonObject[] items) => new() { ["request"] = new JsonObject { ["requests"] = new JsonArray([.. items.Select(item => (JsonNode)item)]) } };

	private static JsonObject BodyItem(string resource, string name, string value) => new() { ["resource"] = resource, [name] = value };

	[Test]
	public async Task A_small_text_document_returns_inline_in_body()
	{
		var record = Fixtures.Record("issue", "Small body", body: "A short body.");
		await using var host = await FakeLocalHost.StartAsync(StoresWith(record));
		var workspace = NewWorkspace("mcp-small-body");
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_body", BodyRequest(BodyItem("entity", "entityId", record.Reference)));

		await Assert.That(result["content"]!.AsArray().Count).IsEqualTo(1);
		var item = Text(result)["results"]![0]!;
		await Assert.That(item["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(item["reference"]!.GetValue<string>()).IsEqualTo(record.Reference);
		await Assert.That(item["file"]).IsNull();
		await Assert.That(item["body"]!.GetValue<string>()).IsEqualTo("A short body.");
	}

	[Test]
	public async Task A_large_text_document_is_written_to_a_file_that_holds_the_whole_text()
	{
		var body = string.Concat(Enumerable.Repeat("ab\U0001F600å\n", 40000));
		var record = Fixtures.Record("issue", "Large body", body: body);
		await using var host = await FakeLocalHost.StartAsync(StoresWith(record));
		var workspace = NewWorkspace("mcp-large-body");
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_body", BodyRequest(BodyItem("entity", "entityId", record.Reference)));

		await Assert.That(result["content"]!.AsArray().Count).IsEqualTo(1);
		var item = Text(result)["results"]![0]!;
		await Assert.That(item["reference"]!.GetValue<string>()).IsEqualTo(record.Reference);
		var path = item["file"]!["path"]!.GetValue<string>();
		await Assert.That(path).EndsWith(".md");
		await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo(body);
	}

	[Test]
	public async Task Several_reads_return_small_bodies_inline_and_large_bodies_as_files_and_a_failed_read_does_not_fail_the_others()
	{
		var first = Fixtures.Record("issue", "First", body: "First body.");
		var largeBody = new string('x', 3000);
		var second = Fixtures.Record("issue", "Second", body: largeBody, serial: 2);
		await using var host = await FakeLocalHost.StartAsync(StoresWith(first, second));
		var workspace = NewWorkspace("mcp-batch-body");
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_body", BodyRequest(
			BodyItem("entity", "entityId", first.Reference),
			BodyItem("entity", "entityId", "ISS-9999999"),
			BodyItem("entity", "entityId", second.Reference)));

		await Assert.That(result["isError"]).IsNull();
		var items = Text(result)["results"]!.AsArray();
		await Assert.That(items.Count).IsEqualTo(3);
		await Assert.That(items[0]!["body"]!.GetValue<string>()).IsEqualTo("First body.");
		await Assert.That(items[0]!["file"]).IsNull();
		await Assert.That(items[1]!["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(items[1]!["error"]!.GetValue<string>()).IsNotEmpty();
		var secondPath = items[2]!["file"]!["path"]!.GetValue<string>();
		await Assert.That(SamePath(secondPath)).StartsWith(SamePath(Path.Combine(workspace, ".agent-logbook", "out")));
		await Assert.That(await File.ReadAllTextAsync(secondPath)).IsEqualTo(largeBody);
	}

	[Test]
	public async Task An_empty_list_of_reads_is_an_input_error()
	{
		await using var host = await FakeLocalHost.StartAsync(StoresWith());
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-empty-body"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_body", BodyRequest());

		await Assert.That(result["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task Resource_show_answers_several_reads_in_order_and_a_failed_read_does_not_fail_the_others()
	{
		var first = Fixtures.Record("issue", "First", serial: 1);
		var second = Fixtures.Record("issue", "Second", serial: 2);
		await using var host = await FakeLocalHost.StartAsync(StoresWith(first, second));
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-show-batch"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();
		JsonObject Item(string reference) => new() { ["resource"] = "entity", ["reference"] = reference };

		var result = await mcp.CallToolAsync("resource_show", new JsonObject { ["request"] = new JsonObject { ["requests"] = new JsonArray(Item(second.Reference), Item("ISS_NOSUCHENTITY"), Item(first.Reference)) } });

		await Assert.That(result["isError"]).IsNull();
		var items = Text(result)["results"]!.AsArray();
		await Assert.That(items.Count).IsEqualTo(3);
		await Assert.That(items[0]!["result"]!["entity"]!["reference"]!.GetValue<string>()).IsEqualTo(second.Reference);
		await Assert.That(items[1]!["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(items[2]!["result"]!["entity"]!["reference"]!.GetValue<string>()).IsEqualTo(first.Reference);
	}

	private static OrchestrationSubRunRecord SampleSubRun(string id = "sub-1", string reference = "OSUB_0001", string status = "running", string summary = "Building issue") => new(
		id,
		reference,
		"run-1",
		"builder",
		"issue-1",
		"ISS_0001",
		1,
		status,
		summary,
		"2026-12-16T16:00:00.000Z",
		status == "running" ? null : "2026-12-16T16:05:00.000Z");

	private static OrchestrationRunRecord SampleRun(
		string id = "run-1",
		string reference = "ORUN_0001",
		string initiativeRef = "INIT_0001",
		string status = "running",
		bool stale = false,
		string phase = "executing",
		int? currentWave = 1,
		string summary = "Running wave 1",
		string? stopReason = null,
		string? endedBy = null,
		IReadOnlyList<OrchestrationSubRunRecord>? subRuns = null) => new(
		id,
		reference,
		"init-1",
		initiativeRef,
		status,
		stale,
		phase,
		currentWave,
		summary,
		stopReason,
		"host-a",
		"workspace-a",
		"roen",
		"2026-12-16T16:00:00.000Z",
		"2026-12-16T16:02:00.000Z",
		status == "running" ? null : "2026-12-16T16:10:00.000Z",
		endedBy,
		endedBy == "user" ? "roen" : null,
		subRuns ?? []);

	[Test]
	public async Task Orchestration_run_forwards_all_five_write_actions_and_reports_input_and_store_errors()
	{
		var startedRun = SampleRun(phase: "planning", currentWave: 1, summary: "Starting");
		var updatedRun = SampleRun(phase: "executing", currentWave: 2, summary: "Wave 2");
		var finishedRun = SampleRun(status: "completed", phase: "completeness-check", currentWave: 2, summary: "All done", endedBy: "orchestrator");
		var startedSubRun = SampleSubRun(status: "running", summary: "Working");
		var finishedSubRun = SampleSubRun(status: "completed", summary: "Built and tested");

		var stores = new ScriptedStores();
		stores.OrchestrationScript
			.On(nameof(IOrchestrationStore.StartRunAsync), arguments =>
			{
				var request = (StartOrchestrationRunRequest)arguments[3]!;
				if (request.InitiativeId == "INIT_CONFLICT")
				{
					throw new OrchestrationConflictError(
						"Active orchestration run ORUN_EXISTING already exists.",
						"run-existing",
						"ORUN_EXISTING",
						"alice",
						"2026-12-16T15:00:00.000Z",
						"2026-12-16T15:59:00.000Z");
				}

				return startedRun;
			})
			.On(nameof(IOrchestrationStore.UpdateRunAsync), arguments =>
			{
				var request = (UpdateOrchestrationRunRequest)arguments[3]!;
				if (request.RunId == "ORUN_CLOSED")
				{
					throw new OrchestrationRunClosedError("Orchestration run ORUN_CLOSED is already closed.", "run-closed", "ORUN_CLOSED", "stopped");
				}

				return updatedRun;
			})
			.Returns(nameof(IOrchestrationStore.FinishRunAsync), finishedRun)
			.Returns(nameof(IOrchestrationStore.StartSubRunAsync), startedSubRun)
			.Returns(nameof(IOrchestrationStore.FinishSubRunAsync), finishedSubRun);
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-orch-run"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var start = await mcp.CallToolAsync("orchestration_run", Request(
			("action", "start"), ("initiativeId", "INIT_0001"), ("phase", "planning"), ("currentWave", 1),
			("summary", "Starting"), ("hostLabel", "host-a"), ("workspaceLabel", "workspace-a"), ("force", true)));
		var update = await mcp.CallToolAsync("orchestration_run", Request(
			("action", "update"), ("runId", startedRun.Reference), ("phase", "executing"), ("currentWave", 2), ("summary", "Wave 2")));
		var subStart = await mcp.CallToolAsync("orchestration_run", Request(
			("action", "subrun_start"), ("runId", startedRun.Reference), ("role", "builder"), ("issueId", "ISS_0001"), ("wave", 1), ("summary", "Working")));
		var subFinish = await mcp.CallToolAsync("orchestration_run", Request(
			("action", "subrun_finish"), ("runId", startedRun.Reference), ("subRunId", startedSubRun.Reference), ("status", "completed"), ("summary", "Built and tested")));
		var finish = await mcp.CallToolAsync("orchestration_run", Request(
			("action", "finish"), ("runId", startedRun.Reference), ("status", "completed"), ("summary", "All done"), ("endedBy", "orchestrator")));

		var conflict = await mcp.CallToolAsync("orchestration_run", Request(("action", "start"), ("initiativeId", "INIT_CONFLICT")));
		var closed = await mcp.CallToolAsync("orchestration_run", Request(("action", "update"), ("runId", "ORUN_CLOSED"), ("summary", "Late")));
		var badAction = await mcp.CallToolAsync("orchestration_run", Request(("action", "stop"), ("runId", startedRun.Reference)));
		var missingRequired = await mcp.CallToolAsync("orchestration_run", Request(("action", "start")));
		var badPhase = await mcp.CallToolAsync("orchestration_run", Request(("action", "update"), ("runId", startedRun.Reference), ("phase", "invalid-phase")));

		await Assert.That(Text(start)["run"]!["reference"]!.GetValue<string>()).IsEqualTo("ORUN_0001");
		await Assert.That(Text(update)["run"]!["currentWave"]!.GetValue<int>()).IsEqualTo(2);
		await Assert.That(Text(subStart)["subRun"]!["reference"]!.GetValue<string>()).IsEqualTo("OSUB_0001");
		await Assert.That(Text(subFinish)["subRun"]!["status"]!.GetValue<string>()).IsEqualTo("completed");
		await Assert.That(Text(finish)["run"]!["status"]!.GetValue<string>()).IsEqualTo("completed");

		var startArg = (StartOrchestrationRunRequest)stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StartRunAsync))[0][3]!;
		await Assert.That(startArg.InitiativeId).IsEqualTo("INIT_0001");
		await Assert.That(startArg.Force).IsTrue();
		await Assert.That(startArg.HostLabel).IsEqualTo("host-a");
		await Assert.That(startArg.WorkspaceLabel).IsEqualTo("workspace-a");

		await Assert.That(conflict["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(conflict["content"]![0]!["text"]!.GetValue<string>()).Contains("ORUN_EXISTING");
		await Assert.That(closed["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(closed["content"]![0]!["text"]!.GetValue<string>()).Contains("already closed");
		await Assert.That(badAction["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(missingRequired["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(badPhase["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.UpdateRunAsync)).Count).IsEqualTo(2);
	}

	[Test]
	public async Task Orchestration_read_batches_project_list_initiative_list_and_single_run_details_with_partial_errors()
	{
		var subRun = SampleSubRun();
		var runWithSub = SampleRun(subRuns: [subRun]);
		var initRun = SampleRun(id: "run-2", reference: "ORUN_0002", initiativeRef: "INIT_0002", status: "completed", endedBy: "orchestrator");

		var stores = new ScriptedStores();
		stores.OrchestrationScript
			.On(nameof(IOrchestrationStore.ListRunsAsync), arguments =>
			{
				var request = (ListOrchestrationRunsRequest)arguments[2]!;
				return (IReadOnlyList<OrchestrationRunRecord>)(request.InitiativeId is null ? [runWithSub, initRun] : [initRun]);
			})
			.On(nameof(IOrchestrationStore.GetRunAsync), arguments =>
			{
				var runId = (string)arguments[2]!;
				return runId == runWithSub.Reference
					? runWithSub
					: throw new OrchestrationException($"Orchestration run not found: {runId}");
			});
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-orch-read"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var batch = await mcp.CallToolAsync("orchestration_read", new JsonObject
		{
			["request"] = new JsonObject
			{
				["requests"] = new JsonArray(
					new JsonObject { ["action"] = "list", ["limit"] = 50 },
					new JsonObject { ["action"] = "list", ["initiativeId"] = "INIT_0002", ["statuses"] = new JsonArray("completed") },
					new JsonObject { ["action"] = "show", ["runId"] = runWithSub.Reference },
					new JsonObject { ["action"] = "show", ["runId"] = "ORUN_MISSING" }),
			},
		});
		var empty = await mcp.CallToolAsync("orchestration_read", new JsonObject { ["request"] = new JsonObject { ["requests"] = new JsonArray() } });

		await Assert.That(batch["isError"]).IsNull();
		var items = Text(batch)["results"]!.AsArray();
		await Assert.That(items.Count).IsEqualTo(4);
		await Assert.That(items[0]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(items[0]!["result"]!["runs"]!.AsArray().Count).IsEqualTo(2);
		await Assert.That(items[1]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(items[1]!["result"]!["runs"]![0]!["reference"]!.GetValue<string>()).IsEqualTo("ORUN_0002");
		await Assert.That(items[2]!["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(items[2]!["result"]!["run"]!["subRuns"]![0]!["reference"]!.GetValue<string>()).IsEqualTo("OSUB_0001");
		await Assert.That(items[3]!["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(items[3]!["error"]!.GetValue<string>()).Contains("ORUN_MISSING");
		await Assert.That(empty["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task Code_mode_routes_alias_keys_folderless_aliases_and_folder_paths_across_different_logins_and_tenants_in_one_session()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		var localIssue = Fixtures.Record("issue", "Local Issue", status: "todo", serial: 1);
		var localUpdated = localIssue with { Status = "in-progress", Revision = 2 };
		var localStores = StoresWith(localIssue);
		localStores.EntityScript.On(nameof(IEntityStore.UpdateStatusAsync), _ => new StatusUpdateResult(localUpdated.ToSummary(), "todo"));
		var localControl = new FakeControlStore();

		var cloudIssue = Fixtures.Record("issue", "Cloud Issue", status: "todo", serial: 2);
		var cloudUpdated = cloudIssue with { Status = "done", Revision = 2 };
		var cloudStores = StoresWith(cloudIssue);
		cloudStores.EntityScript.On(nameof(IEntityStore.UpdateStatusAsync), _ => new StatusUpdateResult(cloudUpdated.ToSummary(), "todo"));
		var cloudControl = new FakeControlStore();
		var teamTenant = cloudControl.AddSharedTenant("team");

		var home = Directory.CreateTempSubdirectory("logbook-mcp-multi-home-").FullName;
		var localFolder = NewWorkspace("multi-local");
		var cloudFolder = NewWorkspace("multi-cloud");
		var sessionFolder = NewWorkspace("multi-session");

		using var credentials = new FakeCredentialTools();
		await using var localHost = await FakeLocalHost.StartAsync(localStores, home, controlStore: localControl);
		await using var cloudHost = await FakeLocalHost.StartAsync(cloudStores, controlStore: cloudControl);

		Func<string, string?> env = name => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			OsCredentialStore.ToolFolderVariable => credentials.BinFolder,
			_ => null,
		};
		var folder = ShipyardLogbookFolder.Resolve(env, home);
		var logins = new SavedLoginStore(folder, new OsCredentialStore(env));
		// Saving "cloud" makes it the global active saved login, proving entry login "local" beats global alog auth switch.
		await logins.SaveAsync(new RemoteSavedLogin(
			"cloud",
			cloudHost.Url,
			"entra-tenant-1",
			"user-1",
			"Ada",
			"fake-cloud-token",
			"2099-01-01T00:00:00.000Z",
			null));

		var map = new ProjectMap(folder);
		map.Add("app-local", localFolder, tenant: ProjectMap.PersonalTenantName, tenantChecked: true, project: "shared-app", login: ProjectMap.LocalLoginName);
		map.Add("app-cloud", path: null, tenant: "team", tenantChecked: true, project: "shared-app", login: "cloud");
		map.Add("app-cloud-folder", cloudFolder, tenant: "team", tenantChecked: true, project: "shared-app", login: "cloud");
		map.Add("app-missing-login", path: null, tenant: ProjectMap.PersonalTenantName, tenantChecked: true, project: "shared-app", login: "ghost");

		await using var mcp = McpProcess.Start(
			sessionFolder,
			home,
			["--code-mode"],
			environment: (OsCredentialStore.ToolFolderVariable, credentials.BinFolder));
		await mcp.InitializeAsync();

		// 1. Alias bound to local login + personal tenant (must beat active saved login "cloud").
		var localReadScript = $$"""
			const [id, shown] = await Promise.all([
				logbook.entities.projectIdentity(),
				logbook.entities.show({ reference: "{{localIssue.Reference}}" }),
			]);
			return { project: id.projectIdentity, title: shown.entity.title };
			""";
		var localRead = Text(await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "app-local", ["code"] = localReadScript }));
		await Assert.That(localRead["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(localRead["value"]!["project"]!.GetValue<string>()).IsEqualTo("shared-app");
		await Assert.That(localRead["value"]!["title"]!.GetValue<string>()).IsEqualTo("Local Issue");

		// 2. Folderless alias bound to cloud login + "team" tenant in the same session.
		var cloudReadScript = $$"""
			const [id, shown] = await Promise.all([
				logbook.entities.projectIdentity(),
				logbook.entities.show({ reference: "{{cloudIssue.Reference}}" }),
			]);
			return { project: id.projectIdentity, title: shown.entity.title };
			""";
		var cloudRead = Text(await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "app-cloud", ["code"] = cloudReadScript }));
		await Assert.That(cloudRead["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cloudRead["value"]!["project"]!.GetValue<string>()).IsEqualTo("shared-app");
		await Assert.That(cloudRead["value"]!["title"]!.GetValue<string>()).IsEqualTo("Cloud Issue");

		// 3. Writes to both aliases in the same session route to their own login, tenant, and target project identity.
		var cloudWrite = Text(await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "app-cloud",
			["code"] = $$"""return (await logbook.entities.status({ entityId: "{{cloudIssue.Reference}}", status: "done" })).entity.status;""",
		}));
		var localWrite = Text(await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = "app-local",
			["code"] = $$"""return (await logbook.entities.status({ entityId: "{{localIssue.Reference}}", status: "in-progress" })).entity.status;""",
		}));
		await Assert.That(cloudWrite["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cloudWrite["value"]!.GetValue<string>()).IsEqualTo("done");
		await Assert.That(localWrite["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(localWrite["value"]!.GetValue<string>()).IsEqualTo("in-progress");

		// 4. Folder path resolves to the folder entry's alias, login, tenant, and target project identity.
		var folderRead = Text(await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = cloudFolder,
			["code"] = $$"""return (await logbook.entities.show({ reference: "{{cloudIssue.Reference}}" })).entity.title;""",
		}));
		await Assert.That(folderRead["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(folderRead["value"]!.GetValue<string>()).IsEqualTo("Cloud Issue");

		// 5. Missing remote login fails fast with zero fallback to local or active saved login.
		var missingRaw = await mcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = "app-missing-login",
			["code"] = $$"""return await logbook.entities.show({ reference: "{{localIssue.Reference}}" });""",
		});
		await Assert.That(missingRaw["isError"]!.GetValue<bool>()).IsTrue();
		var missingPayload = Text(missingRaw);
		await Assert.That(missingPayload["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(missingPayload["error"]!["message"]!.GetValue<string>()).Contains("ghost").And.Contains("alog auth login");

		// Verify exact routing coordinates on both hosts.
		var localCalls = localStores.EntityScript.CallsOf(nameof(IEntityStore.GetDetailsAsync));
		var cloudCalls = cloudStores.EntityScript.CallsOf(nameof(IEntityStore.GetDetailsAsync));
		await Assert.That(localCalls.Count).IsEqualTo(2);
		await Assert.That(localCalls.All(args => (string?)args[0] == localControl.PersonalTenant!.Id.ToString("D") && (string?)args[1] == "shared-app")).IsTrue();
		await Assert.That(cloudCalls.Count).IsEqualTo(3);
		await Assert.That(cloudCalls.All(args => (string?)args[0] == teamTenant.Id.ToString("D") && (string?)args[1] == "shared-app")).IsTrue();
	}

	[Test]
	public async Task Code_mode_invalid_project_diagnostics_list_alias_target_project_login_tenant_and_folders()
	{
		var home = Directory.CreateTempSubdirectory("logbook-mcp-diag-home-").FullName;
		var alphaDir = NewWorkspace("diag-alpha");
		var betaDir1 = NewWorkspace("diag-beta-1");
		var betaDir2 = NewWorkspace("diag-beta-2");

		var map = ProjectIdentityResolver.OpenMap(name => name == ShipyardLogbookFolder.HomeVariable ? home : null);
		map.Add("alpha", alphaDir, tenant: ProjectMap.PersonalTenantName, tenantChecked: true, project: "alpha", login: ProjectMap.LocalLoginName);
		map.Add("alpha-cloud", path: null, tenant: "team", tenantChecked: true, project: "alpha", login: "cloud");
		map.Add("beta", betaDir1, tenant: "acme", tenantChecked: true, project: "beta-tracker", login: "work-login");
		map.Add("beta", betaDir2, tenantChecked: true);

		await using var mcp = McpProcess.Start(NewWorkspace("diag-session"), home, ["--code-mode"]);
		await mcp.InitializeAsync();

		var raw = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "no-such-alias", ["code"] = "return 1;" });
		await Assert.That(raw["isError"]!.GetValue<bool>()).IsTrue();
		var payload = Text(raw);
		await Assert.That(payload["ok"]!.GetValue<bool>()).IsFalse();
		await Assert.That(payload["error"]!["code"]!.GetValue<string>()).IsEqualTo("invalid_project");

		var message = payload["error"]!["message"]!.GetValue<string>();
		var normalizedAlpha = ProjectMap.Normalize(alphaDir);
		var normalizedBeta1 = ProjectMap.Normalize(betaDir1);
		var normalizedBeta2 = ProjectMap.Normalize(betaDir2);

		await Assert.That(message).Contains($"alpha (login: local, tenant: personal, folders: {normalizedAlpha})");
		await Assert.That(message).DoesNotContain("alpha -> alpha");
		await Assert.That(message).Contains("alpha-cloud -> alpha (login: cloud, tenant: team, folders: none)");
		await Assert.That(message).Contains($"beta -> beta-tracker (login: work-login, tenant: acme, folders: {normalizedBeta1}, {normalizedBeta2})");
	}
}
