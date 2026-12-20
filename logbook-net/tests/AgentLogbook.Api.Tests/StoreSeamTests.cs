using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The store seam: a host started with <see cref="ApiHostOptions.Stores"/> serves its RPC methods from those stores and needs no
/// database. Each store here answers the one call that the test makes and records the tenant and project identity that the handler passed.
/// </summary>
public class StoreSeamTests
{
	private sealed class RecordingWorkspaces : IWorkspaceInitializer
	{
		public string? TenantId { get; private set; }

		public string? ProjectIdentity { get; private set; }

		public Task<InitializedWorkspace> InitializeAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken = default)
		{
			TenantId = tenantId;
			ProjectIdentity = projectIdentity;
			var project = new WorkspaceEntity("p-id", "p-ref", "p-short", "Project");
			var epic = new WorkspaceEntity("e-id", "e-ref", "e-short", "Epic");
			return Task.FromResult(new InitializedWorkspace(tenantId, project, epic, true, project, epic));
		}

		public Task<InitializedWorkspace> CreateProjectAsync(string tenantId, string projectIdentity, CancellationToken cancellationToken = default) =>
			InitializeAsync(tenantId, projectIdentity, cancellationToken);
	}

	// Every other store answers any call with an exception, so a handler that reaches past its own store fails the test.
#pragma warning disable CA1852 // DispatchProxy creates a subclass, so the type cannot be sealed.
	private class UnusedStore : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
			throw new InvalidOperationException($"{targetMethod?.DeclaringType?.Name}.{targetMethod?.Name} is not part of this test.");
	}

#pragma warning restore CA1852

	private sealed class TestStores(IWorkspaceInitializer workspaces) : ILogbookStores
	{
		public IEntityStore Entities { get; } = DispatchProxy.Create<IEntityStore, UnusedStore>();

		public ICanonicalChainStore CanonicalChains { get; } = DispatchProxy.Create<ICanonicalChainStore, UnusedStore>();

		public IMigrationBundleStore Migrations { get; } = DispatchProxy.Create<IMigrationBundleStore, UnusedStore>();

		public IWorkspaceInitializer Workspaces { get; } = workspaces;

		public IProspectorSettingsStore ProspectorSettings { get; } = DispatchProxy.Create<IProspectorSettingsStore, UnusedStore>();

		public IProjectSettingsStore ProjectSettings { get; } = DispatchProxy.Create<IProjectSettingsStore, UnusedStore>();

		public IProjectGroupStore ProjectGroups { get; } = DispatchProxy.Create<IProjectGroupStore, UnusedStore>();

		public IInstructionStore Instructions { get; } = DispatchProxy.Create<IInstructionStore, UnusedStore>();

		public ITenantAdmin Tenants { get; } = DispatchProxy.Create<ITenantAdmin, UnusedStore>();

		public IOrchestrationStore Orchestrations { get; } = DispatchProxy.Create<IOrchestrationStore, UnusedStore>();

		public IExternalTrackerLinkStore ExternalTrackerLinks { get; } = DispatchProxy.Create<IExternalTrackerLinkStore, UnusedStore>();
	}

	[Test]
	public async Task A_host_with_other_stores_serves_the_rpc_method_from_them_without_a_database()
	{
		var workspaces = new RecordingWorkspaces();
		await using var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable("seam"),
			Stores = new TestStores(workspaces),
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});

		using var client = new HttpClient { BaseAddress = host.Url };
		client.DefaultRequestHeaders.Add(RpcWire.ProjectIdentityHeader, "github.com/example/seam");
		using var response = await client.PostAsJsonAsync(
			RpcWire.Path, new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = WorkspaceRpc.InitializeMethod });
		var body = JsonElement.Parse(await response.Content.ReadAsStringAsync());

		await Assert.That(body.GetProperty("result").GetProperty("tenantId").GetString()).IsEqualTo("local-seam");
		await Assert.That(workspaces.TenantId).IsEqualTo("local-seam");
		await Assert.That(workspaces.ProjectIdentity).IsEqualTo("github.com/example/seam");

		using var ready = await client.GetAsync(ApiHost.ReadyPath);
		await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_host_without_stores_and_without_a_data_source_does_not_start()
	{
		await Assert.That(async () => await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable("seam"),
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		})).Throws<InvalidOperationException>();
	}
}
