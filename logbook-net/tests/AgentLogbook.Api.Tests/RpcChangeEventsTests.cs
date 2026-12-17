using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// <c>POST /rpc</c> write notifications over <c>GET /events</c>: verifies that CLI and MCP RPC writes publish
/// tenant-scoped <c>snapshot-changed</c> SSE events without changing JSON-RPC responses or leaking across tenants.
/// </summary>
public class RpcChangeEventsTests
{
	private const string ProjectId = "11111111-1111-1111-1111-111111111111";

	private const string IssueDetails = """
		{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue","title":"RPC issue","status":"todo"},
		"incoming":[{"relationType":"tracks","entity":{"id":"init-1","kind":"initiative"}}]}
		""";

	private const string PlanDetails = """
		{"entity":{"id":"plan-1","reference":"PLAN1","kind":"plan","title":"RPC plan","status":"in-progress"},
		"incoming":[{"relationType":"owns","entity":{"id":"init-1","kind":"initiative"}}]}
		""";

	private const string InitiativeDetails = """
		{"entity":{"id":"init-1","reference":"INIT1","kind":"initiative","title":"RPC initiative"},"incoming":[]}
		""";

	private const string SecondInitiativeDetails = """
		{"entity":{"id":"init-2","reference":"INIT2","kind":"initiative","title":"Second initiative"},"incoming":[]}
		""";

	private static FakeStores FullTrackerStore()
	{
		var stores = new FakeStores();
		stores.Entity
			.On("ListAsync", arguments => (string?)arguments[2] == "project"
				? new[] { Wire.Read<EntitySummary>($$"""{"id":"{{ProjectId}}","reference":"PROJ1","kind":"project","title":"my-repo"}""") }
				: Array.Empty<EntitySummary>())
			.On("GetDetailsAsync", arguments => (string)arguments[2]! switch
			{
				"issue-1" or "ISS1" => Wire.Read<EntityDetails>(IssueDetails),
				"issue-2" or "ISS2" => Wire.Read<EntityDetails>("""{"entity":{"id":"issue-2","reference":"ISS2","kind":"issue","title":"Second issue","status":"todo"},"incoming":[{"relationType":"tracks","entity":{"id":"init-1","kind":"initiative"}}]}"""),
				"plan-1" or "PLAN1" => Wire.Read<EntityDetails>(PlanDetails),
				"init-1" or "INIT1" => Wire.Read<EntityDetails>(InitiativeDetails),
				"init-2" or "INIT2" => Wire.Read<EntityDetails>(SecondInitiativeDetails),
				var other => throw new EntityException($"Entity not found: {other}"),
			})
			.On("CreateAsync", arguments => ((CreateEntityRequest)arguments[3]!).Kind == "project"
				? Wire.Read<EntitySummary>("""{"id":"proj-created","reference":"PROJ_C","kind":"project","title":"Created project"}""")
				: Wire.Read<EntitySummary>("""{"id":"issue-1","reference":"ISS1","kind":"issue","title":"Created"}"""))
			.On("UpdateAsync", arguments => (string?)((UpdateEntityRequest)arguments[3]!).EntityId == ProjectId
				? Wire.Read<EntityRecord>($$"""{"id":"{{ProjectId}}","reference":"PROJ1","kind":"project","title":"Renamed project"}""")
				: Wire.Read<EntityRecord>("""{"id":"issue-1","reference":"ISS1","kind":"issue","title":"Updated"}"""))
			.On("SetBodyAsync", _ => Wire.Read<EntityRecord>("""{"id":"issue-1","reference":"ISS1","kind":"issue","title":"Body"}"""))
			.On("UpdateStatusAsync", _ => Wire.Read<StatusUpdateResult>("""{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue","status":"in-progress"},"previousStatus":"todo"}"""))
			.On("ArchiveAsync", _ => Wire.Read<StatusUpdateResult>("""{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue","status":"archived"},"previousStatus":"todo"}"""))
			.On("RestoreAsync", _ => Wire.Read<MaterializedEntityRevision>("""{"entityId":"issue-1","targetRevision":1,"headRevision":3,"title":"Restored","body":"","bodySource":"authored","status":"todo"}"""))
			.On("ConfirmPlanAsync", _ => Wire.Read<PlanConfirmationResult>("""{"entity":{"id":"plan-1","reference":"PLAN1","kind":"plan","status":"ready"},"previousStatus":"in-progress","confirmed":true}"""))
			.On("LinkAsync", arguments =>
			{
				var request = (RelationRequest)arguments[3]!;
				return Wire.Read<LinkResult>($$"""{"relation":{"fromId":"issue-1","toId":"issue-2","type":"{{request.RelationType}}"},"created":true}""");
			})
			.On("UnlinkAsync", arguments =>
			{
				var request = (RelationRequest)arguments[2]!;
				return Wire.Read<UnlinkResult>($$"""{"relation":{"fromId":"issue-1","toId":"issue-2","type":"{{request.RelationType}}"},"removed":true}""");
			})
			.On("ApplyRelationsAsync", _ => Wire.Read<ApplyRelationsResult>("""{"inserted":1}"""))
			.On("CreateIssueCommentAsync", _ => Wire.Read<IssueCommentSummary>("""{"id":"com-1","reference":"COM1","issueId":"issue-1"}"""))
			.On("UpdateIssueCommentAsync", _ => Wire.Read<IssueCommentRecord>("""{"id":"com-1","reference":"COM1","issueId":"issue-1","body":"Edited"}"""))
			.On("DeleteIssueCommentAsync", _ => Wire.Read<IssueCommentRecord>("""{"id":"com-1","reference":"COM1","issueId":"issue-1","tombstone":true}"""))
			.On("GetPlanEntryAsync", _ => Wire.Read<PlanEntryRecord>("""{"id":"pe-1","reference":"PE1","planId":"plan-1","role":"decision","body":"Keep"}"""))
			.On("CreatePlanEntryAsync", _ => Wire.Read<PlanEntrySummary>("""{"id":"pe-1","reference":"PE1","planId":"plan-1","role":"decision"}"""))
			.On("UpdatePlanEntryAsync", _ => Wire.Read<PlanEntryRecord>("""{"id":"pe-1","reference":"PE1","planId":"plan-1","role":"decision","body":"Edited"}"""))
			.On("DeletePlanEntryAsync", _ => Wire.Read<PlanEntryRecord>("""{"id":"pe-1","reference":"PE1","planId":"plan-1","role":"decision","tombstone":true}"""))
			.On("LinkPlanEntryEntityAsync", _ => Wire.Read<LinkResult>("""{"relation":{"fromId":"pe-1","toId":"issue-1","type":"informs"},"created":true}"""))
			.On("UnlinkPlanEntryEntityAsync", _ => Wire.Read<UnlinkResult>("""{"relation":{"fromId":"pe-1","toId":"issue-1","type":"informs"},"removed":true}"""))
			.On("UpsertContextAsync", _ => Wire.Read<ContextWriteResult>("""{"context":{"key":"init-1","scopeKind":"initiative","scopeEntityId":"init-1","title":"Context"}}"""))
			.On("DefineContextTermAsync", _ => Wire.Read<DefineContextTermAcknowledgement>("""{"context":{"key":"init-1","scopeKind":"initiative","scopeEntityId":"init-1","title":"Context"},"term":{"id":"t-1","term":"Slice"},"created":true}"""))
			.On("ForgetContextTermAsync", _ => Wire.Read<ForgetContextTermResult>("""{"context":{"key":"default","scopeKind":"global","scopeEntityId":null,"title":"Shared"},"term":"Slice","removed":true}"""))
			.On("RestoreContextRevisionAsync", _ => Wire.Read<MaterializedContextRevision>("""{"contextKey":"init-1","targetRevision":1,"headRevision":2}"""))
			.On("RestoreContextTermRevisionAsync", _ => Wire.Read<MaterializedContextTermRevision>("""{"id":"t-1","contextKey":"init-1","term":"Slice","targetRevision":1,"headRevision":2}"""))
			.On("ApproveIssueBreakdownDraftAsync", arguments =>
			{
				var request = (ApproveIssueBreakdownDraftRequest)arguments[3]!;
				return request.SnapshotDigest == "stale"
					? Wire.Read<IssueBreakdownApprovalResult>("""{"status":"stale","draft":{"id":"draft-1","status":"active","targetId":"init-1","targetReference":"INIT1","issues":[],"snapshotDigest":"fresh"}}""")
					: Wire.Read<IssueBreakdownApprovalResult>("""{"status":"approved","targetReference":"INIT1","createdIssueReferences":["ISS1","ISS2"]}""");
			});
		stores.Workspace
			.On("CreateProjectAsync", _ => Wire.Read<InitializedWorkspace>("""{"tenantId":"local-rpc","project":{"id":"proj-new","reference":"PROJ_NEW","shortReference":"PROJ_1","title":"new-repo"},"epic":{"id":"epic-new"},"created":true,"defaultProject":{"id":"proj-def"},"defaultEpic":{"id":"epic-def"}}"""))
			.On("InitializeAsync", arguments => (string?)arguments[1] == "fresh-workspace"
				? Wire.Read<InitializedWorkspace>("""{"tenantId":"local-rpc","project":{"id":"proj-fresh","reference":"PROJ_FRESH","shortReference":"PROJ_2","title":"fresh-workspace"},"epic":{"id":"epic-fresh"},"created":true,"defaultProject":{"id":"proj-def"},"defaultEpic":{"id":"epic-def"}}""")
				: Wire.Read<InitializedWorkspace>("""{"tenantId":"local-rpc","project":{"id":"proj-def","reference":"PROJ_DEF","shortReference":"PROJ_0","title":"Default"},"epic":{"id":"epic-def"},"created":false,"defaultProject":{"id":"proj-def"},"defaultEpic":{"id":"epic-def"}}"""));
		stores.Tenant
			.On("RenameAsync", _ => Wire.Read<RenameTenantResult>("""{"counters":1,"counts":{"contexts":0,"contextTerms":0,"entities":1,"historyEntries":1,"relations":0},"newDisplayName":"Renamed","newTenantId":"renamed","previousDisplayName":"Old","previousTenantId":"local-rpc","renamed":true}"""))
			.On("DeleteAsync", _ => Wire.Read<DeleteTenantResult>("""{"counters":1,"counts":{"contexts":0,"contextTerms":0,"entities":1,"historyEntries":1,"relations":0},"displayName":"Old","removed":true,"tenantId":"local-rpc"}"""));
		stores.Chains
			.Returns("ImportAsync", Wire.Read<CanonicalChainImportResult>("""{"entitiesCreated":[],"entitiesAdvanced":[]}"""));
		stores.Migration
			.Returns("ImportAsync", Wire.Read<MigrationRecordCounts>("""{"entities":1,"relations":0}"""))
			.Returns("RestoreProjectAsync", Wire.Read<MigrationRecordCounts>("""{"entities":1,"relations":0}"""))
			.Returns("RestoreTenantContentAsync", Wire.Read<TenantContentCounts>("""{"themes":0,"canvasScripts":0,"backgroundImages":0,"contexts":0,"contextTerms":0}"""));
		var orchestrationRun = new OrchestrationRunRecord(
			"run-1",
			"ORUN_1",
			"init-1",
			"INIT1",
			"running",
			false,
			"executing",
			1,
			"Wave 1",
			null,
			null,
			null,
			"rpc-user",
			"2026-12-16T15:00:00.000Z",
			"2026-12-16T15:01:00.000Z",
			null,
			null,
			null,
			[]);
		var orchestrationSubRun = new OrchestrationSubRunRecord(
			"sub-1",
			"OSUB_1",
			"run-1",
			"builder",
			"issue-1",
			"ISS1",
			1,
			"running",
			"Building",
			"2026-12-16T15:00:30.000Z",
			null);
		stores.Orchestration
			.Returns("StartRunAsync", orchestrationRun)
			.Returns("UpdateRunAsync", orchestrationRun)
			.Returns("FinishRunAsync", orchestrationRun with { Status = "completed", EndedAt = "2026-12-16T15:05:00.000Z", EndedBy = "orchestrator" })
			.Returns("StopRunAsync", orchestrationRun with { Status = "stopped", EndedAt = "2026-12-16T15:05:00.000Z", EndedBy = "user", StoppedBy = "rpc-user" })
			.Returns("StartSubRunAsync", orchestrationSubRun)
			.Returns("FinishSubRunAsync", orchestrationSubRun with { Status = "completed", EndedAt = "2026-12-16T15:04:00.000Z" })
			.Returns("GetRunAsync", orchestrationRun)
			.Returns("ListRunsAsync", new[] { orchestrationRun });
		return stores;
	}

	private static async Task<(HttpResponseMessage Response, StreamReader Reader)> OpenEventsAsync(
		HttpClient client,
		CancellationToken cancellationToken,
		string? bearerToken = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/events");
		if (bearerToken is not null)
		{
			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearerToken}");
		}

		var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		response.EnsureSuccessStatusCode();
		var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
		var reader = new StreamReader(stream);

		var retryLine = await reader.ReadLineAsync(cancellationToken);
		await Assert.That(retryLine).IsEqualTo("retry: 1000");
		var connected = await ReadEventDataAsync(reader, cancellationToken);
		await Assert.That(connected.GetProperty("type").GetString()).IsEqualTo("connected");
		return (response, reader);
	}

	private static async Task<JsonElement> ReadEventDataAsync(StreamReader reader, CancellationToken cancellationToken)
	{
		while (true)
		{
			var line = await reader.ReadLineAsync(cancellationToken);
			if (line is null)
			{
				throw new EndOfStreamException("The /events stream closed before the expected SSE event arrived.");
			}

			if (line.StartsWith("data: ", StringComparison.Ordinal))
			{
				var payload = JsonElement.Parse(line["data: ".Length..]);
				await reader.ReadLineAsync(cancellationToken);
				return payload;
			}
		}
	}

	private static async Task<JsonElement> PostRpcAsync(
		RunningApiHost host,
		string method,
		object? parameters = null,
		string? projectIdentity = null,
		string? bearerToken = null)
	{
		using var client = new HttpClient { BaseAddress = host.Url };
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }),
		};
		if (projectIdentity is not null)
		{
			request.Headers.Add(RpcWire.ProjectIdentityHeader, projectIdentity);
		}

		if (bearerToken is not null)
		{
			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearerToken}");
		}

		using var response = await client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		return JsonElement.Parse(await response.Content.ReadAsStringAsync());
	}

	private static string[] Strings(JsonElement eventJson, string property) =>
		[.. eventJson.GetProperty(property).EnumerateArray().Select(item => item.GetString()!)];

	[Test]
	public async Task An_entity_rpc_write_delivers_a_snapshot_changed_event_with_resolved_project_and_initiative_scope()
	{
		var stores = FullTrackerStore();
		await using var host = await TestApi.StartAsync(stores, "rpc-sse-user");
		using var eventsClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var (response, reader) = await OpenEventsAsync(eventsClient, timeout.Token);
		using var _response = response;
		using var _reader = reader;

		var rpcResult = await TestApi.ResultAsync(
			host,
			EntityLifecycleRpc.UpdateStatusMethod,
			new { entityId = "ISS1", status = "in-progress" },
			projectIdentity: "my-repo");

		await Assert.That(rpcResult.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("in-progress");
		await Assert.That(rpcResult.GetProperty("previousStatus").GetString()).IsEqualTo("todo");

		var changed = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("category").GetString()).IsEqualTo("entity");
		await Assert.That(changed.GetProperty("projectId").GetString()).IsEqualTo(ProjectId);
		await Assert.That(changed.GetProperty("correlationId").GetString()).IsNotNull().And.IsNotEmpty();
		await Assert.That(changed.GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();
		await Assert.That(Strings(changed, "affectedEntityIds")).Contains("issue-1");
		await Assert.That(Strings(changed, "affectedEntityKinds")).IsEquivalentTo(["issue"]);
		await Assert.That(Strings(changed, "affectedInitiativeIds")).IsEquivalentTo(["init-1"]);
		await Assert.That(changed.GetProperty("at").GetString()).Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$");
	}

	[Test]
	public async Task Delete_and_move_rpc_writes_merge_pre_write_and_post_write_initiative_scope()
	{
		var stores = FullTrackerStore();
		var deleted = false;
		var moved = false;
		stores.Entity
			.On("GetDetailsAsync", arguments => (string)arguments[2]! switch
			{
				"issue-1" or "ISS1" when !deleted => Wire.Read<EntityDetails>(moved
					? """{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue"},"incoming":[{"relationType":"tracks","entity":{"id":"init-2","kind":"initiative"}}]}"""
					: IssueDetails),
				"init-1" => Wire.Read<EntityDetails>(InitiativeDetails),
				"init-2" => Wire.Read<EntityDetails>(SecondInitiativeDetails),
				var other => throw new EntityException($"Entity not found: {other}"),
			})
			.On("MoveAsync", _ =>
			{
				moved = true;
				return Wire.Read<MoveResult>("""{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue"},"previousParentId":"init-1","newParentId":"init-2","relationType":"tracks"}""");
			})
			.On("DeleteAsync", _ =>
			{
				deleted = true;
				return Wire.Read<DeleteResult>("""{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue"},"removed":true}""");
			});

		await using var host = await TestApi.StartAsync(stores, "rpc-move-delete");
		using var eventsClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var (response, reader) = await OpenEventsAsync(eventsClient, timeout.Token);
		using var _response = response;
		using var _reader = reader;

		await TestApi.ResultAsync(host, EntityLifecycleRpc.MoveMethod, new { entityId = "ISS1", newParentId = "init-2" }, projectIdentity: "my-repo");
		var moveEvent = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(moveEvent.GetProperty("category").GetString()).IsEqualTo("entity");
		await Assert.That(Strings(moveEvent, "affectedInitiativeIds")).IsEquivalentTo(["init-1", "init-2"]);

		await TestApi.ResultAsync(host, EntityLifecycleRpc.DeleteMethod, new { entityId = "ISS1" }, projectIdentity: "my-repo");
		var deleteEvent = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(deleteEvent.GetProperty("category").GetString()).IsEqualTo("entity");
		await Assert.That(Strings(deleteEvent, "affectedInitiativeIds")).IsEquivalentTo(["init-2"]);
		await Assert.That(Strings(deleteEvent, "affectedEntityKinds")).IsEquivalentTo(["issue"]);
	}

	[Test]
	[Arguments(EntityRpc.CreateMethod, """{"kind":"issue","title":"Created"}""", "entity", "issue-1", "init-1", true)]
	[Arguments(EntityLifecycleRpc.UpdateMethod, """{"entityId":"ISS1","title":"Updated","expectedRevision":1,"expectedContentHash":"h"}""", "entity", "issue-1", "init-1", true)]
	[Arguments(EntityLifecycleRpc.SetBodyMethod, """{"entityId":"ISS1","body":"Body","expectedRevision":1,"expectedContentHash":"h"}""", "entity", "issue-1", "init-1", true)]
	[Arguments(EntityLifecycleRpc.ArchiveMethod, """{"entityId":"ISS1"}""", "entity", "issue-1", "init-1", true)]
	[Arguments(EntityLifecycleRpc.RestoreMethod, """{"entityId":"ISS1","revision":1,"expectedRevision":2,"expectedContentHash":"h"}""", "entity", "issue-1", "init-1", true)]
	[Arguments(PlanEntryRpc.ConfirmPlanMethod, """{"planId":"PLAN1","snapshotDigest":"digest"}""", "entity", "plan-1", "init-1", false)]
	[Arguments(RelationRpc.LinkMethod, """{"fromId":"ISS1","toId":"ISS2","relationType":"blocks"}""", "relation", "issue-1", "init-1", false)]
	[Arguments(RelationRpc.LinkMethod, """{"fromId":"INIT1","toId":"ISS1","relationType":"tracks"}""", "relation", "issue-1", "init-1", true)]
	[Arguments(RelationRpc.UnlinkMethod, """{"fromId":"INIT1","toId":"ISS1","relationType":"tracks"}""", "relation", "issue-1", "init-1", true)]
	[Arguments(ProjectReadRpc.ApplyRelationsMethod, """{"relations":[]}""", "bulk", null, null, true)]
	[Arguments(IssueCommentRpc.CreateMethod, """{"issueId":"ISS1","body":"Note"}""", "issue-comment", "issue-1", "init-1", false)]
	[Arguments(IssueCommentRpc.UpdateMethod, """{"commentId":"COM1","body":"Edited","expectedRevision":1,"expectedContentHash":"h"}""", "issue-comment", "issue-1", "init-1", false)]
	[Arguments(IssueCommentRpc.DeleteMethod, """{"commentId":"COM1","expectedRevision":1,"expectedContentHash":"h"}""", "issue-comment", "issue-1", "init-1", false)]
	[Arguments(PlanEntryRpc.CreateMethod, """{"planId":"PLAN1","role":"decision","body":"Keep"}""", "plan-entry", "plan-1", "init-1", false)]
	[Arguments(PlanEntryRpc.UpdateMethod, """{"entryId":"PE1","body":"Edited","expectedRevision":1,"expectedContentHash":"h"}""", "plan-entry", "plan-1", "init-1", false)]
	[Arguments(PlanEntryRpc.DeleteMethod, """{"entryId":"PE1","expectedRevision":1,"expectedContentHash":"h"}""", "plan-entry", "plan-1", "init-1", false)]
	[Arguments(PlanEntryRpc.LinkMethod, """{"entryId":"PE1","targetId":"ISS1"}""", "plan-entry", "plan-1", "init-1", false)]
	[Arguments(PlanEntryRpc.UnlinkMethod, """{"entryId":"PE1","targetId":"ISS1"}""", "plan-entry", "plan-1", "init-1", false)]
	[Arguments(ContextRpc.UpsertMethod, """{"scopeRef":"INIT1","title":"Context","summary":"Summary"}""", "context", "init-1", "init-1", false)]
	[Arguments(ContextRpc.DefineTermMethod, """{"scopeRef":"INIT1","term":"Slice","definition":"Vertical unit"}""", "context", "init-1", "init-1", false)]
	[Arguments(ContextRpc.ForgetTermMethod, """{"term":"Slice"}""", "context", null, null, false)]
	[Arguments(ContextRpc.RestoreMethod, """{"scopeRef":"INIT1","revision":1,"expectedRevision":2,"expectedContentHash":"h"}""", "context", "init-1", "init-1", false)]
	[Arguments(ContextRpc.RestoreTermMethod, """{"scopeRef":"INIT1","term":"Slice","revision":1,"expectedRevision":2,"expectedContentHash":"h"}""", "context", "init-1", "init-1", false)]
	[Arguments(IssueBreakdownRpc.ApproveMethod, """{"draftId":"draft-1","snapshotDigest":"fresh"}""", "entity", "issue-1", "init-1", true)]
	[Arguments(OrchestrationRpc.StartRunMethod, """{"initiativeId":"INIT1","phase":"planning"}""", "orchestration", "init-1", "init-1", false)]
	[Arguments(OrchestrationRpc.UpdateRunMethod, """{"runId":"ORUN_1","phase":"executing","currentWave":1}""", "orchestration", "init-1", "init-1", false)]
	[Arguments(OrchestrationRpc.FinishRunMethod, """{"runId":"ORUN_1","status":"completed"}""", "orchestration", "init-1", "init-1", false)]
	[Arguments(OrchestrationRpc.StopRunMethod, """{"runId":"ORUN_1","status":"stopped","endedBy":"user"}""", "orchestration", "init-1", "init-1", false)]
	[Arguments(OrchestrationRpc.StartSubRunMethod, """{"runId":"ORUN_1","role":"builder","issueId":"ISS1","wave":1}""", "orchestration", "issue-1", "init-1", false)]
	[Arguments(OrchestrationRpc.FinishSubRunMethod, """{"runId":"ORUN_1","subRunId":"OSUB_1","status":"completed"}""", "orchestration", "issue-1", "init-1", false)]
	public async Task Project_scoped_rpc_write_methods_broadcast_expected_categories_and_scopes(
		string method,
		string paramsJson,
		string expectedCategory,
		string? expectedEntityId,
		string? expectedInitiativeId,
		bool expectedAffectsProjectSummary)
	{
		var stores = FullTrackerStore();
		await using var host = await TestApi.StartAsync(stores, "rpc-categories");
		using var eventsClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var (response, reader) = await OpenEventsAsync(eventsClient, timeout.Token);
		using var _response = response;
		using var _reader = reader;

		using var parsedParams = JsonDocument.Parse(paramsJson);
		await TestApi.ResultAsync(host, method, parsedParams.RootElement, projectIdentity: "my-repo");

		var changed = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("category").GetString()).IsEqualTo(expectedCategory);
		await Assert.That(changed.GetProperty("projectId").GetString()).IsEqualTo(ProjectId);
		await Assert.That(changed.GetProperty("affectsProjectSummary").GetBoolean()).IsEqualTo(expectedAffectsProjectSummary);
		if (expectedEntityId is not null)
		{
			await Assert.That(Strings(changed, "affectedEntityIds")).Contains(expectedEntityId);
		}

		if (expectedInitiativeId is not null)
		{
			await Assert.That(Strings(changed, "affectedInitiativeIds")).Contains(expectedInitiativeId);
		}
	}

	[Test]
	[Arguments(WorkspaceRpc.CreateProjectMethod, "{}", "new-repo", "entity", "proj-new")]
	[Arguments(WorkspaceRpc.InitializeMethod, "{}", "fresh-workspace", "entity", "proj-fresh")]
	[Arguments(EntityRpc.CreateMethod, """{"kind":"project","title":"Created project"}""", "my-repo", "entity", "proj-created")]
	[Arguments(EntityLifecycleRpc.UpdateMethod, $$"""{"entityId":"{{ProjectId}}","title":"Renamed project","expectedRevision":1,"expectedContentHash":"h"}""", "my-repo", "entity", ProjectId)]
	[Arguments(TenantAdminRpc.RenameMethod, """{"previousTenantId":"local-rpc","newTenantId":"renamed"}""", null, "bulk", null)]
	[Arguments(TenantAdminRpc.DeleteMethod, """{"tenantId":"local-rpc"}""", null, "bulk", null)]
	[Arguments(SynchronizeRpc.ImportCanonicalChainsMethod, """{"bundle":{"entities":[],"contexts":[],"contextTerms":[],"issueComments":[],"planEntries":[],"users":[]}}""", null, "bulk", null)]
	[Arguments(MigrationRpc.ImportMigrationBundleMethod, """{"bundle":{"chains":{"entities":[],"contexts":[],"contextTerms":[],"issueComments":[],"planEntries":[],"users":[]},"relations":[],"issueBreakdownDrafts":[],"projectSettings":[],"instructions":{"overrides":[],"personalFragments":[],"history":[]}}}""", null, "bulk", null)]
	[Arguments(MigrationRpc.RestoreProjectBundleMethod, """{"bundle":{"chains":{"entities":[],"contexts":[],"contextTerms":[],"issueComments":[],"planEntries":[],"users":[]},"relations":[],"issueBreakdownDrafts":[],"projectSettings":[],"instructions":{"overrides":[],"personalFragments":[],"history":[]}}}""", null, "bulk", null)]
	[Arguments(MigrationRpc.RestoreTenantContentMethod, """{"tenant":{"themes":[],"canvasScripts":[],"backgroundImages":[],"contexts":[],"contextTerms":[],"users":[]}}""", null, "bulk", null)]
	public async Task Tenant_wide_rpc_write_methods_broadcast_without_project_id_and_refresh_project_summary(
		string method,
		string paramsJson,
		string? projectIdentity,
		string expectedCategory,
		string? expectedEntityId)
	{
		var stores = FullTrackerStore();
		await using var host = await TestApi.StartAsync(stores, "rpc");
		using var eventsClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var (response, reader) = await OpenEventsAsync(eventsClient, timeout.Token);
		using var _response = response;
		using var _reader = reader;

		using var parsedParams = JsonDocument.Parse(paramsJson);
		await TestApi.ResultAsync(host, method, parsedParams.RootElement, projectIdentity: projectIdentity);

		var changed = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("category").GetString()).IsEqualTo(expectedCategory);
		await Assert.That(changed.TryGetProperty("projectId", out _)).IsFalse();
		await Assert.That(changed.GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();
		if (expectedEntityId is not null)
		{
			await Assert.That(Strings(changed, "affectedEntityIds")).Contains(expectedEntityId);
			await Assert.That(Strings(changed, "affectedEntityKinds")).Contains("project");
		}
	}

	[Test]
	public async Task Rpc_write_events_deliver_only_to_subscribers_of_the_same_tenant()
	{
		var stores = new FakeStores();
		stores.Entity
			.On("ListAsync", _ => Array.Empty<EntitySummary>())
			.On("GetDetailsAsync", arguments =>
			{
				var tenant = (string)arguments[0]!;
				var entityId = (string)arguments[2]!;
				return Wire.Read<EntityDetails>($$"""{"entity":{"id":"{{entityId}}","kind":"issue","title":"{{tenant}}"},"incoming":[]}""");
			})
			.On("UpdateStatusAsync", arguments =>
			{
				var entityId = (string)arguments[3]!;
				return Wire.Read<StatusUpdateResult>($$"""{"entity":{"id":"{{entityId}}","kind":"issue","status":"done"},"previousStatus":"todo"}""");
			});
		stores.Orchestration.On("StartRunAsync", arguments =>
		{
			var request = (StartOrchestrationRunRequest)arguments[3]!;
			return new OrchestrationRunRecord(
				$"run-{request.InitiativeId}",
				$"ORUN_{request.InitiativeId}",
				request.InitiativeId!,
				$"INIT_{request.InitiativeId}",
				"running",
				false,
				"planning",
				1,
				"Started",
				null,
				null,
				null,
				(string)arguments[2]!,
				"2026-12-16T15:00:00.000Z",
				"2026-12-16T15:00:00.000Z",
				null,
				null,
				null,
				[]);
		});

		var auth = new TokenTenantAuthProvider(new Dictionary<string, ApiIdentity>(StringComparer.Ordinal)
		{
			["token-alpha"] = new("tenant-alpha", "user-alpha", null),
			["token-beta"] = new("tenant-beta", "user-beta", null),
		});

		await using var host = await TestApi.StartAsync(stores, auth: auth);
		using var alphaClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var betaClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

		var (alphaResponse, alphaReader) = await OpenEventsAsync(alphaClient, timeout.Token, bearerToken: "token-alpha");
		using var _alphaResponse = alphaResponse;
		using var _alphaReader = alphaReader;
		var (betaResponse, betaReader) = await OpenEventsAsync(betaClient, timeout.Token, bearerToken: "token-beta");
		using var _betaResponse = betaResponse;
		using var _betaReader = betaReader;

		await PostRpcAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "issue-alpha", status = "done" }, projectIdentity: "proj-a", bearerToken: "token-alpha");
		await PostRpcAsync(host, OrchestrationRpc.StartRunMethod, new { initiativeId = "init-beta" }, projectIdentity: "proj-b", bearerToken: "token-beta");
		await PostRpcAsync(host, OrchestrationRpc.StartRunMethod, new { initiativeId = "init-alpha" }, projectIdentity: "proj-a", bearerToken: "token-alpha");

		var alphaEvent = await ReadEventDataAsync(alphaReader, timeout.Token);
		var alphaSecondEvent = await ReadEventDataAsync(alphaReader, timeout.Token);
		var betaEvent = await ReadEventDataAsync(betaReader, timeout.Token);

		await Assert.That(Strings(alphaEvent, "affectedEntityIds")).IsEquivalentTo(["issue-alpha"]);
		await Assert.That(alphaEvent.GetProperty("projectId").GetString()).IsEqualTo("proj-a");
		await Assert.That(alphaSecondEvent.GetProperty("category").GetString()).IsEqualTo("orchestration");
		await Assert.That(Strings(alphaSecondEvent, "affectedInitiativeIds")).IsEquivalentTo(["init-alpha"]);
		await Assert.That(betaEvent.GetProperty("category").GetString()).IsEqualTo("orchestration");
		await Assert.That(Strings(betaEvent, "affectedInitiativeIds")).IsEquivalentTo(["init-beta"]);
		await Assert.That(betaEvent.GetProperty("projectId").GetString()).IsEqualTo("proj-b");
	}

	[Test]
	public async Task Reads_failed_writes_and_no_op_outcomes_emit_no_events_and_writes_without_subscribers_skip_scope_reads()
	{
		var stores = FullTrackerStore();
		stores.Entity.On("UpdateStatusAsync", arguments => (string)arguments[3]! == "missing"
			? throw new EntityException("Entity not found: missing")
			: Wire.Read<StatusUpdateResult>("""{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue","status":"done"},"previousStatus":"todo"}"""));

		await using var host = await TestApi.StartAsync(stores, "rpc-noop");

		// Without any /events subscriber, a write does zero extra scope-resolution store calls.
		var withoutSub = await TestApi.ResultAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "ISS1", status = "done" }, projectIdentity: "my-repo");
		await Assert.That(withoutSub.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("done");
		await Assert.That(stores.Entity.CallsTo("GetDetailsAsync")).IsEmpty();
		await Assert.That(stores.Entity.CallsTo("ListAsync")).IsEmpty();

		using var eventsClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var (response, reader) = await OpenEventsAsync(eventsClient, timeout.Token);
		using var _response = response;
		using var _reader = reader;

		// Read calls, failed write, stale breakdown approval, and existing workspace init must emit nothing.
		await TestApi.ResultAsync(host, EntityRpc.ListMethod, new { kind = "issue" }, projectIdentity: "my-repo");
		await TestApi.ResultAsync(host, OrchestrationRpc.ListRunsMethod, projectIdentity: "my-repo");
		await TestApi.ResultAsync(host, OrchestrationRpc.GetRunMethod, new { runId = "ORUN_1" }, projectIdentity: "my-repo");
		var failed = await TestApi.CallAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "missing", status = "done" }, projectIdentity: "my-repo");
		await Assert.That(failed.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Entity not found: missing");
		var stale = await TestApi.ResultAsync(host, IssueBreakdownRpc.ApproveMethod, new { draftId = "draft-1", snapshotDigest = "stale" }, projectIdentity: "my-repo");
		await Assert.That(stale.GetProperty("status").GetString()).IsEqualTo("stale");
		var existingInit = await TestApi.ResultAsync(host, WorkspaceRpc.InitializeMethod, projectIdentity: "my-repo");
		await Assert.That(existingInit.GetProperty("created").GetBoolean()).IsFalse();

		// Sentinel write must arrive as the very next event on the stream.
		await TestApi.ResultAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "ISS1", status = "done" }, projectIdentity: "my-repo");
		var sentinel = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(sentinel.GetProperty("category").GetString()).IsEqualTo("entity");
		await Assert.That(Strings(sentinel, "affectedEntityIds")).Contains("issue-1");
	}

	[Test]
	public async Task A_scope_lookup_failure_does_not_break_the_rpc_response_or_suppress_the_change_event()
	{
		var stores = new FakeStores();
		stores.Entity
			.On("ListAsync", _ => throw new InvalidOperationException("project lookup failed"))
			.On("GetDetailsAsync", _ => throw new InvalidOperationException("details lookup failed"))
			.On("UpdateStatusAsync", _ => Wire.Read<StatusUpdateResult>("""{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue","status":"done"},"previousStatus":"todo"}"""));

		await using var host = await TestApi.StartAsync(stores, "rpc-resilient");
		using var eventsClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var (response, reader) = await OpenEventsAsync(eventsClient, timeout.Token);
		using var _response = response;
		using var _reader = reader;

		var result = await TestApi.ResultAsync(host, EntityLifecycleRpc.UpdateStatusMethod, new { entityId = "ISS1", status = "done" }, projectIdentity: "fallback-repo");
		await Assert.That(result.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("done");

		var changed = await ReadEventDataAsync(reader, timeout.Token);
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("category").GetString()).IsEqualTo("entity");
		await Assert.That(changed.GetProperty("projectId").GetString()).IsEqualTo("fallback-repo");
		await Assert.That(Strings(changed, "affectedEntityIds")).Contains("issue-1");
	}

	private sealed class TokenTenantAuthProvider(Dictionary<string, ApiIdentity> identitiesByToken) : IAuthProvider
	{
		public object Metadata => new { provider = "test-tokens" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
		{
			var header = context.Request.Headers.Authorization.FirstOrDefault();
			if (header is not null
				&& header.StartsWith("Bearer ", StringComparison.Ordinal)
				&& identitiesByToken.TryGetValue(header["Bearer ".Length..], out var identity))
			{
				return ValueTask.FromResult<ApiIdentity?>(identity);
			}

			return ValueTask.FromResult<ApiIdentity?>(null);
		}
	}
}
