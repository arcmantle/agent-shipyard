using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>The <c>create</c>, <c>show</c> and <c>list</c> commands against a Local API host that serves fixed answers.</summary>
public class EntityCommandTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-entities-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task<FakeLocalHost> StartHostAsync(Action<ScriptedStores>? script = null)
	{
		var stores = new ScriptedStores();
		stores.WorkspaceScript.On(nameof(IWorkspaceInitializer.InitializeAsync), _ => throw new InvalidOperationException("The CLI must not initialize the workspace here."));
		script?.Invoke(stores);
		return await FakeLocalHost.StartAsync(stores);
	}

	private static JsonElement Json(string text) => JsonElement.Parse(text);

	/// <summary>The JSON that a command printed. A command that failed fails the test with its stderr.</summary>
	private static JsonElement Printed((int Exit, string Out, string Err) run) =>
		run.Exit == 0 ? Json(run.Out) : throw new InvalidOperationException($"The command exited with {run.Exit}: {run.Err}");

	[Test]
	public async Task Create_show_and_list_print_the_fields_of_the_stored_records_as_json()
	{
		var initiative = Fixtures.Record("initiative", "Round trip", "draft", serial: 1);
		var issue = Fixtures.Record("issue", "The issue", "in-progress", "First line\n\nSecond line\n", serial: 2, priority: "high", category: "technical");
		await using var host = await StartHostAsync(stores => stores.EntityScript
			.On(nameof(IEntityStore.CreateAsync), arguments => ((CreateEntityRequest)arguments[3]!).Kind == "initiative" ? initiative.ToSummary() : issue.ToSummary())
			.Returns(
				nameof(IEntityStore.GetDetailsAsync),
				Fixtures.Details(issue, incoming: [new EntityRelationLink("tracks", initiative.ToSummary())]))
			.Returns(
				nameof(IEntityStore.QueryAsync),
				new QueryEntitiesResult([issue.ToSummary()], 1) { OpenBlockers = new Dictionary<string, IReadOnlyList<string>> { [issue.Reference] = [] } }));
		var workspace = NewWorkspace("round-trip");
		var bodyFile = Path.Combine(workspace, "body.md");
		File.WriteAllText(bodyFile, "First line\n\nSecond line\n");

		var created = Printed(Run(workspace, host, "create", "initiative", "--title", "Round trip", "--json"));
		var createdIssue = Printed(Run(workspace, host, "create", "issue", "--title", "The issue", "--parent", initiative.Reference,
			"--status", "in-progress", "--priority", "high", "--category", "technical", "--body-file", bodyFile, "--json"));
		var shown = Printed(Run(workspace, host, "show", issue.Reference, "--json"));
		var listed = Printed(Run(workspace, host, "list", "issue", "--json"));

		await Assert.That(created.GetProperty("operation").GetString()).IsEqualTo("create");
		await Assert.That(created.GetProperty("status").GetString()).IsEqualTo("draft");
		await Assert.That(created.GetProperty("revision").GetInt32()).IsEqualTo(1);
		await Assert.That(createdIssue.GetProperty("status").GetString()).IsEqualTo("in-progress");
		var request = (CreateEntityRequest)host.Stores.EntityScript.CallsOf(nameof(IEntityStore.CreateAsync))[1][3]!;
		await Assert.That(request.Body).IsEqualTo("First line\n\nSecond line\n");
		await Assert.That(request.Priority).IsEqualTo("high");
		await Assert.That(request.Category).IsEqualTo("technical");
		await Assert.That(request.ParentId).IsEqualTo(initiative.Reference);
		var entity = shown.GetProperty("entity");
		await Assert.That(entity.GetProperty("title").GetString()).IsEqualTo("The issue");
		await Assert.That(entity.GetProperty("body").GetString()).IsEqualTo("First line\n\nSecond line\n");
		await Assert.That(entity.GetProperty("priority").GetString()).IsEqualTo("high");
		await Assert.That(entity.GetProperty("type").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(shown.GetProperty("incoming")[0].GetProperty("entity").GetProperty("reference").GetString()).IsEqualTo(initiative.Reference);
		await Assert.That(shown.GetProperty("comments").GetProperty("total").GetInt32()).IsEqualTo(0);
		await Assert.That(listed.GetProperty("total").GetInt32()).IsEqualTo(1);
		await Assert.That(listed.GetProperty("items")[0].EnumerateObject().Select(property => property.Name)).IsEquivalentTo(["id", "reference", "kind", "status", "title"]);
		await Assert.That(listed.GetProperty("openBlockers").EnumerateObject().Single().Name).IsEqualTo(issue.Reference);
	}

	[Test]
	public async Task The_human_output_is_one_line_for_create_and_list_and_a_relation_summary_for_show()
	{
		var initiative = Fixtures.Record("initiative", "Human initiative", "draft", serial: 1);
		var issue = Fixtures.Record("issue", "Human issue", serial: 2);
		await using var host = await StartHostAsync(stores => stores.EntityScript
			.On(nameof(IEntityStore.CreateAsync), arguments => ((CreateEntityRequest)arguments[3]!).Kind == "initiative" ? initiative.ToSummary() : issue.ToSummary())
			.Returns(nameof(IEntityStore.GetDetailsAsync), Fixtures.Details(issue, incoming: [new EntityRelationLink("tracks", initiative.ToSummary())]))
			.On(nameof(IEntityStore.QueryAsync), arguments => ((QueryEntitiesRequest)arguments[2]!).Kind == "issue"
				? new QueryEntitiesResult([issue.ToSummary()], 1)
				: new QueryEntitiesResult([], 0)));
		var workspace = NewWorkspace("human");

		var created = Run(workspace, host, "create", "initiative", "--title", "Human initiative");
		var createdIssue = Run(workspace, host, "create", "issue", "--title", "Human issue", "--parent", initiative.Reference);
		var list = Run(workspace, host, "list", "issue");
		var show = Run(workspace, host, "show", issue.Reference);
		var none = Run(workspace, host, "list", "prd");

		await Assert.That(created).IsEqualTo((0, $"{initiative.Reference} initiative draft Human initiative\n", string.Empty));
		await Assert.That(createdIssue.Out).IsEqualTo($"{issue.Reference} issue todo Human issue\n");
		await Assert.That(list.Out).IsEqualTo($"{issue.Reference} todo Human issue\n");
		await Assert.That(show.Out).IsEqualTo(
			$"{issue.Reference} issue todo Human issue\nIncoming:\n{initiative.Reference} initiative --tracks--> {issue.Reference}\nOutgoing:\nnone\nRelated Plan entries:\nnone\n");
		await Assert.That(none.Out).IsEqualTo("No prd entities found.\n");
	}

	[Test]
	public async Task A_list_sends_the_status_parent_and_limit_filters_and_pretty_json_is_indented()
	{
		var initiative = Fixtures.Record("initiative", "Filters", "draft", serial: 1);
		var one = Fixtures.Summary("issue", "One", "in-progress", serial: 2);
		await using var host = await StartHostAsync(stores => stores.EntityScript
			.Returns(nameof(IEntityStore.QueryAsync), new QueryEntitiesResult([one], 3)));
		var workspace = NewWorkspace("filters");

		var limited = Printed(Run(workspace, host, "list", "issue", "--parent", initiative.Reference, "--status", "todo, in-progress", "--limit", "2", "--json"));
		var pretty = Run(workspace, host, "list", "initiative", "--json", "--pretty");

		var request = (QueryEntitiesRequest)host.Stores.EntityScript.CallsOf(nameof(IEntityStore.QueryAsync))[0][2]!;
		await Assert.That(request.Kind).IsEqualTo("issue");
		await Assert.That(request.Statuses).IsEquivalentTo(["todo", "in-progress"]);
		await Assert.That(request.ParentId).IsEqualTo(initiative.Reference);
		await Assert.That(request.Limit).IsEqualTo(2);
		await Assert.That(limited.GetProperty("total").GetInt32()).IsEqualTo(3);
		await Assert.That(limited.GetProperty("items")[0].GetProperty("title").GetString()).IsEqualTo("One");
		await Assert.That(pretty.Out).StartsWith("{\n  \"items\": [\n    {\n      \"id\":");
		await Assert.That(pretty.Out).EndsWith("\n}\n");
	}

	[Test]
	public async Task The_commands_ask_for_the_project_of_the_workspace_that_runs_them()
	{
		await using var host = await StartHostAsync(stores => stores.EntityScript
			.Returns(nameof(IEntityStore.QueryAsync), new QueryEntitiesResult([], 0)));
		var first = NewWorkspace("first-repo");
		var second = NewWorkspace("second-repo");

		Run(first, host, "list", "initiative", "--json");
		Run(second, host, "list", "initiative", "--json");

		var calls = host.Stores.EntityScript.CallsOf(nameof(IEntityStore.QueryAsync));
		await Assert.That(calls.Count).IsEqualTo(2);
		await Assert.That((string?)calls[0][1]).IsNotNull();
		await Assert.That((string?)calls[1][1]).IsNotNull();
		await Assert.That((string?)calls[0][1]).IsNotEqualTo((string?)calls[1][1]);
	}

	[Test]
	public async Task A_refused_command_prints_one_line_on_stderr_and_nothing_on_stdout()
	{
		await using var host = await StartHostAsync(stores => stores.EntityScript
			.On(nameof(IEntityStore.CreateAsync), _ => throw new EntityException("Entity not found: missing"))
			.On(nameof(IEntityStore.GetDetailsAsync), _ => throw new EntityException("Entity not found: missing")));
		var workspace = NewWorkspace("errors");
		var missingFile = Path.Combine(workspace, "missing.md");

		var cases = new (string[] Args, string Message)[]
		{
			(["create", "bogus", "--title", "x"], "Unknown entity kind: bogus"),
			(["create", "initiative"], "--title is required for create."),
			(["create"], "Missing argument. Usage: create <kind>"),
			(["create", "issue", "--title", "x", "--parent", "missing"], "Entity not found: missing"),
			(["create", "initiative", "--title", "x", "--body-file", missingFile], $"Could not read --body-file {missingFile}: "),
			(["show"], "Missing argument. Usage: show <id>"),
			(["show", "missing"], "Entity not found: missing"),
			(["list"], "Missing argument. Usage: list <kind>"),
			(["list", "bogus"], "Unknown entity kind: bogus"),
			(["list", "issue", "--status", "done,bogus"], "Invalid issue status: bogus"),
			(["list", "issue", "--limit", "0"], "--limit must be a positive integer: 0"),
			(["list", "issue", "--limit", "many"], "--limit must be a positive integer: many"),
		};

		foreach (var (args, message) in cases)
		{
			var human = Run(workspace, host, args);
			var json = Run(workspace, host, [.. args, "--json"]);

			await Assert.That(human.Exit).IsEqualTo(1);
			await Assert.That(human.Out).IsEmpty();
			await Assert.That(human.Err).StartsWith($"agent-logbook {args[0]}: {message}");
			await Assert.That(human.Err.AsSpan().Count('\n')).IsEqualTo(1);
			await Assert.That(json.Exit).IsEqualTo(1);
			await Assert.That(json.Out).IsEmpty();
			await Assert.That(Json(json.Err).GetProperty("error").GetString()).StartsWith(message);
		}
	}

	[Test]
	public async Task Show_prints_the_graph_of_an_initiative_and_the_projection_of_a_plan()
	{
		var initiative = Fixtures.Record("initiative", "Initiative", "draft", serial: 1);
		var issue = Fixtures.Record("issue", "Tracked", serial: 2);
		var plan = Fixtures.Record("plan", "Plan", "draft", serial: 3);
		await using var host = await StartHostAsync(stores => stores.EntityScript
			.Returns(nameof(IEntityStore.GetInitiativeBundleAsync), new InitiativeBundle(initiative, [issue], [], [], [], [issue], [], [], [], [], []))
			.On(nameof(IEntityStore.GetDetailsAsync), arguments => Fixtures.Details((string?)arguments[2] == plan.Reference ? plan : initiative))
			.Returns(nameof(IEntityStore.ListPlanEntriesAsync), (IReadOnlyList<PlanEntryRecord>)[])
			.Returns(nameof(IEntityStore.ListPlanEntryHistoryAsync), (IReadOnlyList<PlanEntryHistoryEntry>)[]));
		var workspace = NewWorkspace("projections");

		var bundle = Run(workspace, host, "show", initiative.Reference);
		var bundleJson = Printed(Run(workspace, host, "show", initiative.Reference, "--json"));
		var planHuman = Run(workspace, host, "show", plan.Reference);
		var planJson = Printed(Run(workspace, host, "show", plan.Reference, "--json"));

		await Assert.That(bundle.Out).IsEqualTo(
			$"{initiative.Reference} draft Initiative\nPRDs: none\nUser Stories: none\nADRs: none\nIssues: {issue.Reference}:todo\nFixes: none\nSub-issues: none\nBlockers: none\nConstrains: none\n");
		await Assert.That(bundleJson.GetProperty("initiative").GetProperty("reference").GetString()).IsEqualTo(initiative.Reference);
		await Assert.That(bundleJson.GetProperty("issues").GetArrayLength()).IsEqualTo(1);
		await Assert.That(bundleJson.GetProperty("versionCoverage").GetArrayLength()).IsEqualTo(0);
		await Assert.That(planHuman.Out).EndsWith("Related Plan entries:\nnone\nCurrent Plan:\nQuestions: none\nDecisions: none\nIncluded scope: none\nExcluded scope: none\nConstraints: none\nPreferences: none\nConsiderations: none\nHistory:\nnone\n");
		await Assert.That(planJson.GetProperty("current").GetArrayLength()).IsEqualTo(7);
		await Assert.That(planJson.GetProperty("current")[0].GetProperty("title").GetString()).IsEqualTo("Questions");
		await Assert.That(planJson.GetProperty("history").GetArrayLength()).IsEqualTo(0);
		await Assert.That(planJson.GetProperty("entity").GetProperty("kind").GetString()).IsEqualTo("plan");
	}

	[Test]
	public async Task When_no_host_can_start_the_commands_fail_with_the_reason()
	{
		var workspace = NewWorkspace("no-host");
		var emptyHome = ServeProcess.NewShipyardHome();

		foreach (var args in new[] { new[] { "create", "initiative", "--title", "x" }, ["show", "x"], ["list", "issue"] })
		{
			var run = await AutoStart.CliProcess.RunWithAsync(
				workspace, emptyHome, [(FixedAnswers.StartErrorVariable, "the store is not reachable")], args);

			await Assert.That(run.Exit).IsEqualTo(1);
			await Assert.That(run.Out).IsEmpty();
			await Assert.That(run.Err).StartsWith($"agent-logbook {args[0]}: The Local API host did not start.");
		}
	}

	[Test]
	public async Task The_help_of_the_commands_names_the_values_of_the_workflow()
	{
		var workspace = NewWorkspace("help");
		var home = ServeProcess.NewShipyardHome();
		var stdout = new StringWriter();

		var exit = CliApp.Run(["create", "--help"], stdout, new StringWriter(), workspace, name => name == AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.HomeVariable ? home : null);

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(stdout.ToString()).Contains("kind | Entity kind to create. | required | allowed: project, epic, version, initiative, prd, userStory, adr, issue, debt, handoff, plan");
		await Assert.That(stdout.ToString()).Contains("--title <title> | Entity title. | required");
		await Assert.That(stdout.ToString()).Contains("allowed: active, approved, archived, blocked, current, deferred, done, draft, in-progress, open, paused, ready, resolved, superseded, todo");
		await Assert.That(stdout.ToString()).Contains("--link <relationType> <targetId> | Create a relation from the new entity to a target.").And.DoesNotContain("--db");
	}
}
