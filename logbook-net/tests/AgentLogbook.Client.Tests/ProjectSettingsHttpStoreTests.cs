using System.Text.Json;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client.Tests;

public class ProjectSettingsHttpStoreTests
{
	[Test]
	public async Task Get_upsert_and_clear_provider_call_post_rpc_and_deserialize_typed_records()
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
				ProjectSettingsRpc.GetMethod =>
					"""{"projectId":"proj-1","settings":{"externalTrackers":{}},"revision":0,"updatedAt":null}""",
				ProjectSettingsRpc.UpsertMethod =>
					"""{"projectId":"proj-1","settings":{"externalTrackers":{"asana":{"workspaceGid":"111","workspaceName":"Engineering","boardGid":"222","boardName":"Roadmap","defaultColumnGid":"333","defaultColumnName":"Backlog"}}},"revision":1,"updatedAt":"2026-12-19T12:00:00.000Z"}""",
				ProjectSettingsRpc.ClearProviderMethod =>
					"""{"projectId":"proj-1","settings":{"externalTrackers":{}},"revision":2,"updatedAt":"2026-12-19T12:05:00.000Z"}""",
				_ => throw new InvalidOperationException($"Unexpected method {method}"),
			};
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{resultJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-1",
		});

		var empty = await store.GetProjectSettingsAsync();
		var upserted = await store.UpsertProjectSettingsAsync(new UpsertProjectSettingsRequest
		{
			Settings = new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings
					{
						WorkspaceGid = "111",
						WorkspaceName = "Engineering",
						BoardGid = "222",
						BoardName = "Roadmap",
						DefaultColumnGid = "333",
						DefaultColumnName = "Backlog",
					},
				},
			},
		});
		var cleared = await store.ClearProjectSettingsProviderAsync(new ClearProjectSettingsProviderRequest
		{
			Provider = "asana",
		});

		await Assert.That(methods).IsEquivalentTo([
			ProjectSettingsRpc.GetMethod,
			ProjectSettingsRpc.UpsertMethod,
			ProjectSettingsRpc.ClearProviderMethod,
		]);
		await Assert.That(empty.Revision).IsEqualTo(0);
		await Assert.That(empty.Settings.ExternalTrackers.Asana).IsNull();
		await Assert.That(upserted.Revision).IsEqualTo(1);
		await Assert.That(upserted.Settings.ExternalTrackers.Asana!.BoardGid).IsEqualTo("222");
		await Assert.That(upserted.Settings.ExternalTrackers.Asana.DefaultColumnName).IsEqualTo("Backlog");
		await Assert.That(cleared.Revision).IsEqualTo(2);
		await Assert.That(cleared.Settings.ExternalTrackers.Asana).IsNull();
	}

	[Test]
	public async Task Set_asana_credential_status_boards_and_sections_call_post_rpc_and_deserialize_typed_results()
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
				ExternalTrackerLinkRpc.GetCredentialStatusMethod =>
					"""{"provider":"asana","configured":true,"source":"environment","environmentConfigured":true,"localFileConfigured":false,"localFilePath":"/Users/tester/.shipyard/logbook/asana-credentials.json"}""",
				ExternalTrackerLinkRpc.ListBoardsMethod =>
					"""{"provider":"asana","boards":[{"gid":"120555666777888","name":"Roadmap","workspaceGid":"120111222333444","workspaceName":"Arcmantle","permalinkUrl":"https://app.asana.com/0/120555666777888","archived":false}]}""",
				ExternalTrackerLinkRpc.ListSectionsMethod =>
					"""{"provider":"asana","board":{"gid":"120555666777888","name":"Roadmap","workspaceGid":"120111222333444","workspaceName":"Arcmantle","permalinkUrl":"https://app.asana.com/0/120555666777888","archived":false},"sections":[{"gid":"120900000000001","name":"Backlog"},{"gid":"120900000000002","name":"In Progress"}]}""",
				ProjectSettingsRpc.SetAsanaMethod =>
					"""{"projectId":"proj-1","settings":{"externalTrackers":{"asana":{"workspaceGid":"120111222333444","workspaceName":"Arcmantle","boardGid":"120555666777888","boardName":"Roadmap","defaultColumnGid":"120900000000001","defaultColumnName":"Backlog"}}},"revision":1,"updatedAt":"2026-12-19T12:00:00.000Z"}""",
				_ => throw new InvalidOperationException($"Unexpected method {method}"),
			};
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{resultJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-1",
		});

		var status = await store.GetExternalTrackerCredentialStatusAsync();
		var boards = await store.ListExternalTrackerBoardsAsync(new ListExternalTrackerBoardsRequest { WorkspaceGid = "120111222333444" });
		var sections = await store.ListExternalTrackerSectionsAsync(new ListExternalTrackerSectionsRequest { Board = "https://app.asana.com/0/120555666777888/board" });
		var saved = await store.SetProjectSettingsAsanaAsync(new SetProjectSettingsAsanaRequest
		{
			Board = "https://app.asana.com/0/120555666777888/board",
			DefaultColumn = "Backlog",
		});

		await Assert.That(methods).IsEquivalentTo([
			ExternalTrackerLinkRpc.GetCredentialStatusMethod,
			ExternalTrackerLinkRpc.ListBoardsMethod,
			ExternalTrackerLinkRpc.ListSectionsMethod,
			ProjectSettingsRpc.SetAsanaMethod,
		]);
		await Assert.That(status.Configured).IsTrue();
		await Assert.That(status.Source).IsEqualTo("environment");
		await Assert.That(boards.Boards.Count).IsEqualTo(1);
		await Assert.That(boards.Boards[0].Gid).IsEqualTo("120555666777888");
		await Assert.That(sections.Board.Name).IsEqualTo("Roadmap");
		await Assert.That(sections.Sections.Count).IsEqualTo(2);
		await Assert.That(saved.Settings.ExternalTrackers.Asana!.WorkspaceName).IsEqualTo("Arcmantle");
		await Assert.That(saved.Settings.ExternalTrackers.Asana.DefaultColumnName).IsEqualTo("Backlog");
	}
}
