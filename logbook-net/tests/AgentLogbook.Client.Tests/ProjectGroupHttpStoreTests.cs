using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client.Tests;

public class ProjectGroupHttpStoreTests
{
	[Test]
	public async Task Project_group_and_discovery_methods_call_post_rpc_and_deserialize_typed_results()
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
				ProjectGroupRpc.ListMethod =>
					"""[{"id":"grp-1","name":"Shipyard","description":"Tools","color":"teal","icon":"anchor","sortOrder":1,"projectIds":["proj-1"],"createdAt":"2026-12-20T10:00:00.000Z","updatedAt":"2026-12-20T10:00:00.000Z"}]""",
				ProjectGroupRpc.CreateMethod =>
					"""{"id":"grp-2","name":"Platform","description":null,"color":"blue","icon":"layers","sortOrder":2,"projectIds":[],"createdAt":"2026-12-20T10:01:00.000Z","updatedAt":"2026-12-20T10:01:00.000Z"}""",
				ProjectGroupRpc.EditMethod =>
					"""{"id":"grp-2","name":"Core Platform","description":"Shared infra","color":"indigo","icon":"server","sortOrder":0,"projectIds":[],"createdAt":"2026-12-20T10:01:00.000Z","updatedAt":"2026-12-20T10:02:00.000Z"}""",
				ProjectGroupRpc.AssignMethod =>
					"""{"id":"grp-2","name":"Core Platform","description":"Shared infra","color":"indigo","icon":"server","sortOrder":0,"projectIds":["proj-2"],"createdAt":"2026-12-20T10:01:00.000Z","updatedAt":"2026-12-20T10:02:00.000Z"}""",
				ProjectGroupRpc.UnassignMethod =>
					"""{"projectId":"proj-2","removed":true}""",
				ProjectGroupRpc.DeleteMethod =>
					"""{"groupId":"grp-2","removed":true}""",
				ProjectReadRpc.GetProjectDiscoveryMethod =>
					"""{"kind":"available","projects":[{"project":{"id":"proj-1","reference":"PROJ1","shortReference":"PROJ_1","kind":"project","title":"Logbook","body":"","bodySource":"authored","status":"active","revision":1,"contentHash":"h1","createdBy":"u1","updatedBy":"u1","createdAt":"2026-12-20T10:00:00.000Z","updatedAt":"2026-12-20T10:00:00.000Z"},"epicCount":1,"initiativeCount":2,"completedInitiativeCount":1,"groupId":"grp-1"}],"groups":[{"id":"grp-1","name":"Shipyard","description":"Tools","color":"teal","icon":"anchor","sortOrder":1,"projectIds":["proj-1"],"createdAt":"2026-12-20T10:00:00.000Z","updatedAt":"2026-12-20T10:00:00.000Z"}]}""",
				_ => throw new InvalidOperationException($"Unexpected method {method}"),
			};
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{resultJson}}}}""");
		};

		using var store = new HttpStore(new HttpStoreOptions { BaseUrl = server.Url });

		var groups = await store.ListProjectGroupsAsync();
		var created = await store.CreateProjectGroupAsync(new CreateProjectGroupRpcRequest { Name = "Platform", Color = "blue", SortOrder = 2 });
		var edited = await store.EditProjectGroupAsync(new EditProjectGroupRpcRequest { GroupId = "grp-2", Name = "Core Platform", Description = "Shared infra", Color = "indigo", Icon = "server", SortOrder = 0 });
		var assigned = await store.AssignProjectGroupAsync("grp-2", "proj-2");
		var unassigned = await store.UnassignProjectGroupAsync("proj-2");
		var deleted = await store.DeleteProjectGroupAsync("grp-2");
		var discovery = await store.GetProjectDiscoveryAsync();

		await Assert.That(methods).IsEquivalentTo([
			ProjectGroupRpc.ListMethod,
			ProjectGroupRpc.CreateMethod,
			ProjectGroupRpc.EditMethod,
			ProjectGroupRpc.AssignMethod,
			ProjectGroupRpc.UnassignMethod,
			ProjectGroupRpc.DeleteMethod,
			ProjectReadRpc.GetProjectDiscoveryMethod,
		]);
		await Assert.That(groups.Count).IsEqualTo(1);
		await Assert.That(groups[0].Name).IsEqualTo("Shipyard");
		await Assert.That(created.Id).IsEqualTo("grp-2");
		await Assert.That(edited.Name).IsEqualTo("Core Platform");
		await Assert.That(assigned.ProjectIds).IsEquivalentTo(["proj-2"]);
		await Assert.That(unassigned.Removed).IsTrue();
		await Assert.That(deleted.Removed).IsTrue();
		await Assert.That(discovery.Groups!.Single().Id).IsEqualTo("grp-1");
		await Assert.That(discovery.Projects!.Single().GroupId).IsEqualTo("grp-1");
	}
}
