using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>
/// In-memory <see cref="IControlStore"/> for <see cref="FakeLocalHost"/> tests that exercise tenant routing and
/// <c>listAccessibleTenants</c> without a PostgreSQL server.
/// </summary>
public sealed class FakeControlStore : IControlStore
{
	private readonly Lock gate = new();
	private readonly Dictionary<string, (ControlUser User, ControlTenant Personal)> usersByObjectId = new(StringComparer.Ordinal);
	private readonly Dictionary<Guid, ControlTenant> personalByUserId = [];
	private readonly List<ControlTenant> sharedTenants = [];

	/// <summary>Adds an active shared tenant that every signed-in user in this fake store can access as admin.</summary>
	public ControlTenant AddSharedTenant(string slug, string? displayName = null)
	{
		lock (gate)
		{
			var tenant = new ControlTenant(
				Guid.NewGuid(),
				slug,
				displayName ?? slug,
				TenantKind.Shared,
				TenantStatus.Active,
				DedicatedDatabase: null);
			sharedTenants.Add(tenant);
			return tenant;
		}
	}

	/// <summary>The personal tenant created for the first signed-in user, or null before any sign-in.</summary>
	public ControlTenant? PersonalTenant
	{
		get
		{
			lock (gate)
			{
				return personalByUserId.Values.FirstOrDefault();
			}
		}
	}

	public Task<SignInResult> SignInAsync(SignInIdentity identity, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!usersByObjectId.TryGetValue(identity.ObjectId, out var entry))
			{
				var user = new ControlUser(Guid.NewGuid(), identity.ObjectId, identity.DisplayName, identity.Email, identity.Upn);
				var personal = new ControlTenant(
					Guid.NewGuid(),
					"personal",
					identity.DisplayName ?? "Personal",
					TenantKind.Personal,
					TenantStatus.Active,
					DedicatedDatabase: null);
				entry = (user, personal);
				usersByObjectId[identity.ObjectId] = entry;
				personalByUserId[user.Id] = personal;
			}

			return Task.FromResult(new SignInResult(entry.User, entry.Personal));
		}
	}

	public Task<TenantAccess?> ResolveAccessAsync(Guid userId, string? tenant, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!personalByUserId.TryGetValue(userId, out var personal))
			{
				return Task.FromResult<TenantAccess?>(null);
			}

			if (tenant is null)
			{
				return Task.FromResult<TenantAccess?>(personal.Status == TenantStatus.Active ? new TenantAccess(personal, TenantRole.Admin) : null);
			}

			var match = AllTenantsFor(personal).FirstOrDefault(item =>
				item.Status == TenantStatus.Active
				&& (string.Equals(item.Slug, tenant, StringComparison.Ordinal) || string.Equals(item.DataTenantId, tenant, StringComparison.OrdinalIgnoreCase)));
			return Task.FromResult<TenantAccess?>(match is null ? null : new TenantAccess(match, TenantRole.Admin));
		}
	}

	public Task<IReadOnlyList<TenantAccess>> ListTenantsForUserAsync(Guid userId, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!personalByUserId.TryGetValue(userId, out var personal))
			{
				return Task.FromResult<IReadOnlyList<TenantAccess>>([]);
			}

			IReadOnlyList<TenantAccess> list = AllTenantsFor(personal)
				.Where(item => item.Status == TenantStatus.Active)
				.Select(item => new TenantAccess(item, TenantRole.Admin))
				.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<IReadOnlyList<ControlUser>> ListUsersAsync(CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			IReadOnlyList<ControlUser> users = usersByObjectId.Values.Select(entry => entry.User).ToList();
			return Task.FromResult(users);
		}
	}

	public Task<IReadOnlyList<ControlTenant>> ListTenantsAsync(TenantStatus? status = null, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			IEnumerable<ControlTenant> all = personalByUserId.Values.Concat(sharedTenants);
			if (status is { } filter)
			{
				all = all.Where(item => item.Status == filter);
			}

			IReadOnlyList<ControlTenant> list = all.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<ControlTenant> CreateSharedTenantAsync(NewTenant tenant, CancellationToken cancellationToken = default) =>
		Task.FromResult(AddSharedTenant(tenant.Slug, tenant.DisplayName));

	public Task<ControlTenant> RegisterDedicatedTenantAsync(NewTenant tenant, string? databaseName = null, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			var created = new ControlTenant(
				Guid.NewGuid(),
				tenant.Slug,
				tenant.DisplayName,
				TenantKind.Shared,
				TenantStatus.Active,
				databaseName ?? TenantSlug.DefaultDatabaseName(tenant.Slug));
			sharedTenants.Add(created);
			return Task.FromResult(created);
		}
	}

	public Task<ControlTenant> ArchiveTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task<ControlTenant> UpdateTenantAsync(
		Guid actingUserId,
		Guid tenantId,
		string? slug,
		string? displayName,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task<ControlTenant> ReenableTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task<TenantMembers> ListMembersAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task<MemberGrant> AddMemberAsync(Guid actingUserId, Guid tenantId, MemberSelector member, TenantRole role, bool actingIsInstanceAdmin = false, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task SetMemberRoleAsync(Guid actingUserId, Guid tenantId, Guid userId, TenantRole role, bool actingIsInstanceAdmin = false, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task<bool> RemoveMemberAsync(Guid actingUserId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public Task<bool> RemovePreassignmentAsync(Guid actingUserId, Guid tenantId, Guid preassignmentId, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	private IEnumerable<ControlTenant> AllTenantsFor(ControlTenant personal)
	{
		yield return personal;
		foreach (var shared in sharedTenants)
		{
			yield return shared;
		}
	}
}
