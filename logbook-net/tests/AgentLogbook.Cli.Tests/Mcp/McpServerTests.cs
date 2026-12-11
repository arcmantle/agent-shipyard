using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Mcp;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Mcp;

/// <summary>
/// The installed <c>agent-logbook --mcp</c> command as an MCP host runs it: a real process on standard input and output, over a host with
/// fixed store answers. The tests check tool arguments, refusals, paging tokens and output text. The data rules are in the storage tests.
/// </summary>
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
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-shown"), host.ShipyardHome, []);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_show", Request(("resource", "entity"), ("reference", record.Reference)));

		await Assert.That(result["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var shown = Text(result);
		var entity = shown["entity"]!.AsObject();
		await Assert.That(entity["reference"]!.GetValue<string>()).IsEqualTo(record.Reference);
		await Assert.That(entity["title"]!.GetValue<string>()).IsEqualTo("Shown over MCP");
		await Assert.That(entity["kind"]!.GetValue<string>()).IsEqualTo("initiative");
		await Assert.That(entity["category"] is null).IsTrue();
		await Assert.That(entity.ContainsKey("body")).IsFalse();
		await Assert.That(entity.ContainsKey("bodySource")).IsFalse();
		await Assert.That(shown["reads"]!["details"]!.ToJsonString())
			.IsEqualTo($$"""{"command":"agent-logbook","arguments":["show","{{record.Reference}}","--json"]}""");
		await Assert.That(shown["reads"]!["body"]!["tool"]!.GetValue<string>()).IsEqualTo("resource_body");
		await Assert.That(result["structuredContent"]!.ToJsonString()).IsEqualTo(shown.ToJsonString());
	}

	[Test]
	public async Task Resource_show_reports_a_missing_entity_as_a_tool_error()
	{
		await using var host = await FakeLocalHost.StartAsync(StoresWith());
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-missing"), host.ShipyardHome, []);
		await mcp.InitializeAsync();

		var result = await mcp.CallToolAsync("resource_show", Request(("resource", "entity"), ("reference", "ISS_NOSUCHENTITY")));

		await Assert.That(result["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(result["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Entity not found: ISS_NOSUCHENTITY");
	}

	[Test]
	public async Task Resource_show_reports_a_host_that_cannot_start_and_a_resource_that_is_not_ported()
	{
		await using var mcp = McpProcess.Start(
			NewWorkspace("mcp-no-host"),
			ServeProcess.NewShipyardHome(),
			[],
			environment: (FixedAnswers.StartErrorVariable, "the store is not reachable"));
		await mcp.InitializeAsync();

		var noHost = await mcp.CallToolAsync("resource_show", Request(("resource", "entity"), ("reference", "ISS_ANY")));
		var notPorted = await mcp.CallToolAsync("resource_show", Request(("resource", "comment")));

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
	public async Task The_lifecycle_tools_change_status_and_archive_an_entity_and_report_a_stale_edit()
	{
		var issue = Fixtures.Record("issue", "Lifecycle issue", serial: 2);
		var stores = StoresWith(issue);
		stores.EntityScript
			.On(nameof(IEntityStore.UpdateStatusAsync), arguments => new StatusUpdateResult(Fixtures.Record("issue", "Lifecycle issue", (string)arguments[4]!, serial: 2).ToSummary(), "todo"))
			.On(nameof(IEntityStore.ArchiveAsync), _ => new StatusUpdateResult(Fixtures.Record("issue", "Lifecycle issue", "done", serial: 2).ToSummary(), "in-progress"))
			.On(nameof(IEntityStore.UpdateAsync), _ => throw new EntityConflictError(issue.Reference, 2, issue.ContentHash));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-lifecycle"), host.ShipyardHome, []);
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
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-tenant-rename"), host.ShipyardHome, []);
		await mcp.InitializeAsync();
		var tenant = $"local-{Environment.UserName}";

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
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-relations"), host.ShipyardHome, []);
		await mcp.InitializeAsync();

		var linked = Text(await mcp.CallToolAsync("relation_link", Arguments(("fromId", first.Reference), ("relationType", "blocks"), ("toId", second.Reference))));
		var cycle = await mcp.CallToolAsync("relation_link", Arguments(("fromId", second.Reference), ("relationType", "blocks"), ("toId", first.Reference)));
		var page = Text(await mcp.CallToolAsync("relation_query", Arguments(("entityId", second.Reference))));
		var sideways = await mcp.CallToolAsync("relation_query", Arguments(("entityId", second.Reference), ("direction", "sideways")));
		var emptyId = await mcp.CallToolAsync("relation_link", Arguments(("fromId", ""), ("relationType", "blocks"), ("toId", second.Reference)));
		var invalid = await mcp.CallToolAsync("relation_query", Arguments(("entityId", second.Reference), ("continuation", "not-a-token")));
		var unlinked = Text(await mcp.CallToolAsync("relation_unlink", Arguments(("fromId", first.Reference), ("relationType", "blocks"), ("toId", second.Reference))));

		await Assert.That(linked["created"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cycle["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(cycle["content"]![0]!["text"]!.GetValue<string>()).Contains("would create a cycle");
		await Assert.That(page["incoming"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(page["outgoing"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That(page["nextContinuation"]).IsNull();
		await Assert.That(sideways["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(sideways["content"]![0]!["text"]!.GetValue<string>()).StartsWith("Invalid relation_query input");
		await Assert.That(emptyId["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(invalid["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(invalid["content"]![0]!["text"]!.GetValue<string>()).IsEqualTo("Invalid relation_query continuation or changed request. Restart without continuation.");
		await Assert.That(unlinked["removed"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task Delete_needs_the_token_of_its_own_inspection_once()
	{
		var doomed = Fixtures.Record("issue", "Doomed", serial: 2);
		var other = Fixtures.Record("issue", "Other", serial: 3);
		var stores = StoresWith(doomed, other);
		stores.EntityScript.Returns(nameof(IEntityStore.DeleteAsync), new DeleteResult(doomed.ToSummary(), true));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-confirmation"), host.ShipyardHome, []);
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
	public async Task The_orphan_list_returns_summaries_filters_by_kind_and_refuses_other_resources_and_a_bad_continuation()
	{
		var first = Fixtures.Record("issue", "Loose one", serial: 1);
		var second = Fixtures.Record("issue", "Loose two", serial: 2);
		var stores = new ScriptedStores();
		stores.EntityScript.On(
			nameof(IEntityStore.ListOrphansAsync),
			arguments => (IReadOnlyList<EntityRecord>)((string?)arguments[2] is null ? [second, first] : []));
		await using var host = await FakeLocalHost.StartAsync(stores);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-orphans"), host.ShipyardHome, []);
		await mcp.InitializeAsync();

		var all = await mcp.CallToolAsync("resource_list", Request(("resource", "orphanEntity")));
		var onlyAdrs = await mcp.CallToolAsync("resource_list", Request(("resource", "orphanEntity"), ("kind", "adr")));
		var other = await mcp.CallToolAsync("resource_list", Request(("resource", "tenant")));
		var badContinuation = await mcp.CallToolAsync("resource_list", Request(("resource", "orphanEntity"), ("continuation", "not-a-token")));

		var entities = all["structuredContent"]!["entities"]!.AsArray();
		await Assert.That(string.Join(",", entities.Select(entity => entity!["id"]!.GetValue<string>()))).IsEqualTo(string.Join(",", new[] { first.Id, second.Id }.Order(StringComparer.Ordinal)));
		await Assert.That(entities[0]!["reads"]!["details"]!["command"]!.GetValue<string>()).IsEqualTo("agent-logbook");
		await Assert.That(entities[0]!.AsObject().ContainsKey("body")).IsFalse();
		await Assert.That(all["structuredContent"]!["nextContinuation"]).IsNull();
		await Assert.That(onlyAdrs["structuredContent"]!["entities"]!.AsArray().Count).IsEqualTo(0);
		await Assert.That((string?)host.Stores.EntityScript.CallsOf(nameof(IEntityStore.ListOrphansAsync))[1][2]).IsEqualTo("adr");
		await Assert.That(other["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(other["content"]![0]!["text"]!.GetValue<string>()).Contains("orphanEntity");
		await Assert.That(badContinuation["isError"]!.GetValue<bool>()).IsTrue();
	}

	[Test]
	public async Task The_tools_refuse_a_bad_digest_a_draft_without_fields_an_empty_id_or_a_limit_over_the_bound_before_they_ask_the_store()
	{
		await using var host = await FakeLocalHost.StartAsync(new ScriptedStores());
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-bad-input"), host.ShipyardHome, []);
		await mcp.InitializeAsync();

		var badPlanDigest = await mcp.CallToolAsync("plan_confirm", Arguments(("planId", "PLAN_ANY"), ("snapshotDigest", "NOT-A-DIGEST")));
		var badDraftDigest = await mcp.CallToolAsync("issue_breakdown_approve", Arguments(("draftId", "DRAFT_ANY"), ("snapshotDigest", "NOT-A-DIGEST")));
		var invalidDraft = await mcp.CallToolAsync("issue_breakdown_create", Arguments(("targetId", "INIT_ANY"), ("issues", new JsonArray(new JsonObject { ["key"] = "x" }))));
		var tooMany = await mcp.CallToolAsync("entity_next_work", Arguments(("scopeId", "INIT_ANY"), ("limit", 21)));
		var emptyBundle = await mcp.CallToolAsync("initiative_bundle", Arguments(("initiativeId", "")));
		var badContextView = await mcp.CallToolAsync("context_search", Arguments(("view", "sideways")));

		foreach (var refused in new[] { badPlanDigest, badDraftDigest, invalidDraft, tooMany, emptyBundle, badContextView })
		{
			await Assert.That(refused["isError"]!.GetValue<bool>()).IsTrue();
			await Assert.That(refused["content"]![0]!["text"]!.GetValue<string>()).IsNotEqualTo("Internal error.");
		}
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
}
