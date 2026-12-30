using System.Collections.Concurrent;
using System.Reflection;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.ControlDatabase;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>
/// A store whose methods answer by name. A method that has no handler fails the test, so a handler that reaches past what the test
/// expects is visible.
/// </summary>
#pragma warning disable CA1852 // DispatchProxy creates a subclass, so the type cannot be sealed.
internal class HandlerStore : DispatchProxy
{
	private Dictionary<string, Func<object?[], object?>> handlers = [];

	public static T Create<T>(Dictionary<string, Func<object?[], object?>> handlers)
		where T : class
	{
		var proxy = Create<T, HandlerStore>();
		((HandlerStore)(object)proxy).handlers = handlers;
		return proxy;
	}

	protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
		handlers.TryGetValue(targetMethod!.Name, out var handler)
			? handler(args ?? [])
			: throw new InvalidOperationException($"{targetMethod.DeclaringType?.Name}.{targetMethod.Name} is not part of this test.");
}

#pragma warning restore CA1852

/// <summary>Stores that answer only the calls of the tests. <see cref="ListGate"/> keeps a <c>listEntities</c> call active until a test releases it.</summary>
internal sealed class FakeStores : ILogbookStores
{
	private readonly Lazy<IEntityStore> entities;

	public FakeStores()
	{
		entities = new(() => HandlerStore.Create<IEntityStore>(new()
		{
			// Every authenticated call registers its user first.
			["UpsertUserAsync"] = args => Task.FromResult(new UserDirectoryRecord("u", (string)args[2]!, (string?)args[3], "2026-01-01T00:00:00Z")),
			["ListUsersAsync"] = _ => Task.FromResult<IReadOnlyList<UserDirectoryRecord>>([]),
			["ListAsync"] = _ => ListAsync(),
		}));
		// One group with a custom icon. It answers the icon read, upload, and delete.
		ProjectGroups = HandlerStore.Create<IProjectGroupStore>(new()
		{
			["GetCustomIconAsync"] = _ => Task.FromResult<ProjectGroupCustomIcon?>(new("image/png", [1, 2, 3], "hash")),
			["SetCustomIconAsync"] = args =>
			{
				IconWrites.Enqueue("set");
				return Task.FromResult(IconGroup((string)args[1]!));
			},
			["DeleteCustomIconAsync"] = args =>
			{
				IconWrites.Enqueue("delete");
				return Task.FromResult(new ProjectGroupCustomIconDeleteResult(IconGroup((string)args[1]!), true));
			},
		});
	}

	/// <summary>The icon changes that reached the store.</summary>
	public ConcurrentQueue<string> IconWrites { get; } = [];

	public TaskCompletionSource ListEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public TaskCompletionSource ListGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public IEntityStore Entities => entities.Value;

	public ICanonicalChainStore CanonicalChains { get; } = HandlerStore.Create<ICanonicalChainStore>([]);

	public IMigrationBundleStore Migrations { get; } = HandlerStore.Create<IMigrationBundleStore>([]);

	public IWorkspaceInitializer Workspaces { get; } = HandlerStore.Create<IWorkspaceInitializer>([]);

	public IProspectorSettingsStore ProspectorSettings { get; } = HandlerStore.Create<IProspectorSettingsStore>([]);

	public IInstructionStore Instructions { get; } = HandlerStore.Create<IInstructionStore>([]);

	public ITenantAdmin Tenants { get; } = HandlerStore.Create<ITenantAdmin>([]);

	public IOrchestrationStore Orchestrations { get; } = HandlerStore.Create<IOrchestrationStore>([]);

	public IExternalTrackerLinkStore ExternalTrackerLinks { get; } = HandlerStore.Create<IExternalTrackerLinkStore>([]);

	public IProjectSettingsStore ProjectSettings { get; } = HandlerStore.Create<IProjectSettingsStore>([]);

	public IProjectGroupStore ProjectGroups { get; }

	private static ProjectGroupRecord IconGroup(string id) =>
		new(id, "Group", null, "#000000", "folder", 0, [], "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z");

	private async Task<IReadOnlyList<EntitySummary>> ListAsync()
	{
		ListEntered.TrySetResult();
		await ListGate.Task;
		return [];
	}
}

/// <summary>A production host with fake stores and fake tokens: no startup setup and no database.</summary>
internal sealed class FakeDeployment
{
	public FakeStores Stores { get; } = new();

	public TestSigning Signing { get; } = new();

	/// <summary>The role that the fake control database gives every user in the one tenant.</summary>
	public TenantRole Role { get; set; } = TenantRole.Admin;

	/// <summary>Whether the fake control database marks the signed-in user as an Instance admin.</summary>
	public bool IsInstanceAdmin { get; set; }

	/// <summary>The sign-in identities that reached the fake control database.</summary>
	public ConcurrentQueue<SignInIdentity> SignedInIdentities { get; } = new();

	/// <summary>The subjects that signed in through the fake control database.</summary>
	public ConcurrentQueue<string> SignedInObjectIds { get; } = new();

	/// <summary>The client that calls Asana. Null uses the real one, which no test with an Asana token may do.</summary>
	public HttpClient? AsanaHttpClient { get; init; }

	/// <summary>A control database with one tenant: every login is a member with <see cref="Role"/>.</summary>
	private IControlStore ControlStore()
	{
		var tenant = new ControlTenant(Guid.Parse("66666666-6666-4666-8666-666666666666"), "team", "Team", TenantKind.Shared, TenantStatus.Active, null);
		var userId = Guid.Parse("77777777-7777-4777-8777-777777777777");
		return HandlerStore.Create<IControlStore>(new()
		{
			["SignInAsync"] = args =>
			{
				var identity = (SignInIdentity)args[0]!;
				SignedInIdentities.Enqueue(identity);
				SignedInObjectIds.Enqueue(identity.Subject);
				return Task.FromResult(new SignInResult(
					new ControlUser(userId, identity.Issuer, identity.Subject, identity.DisplayName, identity.Email, identity.Upn, IsInstanceAdmin),
					tenant));
			},
			["ResolveAccessAsync"] = _ => Task.FromResult<TenantAccess?>(new TenantAccess(tenant, Role)),
			["ListTenantsForUserAsync"] = _ => Task.FromResult<IReadOnlyList<TenantAccess>>([new TenantAccess(tenant, Role)]),
			["ListTenantsAsync"] = _ => Task.FromResult<IReadOnlyList<ControlTenant>>([tenant]),
		});
	}

	private static Dictionary<string, string?> Environment(params (string Name, string? Value)[] overrides)
	{
		var settings = new Dictionary<string, string?>
		{
			["DATABASE_URL"] = "postgres://runtime@127.0.0.1:1/agent_logbook_data?sslmode=verify-full",
			["CONTROL_DATABASE_URL"] = "postgres://runtime@127.0.0.1:1/agent_logbook_control?sslmode=verify-full",
			["DATABASE_MANAGED_IDENTITY_CLIENT_ID"] = ClientIdOfRuntime,
			["OIDC_ISSUER"] = TestIds.Issuer,
			["OIDC_AUDIENCE"] = TestIds.Audience,
			["OIDC_CLIENT_ID"] = TestIds.ClientId,
			["OIDC_SCOPES"] = TestIds.Scopes,
			["HOST"] = "127.0.0.1",
			["PORT"] = "0",
		};
		foreach (var (name, value) in overrides)
		{
			settings[name] = value;
		}

		return settings;
	}

	private const string ClientIdOfRuntime = "aaaaaaaa-0000-4000-8000-000000000001";

	private ProductionHostDependencies Dependencies(bool fakeStores) => new()
	{
		Tokens = new FakeTokenProvider(new Dictionary<string, string> { [ClientIdOfRuntime] = "unused" }),
		DatabaseSslMode = SslMode.Disable,
		SigningKeys = Signing.Keys,
		ToolVersion = "0.0.0-production-test",
		Stores = fakeStores ? Stores : null,
		ControlStore = fakeStores ? ControlStore() : null,
		ReadinessCheck = fakeStores ? _ => Task.CompletedTask : null,
		AsanaHttpClient = AsanaHttpClient,
	};

	/// <summary>Starts the host on the fake stores. The readiness check passes.</summary>
	public async Task<ProductionHost> StartAsync(params (string Name, string? Value)[] overrides)
	{
		var environment = Environment(overrides);
		return await ProductionHost.StartAsync(ProductionSettings.Parse(name => environment.GetValueOrDefault(name)), Dependencies(fakeStores: true));
	}

	/// <summary>Starts the host with its real database parts on an address where nothing listens. Only the probes work.</summary>
	public async Task<ProductionHost> StartWithUnreachableDatabaseAsync()
	{
		var environment = Environment();
		return await ProductionHost.StartAsync(ProductionSettings.Parse(name => environment.GetValueOrDefault(name)), Dependencies(fakeStores: false));
	}
}
