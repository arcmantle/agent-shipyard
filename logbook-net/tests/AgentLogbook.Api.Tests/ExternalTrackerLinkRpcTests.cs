using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// JSON-RPC tests for External-tracker link, relink, show, and unlink over a real API host with a stubbed Asana HTTP handler.
/// </summary>
public class ExternalTrackerLinkRpcTests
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
		public List<(HttpMethod Method, Uri? Uri)> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add((request.Method, request.RequestUri));
			return Task.FromResult(respond(request));
		}
	}

	private static ExternalTrackerLinkRecord SampleLink(string parentGid = "1209876543210987", string? managedSubtaskId = null) => new(
		"link-1",
		"init-1",
		"INIT_1",
		"asana",
		parentGid,
		managedSubtaskId,
		null,
		null,
		"2026-12-19T00:00:00.000Z",
		"2026-12-19T00:00:00.000Z");

	[Test]
	public async Task Link_verifies_parent_task_via_get_only_and_stores_canonical_gid_from_url()
	{
		using var handler = new RecordingAsanaHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(
				"""{"data":{"gid":"1209876543210987","name":"Roadmap Initiative","completed":false,"permalink_url":"https://app.asana.com/0/123/1209876543210987"}}""",
				Encoding.UTF8,
				"application/json"),
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.ExternalTrackerLink
			.Returns("GetAsync", (ExternalTrackerLinkRecord?)null)
			.On("CreateAsync", args =>
			{
				var req = (CreateExternalTrackerLinkRequest)args[2]!;
				return SampleLink(req.ParentExternalId!);
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.LinkMethod,
			new { initiativeId = "INIT_1", provider = "asana", target = "https://app.asana.com/1/999/project/888/task/1209876543210987/focus" },
			projectIdentity: "proj-1");

		await Assert.That(result.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");
		await Assert.That(result.GetProperty("verifiedTask").GetProperty("name").GetString()).IsEqualTo("Roadmap Initiative");
		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		await Assert.That(handler.Requests[0].Method).IsEqualTo(HttpMethod.Get);

		var createCall = stores.ExternalTrackerLink.Single("CreateAsync");
		var createReq = (CreateExternalTrackerLinkRequest)createCall.Arguments[2]!;
		await Assert.That(createReq.ParentExternalId).IsEqualTo("1209876543210987");
		await Assert.That(createReq.Provider).IsEqualTo("asana");
	}

	[Test]
	public async Task Link_rejects_already_linked_initiative_and_requires_explicit_relink_or_unlink()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Should not call Asana when already linked."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.ExternalTrackerLink.Returns("GetAsync", SampleLink("1201111111111111"));

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var envelope = await TestApi.CallAsync(
			host,
			ExternalTrackerLinkRpc.LinkMethod,
			new { initiativeId = "INIT_1", provider = "asana", target = "1202222222222222" });

		await Assert.That(envelope.TryGetProperty("error", out var error)).IsTrue();
		await Assert.That(error.GetProperty("message").GetString()).Contains("already has a 'asana' External-tracker link");
		await Assert.That(error.GetProperty("data").GetProperty("externalTrackerLinkConflict").GetBoolean()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Link_fails_cleanly_when_task_inaccessible_or_token_missing()
	{
		using var missingTokenHandler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Should not send HTTP without token."));
		using var missingTokenHttp = new HttpClient(missingTokenHandler);
		using var missingTokenAsana = new AsanaApiClient(new StubCredentialProvider(null), missingTokenHttp);

		var stores1 = new FakeStores();
		stores1.ExternalTrackerLink.Returns("GetAsync", (ExternalTrackerLinkRecord?)null);
		await using var host1 = await TestApi.StartAsync(stores1, asanaClient: missingTokenAsana);

		var missingTokenEnvelope = await TestApi.CallAsync(
			host1,
			ExternalTrackerLinkRpc.LinkMethod,
			new { initiativeId = "INIT_1", provider = "asana", target = "1209876543210987" });
		await Assert.That(missingTokenEnvelope.GetProperty("error").GetProperty("message").GetString())
			.Contains("No Asana Personal Access Token is configured");

		using var notFoundHandler = new RecordingAsanaHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
		{
			Content = new StringContent("""{"errors":[{"message":"Unknown object"}]}""", Encoding.UTF8, "application/json"),
		});
		using var notFoundHttp = new HttpClient(notFoundHandler);
		using var notFoundAsana = new AsanaApiClient(new StubCredentialProvider("test-pat"), notFoundHttp);

		var stores2 = new FakeStores();
		stores2.ExternalTrackerLink.Returns("GetAsync", (ExternalTrackerLinkRecord?)null);
		await using var host2 = await TestApi.StartAsync(stores2, asanaClient: notFoundAsana);

		var notFoundEnvelope = await TestApi.CallAsync(
			host2,
			ExternalTrackerLinkRpc.LinkMethod,
			new { initiativeId = "INIT_1", provider = "asana", target = "1209876543210987" });
		await Assert.That(notFoundEnvelope.GetProperty("error").GetProperty("message").GetString())
			.Contains("404").And.Contains("Unknown object");
	}

	[Test]
	public async Task Relink_verifies_new_parent_task_and_updates_link()
	{
		using var handler = new RecordingAsanaHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(
				"""{"data":{"gid":"1202222222222222","name":"New Parent Task","completed":false,"permalink_url":"https://app.asana.com/0/123/1202222222222222"}}""",
				Encoding.UTF8,
				"application/json"),
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.ExternalTrackerLink
			.Returns("GetAsync", SampleLink("1201111111111111", "sub-old"))
			.On("RelinkAsync", args =>
			{
				var req = (RelinkExternalTrackerLinkRequest)args[2]!;
				return SampleLink(req.ParentExternalId!, null);
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.RelinkMethod,
			new { initiativeId = "INIT_1", provider = "asana", target = "https://app.asana.com/0/123/1202222222222222/f" });

		await Assert.That(result.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1202222222222222");
		await Assert.That(result.GetProperty("verifiedTask").GetProperty("name").GetString()).IsEqualTo("New Parent Task");
		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		await Assert.That(handler.Requests[0].Method).IsEqualTo(HttpMethod.Get);
	}

	[Test]
	public async Task Show_and_unlink_send_zero_requests_to_asana()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Show and unlink must never call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var stores = new FakeStores();
		stores.ExternalTrackerLink
			.Returns("GetAsync", SampleLink("1209876543210987", "sub-1"))
			.Returns("DeleteAsync", true);

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var shown = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.GetMethod,
			new { initiativeId = "INIT_1", provider = "asana" });
		var unlinked = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.UnlinkMethod,
			new { initiativeId = "INIT_1", provider = "asana" });

		await Assert.That(shown.GetProperty("linked").GetBoolean()).IsTrue();
		await Assert.That(shown.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");
		await Assert.That(unlinked.GetProperty("unlinked").GetBoolean()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	private static EntityRecord MakeEntity(string id, string reference, string kind, string title, string status) => new(
		Id: id,
		Reference: reference,
		ShortReference: reference,
		CreatedBy: "user-1",
		UpdatedBy: "user-1",
		Kind: kind,
		Title: title,
		Status: status,
		Body: $"Body for {reference}",
		BodySource: "markdown",
		Category: null,
		Priority: null,
		Type: null,
		Revision: 1,
		ContentHash: $"hash-{id}",
		CreatedAt: "2026-12-18T12:00:00Z",
		UpdatedAt: "2026-12-18T12:00:00Z");

	private static InitiativeBundle SampleInitiativeBundle()
	{
		var initiative = MakeEntity("init-1", "INIT_1", "initiative", "Asana Progress Sync", "active");
		var doneIssue = MakeEntity("iss-1", "ISS_1", "issue", "Ship link store", "done");
		var inProgressIssue = MakeEntity("iss-2", "ISS_2", "issue", "Build dry-run preview", "in-progress");
		var todoIssue = MakeEntity("iss-3", "ISS_3", "issue", "Implement manual push", "todo");
		var deferredIssue = MakeEntity("iss-4", "ISS_4", "issue", "Later enhancement", "deferred");
		var archivedIssue = MakeEntity("iss-5", "ISS_5", "issue", "Old archived work", "archived");
		var prd = MakeEntity("prd-1", "PRD_1", "prd", "Internal PRD", "in-progress");
		var adr = MakeEntity("adr-1", "ADR_1", "adr", "Internal ADR", "current");

		return new InitiativeBundle(
			Initiative: initiative,
			Entities: [initiative, doneIssue, inProgressIssue, todoIssue, deferredIssue, archivedIssue, prd, adr],
			Prds: [prd],
			UserStories: [],
			Adrs: [adr],
			Issues: [doneIssue, inProgressIssue, todoIssue, deferredIssue, archivedIssue],
			FixLinks: [],
			SubIssueLinks: [],
			BlockerLinks: [],
			ConstrainsLinks: [],
			VersionCoverage: []);
	}

	[Test]
	public async Task Preview_returns_projected_summary_html_notes_hash_and_link_state_with_zero_asana_requests()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Dry-run preview must never call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle());
		stores.ExternalTrackerLink.Returns("GetAsync", SampleLink("1209876543210987", "sub-99"));

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PreviewMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");

		await Assert.That(result.GetProperty("dryRun").GetBoolean()).IsTrue();
		await Assert.That(result.GetProperty("provider").GetString()).IsEqualTo("asana");
		await Assert.That(result.GetProperty("linked").GetBoolean()).IsTrue();
		await Assert.That(result.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");
		await Assert.That(result.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("sub-99");

		var summary = result.GetProperty("summary");
		await Assert.That(summary.GetProperty("initiativeReference").GetString()).IsEqualTo("INIT_1");
		await Assert.That(summary.GetProperty("counts").GetProperty("activeTotal").GetInt32()).IsEqualTo(3);
		await Assert.That(summary.GetProperty("counts").GetProperty("done").GetInt32()).IsEqualTo(1);
		await Assert.That(summary.GetProperty("counts").GetProperty("inProgress").GetInt32()).IsEqualTo(1);
		await Assert.That(summary.GetProperty("counts").GetProperty("remaining").GetInt32()).IsEqualTo(1);
		await Assert.That(summary.GetProperty("counts").GetProperty("deferred").GetInt32()).IsEqualTo(1);

		var htmlNotes = result.GetProperty("htmlNotes").GetString()!;
		await Assert.That(htmlNotes).StartsWith("<body>").And.EndsWith("</body>");
		await Assert.That(htmlNotes).Contains("ISS_1").And.Contains("ISS_2").And.Contains("ISS_3");
		await Assert.That(htmlNotes).Contains("Deferred:</strong> 1");
		await Assert.That(htmlNotes).DoesNotContain("PRD_1").And.DoesNotContain("ADR_1").And.DoesNotContain("ISS_5");

		await Assert.That(result.GetProperty("contentHash").GetString()!.Length).IsEqualTo(64);
		await Assert.That(result.GetProperty("lastUpdatedAt").GetString()).IsNotEmpty();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Preview_works_for_unlinked_initiative_without_calling_asana()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Dry-run preview must never call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle());
		stores.ExternalTrackerLink.Returns("GetAsync", (ExternalTrackerLinkRecord?)null);

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PreviewMethod,
			new { initiativeId = "INIT_1" });

		await Assert.That(result.GetProperty("dryRun").GetBoolean()).IsTrue();
		await Assert.That(result.GetProperty("linked").GetBoolean()).IsFalse();
		await Assert.That(result.GetProperty("link").ValueKind).IsEqualTo(System.Text.Json.JsonValueKind.Null);
		await Assert.That(result.GetProperty("htmlNotes").GetString()).Contains("Asana Progress Sync");
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	private static InitiativeBundle SampleInitiativeBundle(string initiativeStatus)
	{
		var initiative = MakeEntity("init-1", "INIT_1", "initiative", "Asana Progress Sync", initiativeStatus);
		var doneIssue = MakeEntity("iss-1", "ISS_1", "issue", "Ship link store", "done");
		var inProgressIssue = MakeEntity("iss-2", "ISS_2", "issue", "Build dry-run preview", "in-progress");

		return new InitiativeBundle(
			Initiative: initiative,
			Entities: [initiative, doneIssue, inProgressIssue],
			Prds: [],
			UserStories: [],
			Adrs: [],
			Issues: [doneIssue, inProgressIssue],
			FixLinks: [],
			SubIssueLinks: [],
			BlockerLinks: [],
			ConstrainsLinks: [],
			VersionCoverage: []);
	}

	[Test]
	public async Task Push_first_time_creates_managed_subtask_stores_gid_and_leaves_parent_unchanged()
	{
		var bodies = new List<string>();
		using var handler = new RecordingAsanaHandler(request =>
		{
			bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
			return new HttpResponseMessage(HttpStatusCode.Created)
			{
				Content = new StringContent(
					"""{"data":{"gid":"1205555555555555","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/123/1205555555555555"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle("active"));
		stores.ExternalTrackerLink
			.Returns("GetAsync", SampleLink("1209876543210987", null))
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				return SampleLink("1209876543210987", req.ManagedSubtaskId) with
				{
					LastPushAt = req.LastPushAt,
					LastPushHash = req.LastPushHash,
				};
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");

		await Assert.That(result.GetProperty("created").GetBoolean()).IsTrue();
		await Assert.That(result.GetProperty("recreated").GetBoolean()).IsFalse();
		await Assert.That(result.GetProperty("completed").GetBoolean()).IsFalse();
		await Assert.That(result.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("1205555555555555");
		await Assert.That(result.GetProperty("link").GetProperty("lastPushHash").GetString()!.Length).IsEqualTo(64);
		await Assert.That(result.GetProperty("link").GetProperty("lastPushAt").GetString()).IsNotEmpty();
		await Assert.That(result.GetProperty("subtask").GetProperty("gid").GetString()).IsEqualTo("1205555555555555");

		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		await Assert.That(handler.Requests[0].Method).IsEqualTo(HttpMethod.Post);
		await Assert.That(handler.Requests[0].Uri!.AbsoluteUri).Contains("/tasks/1209876543210987/subtasks");
		using var doc = JsonDocument.Parse(bodies[0]);
		var data = doc.RootElement.GetProperty("data");
		await Assert.That(data.GetProperty("completed").GetBoolean()).IsFalse();
		await Assert.That(data.GetProperty("html_notes").GetString()).StartsWith("<body>").And.Contains("ISS_1");
	}

	[Test]
	public async Task Push_subsequent_updates_managed_subtask_and_syncs_done_and_reopen_status()
	{
		var bodies = new List<string>();
		var status = "done";
		using var handler = new RecordingAsanaHandler(request =>
		{
			var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
			bodies.Add(body);
			var completed = JsonElement.Parse(body).GetProperty("data").GetProperty("completed").GetBoolean();
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					$$$"""{"data":{"gid":"1205555555555555","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":{{{(completed ? "true" : "false")}}},"permalink_url":"https://app.asana.com/0/123/1205555555555555"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.Entity.On("GetInitiativeBundleAsync", _ => SampleInitiativeBundle(status));
		stores.ExternalTrackerLink
			.Returns("GetAsync", SampleLink("1209876543210987", "1205555555555555"))
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				return SampleLink("1209876543210987", req.ManagedSubtaskId) with
				{
					LastPushAt = req.LastPushAt,
					LastPushHash = req.LastPushHash,
				};
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		// Push while initiative is done -> completed: true
		var doneResult = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" });
		await Assert.That(doneResult.GetProperty("created").GetBoolean()).IsFalse();
		await Assert.That(doneResult.GetProperty("recreated").GetBoolean()).IsFalse();
		await Assert.That(doneResult.GetProperty("completed").GetBoolean()).IsTrue();
		await Assert.That(doneResult.GetProperty("subtask").GetProperty("completed").GetBoolean()).IsTrue();

		// Reopen initiative to active -> completed: false
		status = "active";
		var reopenedResult = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" });
		await Assert.That(reopenedResult.GetProperty("completed").GetBoolean()).IsFalse();
		await Assert.That(reopenedResult.GetProperty("subtask").GetProperty("completed").GetBoolean()).IsFalse();

		await Assert.That(handler.Requests.Count).IsEqualTo(2);
		await Assert.That(handler.Requests[0].Method).IsEqualTo(HttpMethod.Put);
		await Assert.That(handler.Requests[0].Uri!.AbsoluteUri).Contains("/tasks/1205555555555555");
		await Assert.That(handler.Requests[1].Method).IsEqualTo(HttpMethod.Put);
		await Assert.That(JsonElement.Parse(bodies[0]).GetProperty("data").GetProperty("completed").GetBoolean()).IsTrue();
		await Assert.That(JsonElement.Parse(bodies[1]).GetProperty("data").GetProperty("completed").GetBoolean()).IsFalse();
	}

	[Test]
	public async Task Push_recreates_managed_subtask_on_404_saves_new_gid_and_reports_recreation()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			if (request.Method == HttpMethod.Put)
			{
				return new HttpResponseMessage(HttpStatusCode.NotFound)
				{
					Content = new StringContent("""{"errors":[{"message":"Unknown object: 1205555555555555"}]}""", Encoding.UTF8, "application/json"),
				};
			}

			return new HttpResponseMessage(HttpStatusCode.Created)
			{
				Content = new StringContent(
					"""{"data":{"gid":"1206666666666666","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/123/1206666666666666"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle("active"));
		stores.ExternalTrackerLink
			.Returns("GetAsync", SampleLink("1209876543210987", "1205555555555555"))
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				return SampleLink("1209876543210987", req.ManagedSubtaskId) with
				{
					LastPushAt = req.LastPushAt,
					LastPushHash = req.LastPushHash,
				};
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" });

		await Assert.That(result.GetProperty("created").GetBoolean()).IsFalse();
		await Assert.That(result.GetProperty("recreated").GetBoolean()).IsTrue();
		await Assert.That(result.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("1206666666666666");
		await Assert.That(result.GetProperty("subtask").GetProperty("gid").GetString()).IsEqualTo("1206666666666666");

		await Assert.That(handler.Requests.Count).IsEqualTo(2);
		await Assert.That(handler.Requests[0].Method).IsEqualTo(HttpMethod.Put);
		await Assert.That(handler.Requests[0].Uri!.AbsoluteUri).Contains("/tasks/1205555555555555");
		await Assert.That(handler.Requests[1].Method).IsEqualTo(HttpMethod.Post);
		await Assert.That(handler.Requests[1].Uri!.AbsoluteUri).Contains("/tasks/1209876543210987/subtasks");
	}

	[Test]
	public async Task Push_fails_cleanly_when_unlinked_or_token_missing()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Should not call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		// Unlinked initiative
		var unlinkedStores = new FakeStores();
		unlinkedStores.ExternalTrackerLink.Returns("GetAsync", (ExternalTrackerLinkRecord?)null);
		await using var unlinkedHost = await TestApi.StartAsync(unlinkedStores, asanaClient: asanaClient);

		var unlinkedEnvelope = await TestApi.CallAsync(
			unlinkedHost,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" });
		await Assert.That(unlinkedEnvelope.GetProperty("error").GetProperty("message").GetString())
			.Contains("No 'asana' External-tracker link exists");

		// Linked initiative with missing token
		var missingTokenStores = new FakeStores();
		missingTokenStores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle("active"));
		missingTokenStores.ExternalTrackerLink.Returns("GetAsync", SampleLink("1209876543210987", null));
		await using var missingTokenHost = await TestApi.StartAsync(missingTokenStores, asanaClient: asanaClient);

		var missingTokenEnvelope = await TestApi.CallAsync(
			missingTokenHost,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" });
		await Assert.That(missingTokenEnvelope.GetProperty("error").GetProperty("message").GetString())
			.Contains("No Asana Personal Access Token is configured");
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	private static ProjectSettingsRecord ConfiguredProjectSettings(
		string boardGid = "1208888888888888",
		string? boardName = "Product Roadmap",
		string? defaultColumnGid = "1207777777777777",
		string? defaultColumnName = "Backlog") => new(
		"proj-1",
		new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = new AsanaProjectSettings
				{
					WorkspaceGid = "1201111111111111",
					WorkspaceName = "Acme",
					BoardGid = boardGid,
					BoardName = boardName,
					DefaultColumnGid = defaultColumnGid,
					DefaultColumnName = defaultColumnName,
				},
			},
		},
		1,
		"2026-12-19T00:00:00.000Z");

	[Test]
	public async Task Push_to_board_creates_empty_note_parent_task_saves_link_and_pushes_managed_subtask()
	{
		var capturedBodies = new List<string>();
		using var handler = new RecordingAsanaHandler(request =>
		{
			var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
			capturedBodies.Add(body);
			if (request.RequestUri!.AbsolutePath.EndsWith("/tasks", StringComparison.Ordinal))
			{
				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						"""{"data":{"gid":"1209990001112223","name":"Asana Progress Sync","completed":false,"permalink_url":"https://app.asana.com/0/1208888888888888/1209990001112223"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			if (request.RequestUri.AbsolutePath.EndsWith("/tasks/1209990001112223/subtasks", StringComparison.Ordinal))
			{
				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						"""{"data":{"gid":"1205554443332221","name":"Logbook Progress: Asana Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/1208888888888888/1205554443332221"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.Method} {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle("active"));
		stores.ProjectSettings.Returns("GetAsync", ConfiguredProjectSettings());
		stores.ExternalTrackerLink
			.Returns("GetAsync", (ExternalTrackerLinkRecord?)null)
			.On("CreateAsync", args =>
			{
				var req = (CreateExternalTrackerLinkRequest)args[2]!;
				return SampleLink(req.ParentExternalId!);
			})
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				return SampleLink("1209990001112223", req.ManagedSubtaskId) with
				{
					LastPushAt = req.LastPushAt,
					LastPushHash = req.LastPushHash,
				};
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var result = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushToBoardMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");

		await Assert.That(result.GetProperty("provider").GetString()).IsEqualTo("asana");
		await Assert.That(result.GetProperty("boardGid").GetString()).IsEqualTo("1208888888888888");
		await Assert.That(result.GetProperty("boardName").GetString()).IsEqualTo("Product Roadmap");
		await Assert.That(result.GetProperty("columnGid").GetString()).IsEqualTo("1207777777777777");
		await Assert.That(result.GetProperty("columnName").GetString()).IsEqualTo("Backlog");
		await Assert.That(result.GetProperty("parentTask").GetProperty("gid").GetString()).IsEqualTo("1209990001112223");
		await Assert.That(result.GetProperty("parentTask").GetProperty("name").GetString()).IsEqualTo("Asana Progress Sync");
		await Assert.That(result.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209990001112223");
		await Assert.That(result.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("1205554443332221");
		await Assert.That(result.GetProperty("subtask").GetProperty("gid").GetString()).IsEqualTo("1205554443332221");

		// Verify parent task payload: initiative title, empty notes, configured board and default section
		await Assert.That(handler.Requests.Count).IsEqualTo(2);
		await Assert.That(handler.Requests[0].Method).IsEqualTo(HttpMethod.Post);
		await Assert.That(handler.Requests[1].Method).IsEqualTo(HttpMethod.Post);
		using var parentPayload = JsonDocument.Parse(capturedBodies[0]);
		var parentData = parentPayload.RootElement.GetProperty("data");
		await Assert.That(parentData.GetProperty("name").GetString()).IsEqualTo("Asana Progress Sync");
		await Assert.That(parentData.GetProperty("notes").GetString()).IsEqualTo(string.Empty);
		await Assert.That(parentData.GetProperty("projects")[0].GetString()).IsEqualTo("1208888888888888");
		await Assert.That(parentData.GetProperty("memberships")[0].GetProperty("project").GetString()).IsEqualTo("1208888888888888");
		await Assert.That(parentData.GetProperty("memberships")[0].GetProperty("section").GetString()).IsEqualTo("1207777777777777");

		var createLinkCall = stores.ExternalTrackerLink.Single("CreateAsync");
		var createLinkReq = (CreateExternalTrackerLinkRequest)createLinkCall.Arguments[2]!;
		await Assert.That(createLinkReq.ParentExternalId).IsEqualTo("1209990001112223");
	}

	[Test]
	public async Task Push_to_board_resolves_per_call_column_override_by_case_insensitive_name_and_falls_back_to_board_default_section_when_unset()
	{
		var capturedBodies = new List<string>();
		using var handler = new RecordingAsanaHandler(request =>
		{
			if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/projects/1208888888888888/sections", StringComparison.Ordinal))
			{
				return new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = new StringContent(
						"""{"data":[{"gid":"1207777777777777","name":"Backlog"},{"gid":"1207777777777778","name":"In Progress"}]}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
			capturedBodies.Add(body);
			if (request.RequestUri!.AbsolutePath.EndsWith("/tasks", StringComparison.Ordinal))
			{
				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						"""{"data":{"gid":"1209990001112224","name":"Asana Sync","completed":false,"permalink_url":"https://app.asana.com/0/1208888888888888/1209990001112224"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			return new HttpResponseMessage(HttpStatusCode.Created)
			{
				Content = new StringContent(
					"""{"data":{"gid":"1205554443332222","name":"Logbook Progress: Asana Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/1208888888888888/1205554443332222"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle("active"));
		stores.ProjectSettings.Returns("GetAsync", ConfiguredProjectSettings());
		stores.ExternalTrackerLink
			.Returns("GetAsync", (ExternalTrackerLinkRecord?)null)
			.On("CreateAsync", args => SampleLink(((CreateExternalTrackerLinkRequest)args[2]!).ParentExternalId!))
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				return SampleLink("1209990001112224", req.ManagedSubtaskId) with
				{
					LastPushAt = req.LastPushAt,
					LastPushHash = req.LastPushHash,
				};
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var overrideResult = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushToBoardMethod,
			new { initiativeId = "INIT_1", provider = "asana", column = "in progress" },
			projectIdentity: "proj-1");

		await Assert.That(overrideResult.GetProperty("columnGid").GetString()).IsEqualTo("1207777777777778");
		await Assert.That(overrideResult.GetProperty("columnName").GetString()).IsEqualTo("In Progress");
		using (var parentPayload = JsonDocument.Parse(capturedBodies[0]))
		{
			await Assert.That(parentPayload.RootElement.GetProperty("data").GetProperty("memberships")[0].GetProperty("section").GetString())
				.IsEqualTo("1207777777777778");
		}

		// When neither override nor defaultColumnGid is set, memberships is omitted (Asana board default section).
		capturedBodies.Clear();
		stores.ProjectSettings.Returns("GetAsync", ConfiguredProjectSettings(defaultColumnGid: null, defaultColumnName: null));

		var defaultSectionResult = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushToBoardMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");

		await Assert.That(defaultSectionResult.GetProperty("columnGid").ValueKind).IsEqualTo(JsonValueKind.Null);
		using (var parentPayload = JsonDocument.Parse(capturedBodies[0]))
		{
			await Assert.That(parentPayload.RootElement.GetProperty("data").TryGetProperty("memberships", out _)).IsFalse();
		}
	}

	[Test]
	public async Task Push_to_board_rejects_unconfigured_board_and_already_linked_initiative_without_calling_asana()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Should not call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		// Unconfigured board
		var unconfiguredStores = new FakeStores();
		unconfiguredStores.ExternalTrackerLink.Returns("GetAsync", (ExternalTrackerLinkRecord?)null);
		unconfiguredStores.ProjectSettings.Returns("GetAsync", new ProjectSettingsRecord("proj-1", ProjectSettingsDocument.Empty, 0, null));
		await using var unconfiguredHost = await TestApi.StartAsync(unconfiguredStores, asanaClient: asanaClient);

		var unconfiguredEnvelope = await TestApi.CallAsync(
			unconfiguredHost,
			ExternalTrackerLinkRpc.PushToBoardMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");
		await Assert.That(unconfiguredEnvelope.GetProperty("error").GetProperty("message").GetString())
			.Contains("No Asana board is configured in Project settings");
		await Assert.That(handler.Requests.Count).IsEqualTo(0);

		// Already linked initiative
		var linkedStores = new FakeStores();
		linkedStores.ExternalTrackerLink.Returns("GetAsync", SampleLink("1201111111111111"));
		linkedStores.ProjectSettings.Returns("GetAsync", ConfiguredProjectSettings());
		await using var linkedHost = await TestApi.StartAsync(linkedStores, asanaClient: asanaClient);

		var conflictEnvelope = await TestApi.CallAsync(
			linkedHost,
			ExternalTrackerLinkRpc.PushToBoardMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");
		await Assert.That(conflictEnvelope.GetProperty("error").GetProperty("message").GetString())
			.Contains("already has a 'asana' External-tracker link");
		await Assert.That(conflictEnvelope.GetProperty("error").GetProperty("data").GetProperty("externalTrackerLinkConflict").GetBoolean()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Push_to_board_keeps_saved_link_and_returns_partial_failure_with_parent_gid_and_url_when_subtask_push_fails_so_normal_push_recovers()
	{
		var subtaskAttempts = 0;
		using var handler = new RecordingAsanaHandler(request =>
		{
			if (request.Method == HttpMethod.Delete)
			{
				throw new InvalidOperationException("Must never delete the created parent task in Asana.");
			}

			if (request.RequestUri!.AbsolutePath.EndsWith("/tasks", StringComparison.Ordinal))
			{
				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						"""{"data":{"gid":"1209990001112229","name":"Asana Sync","completed":false,"permalink_url":"https://app.asana.com/0/1208888888888888/1209990001112229"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			if (request.RequestUri.AbsolutePath.EndsWith("/tasks/1209990001112229/subtasks", StringComparison.Ordinal))
			{
				subtaskAttempts++;
				if (subtaskAttempts == 1)
				{
					return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
					{
						Content = new StringContent("""{"errors":[{"message":"Temporary outage"}]}""", Encoding.UTF8, "application/json"),
					};
				}

				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						"""{"data":{"gid":"1205554443332229","name":"Logbook Progress: Asana Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/1208888888888888/1205554443332229"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.Method} {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		ExternalTrackerLinkRecord? persistedLink = null;
		var stores = new FakeStores();
		stores.Entity.Returns("GetInitiativeBundleAsync", SampleInitiativeBundle("active"));
		stores.ProjectSettings.Returns("GetAsync", ConfiguredProjectSettings());
		stores.ExternalTrackerLink
			.On("GetAsync", _ => persistedLink)
			.On("CreateAsync", args =>
			{
				var req = (CreateExternalTrackerLinkRequest)args[2]!;
				persistedLink = SampleLink(req.ParentExternalId!);
				return persistedLink;
			})
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				persistedLink = persistedLink! with
				{
					ManagedSubtaskId = req.ManagedSubtaskId,
					LastPushAt = req.LastPushAt,
					LastPushHash = req.LastPushHash,
				};
				return persistedLink;
			});

		await using var host = await TestApi.StartAsync(stores, asanaClient: asanaClient);

		var partialEnvelope = await TestApi.CallAsync(
			host,
			ExternalTrackerLinkRpc.PushToBoardMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");

		var error = partialEnvelope.GetProperty("error");
		var errorMessage = error.GetProperty("message").GetString()!;
		await Assert.That(errorMessage).Contains("1209990001112229");
		await Assert.That(errorMessage).Contains("https://app.asana.com/0/1208888888888888/1209990001112229");
		var errorData = error.GetProperty("data");
		await Assert.That(errorData.GetProperty("partialFailure").GetBoolean()).IsTrue();
		await Assert.That(errorData.GetProperty("parentTaskGid").GetString()).IsEqualTo("1209990001112229");
		await Assert.That(errorData.GetProperty("parentTaskUrl").GetString()).IsEqualTo("https://app.asana.com/0/1208888888888888/1209990001112229");

		// Saved link remains intact in storage and DeleteAsync was never called.
		await Assert.That(persistedLink).IsNotNull();
		await Assert.That(persistedLink!.ParentExternalId).IsEqualTo("1209990001112229");
		await Assert.That(persistedLink.ManagedSubtaskId).IsNull();
		await Assert.That(stores.ExternalTrackerLink.Calls.Any(call => call.Method == "DeleteAsync")).IsFalse();

		// Retry with normal Push uses the saved link without creating a second parent task.
		var recoveryResult = await TestApi.ResultAsync(
			host,
			ExternalTrackerLinkRpc.PushMethod,
			new { initiativeId = "INIT_1", provider = "asana" },
			projectIdentity: "proj-1");

		await Assert.That(recoveryResult.GetProperty("created").GetBoolean()).IsTrue();
		await Assert.That(recoveryResult.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209990001112229");
		await Assert.That(recoveryResult.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("1205554443332229");
		await Assert.That(handler.Requests.Count(r => r.Uri!.AbsolutePath.EndsWith("/tasks", StringComparison.Ordinal))).IsEqualTo(1);
	}
}
