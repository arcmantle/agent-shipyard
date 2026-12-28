using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using TUnit.Assertions.Enums;

namespace AgentLogbook.Client.Tests;

public class WorkspaceStoreTests
{
	[Test]
	public async Task OpenAsync_resolves_tenant_from_explicit_option_then_project_binding_then_personal_tenant()
	{
		var root = Directory.CreateTempSubdirectory("ws-tenant-").FullName;
		var home = Path.Combine(root, "home");
		var firstFolder = Path.Combine(root, "clone-one");
		var secondFolder = Path.Combine(root, "clone-two");
		var defaultBoundFolder = Path.Combine(root, "default-bound");
		var unboundFolder = Path.Combine(root, "unbound");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(firstFolder);
		Directory.CreateDirectory(secondFolder);
		Directory.CreateDirectory(defaultBoundFolder);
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
			var map = new ProjectMap(folder);
			map.Add("bound-project", firstFolder, tenant: "work");
			map.Add("bound-project", secondFolder);
			map.Add("default-bound-project", defaultBoundFolder, tenant: RpcWire.DefaultTenantName);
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

			using (var store = await WorkspaceStore.OpenAsync(defaultBoundFolder, env))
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

			var headers = server.Requests.Select(request => request.Headers.GetValueOrDefault(RpcWire.TenantHeader)).ToList();
			await Assert.That(headers).IsEquivalentTo(["work", "work", "override", "work", null, null, "work"], CollectionOrdering.Matching);
			await Assert.That(server.Requests[^1].Headers[RpcWire.ProjectIdentityHeader]).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task OpenAsync_with_a_saved_login_sends_the_chosen_hosted_tenant_and_no_header_for_the_personal_tenant()
	{
		var root = Directory.CreateTempSubdirectory("ws-hosted-tenant-").FullName;
		var home = Path.Combine(root, "home");
		var boundFolder = Path.Combine(root, "bound");
		var resetFolder = Path.Combine(root, "reset");
		var unboundFolder = Path.Combine(root, "unbound");
		foreach (var path in new[] { home, boundFolder, resetFolder, unboundFolder })
		{
			Directory.CreateDirectory(path);
		}

		try
		{
			await using var server = await RpcTestServer.StartAsync();
			Func<string, string?> env = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			var map = new ProjectMap(folder);
			map.Add("bound-project", boundFolder, tenant: "team");
			map.Add("reset-project", resetFolder, tenant: RpcWire.DefaultTenantName);
			map.Add("unbound-project", unboundFolder);
			var logins = new SavedLoginStore(folder, new SavedLoginTests.MemoryCredentials());
			await logins.SaveAsync(new RemoteSavedLogin("cloud", server.Url.OriginalString, "tenant-1", "user-1", "Ada", "fake-token", "2099-01-01T00:00:00.000Z", null));
			var routing = new SavedLoginRouting(logins, new SavedLoginTests.FakeEntra());

			foreach (var (workspace, tenant) in new (string, string?)[]
			{
				(boundFolder, null),
				(boundFolder, "other"),
				(boundFolder, RpcWire.DefaultTenantName),
				(resetFolder, null),
				(unboundFolder, null),
				(unboundFolder, "other"),
			})
			{
				using var store = await WorkspaceStore.OpenAsync(workspace, env, projectIdentity: null, tenant, routing, CancellationToken.None);
				await store.CallAsync("getEntityDetails");
			}

			var headers = server.Requests.Select(request => request.Headers.GetValueOrDefault(RpcWire.TenantHeader)).ToList();
			await Assert.That(headers).IsEquivalentTo(["team", "other", null, null, null, "other"], CollectionOrdering.Matching);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task OpenAsync_forwards_dev_user_on_loopback_and_refuses_it_on_remote_saved_login_or_blank_value()
	{
		var root = Directory.CreateTempSubdirectory("ws-dev-user-").FullName;
		var home = Path.Combine(root, "home");
		var workspace = Path.Combine(root, "ws");
		Directory.CreateDirectory(home);
		Directory.CreateDirectory(workspace);

		try
		{
			await using var server = await RpcTestServer.StartAsync();
			Func<string, string?> localEnv = name => name switch
			{
				ShipyardLogbookFolder.HomeVariable => home,
				BackendRouter.ApiUrlVariable => server.Url.OriginalString,
				_ => null,
			};
			var folder = ShipyardLogbookFolder.Resolve(localEnv, home).EnsureExists();
			new ProjectMap(folder).Add("test-project", workspace);

			using (var store = await WorkspaceStore.OpenAsync(workspace, localEnv, devUser: " alice "))
			{
				await store.CallAsync("getEntityDetails");
			}

			await Assert.That(server.Requests.Single().Headers[RpcWire.DevUserHeader]).IsEqualTo("alice");

			await Assert.That(async () => await WorkspaceStore.OpenAsync(workspace, localEnv, devUser: "  "))
				.Throws<InvalidBackendRouteException>();

			Func<string, string?> remoteEnv = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
			var logins = new SavedLoginStore(folder, new SavedLoginTests.MemoryCredentials());
			await logins.SaveAsync(new RemoteSavedLogin("cloud", server.Url.OriginalString, "tenant-1", "user-1", "Ada", "fake-token", "2099-01-01T00:00:00.000Z", null));
			var routing = new SavedLoginRouting(logins, new SavedLoginTests.FakeEntra());

			var exception = await Assert.That(async () => await WorkspaceStore.OpenAsync(workspace, remoteEnv, projectIdentity: null, tenant: null, routing, devUser: "alice", CancellationToken.None))
				.Throws<InvalidBackendRouteException>();
			await Assert.That(exception!.Message).Contains("--as-user").And.Contains("remote");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
