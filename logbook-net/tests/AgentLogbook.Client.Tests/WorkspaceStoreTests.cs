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
			map.Add("bound-project", boundFolder, tenant: "team", login: "cloud");
			map.Add("reset-project", resetFolder, tenant: ProjectMap.PersonalTenantName, login: "cloud");
			map.Add("unbound-project", unboundFolder, login: "cloud");
			var logins = new SavedLoginStore(folder, new SavedLoginTests.MemoryCredentials());
			await logins.SaveAsync(new RemoteSavedLogin("cloud", server.Url.OriginalString, "tenant-1", "user-1", "Ada", "fake-token", "2099-01-01T00:00:00.000Z", null));
			var routing = new SavedLoginRouting(logins, new SavedLoginTests.FakeEntra());

			foreach (var (workspace, tenant) in new (string, string?)[]
			{
				(boundFolder, null),
				(boundFolder, "other"),
				(boundFolder, ProjectMap.PersonalTenantName),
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
			new ProjectMap(folder).Bind("test-project", login: "cloud");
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

	[Test]
	public async Task OpenAsync_routes_by_alias_entry_login_tenant_and_target_project_identity_with_strict_precedence()
	{
		var root = Directory.CreateTempSubdirectory("ws-alias-route-").FullName;
		var home = Path.Combine(root, "home");
		var personalFolder = Path.Combine(root, "personal-clone");
		var otherFolder = Path.Combine(root, "other");
		foreach (var path in new[] { home, personalFolder, otherFolder })
		{
			Directory.CreateDirectory(path);
		}

		try
		{
			await using var workServer = await RpcTestServer.StartAsync();
			await using var personalServer = await RpcTestServer.StartAsync();
			await using var activeServer = await RpcTestServer.StartAsync();
			await using var envOverrideServer = await RpcTestServer.StartAsync();

			Func<string, string?> env = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
			Func<string, string?> envWithApiUrl = name => name switch
			{
				ShipyardLogbookFolder.HomeVariable => home,
				BackendRouter.ApiUrlVariable => envOverrideServer.Url.OriginalString,
				_ => null,
			};

			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			var map = new ProjectMap(folder);
			map.Add("work-logbook", path: null, tenant: "acme", project: "logbook", login: "work");
			map.Add("personal-logbook", personalFolder, tenant: ProjectMap.PersonalTenantName, project: "logbook", login: "personal-cloud");

			var logins = new SavedLoginStore(folder, new SavedLoginTests.MemoryCredentials());
			await logins.SaveAsync(new RemoteSavedLogin("work", workServer.Url.OriginalString, "t-work", "u-1", "Ada", "work-token", "2099-01-01T00:00:00.000Z", null));
			await logins.SaveAsync(new RemoteSavedLogin("personal-cloud", personalServer.Url.OriginalString, "t-pers", "u-1", "Ada", "personal-token", "2099-01-01T00:00:00.000Z", null));
			await logins.SaveAsync(new RemoteSavedLogin("active-cloud", activeServer.Url.OriginalString, "t-act", "u-1", "Ada", "active-token", "2099-01-01T00:00:00.000Z", null));
			var routing = new SavedLoginRouting(logins, new SavedLoginTests.FakeEntra());

			// Folderless alias routes to entry login, forwards tenant header, and sends target tracker Project identity ("logbook").
			using (var store = await WorkspaceStore.OpenAsync(otherFolder, env, projectIdentity: "work-logbook", tenant: null, routing, devUser: null, login: null, CancellationToken.None))
			{
				await store.CallAsync("getEntityDetails");
			}

			var workRequest = workServer.Requests.Single();
			await Assert.That(workRequest.Headers["authorization"]).IsEqualTo("Bearer work-token");
			await Assert.That(workRequest.Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("logbook");
			await Assert.That(workRequest.Headers[RpcWire.TenantHeader]).IsEqualTo("acme");

			// Folder match routes to entry login, omits x-agent-logbook-tenant for "personal", and sends target tracker Project identity ("logbook").
			using (var store = await WorkspaceStore.OpenAsync(personalFolder, env, projectIdentity: null, tenant: null, routing, devUser: null, login: null, CancellationToken.None))
			{
				await store.CallAsync("getEntityDetails");
			}

			var personalRequest = personalServer.Requests.Single();
			await Assert.That(personalRequest.Headers["authorization"]).IsEqualTo("Bearer personal-token");
			await Assert.That(personalRequest.Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("logbook");
			await Assert.That(personalRequest.Headers.ContainsKey(RpcWire.TenantHeader)).IsFalse();

			// Explicit login override beats entry login.
			using (var store = await WorkspaceStore.OpenAsync(otherFolder, env, projectIdentity: "work-logbook", tenant: null, routing, devUser: null, login: "active-cloud", CancellationToken.None))
			{
				await store.CallAsync("getEntityDetails");
			}

			var overrideRequest = activeServer.Requests.Single();
			await Assert.That(overrideRequest.Headers["authorization"]).IsEqualTo("Bearer active-token");
			await Assert.That(overrideRequest.Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("logbook");
			await Assert.That(overrideRequest.Headers[RpcWire.TenantHeader]).IsEqualTo("acme");

			// AGENT_LOGBOOK_API_URL beats both explicit login override and entry login.
			using (var store = await WorkspaceStore.OpenAsync(otherFolder, envWithApiUrl, projectIdentity: "work-logbook", tenant: null, routing, devUser: null, login: "active-cloud", CancellationToken.None))
			{
				await store.CallAsync("getEntityDetails");
			}

			var envRequest = envOverrideServer.Requests.Single();
			await Assert.That(envRequest.Headers.ContainsKey("authorization")).IsFalse();
			await Assert.That(envRequest.Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("logbook");
			await Assert.That(envRequest.Headers[RpcWire.TenantHeader]).IsEqualTo("acme");

			// resolveAlias: false sends the literal projectIdentity without alias lookup or alias login/tenant inheritance.
			using (var store = await WorkspaceStore.OpenAsync(otherFolder, env, projectIdentity: "work-logbook", tenant: null, routing, devUser: null, login: "active-cloud", resolveAlias: false, cancellationToken: CancellationToken.None))
			{
				await store.CallAsync("getEntityDetails");
			}

			var literalRequest = activeServer.Requests[^1];
			await Assert.That(literalRequest.Headers["authorization"]).IsEqualTo("Bearer active-token");
			await Assert.That(literalRequest.Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("work-logbook");
			await Assert.That(literalRequest.Headers.ContainsKey(RpcWire.TenantHeader)).IsFalse();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task OpenAsync_fails_fast_when_entry_login_is_missing_or_expired_without_fallback()
	{
		var root = Directory.CreateTempSubdirectory("ws-fail-fast-").FullName;
		var home = Path.Combine(root, "home");
		var missingFolder = Path.Combine(root, "missing");
		var expiredFolder = Path.Combine(root, "expired");
		foreach (var path in new[] { home, missingFolder, expiredFolder })
		{
			Directory.CreateDirectory(path);
		}

		try
		{
			await using var localServer = await RpcTestServer.StartAsync();
			await using var activeServer = await RpcTestServer.StartAsync();
			Func<string, string?> env = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			new Core.LocalApi.LocalApiDiscovery(localServer.Url.GetLeftPart(UriPartial.Authority), localServer.Url.Port, Environment.ProcessId, "1.0.0", DateTimeOffset.UtcNow)
				.Write(folder);

			var map = new ProjectMap(folder);
			map.Add("missing-proj", missingFolder, login: "missing-cloud", tenant: "personal");
			map.Add("expired-proj", expiredFolder, login: "expired-cloud", tenant: "personal");

			var logins = new SavedLoginStore(folder, new SavedLoginTests.MemoryCredentials());
			await logins.SaveAsync(new RemoteSavedLogin("expired-cloud", "https://expired.example.test", "t-exp", "u-1", "Ada", "old-token", "2020-01-01T00:00:00.000Z", null));
			await logins.SaveAsync(new RemoteSavedLogin("active-cloud", activeServer.Url.OriginalString, "t-act", "u-1", "Ada", "active-token", "2099-01-01T00:00:00.000Z", null));
			var routing = new SavedLoginRouting(logins, new SavedLoginTests.FakeEntra());

			var missing = await Assert.That(async () => await WorkspaceStore.OpenAsync(missingFolder, env, projectIdentity: null, tenant: null, routing, CancellationToken.None))
				.Throws<SavedLoginException>();
			await Assert.That(missing!.Message).Contains("missing-cloud").And.Contains("alog auth login");

			var expired = await Assert.That(async () => await WorkspaceStore.OpenAsync(expiredFolder, env, projectIdentity: null, tenant: null, routing, CancellationToken.None))
				.Throws<SavedLoginException>();
			await Assert.That(expired!.Message).Contains("expired-cloud").And.Contains("alog auth login");

			await Assert.That(localServer.Requests).IsEmpty();
			await Assert.That(activeServer.Requests).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task HostedTenant_translates_personal_to_null_and_forwards_tenant_slugs()
	{
		await Assert.That(WorkspaceStore.HostedTenant(null)).IsNull();
		await Assert.That(WorkspaceStore.HostedTenant(ProjectMap.PersonalTenantName)).IsNull();
		await Assert.That(WorkspaceStore.HostedTenant("PERSONAL")).IsNull();
		await Assert.That(WorkspaceStore.HostedTenant("acme")).IsEqualTo("acme");
		await Assert.That(() => WorkspaceStore.HostedTenant("  ")).Throws<InvalidBackendRouteException>();
		await Assert.That(() => WorkspaceStore.HostedTenant("-acme")).Throws<InvalidBackendRouteException>();
	}
}
