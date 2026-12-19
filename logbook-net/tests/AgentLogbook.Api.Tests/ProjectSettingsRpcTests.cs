using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// JSON-RPC tests for generic Project settings get, upsert, provider clear, Asana board/column resolution, discovery, and credential status.
/// </summary>
public class ProjectSettingsRpcTests
{
	private sealed class StubCredentialProvider(
		string? token,
		AsanaCredentialSource source = AsanaCredentialSource.Environment,
		bool environmentConfigured = true,
		bool localFileConfigured = false,
		string localFilePath = "/Users/tester/.shipyard/logbook/asana-credentials.json") : IAsanaCredentialProvider
	{
		public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
			token is not null
				? Task.FromResult(token)
				: Task.FromException<string>(new AsanaCredentialException("No Asana Personal Access Token is configured."));

		public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new AsanaCredentialStatus(
				token is not null,
				token is not null ? source : AsanaCredentialSource.None,
				token is not null && environmentConfigured,
				token is not null && localFileConfigured,
				localFilePath));
	}

	private sealed class RecordingAsanaHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		public List<(HttpMethod Method, Uri? Uri)> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add((request.Method, request.RequestUri));
			return Task.FromResult(respond(request));
		}
	}

	private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
		new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
	[Test]
	public async Task Get_upsert_and_clear_provider_forward_tenant_project_and_normalized_inputs_to_store()
	{
		var stores = new FakeStores();
		stores.ProjectSettings
			.Returns("GetAsync", new ProjectSettingsRecord("proj-id", ProjectSettingsDocument.Empty, 0, null))
			.On("UpsertAsync", args =>
			{
				var doc = (ProjectSettingsDocument)args[2]!;
				return new ProjectSettingsRecord("proj-id", doc, 1, "2026-12-19T12:00:00.000Z");
			})
			.Returns("ClearProviderAsync", new ProjectSettingsRecord("proj-id", ProjectSettingsDocument.Empty, 2, "2026-12-19T12:05:00.000Z"));

		await using var host = await TestApi.StartAsync(stores);

		var empty = await TestApi.ResultAsync(host, ProjectSettingsRpc.GetMethod, projectIdentity: "proj-alpha");
		await Assert.That(empty.GetProperty("projectId").GetString()).IsEqualTo("proj-id");
		await Assert.That(empty.GetProperty("revision").GetInt32()).IsEqualTo(0);
		await Assert.That(empty.GetProperty("updatedAt").ValueKind).IsEqualTo(System.Text.Json.JsonValueKind.Null);

		var upserted = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.UpsertMethod,
			new
			{
				settings = new
				{
					externalTrackers = new
					{
						asana = new
						{
							workspaceGid = " 111 ",
							workspaceName = " Engineering ",
							boardGid = " 222 ",
							boardName = " Roadmap ",
							defaultColumnGid = " 333 ",
							defaultColumnName = " Backlog ",
						},
					},
				},
			},
			projectIdentity: "proj-alpha");

		await Assert.That(upserted.GetProperty("revision").GetInt32()).IsEqualTo(1);
		var asana = upserted.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana");
		await Assert.That(asana.GetProperty("boardGid").GetString()).IsEqualTo("222");
		await Assert.That(asana.GetProperty("workspaceName").GetString()).IsEqualTo("Engineering");

		var cleared = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.ClearProviderMethod,
			new { provider = "  Asana  " },
			projectIdentity: "proj-alpha");

		await Assert.That(cleared.GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(cleared.GetProperty("settings").GetProperty("externalTrackers").TryGetProperty("asana", out _)).IsFalse();

		var clearCall = stores.ProjectSettings.Single("ClearProviderAsync");
		await Assert.That(clearCall.Arguments[1]).IsEqualTo("proj-alpha");
		await Assert.That(clearCall.Arguments[2]).IsEqualTo("asana");
	}

	[Test]
	public async Task Upsert_rejects_secret_fields_and_invalid_parameters_before_calling_store()
	{
		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores);

		var secretError = await TestApi.CallAsync(
			host,
			ProjectSettingsRpc.UpsertMethod,
			new
			{
				settings = new
				{
					externalTrackers = new
					{
						asana = new
						{
							boardGid = "222",
							personalAccessToken = "1/secret-pat",
						},
					},
				},
			},
			projectIdentity: "proj-alpha");

		await Assert.That(secretError.TryGetProperty("error", out var error)).IsTrue();
		await Assert.That(error.GetProperty("message").GetString()).Contains("secrets");

		var missingBoardError = await TestApi.CallAsync(
			host,
			ProjectSettingsRpc.UpsertMethod,
			new { settings = new { externalTrackers = new { asana = new { boardGid = " " } } } },
			projectIdentity: "proj-alpha");

		await Assert.That(missingBoardError.TryGetProperty("error", out var boardError)).IsTrue();
		await Assert.That(boardError.GetProperty("message").GetString()).Contains("boardGid");
		await Assert.That(stores.ProjectSettings.Calls).IsEmpty();
	}

	[Test]
	public async Task Set_asana_resolves_pasted_board_url_and_optional_column_and_caches_display_names()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			if (path.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Engineering Roadmap","archived":false,"permalink_url":"https://app.asana.com/0/120555666777888","workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			if (path.EndsWith("/projects/120555666777888/sections", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120900000000001","name":"Backlog"},{"gid":"120900000000002","name":"In Progress"}]}
					""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("secret-pat-value"), httpClient);

		ProjectSettingsDocument storedDoc = ProjectSettingsDocument.Empty;
		var revision = 0;
		var stores = new FakeStores();
		stores.ProjectSettings
			.On("GetAsync", _ => new ProjectSettingsRecord("proj-id", storedDoc, revision, revision == 0 ? null : "2026-12-19T12:00:00.000Z"))
			.On("UpsertAsync", args =>
			{
				storedDoc = (ProjectSettingsDocument)args[2]!;
				revision++;
				return new ProjectSettingsRecord("proj-id", storedDoc, revision, "2026-12-19T12:01:00.000Z");
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var savedByUrlAndName = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new
			{
				board = "https://app.asana.com/1/120111222333444/project/120555666777888/board",
				defaultColumn = "in progress",
			},
			projectIdentity: "proj-alpha");

		var asana = savedByUrlAndName.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana");
		await Assert.That(asana.GetProperty("workspaceGid").GetString()).IsEqualTo("120111222333444");
		await Assert.That(asana.GetProperty("workspaceName").GetString()).IsEqualTo("Arcmantle");
		await Assert.That(asana.GetProperty("boardGid").GetString()).IsEqualTo("120555666777888");
		await Assert.That(asana.GetProperty("boardName").GetString()).IsEqualTo("Engineering Roadmap");
		await Assert.That(asana.GetProperty("defaultColumnGid").GetString()).IsEqualTo("120900000000002");
		await Assert.That(asana.GetProperty("defaultColumnName").GetString()).IsEqualTo("In Progress");

		var savedWithoutColumn = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888" },
			projectIdentity: "proj-alpha");

		var asanaNoCol = savedWithoutColumn.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana");
		await Assert.That(asanaNoCol.GetProperty("boardGid").GetString()).IsEqualTo("120555666777888");
		await Assert.That(asanaNoCol.GetProperty("boardName").GetString()).IsEqualTo("Engineering Roadmap");
		await Assert.That(asanaNoCol.GetProperty("defaultColumnGid").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(asanaNoCol.GetProperty("defaultColumnName").ValueKind).IsEqualTo(JsonValueKind.Null);
	}

	[Test]
	public async Task Set_asana_rejects_unknown_column_and_secret_fields_before_saving()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			if (path.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Engineering Roadmap","archived":false,"workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			if (path.EndsWith("/projects/120555666777888/sections", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"120900000000001","name":"Backlog"}]}""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("secret-pat-value"), httpClient);

		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var secretEnvelope = await TestApi.CallAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888", accessToken = "1/secret" },
			projectIdentity: "proj-alpha");
		await Assert.That(secretEnvelope.TryGetProperty("error", out var secretError)).IsTrue();
		await Assert.That(secretError.GetProperty("message").GetString()).Contains("secrets");

		var unknownColEnvelope = await TestApi.CallAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888", defaultColumn = "Does Not Exist" },
			projectIdentity: "proj-alpha");
		await Assert.That(unknownColEnvelope.TryGetProperty("error", out var colError)).IsTrue();
		await Assert.That(colError.GetProperty("message").GetString()).Contains("Does Not Exist");
		await Assert.That(stores.ProjectSettings.CallsTo("UpsertAsync")).IsEmpty();
	}

	[Test]
	public async Task Set_asana_rejects_ambiguous_column_name_and_credential_status_reports_unconfigured_state()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			if (path.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Engineering Roadmap","archived":false,"workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			if (path.EndsWith("/projects/120555666777888/sections", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120900000000001","name":"Ready"},{"gid":"120900000000002","name":"Ready"}]}
					""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});
		var unconfiguredProvider = new StubCredentialProvider(null);
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient, asanaCredentialProvider: unconfiguredProvider);

		var status = await TestApi.ResultAsync(host, ExternalTrackerLinkRpc.GetCredentialStatusMethod);
		await Assert.That(status.GetProperty("configured").GetBoolean()).IsFalse();
		await Assert.That(status.GetProperty("source").GetString()).IsEqualTo("none");
		await Assert.That(status.GetProperty("environmentConfigured").GetBoolean()).IsFalse();
		await Assert.That(status.GetProperty("localFileConfigured").GetBoolean()).IsFalse();

		var ambiguous = await TestApi.CallAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888", defaultColumn = "Ready" },
			projectIdentity: "proj-alpha");
		await Assert.That(ambiguous.TryGetProperty("error", out var error)).IsTrue();
		await Assert.That(error.GetProperty("message").GetString()).Contains("Multiple Asana columns");
		await Assert.That(stores.ProjectSettings.CallsTo("UpsertAsync")).IsEmpty();
	}

	[Test]
	public async Task Credential_status_and_live_board_and_section_discovery_rpc_work_without_exposing_token()
	{
		const string secretToken = "1/super-secret-asana-pat-do-not-leak";
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			var query = request.RequestUri.Query;
			if (path.EndsWith("/workspaces", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"120111222333444","name":"Arcmantle"}]}""");
			}

			if (path.EndsWith("/projects", StringComparison.Ordinal) && query.Contains("workspace=120111222333444", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120555666777888","name":"Engineering Roadmap","archived":false,"permalink_url":"https://app.asana.com/0/120555666777888","workspace":{"gid":"120111222333444","name":"Arcmantle"}}]}
					""");
			}

			if (path.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Engineering Roadmap","archived":false,"permalink_url":"https://app.asana.com/0/120555666777888","workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			if (path.EndsWith("/projects/120555666777888/sections", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120900000000001","name":"Backlog"},{"gid":"120900000000002","name":"In Progress"}]}
					""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});

		var credProvider = new StubCredentialProvider(
			secretToken,
			source: AsanaCredentialSource.LocalFile,
			environmentConfigured: false,
			localFileConfigured: true);
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(credProvider, httpClient);

		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient, asanaCredentialProvider: credProvider);

		var status = await TestApi.ResultAsync(host, ExternalTrackerLinkRpc.GetCredentialStatusMethod);
		await Assert.That(status.GetProperty("provider").GetString()).IsEqualTo("asana");
		await Assert.That(status.GetProperty("configured").GetBoolean()).IsTrue();
		await Assert.That(status.GetProperty("source").GetString()).IsEqualTo("localFile");
		await Assert.That(status.GetProperty("environmentConfigured").GetBoolean()).IsFalse();
		await Assert.That(status.GetProperty("localFileConfigured").GetBoolean()).IsTrue();
		await Assert.That(status.GetRawText()).DoesNotContain(secretToken);

		var boards = await TestApi.ResultAsync(host, ExternalTrackerLinkRpc.ListBoardsMethod);
		await Assert.That(boards.GetProperty("provider").GetString()).IsEqualTo("asana");
		await Assert.That(boards.GetProperty("boards").GetArrayLength()).IsEqualTo(1);
		await Assert.That(boards.GetProperty("boards")[0].GetProperty("gid").GetString()).IsEqualTo("120555666777888");
		await Assert.That(boards.GetProperty("boards")[0].GetProperty("workspaceName").GetString()).IsEqualTo("Arcmantle");

		var sections = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.ListSectionsMethod,
			new { board = "https://app.asana.com/0/120555666777888/board" });
		await Assert.That(sections.GetProperty("board").GetProperty("gid").GetString()).IsEqualTo("120555666777888");
		await Assert.That(sections.GetProperty("board").GetProperty("name").GetString()).IsEqualTo("Engineering Roadmap");
		await Assert.That(sections.GetProperty("sections").GetArrayLength()).IsEqualTo(2);
		await Assert.That(sections.GetProperty("sections")[1].GetProperty("name").GetString()).IsEqualTo("In Progress");
	}

	[Test]
	public async Task Set_asana_persists_and_preserves_autoPush_flag()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			if (request.RequestUri!.AbsolutePath.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Engineering Roadmap","archived":false,"workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var currentDoc = ProjectSettingsDocument.Empty;
		var revision = 0;
		var stores = new FakeStores();
		stores.ProjectSettings
			.On("GetAsync", _ => new ProjectSettingsRecord("proj-id", currentDoc, revision, null))
			.On("UpsertAsync", args =>
			{
				currentDoc = (ProjectSettingsDocument)args[2]!;
				revision++;
				return new ProjectSettingsRecord("proj-id", currentDoc, revision, "2026-12-19T20:00:00.000Z");
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var enabled = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888", autoPush = true },
			projectIdentity: "proj-alpha");
		await Assert.That(enabled.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana").GetProperty("autoPush").GetBoolean()).IsTrue();

		var preserved = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888" },
			projectIdentity: "proj-alpha");
		await Assert.That(preserved.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana").GetProperty("autoPush").GetBoolean()).IsTrue();

		var disabled = await TestApi.ResultAsync(
			host,
			ProjectSettingsRpc.SetAsanaMethod,
			new { board = "120555666777888", autoPush = false },
			projectIdentity: "proj-alpha");
		await Assert.That(disabled.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana").GetProperty("autoPush").GetBoolean()).IsFalse();
	}

	[Test]
	public async Task AutoPush_creates_and_links_asana_task_when_initiative_is_created_and_skips_when_disabled()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			if (request.Method == HttpMethod.Post && path.EndsWith("/tasks", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":{"gid":"990001","name":"Auto-synced initiative","completed":false,"permalink_url":"https://app.asana.com/0/120555666777888/990001"}}""");
			}

			if (request.Method == HttpMethod.Post && path.EndsWith("/sections/120900000000001/addTask", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":{}}""");
			}

			if (request.Method == HttpMethod.Post && path.EndsWith("/tasks/990001/subtasks", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":{"gid":"990002","name":"Logbook Progress: Auto-synced initiative (INIT_AUTO01)","completed":false,"permalink_url":"https://app.asana.com/0/0/990002"}}""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.Method} {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var autoPushEnabled = false;
		var initSummary = new EntitySummary("init-1", "INIT_AUTO01", "INIT_AUTO01", "alice", "alice", "initiative", "Auto-synced initiative", "active", null, null, null, 1, "h1", "2026-12-19T20:00:00Z", "2026-12-19T20:00:00Z");
		var initRecord = new EntityRecord("init-1", "INIT_AUTO01", "INIT_AUTO01", "alice", "alice", "initiative", "Auto-synced initiative", "", "inline", "active", null, null, null, 1, "h1", "2026-12-19T20:00:00Z", "2026-12-19T20:00:00Z");
		var bundle = new InitiativeBundle(initRecord, [], [], [], [], [], [], [], [], [], []);
		var savedLink = new ExternalTrackerLinkRecord("link-1", "init-1", "INIT_AUTO01", "asana", "990001", null, null, null, "2026-12-19T20:00:00Z", "2026-12-19T20:00:00Z");

		var stores = new FakeStores();
		stores.ProjectSettings.On("GetAsync", _ => new ProjectSettingsRecord(
			"proj-id",
			new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings
					{
						BoardGid = "120555666777888",
						BoardName = "Engineering Roadmap",
						DefaultColumnGid = "120900000000001",
						DefaultColumnName = "Backlog",
						AutoPush = autoPushEnabled,
					},
				},
			},
			1,
			"2026-12-19T20:00:00Z"));
		stores.Entity
			.Returns("CreateAsync", initSummary)
			.Returns("GetInitiativeBundleAsync", bundle);
		stores.ExternalTrackerLink
			.Returns("GetAsync", (ExternalTrackerLinkRecord?)null)
			.Returns("CreateAsync", savedLink)
			.Returns("UpdatePushMetadataAsync", savedLink with { ManagedSubtaskId = "990002" });

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		await TestApi.ResultAsync(host, EntityRpc.CreateMethod, new { kind = "initiative", title = "Auto-synced initiative" }, projectIdentity: "proj-alpha");
		await Assert.That(handler.Requests).IsEmpty();
		await Assert.That(stores.ExternalTrackerLink.CallsTo("CreateAsync")).IsEmpty();

		autoPushEnabled = true;
		await TestApi.ResultAsync(host, EntityRpc.CreateMethod, new { kind = "initiative", title = "Auto-synced initiative" }, projectIdentity: "proj-alpha");
		await Assert.That(stores.ExternalTrackerLink.CallsTo("CreateAsync").Count).IsEqualTo(1);
		await Assert.That(stores.ExternalTrackerLink.CallsTo("UpdatePushMetadataAsync").Count).IsEqualTo(1);
		await Assert.That(handler.Requests.Count).IsEqualTo(2);
	}

	[Test]
	public async Task AutoPush_refreshes_managed_subtask_on_issue_status_change_and_ignores_asana_failures()
	{
		var failAsana = false;
		using var handler = new RecordingAsanaHandler(request =>
		{
			if (failAsana)
			{
				return JsonResponse("""{"errors":[{"message":"Service Unavailable"}]}""", HttpStatusCode.ServiceUnavailable);
			}

			if (request.Method == HttpMethod.Put && request.RequestUri!.AbsolutePath.EndsWith("/tasks/990002", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":{"gid":"990002","name":"Logbook Progress: Auto-synced initiative (INIT_AUTO01)","completed":false,"permalink_url":"https://app.asana.com/0/0/990002"}}""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.Method} {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var initSummary = new EntitySummary("init-1", "INIT_AUTO01", "INIT_AUTO01", "alice", "alice", "initiative", "Auto-synced initiative", "active", null, null, null, 1, "h1", "2026-12-19T20:00:00Z", "2026-12-19T20:00:00Z");
		var initRecord = new EntityRecord("init-1", "INIT_AUTO01", "INIT_AUTO01", "alice", "alice", "initiative", "Auto-synced initiative", "", "inline", "active", null, null, null, 1, "h1", "2026-12-19T20:00:00Z", "2026-12-19T20:00:00Z");
		var issueSummary = new EntitySummary("iss-1", "ISS_01", "ISS_01", "alice", "alice", "issue", "First issue", "done", null, null, null, 2, "h2", "2026-12-19T20:00:00Z", "2026-12-19T20:01:00Z");
		var issueRecord = new EntityRecord("iss-1", "ISS_01", "ISS_01", "alice", "alice", "issue", "First issue", "", "inline", "done", null, null, null, 2, "h2", "2026-12-19T20:00:00Z", "2026-12-19T20:01:00Z");
		var bundle = new InitiativeBundle(initRecord, [], [], [issueRecord], [], [], [], [], [], [], []);
		var existingLink = new ExternalTrackerLinkRecord("link-1", "init-1", "INIT_AUTO01", "asana", "990001", "990002", null, null, "2026-12-19T20:00:00Z", "2026-12-19T20:00:00Z");

		var stores = new FakeStores();
		stores.ProjectSettings.Returns("GetAsync", new ProjectSettingsRecord(
			"proj-id",
			new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings
					{
						BoardGid = "120555666777888",
						AutoPush = true,
					},
				},
			},
			1,
			"2026-12-19T20:00:00Z"));
		stores.Entity
			.Returns("UpdateStatusAsync", new StatusUpdateResult(issueSummary, "in-progress"))
			.Returns("QueryRelationsAsync", new EntityRelations(
				issueSummary,
				[new EntityRelationLink("owns", initSummary)],
				[],
				[]))
			.Returns("GetInitiativeBundleAsync", bundle);
		stores.ExternalTrackerLink
			.Returns("GetAsync", existingLink)
			.Returns("UpdatePushMetadataAsync", existingLink);

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var okResult = await TestApi.ResultAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "iss-1", status = "done" }, projectIdentity: "proj-alpha");
		await Assert.That(okResult.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("done");
		await Assert.That(stores.ExternalTrackerLink.CallsTo("UpdatePushMetadataAsync").Count).IsEqualTo(1);

		failAsana = true;
		var resilientResult = await TestApi.ResultAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "iss-1", status = "done" }, projectIdentity: "proj-alpha");
		await Assert.That(resilientResult.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("done");
	}
}
