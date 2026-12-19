using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Mcp;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// End-to-end CLI and MCP Code Mode tests for Project settings (`alog project settings ...`),
/// Asana board/column discovery (`alog asana boards`, `alog asana columns`), and Push to board
/// (`alog asana push-to-board`) over FakeLocalHost with a stubbed Asana HTTP handler.
/// </summary>
public class ProjectSettingsAndBoardCommandTests
{
	private sealed class StubCredentialProvider(string? token) : IAsanaCredentialProvider
	{
		public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
			token is not null
				? Task.FromResult(token)
				: Task.FromException<string>(new AsanaCredentialException("No Asana Personal Access Token is configured."));

		public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new AsanaCredentialStatus(
				token is not null,
				token is not null ? AsanaCredentialSource.Environment : AsanaCredentialSource.None,
				token is not null,
				false,
				"/tmp/asana-credentials.json"));
	}

	private sealed class RecordingAsanaHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		public List<(HttpMethod Method, Uri? Uri, string? Body)> Requests { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
			Requests.Add((request.Method, request.RequestUri, body));
			return respond(request);
		}
	}

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-proj-settings-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, Func<string, string?> environment, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static ScriptedStores CreateStatefulStores(out Func<ExternalTrackerLinkRecord?> getCurrentLink)
	{
		var stores = new ScriptedStores();
		var settingsDoc = ProjectSettingsDocument.Empty;
		var revision = 0;
		string? updatedAt = null;
		ExternalTrackerLinkRecord? currentLink = null;
		getCurrentLink = () => currentLink;

		var initiative = Fixtures.Record("initiative", "Board Push Initiative", status: "active", serial: 1);
		var issueDone = Fixtures.Record("issue", "Done Issue", status: "done", serial: 2);
		var issueTodo = Fixtures.Record("issue", "Todo Issue", status: "todo", serial: 3);
		var bundle = new InitiativeBundle(
			initiative,
			[initiative, issueDone, issueTodo],
			[],
			[],
			[],
			[issueDone, issueTodo],
			[],
			[],
			[],
			[],
			[]);

		stores.EntityScript
			.On(nameof(IEntityStore.GetInitiativeBundleAsync), _ => bundle);

		stores.ProjectSettingsScript
			.On(nameof(IProjectSettingsStore.GetAsync), args =>
				new ProjectSettingsRecord((string)args[1]!, settingsDoc, revision, updatedAt))
			.On(nameof(IProjectSettingsStore.UpsertAsync), args =>
			{
				settingsDoc = ProjectSettingsContract.Normalize((ProjectSettingsDocument)args[2]!);
				revision++;
				updatedAt = $"2026-12-19T12:00:0{revision}.000Z";
				return new ProjectSettingsRecord((string)args[1]!, settingsDoc, revision, updatedAt);
			})
			.On(nameof(IProjectSettingsStore.ClearProviderAsync), args =>
			{
				var provider = ProjectSettingsContract.NormalizeProvider((string)args[2]!);
				if (provider == "asana")
				{
					settingsDoc = settingsDoc with
					{
						ExternalTrackers = settingsDoc.ExternalTrackers with { Asana = null },
					};
				}

				revision++;
				updatedAt = $"2026-12-19T12:00:0{revision}.000Z";
				return new ProjectSettingsRecord((string)args[1]!, settingsDoc, revision, updatedAt);
			});

		stores.ExternalTrackerLinkScript
			.On(nameof(IExternalTrackerLinkStore.GetAsync), _ => currentLink)
			.On(nameof(IExternalTrackerLinkStore.CreateAsync), args =>
			{
				var req = (CreateExternalTrackerLinkRequest)args[2]!;
				if (currentLink is not null)
				{
					throw new ExternalTrackerLinkConflictError(
						$"Initiative {currentLink.InitiativeReference} already has an '{currentLink.Provider}' External-tracker link.",
						currentLink.InitiativeId,
						currentLink.InitiativeReference,
						currentLink.Provider,
						currentLink.Id,
						currentLink.ParentExternalId);
				}

				currentLink = new ExternalTrackerLinkRecord(
					"link-board-1",
					initiative.Id,
					initiative.Reference,
					req.Provider!,
					req.ParentExternalId!,
					req.ManagedSubtaskId,
					null,
					null,
					"2026-12-19T12:05:00.000Z",
					"2026-12-19T12:05:00.000Z");
				return currentLink;
			})
			.On(nameof(IExternalTrackerLinkStore.UpdatePushMetadataAsync), args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				currentLink = currentLink! with
				{
					ManagedSubtaskId = req.ManagedSubtaskId ?? currentLink.ManagedSubtaskId,
					LastPushAt = req.LastPushAt ?? "2026-12-19T12:06:00.000Z",
					LastPushHash = req.LastPushHash,
					UpdatedAt = "2026-12-19T12:06:00.000Z",
				};
				return currentLink;
			});

		return stores;
	}

	private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
	{
		Content = new StringContent(json, Encoding.UTF8, "application/json"),
	};

	private static RecordingAsanaHandler CreateStandardAsanaHandler(bool failSubtaskCreate = false) =>
		new(request =>
		{
			var method = request.Method;
			var path = request.RequestUri!.AbsolutePath;
			var query = request.RequestUri.Query;

			if (method == HttpMethod.Get && path.EndsWith("/workspaces", StringComparison.Ordinal))
			{
				return JsonOk("""{"data":[{"gid":"9001","name":"Engineering Workspace"}]}""");
			}

			if (method == HttpMethod.Get && path.EndsWith("/projects", StringComparison.Ordinal))
			{
				if (query.Contains("workspace=9002", StringComparison.Ordinal))
				{
					return JsonOk("""{"data":[{"gid":"1202222222222222","name":"Ops Board","archived":false,"permalink_url":"https://app.asana.com/0/1202222222222222/board","workspace":{"gid":"9002","name":"Ops Workspace"}}]}""");
				}

				return JsonOk("""{"data":[{"gid":"1201111111111111","name":"Product Roadmap","archived":false,"permalink_url":"https://app.asana.com/0/1201111111111111/board","workspace":{"gid":"9001","name":"Engineering Workspace"}}]}""");
			}

			if (method == HttpMethod.Get && path.EndsWith("/projects/1201111111111111", StringComparison.Ordinal))
			{
				return JsonOk("""{"data":{"gid":"1201111111111111","name":"Product Roadmap","archived":false,"permalink_url":"https://app.asana.com/0/1201111111111111/board","workspace":{"gid":"9001","name":"Engineering Workspace"}}}""");
			}

			if (method == HttpMethod.Get && path.EndsWith("/projects/1201111111111111/sections", StringComparison.Ordinal))
			{
				return JsonOk("""{"data":[{"gid":"5001","name":"Backlog"},{"gid":"5002","name":"In Progress"}]}""");
			}

			if (method == HttpMethod.Post && path.EndsWith("/tasks", StringComparison.Ordinal))
			{
				return JsonOk("""{"data":{"gid":"7001","name":"Board Push Initiative","completed":false,"permalink_url":"https://app.asana.com/0/1201111111111111/7001"}}""");
			}

			if (method == HttpMethod.Post && path.EndsWith("/tasks/7001/subtasks", StringComparison.Ordinal))
			{
				if (failSubtaskCreate)
				{
					return new HttpResponseMessage(HttpStatusCode.InternalServerError)
					{
						Content = new StringContent("""{"errors":[{"message":"Asana subtask creation failed"}]}""", Encoding.UTF8, "application/json"),
					};
				}

				return JsonOk("""{"data":{"gid":"7002","name":"Logbook Progress: Board Push Initiative","completed":false,"permalink_url":"https://app.asana.com/0/1201111111111111/7002"}}""");
			}

			return new HttpResponseMessage(HttpStatusCode.NotFound);
		});

	[Test]
	public async Task Cli_project_settings_and_asana_discovery_commands_work_in_human_and_json_modes_without_touching_user_settings()
	{
		using var handler = CreateStandardAsanaHandler();
		using var httpClient = new HttpClient(handler);
		var credentialProvider = new StubCredentialProvider("test-pat");
		using var asanaClient = new AsanaApiClient(credentialProvider, httpClient);

		var stores = CreateStatefulStores(out _);
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient, asanaCredentialProvider: credentialProvider);
		var workspace = NewWorkspace("cli-proj-settings");

		// 1. project settings show (empty) - human & json
		var showEmptyHuman = Run(workspace, host.Environment, "project", "settings", "show");
		await Assert.That(showEmptyHuman.Exit).IsEqualTo(0);
		await Assert.That(showEmptyHuman.Out).Contains("Asana: not configured");

		var showEmptyJson = Run(workspace, host.Environment, "project", "settings", "show", "--json");
		await Assert.That(showEmptyJson.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(showEmptyJson.Out).GetProperty("command").GetString()).IsEqualTo("project-settings-show");
		await Assert.That(JsonElement.Parse(showEmptyJson.Out).GetProperty("revision").GetInt32()).IsEqualTo(0);

		// 2. asana boards - human & json
		var boardsHuman = Run(workspace, host.Environment, "asana", "boards");
		await Assert.That(boardsHuman.Exit).IsEqualTo(0);
		await Assert.That(boardsHuman.Out).Contains("Product Roadmap (1201111111111111)");
		await Assert.That(boardsHuman.Out).Contains("Engineering Workspace");

		var boardsJson = Run(workspace, host.Environment, "asana", "boards", "--workspace", "9002", "--json");
		await Assert.That(boardsJson.Exit).IsEqualTo(0);
		var boardsDoc = JsonElement.Parse(boardsJson.Out);
		await Assert.That(boardsDoc.GetProperty("command").GetString()).IsEqualTo("asana-boards");
		await Assert.That(boardsDoc.GetProperty("boards")[0].GetProperty("gid").GetString()).IsEqualTo("1202222222222222");

		// 3. asana columns - human & json
		var colsHuman = Run(workspace, host.Environment, "asana", "columns", "https://app.asana.com/0/1201111111111111/board");
		await Assert.That(colsHuman.Exit).IsEqualTo(0);
		await Assert.That(colsHuman.Out).Contains("Product Roadmap (1201111111111111)");
		await Assert.That(colsHuman.Out).Contains("Backlog (5001)");
		await Assert.That(colsHuman.Out).Contains("In Progress (5002)");

		var colsJson = Run(workspace, host.Environment, "asana", "columns", "1201111111111111", "--json");
		await Assert.That(colsJson.Exit).IsEqualTo(0);
		var colsDoc = JsonElement.Parse(colsJson.Out);
		await Assert.That(colsDoc.GetProperty("command").GetString()).IsEqualTo("asana-columns");
		await Assert.That(colsDoc.GetProperty("columns").GetArrayLength()).IsEqualTo(2);

		// 4. project settings asana set - missing --board fails clearly
		var missingBoard = Run(workspace, host.Environment, "project", "settings", "asana", "set");
		await Assert.That(missingBoard.Exit).IsEqualTo(1);
		await Assert.That(missingBoard.Err).Contains("--board");

		// 5. project settings asana set - human & json
		var setHuman = Run(workspace, host.Environment, "project", "settings", "asana", "set", "--board", "https://app.asana.com/0/1201111111111111/board", "--column", "Backlog");
		await Assert.That(setHuman.Exit).IsEqualTo(0);
		await Assert.That(setHuman.Out).Contains("Product Roadmap (1201111111111111)");
		await Assert.That(setHuman.Out).Contains("Backlog (5001)");

		var showConfiguredHuman = Run(workspace, host.Environment, "project", "settings", "show");
		await Assert.That(showConfiguredHuman.Exit).IsEqualTo(0);
		await Assert.That(showConfiguredHuman.Out).Contains("Asana board: Product Roadmap (1201111111111111)");
		await Assert.That(showConfiguredHuman.Out).Contains("Asana default column: Backlog (5001)");

		var setJson = Run(workspace, host.Environment, "project", "settings", "asana", "set", "--board", "1201111111111111", "--column", "5002", "--json");
		await Assert.That(setJson.Exit).IsEqualTo(0);
		var setDoc = JsonElement.Parse(setJson.Out);
		await Assert.That(setDoc.GetProperty("command").GetString()).IsEqualTo("project-settings-asana-set");
		await Assert.That(setDoc.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana").GetProperty("defaultColumnGid").GetString()).IsEqualTo("5002");

		// 6. project settings asana clear - human & json
		var clearHuman = Run(workspace, host.Environment, "project", "settings", "asana", "clear");
		await Assert.That(clearHuman.Exit).IsEqualTo(0);
		await Assert.That(clearHuman.Out).Contains("Cleared Asana Project settings");

		var clearJson = Run(workspace, host.Environment, "project", "settings", "asana", "clear", "--json");
		await Assert.That(clearJson.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(clearJson.Out).GetProperty("command").GetString()).IsEqualTo("project-settings-asana-clear");

		// 7. User settings (`alog settings get`) remain untouched
		var userSettings = Run(workspace, host.Environment, "settings", "get", "--json");
		await Assert.That(userSettings.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(userSettings.Out).GetProperty("command").GetString()).IsEqualTo("settings-get");
	}

	[Test]
	public async Task Cli_asana_push_to_board_handles_unconfigured_board_happy_path_column_override_and_conflict()
	{
		using var handler = CreateStandardAsanaHandler();
		using var httpClient = new HttpClient(handler);
		var credentialProvider = new StubCredentialProvider("test-pat");
		using var asanaClient = new AsanaApiClient(credentialProvider, httpClient);

		var stores = CreateStatefulStores(out _);
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient, asanaCredentialProvider: credentialProvider);
		var workspace = NewWorkspace("cli-push-to-board");

		// Unconfigured board error (human & json)
		var unconfiguredHuman = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1");
		await Assert.That(unconfiguredHuman.Exit).IsEqualTo(1);
		await Assert.That(unconfiguredHuman.Err).Contains("No Asana board is configured in Project settings");

		var unconfiguredJson = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1", "--json");
		await Assert.That(unconfiguredJson.Exit).IsEqualTo(1);
		await Assert.That(JsonElement.Parse(unconfiguredJson.Err).GetProperty("error").GetString()).Contains("No Asana board is configured in Project settings");

		// Configure board with default column
		var setRes = Run(workspace, host.Environment, "project", "settings", "asana", "set", "--board", "1201111111111111", "--column", "Backlog");
		await Assert.That(setRes.Exit).IsEqualTo(0);

		// Happy path push-to-board with --column override (--json)
		var pushJson = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1", "--column", "In Progress", "--json");
		await Assert.That(pushJson.Exit).IsEqualTo(0);
		var pushDoc = JsonElement.Parse(pushJson.Out);
		await Assert.That(pushDoc.GetProperty("command").GetString()).IsEqualTo("asana-push-to-board");
		await Assert.That(pushDoc.GetProperty("boardGid").GetString()).IsEqualTo("1201111111111111");
		await Assert.That(pushDoc.GetProperty("columnGid").GetString()).IsEqualTo("5002");
		await Assert.That(pushDoc.GetProperty("parentTask").GetProperty("gid").GetString()).IsEqualTo("7001");
		await Assert.That(pushDoc.GetProperty("subtask").GetProperty("gid").GetString()).IsEqualTo("7002");

		// Already-linked conflict error (human & json)
		var conflictHuman = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1");
		await Assert.That(conflictHuman.Exit).IsEqualTo(1);
		await Assert.That(conflictHuman.Err).Contains("already has a 'asana' External-tracker link");

		var conflictJson = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1", "--json");
		await Assert.That(conflictJson.Exit).IsEqualTo(1);
		await Assert.That(JsonElement.Parse(conflictJson.Err).GetProperty("error").GetString()).Contains("already has a 'asana' External-tracker link");
	}

	[Test]
	public async Task Cli_asana_push_to_board_human_output_and_partial_failure_error_surface_parent_task_gid_and_url()
	{
		// Part A: Human output on happy path
		using (var okHandler = CreateStandardAsanaHandler())
		using (var okHttp = new HttpClient(okHandler))
		using (var okAsana = new AsanaApiClient(new StubCredentialProvider("test-pat"), okHttp))
		{
			var stores = CreateStatefulStores(out _);
			await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: okAsana, asanaCredentialProvider: new StubCredentialProvider("test-pat"));
			var workspace = NewWorkspace("cli-push-human");

			await Assert.That(Run(workspace, host.Environment, "project", "settings", "asana", "set", "--board", "1201111111111111", "--column", "Backlog").Exit).IsEqualTo(0);
			var pushHuman = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1");
			await Assert.That(pushHuman.Exit).IsEqualTo(0);
			await Assert.That(pushHuman.Out).Contains("Product Roadmap (1201111111111111)");
			await Assert.That(pushHuman.Out).Contains("Backlog (5001)");
			await Assert.That(pushHuman.Out).Contains("Parent task: Board Push Initiative (7001)");
			await Assert.That(pushHuman.Out).Contains("Managed subtask: 7002");
		}

		// Part B: Partial failure retains link and surfaces parent task GID + URL in human and --json modes
		using (var failHandler = CreateStandardAsanaHandler(failSubtaskCreate: true))
		using (var failHttp = new HttpClient(failHandler))
		using (var failAsana = new AsanaApiClient(new StubCredentialProvider("test-pat"), failHttp))
		{
			var stores = CreateStatefulStores(out var getLink);
			await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: failAsana, asanaCredentialProvider: new StubCredentialProvider("test-pat"));
			var workspace = NewWorkspace("cli-push-partial");

			await Assert.That(Run(workspace, host.Environment, "project", "settings", "asana", "set", "--board", "1201111111111111").Exit).IsEqualTo(0);

			var partialJson = Run(workspace, host.Environment, "asana", "push-to-board", "INIT_1", "--json");
			await Assert.That(partialJson.Exit).IsEqualTo(1);
			var errDoc = JsonElement.Parse(partialJson.Err);
			await Assert.That(errDoc.GetProperty("partialFailure").GetBoolean()).IsTrue();
			await Assert.That(errDoc.GetProperty("parentTaskGid").GetString()).IsEqualTo("7001");
			await Assert.That(errDoc.GetProperty("parentTaskUrl").GetString()).IsEqualTo("https://app.asana.com/0/1201111111111111/7001");
			await Assert.That(errDoc.GetProperty("error").GetString()).Contains("7001").And.Contains("retry normal Push");

			// Link was retained in storage
			await Assert.That(getLink()).IsNotNull();
			await Assert.That(getLink()!.ParentExternalId).IsEqualTo("7001");
		}
	}

	[Test]
	public async Task Mcp_code_mode_exposes_project_settings_and_board_operations_without_adding_external_tools()
	{
		using var handler = CreateStandardAsanaHandler();
		using var httpClient = new HttpClient(handler);
		var credentialProvider = new StubCredentialProvider("test-pat");
		using var asanaClient = new AsanaApiClient(credentialProvider, httpClient);

		var stores = CreateStatefulStores(out _);
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient, asanaCredentialProvider: credentialProvider);
		var workspace = NewWorkspace("mcp-proj-settings");

		// Default MCP mode (no flags) must expose ONLY the 3 Code Mode tools
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, []);
		await mcp.InitializeAsync();
		var tools = (await mcp.RequestAsync("tools/list", new JsonObject()))["result"]!["tools"]!.AsArray();
		await Assert.That(tools.Select(tool => tool!["name"]!.GetValue<string>()).ToArray())
			.IsEquivalentTo(["search_api", "run_code_read", "run_code_write"]);

		// Discoverable via search_api
		var searchRes = await mcp.CallToolAsync("search_api", new JsonObject { ["query"] = "projectSettings" });
		var searchPayload = JsonNode.Parse(searchRes["content"]![0]!["text"]!.GetValue<string>())!;
		var projectSettingsOps = searchPayload["operations"]!.AsArray().Select(op => op!["operation"]!.GetValue<string>()).ToArray();
		await Assert.That(projectSettingsOps).IsEquivalentTo([
			"entities.projectSettingsShow",
			"entities.projectSettingsUpsert",
			"entities.projectSettingsSetAsana",
			"entities.projectSettingsClear",
		]);

		// Read operations work via run_code_read
		var readScript = """
			const [settings, credStatus, boards, columns] = await Promise.all([
				logbook.entities.projectSettingsShow(),
				logbook.entities.asanaCredentialStatus(),
				logbook.entities.asanaBoards(),
				logbook.entities.asanaColumns({ board: "https://app.asana.com/0/1201111111111111/board" }),
			]);
			return { settings, credStatus, boards, columns };
			""";
		var readRes = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = readScript });
		await Assert.That(readRes["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var readPayload = JsonNode.Parse(readRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(readPayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(readPayload["value"]!["settings"]!["revision"]!.GetValue<int>()).IsEqualTo(0);
		await Assert.That(readPayload["value"]!["credStatus"]!["configured"]!.GetValue<bool>()).IsTrue();
		await Assert.That(readPayload["value"]!["boards"]!["boards"]!.AsArray().Count).IsEqualTo(1);
		await Assert.That(readPayload["value"]!["columns"]!["sections"]!.AsArray().Count).IsEqualTo(2);

		// Write operations are rejected in run_code_read before touching storage
		foreach (var blockedCall in new[]
		{
			"""await logbook.entities.projectSettingsSetAsana({ board: "1201111111111111" });""",
			"""await logbook.entities.projectSettingsUpsert({ settings: { externalTrackers: {} } });""",
			"""await logbook.entities.projectSettingsClear({ provider: "asana" });""",
			"""await logbook.entities.asanaPushToBoard({ initiativeId: "INIT_1" });""",
		})
		{
			var rejected = await mcp.CallToolAsync("run_code_read", new JsonObject { ["project"] = "test-project", ["code"] = blockedCall });
			await Assert.That(rejected["isError"]!.GetValue<bool>()).IsTrue();
			var rejectedPayload = JsonNode.Parse(rejected["content"]![0]!["text"]!.GetValue<string>())!;
			await Assert.That(rejectedPayload["ok"]!.GetValue<bool>()).IsFalse();
		}

		await Assert.That(stores.ProjectSettingsScript.CallsOf(nameof(IProjectSettingsStore.UpsertAsync)).Count).IsEqualTo(0);
		await Assert.That(stores.ProjectSettingsScript.CallsOf(nameof(IProjectSettingsStore.ClearProviderAsync)).Count).IsEqualTo(0);

		// Write operations execute via run_code_write
		var writeScript = """
			const setRes = await logbook.entities.projectSettingsSetAsana({
				board: "1201111111111111",
				defaultColumn: "Backlog",
			});
			const pushRes = await logbook.entities.asanaPushToBoard({
				initiativeId: "INIT_1",
				column: "In Progress",
			});
			const upsertRes = await logbook.entities.projectSettingsUpsert({
				settings: {
					externalTrackers: {
						asana: {
							boardGid: "1201111111111111",
							boardName: "Product Roadmap",
							defaultColumnGid: "5002",
							defaultColumnName: "In Progress",
						},
					},
				},
			});
			const clearRes = await logbook.entities.projectSettingsClear({ provider: "asana" });
			return {
				setColumnGid: setRes.settings.externalTrackers.asana.defaultColumnGid,
				parentGid: pushRes.parentTask.gid,
				subtaskGid: pushRes.subtask.gid,
				pushColumnGid: pushRes.columnGid,
				upsertColumnGid: upsertRes.settings.externalTrackers.asana.defaultColumnGid,
				clearedAsana: clearRes.settings.externalTrackers.asana ?? null,
			};
			""";
		var writeRes = await mcp.CallToolAsync("run_code_write", new JsonObject { ["project"] = "test-project", ["code"] = writeScript });
		await Assert.That(writeRes["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var writePayload = JsonNode.Parse(writeRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(writePayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(writePayload["value"]!["setColumnGid"]!.GetValue<string>()).IsEqualTo("5001");
		await Assert.That(writePayload["value"]!["parentGid"]!.GetValue<string>()).IsEqualTo("7001");
		await Assert.That(writePayload["value"]!["subtaskGid"]!.GetValue<string>()).IsEqualTo("7002");
		await Assert.That(writePayload["value"]!["pushColumnGid"]!.GetValue<string>()).IsEqualTo("5002");
		await Assert.That(writePayload["value"]!["upsertColumnGid"]!.GetValue<string>()).IsEqualTo("5002");
		await Assert.That(writePayload["value"]!["clearedAsana"]).IsNull();
	}
}
