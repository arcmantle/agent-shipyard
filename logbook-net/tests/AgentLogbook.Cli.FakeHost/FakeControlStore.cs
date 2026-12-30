using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>
/// In-memory <see cref="IControlStore"/> for <see cref="FakeLocalHost"/> tests that exercise tenant routing and
/// <c>listAccessibleTenants</c> without a PostgreSQL server.
/// </summary>
public sealed class FakeControlStore : IControlStore
{
	private readonly Lock gate = new();
	private readonly ControlStoreOptions options;
	private readonly Dictionary<(string Issuer, string Subject), ControlUser> usersByIdentity = [];
	private readonly Dictionary<Guid, ControlUser> usersById = [];
	private readonly Dictionary<Guid, ControlTenant> personalByUserId = [];
	private readonly List<ControlTenant> sharedTenants = [];
	private readonly Dictionary<(Guid TenantId, Guid UserId), TenantRole> sharedRoles = [];

	public FakeControlStore(ControlStoreOptions? options = null)
	{
		this.options = options ?? new ControlStoreOptions(AccessApprovalMode.Auto);
	}

	/// <summary>Adds an active shared tenant that every approved signed-in user in this fake store can access as admin unless assigned a specific role.</summary>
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
		ArgumentNullException.ThrowIfNull(identity);
		ArgumentException.ThrowIfNullOrWhiteSpace(identity.Issuer);
		ArgumentException.ThrowIfNullOrWhiteSpace(identity.Subject);

		var issuer = identity.Issuer.Trim();
		var subject = identity.Subject.Trim();
		var email = string.IsNullOrWhiteSpace(identity.Email) ? null : identity.Email.Trim().ToLowerInvariant();
		var upn = string.IsNullOrWhiteSpace(identity.Upn) ? null : identity.Upn.Trim().ToLowerInvariant();
		var displayName = string.IsNullOrWhiteSpace(identity.DisplayName) ? null : identity.DisplayName.Trim();
		var isBootstrapAdmin =
			(!string.IsNullOrWhiteSpace(options.BootstrapAdminEmail)
				&& email is not null
				&& string.Equals(email, options.BootstrapAdminEmail.Trim().ToLowerInvariant(), StringComparison.Ordinal))
			|| (!string.IsNullOrWhiteSpace(options.BootstrapAdminSubject)
				&& string.Equals(subject, options.BootstrapAdminSubject.Trim(), StringComparison.Ordinal));

		lock (gate)
		{
			var key = (issuer, subject);
			if (!usersByIdentity.TryGetValue(key, out var user))
			{
				var status = options.ApprovalMode == AccessApprovalMode.Auto || isBootstrapAdmin
					? ApprovalStatus.Approved
					: ApprovalStatus.Pending;
				user = new ControlUser(Guid.NewGuid(), issuer, subject, displayName, email, upn, isBootstrapAdmin, status);
				usersByIdentity[key] = user;
				usersById[user.Id] = user;
			}
			else
			{
				var nextAdmin = user.IsInstanceAdmin || isBootstrapAdmin;
				var nextStatus = isBootstrapAdmin
					? ApprovalStatus.Approved
					: user.ApprovalStatus == ApprovalStatus.Pending && options.ApprovalMode == AccessApprovalMode.Auto
						? ApprovalStatus.Approved
						: user.ApprovalStatus;
				user = user with
				{
					DisplayName = displayName ?? user.DisplayName,
					Email = email ?? user.Email,
					Upn = upn ?? user.Upn,
					IsInstanceAdmin = nextAdmin,
					ApprovalStatus = nextStatus,
				};
				usersByIdentity[key] = user;
				usersById[user.Id] = user;
			}

			if (user.ApprovalStatus != ApprovalStatus.Approved)
			{
				return Task.FromResult(new SignInResult(user, PersonalTenant: null));
			}

			var personal = EnsurePersonalTenant(user);
			return Task.FromResult(new SignInResult(user, personal));
		}
	}

	public Task<ControlUser> SetInstanceAdminAsync(Guid userId, bool isInstanceAdmin, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!usersById.TryGetValue(userId, out var user))
			{
				throw new ControlStoreException($"User '{userId}' does not exist.");
			}

			if (isInstanceAdmin && user.ApprovalStatus != ApprovalStatus.Approved)
			{
				throw new ControlStoreException("Only an approved user can be made an instance admin.");
			}

			if (!isInstanceAdmin && user.IsInstanceAdmin
				&& usersById.Values.Count(candidate => candidate.IsInstanceAdmin && candidate.ApprovalStatus == ApprovalStatus.Approved) <= 1)
			{
				throw new ControlStoreException("The instance needs at least one instance admin. Give another user the instance admin role first.");
			}

			var updated = user with { IsInstanceAdmin = isInstanceAdmin };
			usersById[userId] = updated;
			usersByIdentity[(updated.Issuer, updated.Subject)] = updated;
			return Task.FromResult(updated);
		}
	}

	public Task<IReadOnlyList<ControlUser>> ListAccessRequestsAsync(ApprovalStatus? status = null, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			IEnumerable<ControlUser> matches = status is { } filter
				? usersById.Values.Where(user => user.ApprovalStatus == filter)
				: usersById.Values.Where(user => user.ApprovalStatus is ApprovalStatus.Pending or ApprovalStatus.Denied);
			IReadOnlyList<ControlUser> list = matches.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<ControlUser> UpdateAccessRequestNoteAsync(Guid userId, string? requestNote, CancellationToken cancellationToken = default)
	{
		if (requestNote?.Contains('\0') == true)
		{
			throw new ControlStoreException("The request note cannot contain a NUL character.");
		}

		var normalized = string.IsNullOrWhiteSpace(requestNote) ? null : requestNote.Trim();
		if (normalized is not null && normalized.Length > ControlUser.MaxRequestNoteLength)
		{
			throw new ControlStoreException($"The request note cannot be longer than {ControlUser.MaxRequestNoteLength} characters.");
		}

		lock (gate)
		{
			if (!usersById.TryGetValue(userId, out var user))
			{
				throw new ControlStoreException($"User '{userId}' does not exist.");
			}

			if (user.ApprovalStatus != ApprovalStatus.Pending)
			{
				throw new ControlStoreException("Only a pending access request can update its request note.");
			}

			var updated = user with { RequestNote = normalized };
			usersById[userId] = updated;
			usersByIdentity[(updated.Issuer, updated.Subject)] = updated;
			return Task.FromResult(updated);
		}
	}

	public Task<SignInResult> ApproveUserAsync(
		Guid userId,
		Guid? sharedTenantId = null,
		TenantRole? sharedTenantRole = null,
		CancellationToken cancellationToken = default)
	{
		if ((sharedTenantId is null) != (sharedTenantRole is null))
		{
			throw new ControlStoreException("Provide both a shared tenant and a role, or neither.");
		}

		lock (gate)
		{
			if (!usersById.TryGetValue(userId, out var user))
			{
				throw new ControlStoreException($"User '{userId}' does not exist.");
			}

			if (user.ApprovalStatus == ApprovalStatus.Approved)
			{
				throw new ControlStoreException($"User '{userId}' is already approved.");
			}

			if (sharedTenantId is { } tenantId)
			{
				var tenant = sharedTenants.FirstOrDefault(item => item.Id == tenantId)
					?? throw new ControlStoreException($"Tenant '{tenantId}' does not exist.");
				if (tenant.Status != TenantStatus.Active)
				{
					throw new ControlStoreException($"Tenant '{tenantId}' is archived.");
				}

				sharedRoles[(tenantId, userId)] = sharedTenantRole!.Value;
			}

			var approved = user with { ApprovalStatus = ApprovalStatus.Approved };
			usersById[userId] = approved;
			usersByIdentity[(approved.Issuer, approved.Subject)] = approved;
			var personal = EnsurePersonalTenant(approved);
			return Task.FromResult(new SignInResult(approved, personal));
		}
	}

	public Task<ControlUser> DenyUserAsync(Guid userId, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!usersById.TryGetValue(userId, out var user))
			{
				throw new ControlStoreException($"User '{userId}' does not exist.");
			}

			if (user.ApprovalStatus != ApprovalStatus.Pending)
			{
				throw new ControlStoreException($"User '{userId}' is not pending approval.");
			}

			var denied = user with { ApprovalStatus = ApprovalStatus.Denied };
			usersById[userId] = denied;
			usersByIdentity[(denied.Issuer, denied.Subject)] = denied;
			return Task.FromResult(denied);
		}
	}

	public Task<TenantAccess?> ResolveAccessAsync(Guid userId, string? tenant, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!usersById.TryGetValue(userId, out var user) || user.ApprovalStatus != ApprovalStatus.Approved
				|| !personalByUserId.TryGetValue(userId, out var personal))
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
			if (match is null)
			{
				return Task.FromResult<TenantAccess?>(null);
			}

			var role = sharedRoles.TryGetValue((match.Id, userId), out var assigned) ? assigned : TenantRole.Admin;
			return Task.FromResult<TenantAccess?>(new TenantAccess(match, role));
		}
	}

	public Task<IReadOnlyList<TenantAccess>> ListTenantsForUserAsync(Guid userId, CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			if (!usersById.TryGetValue(userId, out var user) || user.ApprovalStatus != ApprovalStatus.Approved
				|| !personalByUserId.TryGetValue(userId, out var personal))
			{
				return Task.FromResult<IReadOnlyList<TenantAccess>>([]);
			}

			IReadOnlyList<TenantAccess> list = AllTenantsFor(personal)
				.Where(item => item.Status == TenantStatus.Active)
				.Select(item => new TenantAccess(item, sharedRoles.TryGetValue((item.Id, userId), out var assigned) ? assigned : TenantRole.Admin))
				.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<IReadOnlyList<ControlUser>> ListUsersAsync(CancellationToken cancellationToken = default)
	{
		lock (gate)
		{
			IReadOnlyList<ControlUser> users = usersById.Values.ToList();
			return Task.FromResult(users);
		}
	}

	private ControlTenant EnsurePersonalTenant(ControlUser user)
	{
		if (!personalByUserId.TryGetValue(user.Id, out var personal))
		{
			personal = new ControlTenant(
				Guid.NewGuid(),
				"personal",
				user.DisplayName ?? "Personal",
				TenantKind.Personal,
				TenantStatus.Active,
				DedicatedDatabase: null);
			personalByUserId[user.Id] = personal;
		}

		return personal;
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
