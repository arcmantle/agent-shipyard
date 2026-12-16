using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Client.Tests;

public class WorkspaceStoreTests
{
	[Test]
	public async Task OpenAsync_resolves_tenant_from_explicit_option_then_project_binding_then_default()
	{
		var root = Directory.CreateTempSubdirectory("ws-tenant-").FullName;
		var home = Path.Combine(root, "home");
		var firstFolder = Path.Combine(root, "clone-one");
		var secondFolder = Path.Combine(root, "clone-two");
		var unboundFolder = Path.Combine(root, "unbound");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(firstFolder);
		Directory.CreateDirectory(secondFolder);
		Directory.CreateDirectory(unboundFolder);

		try
		{
			await using var server = await RpcTestServer.StartAsync();
			Func<string, string?> env = name => name switch
			{
				ShipyardLogbookFolder.HomeVariable => home,
				BackendRouter.ApiUrlVariable => server.Url.OriginalString,
				_ => null,
			};

			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			LocalTenantRegistry.Add(folder, new("work", "agent_logbook_work"));
			LocalTenantRegistry.Add(folder, new("override", "agent_logbook_override"));

			var map = new ProjectMap(folder);
			map.Add("bound-project", firstFolder, tenant: "work");
			map.Add("bound-project", secondFolder);
			map.Add("unbound-project", unboundFolder);

			using (var store = await WorkspaceStore.OpenAsync(firstFolder, env))
			{
				await store.CallAsync("getEntityDetails");
			}

			using (var store = await WorkspaceStore.OpenAsync(secondFolder, env))
			{
				await store.CallAsync("getEntityDetails");
			}

			using (var store = await WorkspaceStore.OpenAsync(firstFolder, env, tenant: "override"))
			{
				await store.CallAsync("getEntityDetails");
			}

			using (var store = await WorkspaceStore.OpenAsync(firstFolder, env))
			{
				await store.CallAsync("getEntityDetails");
			}

			using (var store = await WorkspaceStore.OpenAsync(unboundFolder, env))
			{
				await store.CallAsync("getEntityDetails");
			}

			using (var store = await WorkspaceStore.OpenAsync(firstFolder, env, projectIdentity: ""))
			{
				await store.CallAsync("getEntityDetails");
			}

			var headers = server.Requests.Select(request => request.Headers[RpcWire.TenantHeader]).ToList();
			await Assert.That(headers).IsEquivalentTo(["work", "work", "override", "work", "default", "work"]);
			await Assert.That(server.Requests[^1].Headers[RpcWire.ProjectIdentityHeader]).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
