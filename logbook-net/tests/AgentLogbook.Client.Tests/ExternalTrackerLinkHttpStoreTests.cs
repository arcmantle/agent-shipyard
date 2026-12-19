using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client.Tests;

public class ExternalTrackerLinkHttpStoreTests
{
	private const string LinkJson = """
		{"id":"link-1","initiativeId":"init-1","initiativeReference":"INIT_1","provider":"asana","parentExternalId":"1209876543210987","managedSubtaskId":null,"lastPushAt":null,"lastPushHash":null,"createdAt":"2026-12-19T00:00:00.000Z","updatedAt":"2026-12-19T00:00:00.000Z"}
		""";

	private const string VerifiedTaskJson = """
		{"gid":"1209876543210987","name":"Parent Task","completed":false,"permalinkUrl":"https://app.asana.com/0/123/1209876543210987"}
		""";

	[Test]
	public async Task Link_relink_show_and_unlink_call_post_rpc_and_deserialize_typed_results()
	{
		var methods = new List<string>();
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request =>
		{
			using var doc = JsonDocument.Parse(request.Body);
			var method = doc.RootElement.GetProperty("method").GetString()!;
			methods.Add(method);
			var resultJson = method switch
			{
				ExternalTrackerLinkRpc.LinkMethod or ExternalTrackerLinkRpc.RelinkMethod =>
					$$$"""{"link":{{{LinkJson}}},"verifiedTask":{{{VerifiedTaskJson}}}}""",
				ExternalTrackerLinkRpc.GetMethod =>
					$$$"""{"linked":true,"link":{{{LinkJson}}}}""",
				ExternalTrackerLinkRpc.UnlinkMethod =>
					"""{"unlinked":true,"initiativeId":"INIT_1","provider":"asana"}""",
				_ => throw new InvalidOperationException($"Unexpected method {method}"),
			};
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{resultJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-1",
		});

		var linked = await store.LinkExternalTrackerAsync(new LinkExternalTrackerRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
			Target = "https://app.asana.com/0/123/1209876543210987/f",
		});
		var relinked = await store.RelinkExternalTrackerAsync(new RelinkExternalTrackerRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
			Target = "1209876543210987",
		});
		var shown = await store.GetExternalTrackerLinkAsync(new GetExternalTrackerLinkRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
		});
		var unlinked = await store.UnlinkExternalTrackerAsync(new UnlinkExternalTrackerRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
		});

		await Assert.That(methods).IsEquivalentTo([
			ExternalTrackerLinkRpc.LinkMethod,
			ExternalTrackerLinkRpc.RelinkMethod,
			ExternalTrackerLinkRpc.GetMethod,
			ExternalTrackerLinkRpc.UnlinkMethod,
		]);
		await Assert.That(linked.Link.ParentExternalId).IsEqualTo("1209876543210987");
		await Assert.That(linked.VerifiedTask.Name).IsEqualTo("Parent Task");
		await Assert.That(relinked.Link.Provider).IsEqualTo("asana");
		await Assert.That(shown.Linked).IsTrue();
		await Assert.That(shown.Link!.Id).IsEqualTo("link-1");
		await Assert.That(unlinked.Unlinked).IsTrue();
	}

	[Test]
	public async Task Preview_calls_post_rpc_and_deserializes_typed_preview_result()
	{
		string? capturedMethod = null;
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request =>
		{
			using var doc = JsonDocument.Parse(request.Body);
			capturedMethod = doc.RootElement.GetProperty("method").GetString();
			const string previewJson = """
				{
					"dryRun": true,
					"provider": "asana",
					"linked": true,
					"link": {"id":"link-1","initiativeId":"init-1","initiativeReference":"INIT_1","provider":"asana","parentExternalId":"1209876543210987","managedSubtaskId":"sub-1","lastPushAt":null,"lastPushHash":null,"createdAt":"2026-12-19T00:00:00.000Z","updatedAt":"2026-12-19T00:00:00.000Z"},
					"summary": {
						"initiativeId": "init-1",
						"initiativeReference": "INIT_1",
						"initiativeTitle": "Asana Progress Sync",
						"initiativeStatus": "active",
						"counts": {"activeTotal":2,"done":1,"inProgress":1,"blocked":0,"remaining":0,"deferred":1,"inProgressAndBlocked":1},
						"done": [{"id":"iss-1","reference":"ISS_1","shortReference":"ISS_1","title":"Ship link store","status":"done"}],
						"inProgressAndBlocked": [{"id":"iss-2","reference":"ISS_2","shortReference":"ISS_2","title":"Build dry-run preview","status":"in-progress"}],
						"remaining": [],
						"shouldCompleteSubtask": false
					},
					"htmlNotes": "<body><h1>Asana Progress Sync (INIT_1)</h1></body>",
					"contentHash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
					"lastUpdatedAt": "2026-12-19T01:30:00Z"
				}
				""";
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{previewJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-1",
		});

		var preview = await store.PreviewExternalTrackerProgressAsync(new PreviewExternalTrackerProgressRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
		});

		await Assert.That(capturedMethod).IsEqualTo(ExternalTrackerLinkRpc.PreviewMethod);
		await Assert.That(preview.DryRun).IsTrue();
		await Assert.That(preview.Provider).IsEqualTo("asana");
		await Assert.That(preview.Linked).IsTrue();
		await Assert.That(preview.Link!.ManagedSubtaskId).IsEqualTo("sub-1");
		await Assert.That(preview.Summary.InitiativeReference).IsEqualTo("INIT_1");
		await Assert.That(preview.Summary.Counts.ActiveTotal).IsEqualTo(2);
		await Assert.That(preview.Summary.Counts.Deferred).IsEqualTo(1);
		await Assert.That(preview.Summary.Done.Count).IsEqualTo(1);
		await Assert.That(preview.Summary.InProgressAndBlocked.Count).IsEqualTo(1);
		await Assert.That(preview.HtmlNotes).Contains("Asana Progress Sync");
		await Assert.That(preview.ContentHash).IsEqualTo("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
		await Assert.That(preview.LastUpdatedAt).IsEqualTo("2026-12-19T01:30:00Z");
	}

	[Test]
	public async Task Push_calls_post_rpc_and_deserializes_typed_push_result()
	{
		string? capturedMethod = null;
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request =>
		{
			using var doc = JsonDocument.Parse(request.Body);
			capturedMethod = doc.RootElement.GetProperty("method").GetString();
			const string pushJson = """
				{
					"provider": "asana",
					"link": {"id":"link-1","initiativeId":"init-1","initiativeReference":"INIT_1","provider":"asana","parentExternalId":"1209876543210987","managedSubtaskId":"1205555555555555","lastPushAt":"2026-12-19T02:00:00Z","lastPushHash":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","createdAt":"2026-12-19T00:00:00.000Z","updatedAt":"2026-12-19T02:00:00Z"},
					"subtask": {"gid":"1205555555555555","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":true,"permalinkUrl":"https://app.asana.com/0/123/1205555555555555"},
					"created": false,
					"recreated": true,
					"completed": true,
					"summary": {
						"initiativeId": "init-1",
						"initiativeReference": "INIT_1",
						"initiativeTitle": "Asana Progress Sync",
						"initiativeStatus": "done",
						"counts": {"activeTotal":2,"done":2,"inProgress":0,"blocked":0,"remaining":0,"deferred":0,"inProgressAndBlocked":0},
						"done": [{"id":"iss-1","reference":"ISS_1","shortReference":"ISS_1","title":"Ship link store","status":"done"}],
						"inProgressAndBlocked": [],
						"remaining": [],
						"shouldCompleteSubtask": true
					},
					"htmlNotes": "<body><h1>Asana Progress Sync (INIT_1)</h1></body>",
					"contentHash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
					"lastUpdatedAt": "2026-12-19T02:00:00Z"
				}
				""";
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{pushJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-1",
		});

		var pushed = await store.PushExternalTrackerProgressAsync(new PushExternalTrackerProgressRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
		});

		await Assert.That(capturedMethod).IsEqualTo(ExternalTrackerLinkRpc.PushMethod);
		await Assert.That(pushed.Provider).IsEqualTo("asana");
		await Assert.That(pushed.Link.ManagedSubtaskId).IsEqualTo("1205555555555555");
		await Assert.That(pushed.Link.LastPushAt).IsEqualTo("2026-12-19T02:00:00Z");
		await Assert.That(pushed.Subtask.Gid).IsEqualTo("1205555555555555");
		await Assert.That(pushed.Subtask.Completed).IsTrue();
		await Assert.That(pushed.Created).IsFalse();
		await Assert.That(pushed.Recreated).IsTrue();
		await Assert.That(pushed.Completed).IsTrue();
		await Assert.That(pushed.Summary.InitiativeStatus).IsEqualTo("done");
	}

	[Test]
	public async Task Push_to_board_calls_post_rpc_with_optional_column_and_deserializes_typed_result()
	{
		string? capturedMethod = null;
		string? capturedColumn = null;
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request =>
		{
			using var doc = JsonDocument.Parse(request.Body);
			capturedMethod = doc.RootElement.GetProperty("method").GetString();
			capturedColumn = doc.RootElement.GetProperty("params").GetProperty("column").GetString();
			const string pushToBoardJson = """
				{
					"provider": "asana",
					"boardGid": "1208888888888888",
					"boardName": "Product Roadmap",
					"columnGid": "1207777777777778",
					"columnName": "In Progress",
					"parentTask": {"gid":"1209876543210987","name":"Asana Progress Sync","completed":false,"permalinkUrl":"https://app.asana.com/0/1208888888888888/1209876543210987"},
					"link": {"id":"link-1","initiativeId":"init-1","initiativeReference":"INIT_1","provider":"asana","parentExternalId":"1209876543210987","managedSubtaskId":"1205555555555555","lastPushAt":"2026-12-19T02:00:00Z","lastPushHash":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","createdAt":"2026-12-19T00:00:00.000Z","updatedAt":"2026-12-19T02:00:00Z"},
					"subtask": {"gid":"1205555555555555","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":false,"permalinkUrl":"https://app.asana.com/0/1208888888888888/1205555555555555"},
					"completed": false,
					"summary": {
						"initiativeId": "init-1",
						"initiativeReference": "INIT_1",
						"initiativeTitle": "Asana Progress Sync",
						"initiativeStatus": "active",
						"counts": {"activeTotal":2,"done":1,"inProgress":1,"blocked":0,"remaining":0,"deferred":0,"inProgressAndBlocked":1},
						"done": [{"id":"iss-1","reference":"ISS_1","shortReference":"ISS_1","title":"Ship link store","status":"done"}],
						"inProgressAndBlocked": [{"id":"iss-2","reference":"ISS_2","shortReference":"ISS_2","title":"Ship push to board","status":"in-progress"}],
						"remaining": [],
						"shouldCompleteSubtask": false
					},
					"htmlNotes": "<body><h1>Asana Progress Sync (INIT_1)</h1></body>",
					"contentHash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
					"lastUpdatedAt": "2026-12-19T02:00:00Z"
				}
				""";
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{pushToBoardJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-1",
		});

		var result = await store.PushExternalTrackerToBoardAsync(new PushExternalTrackerToBoardRequest
		{
			InitiativeId = "INIT_1",
			Provider = "asana",
			Column = "In Progress",
		});

		await Assert.That(capturedMethod).IsEqualTo(ExternalTrackerLinkRpc.PushToBoardMethod);
		await Assert.That(capturedColumn).IsEqualTo("In Progress");
		await Assert.That(result.Provider).IsEqualTo("asana");
		await Assert.That(result.BoardGid).IsEqualTo("1208888888888888");
		await Assert.That(result.BoardName).IsEqualTo("Product Roadmap");
		await Assert.That(result.ColumnGid).IsEqualTo("1207777777777778");
		await Assert.That(result.ColumnName).IsEqualTo("In Progress");
		await Assert.That(result.ParentTask.Gid).IsEqualTo("1209876543210987");
		await Assert.That(result.Link.ManagedSubtaskId).IsEqualTo("1205555555555555");
		await Assert.That(result.Subtask.Gid).IsEqualTo("1205555555555555");
		await Assert.That(result.Completed).IsFalse();
	}
}
