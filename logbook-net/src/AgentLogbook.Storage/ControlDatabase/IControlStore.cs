namespace AgentLogbook.Storage.ControlDatabase;

/// <summary>
/// The control database: the only authority of hosted users, tenants, memberships, roles and data-database routing.
/// The caller authorizes an operation and the store keeps the data rules, with one exception: a member change names its
/// acting user, and the store checks that this user is an admin of the tenant in the transaction of the change, after it
/// locked the tenant. So a revocation that committed first refuses the change. Every call reads the current data, so a
/// change applies to the next request.
/// </summary>
/// <remarks>
/// The store writes nothing to a data database. The rows of a tenant are made there on first use, through the
/// workspace initializer of that database, with <see cref="ControlTenant.DataTenantId"/> as the tenant ID under
/// row-level security.
/// </remarks>
public interface IControlStore
{
	/// <summary>
	/// Records or updates the user of <paramref name="identity"/>. Under <see cref="AccessApprovalMode.Auto"/>, or when
	/// the user is a bootstrap Instance admin or matches a pre-assignment, the user is approved and receives a personal
	/// tenant. Under <see cref="AccessApprovalMode.Required"/>, other first-time users are recorded as
	/// <see cref="ApprovalStatus.Pending"/> with no personal tenant. Calls that run together for the same user create one
	/// user and at most one personal tenant. Other users lose the email and the user principal name that
	/// <paramref name="identity"/> carries.
	/// </summary>
	Task<SignInResult> SignInAsync(SignInIdentity identity, CancellationToken cancellationToken = default);

	/// <summary>
	/// Sets whether <paramref name="userId"/> is an Instance admin. Removing the last Instance admin is refused.
	/// </summary>
	/// <exception cref="ControlStoreException">The user does not exist, or the change would remove the last Instance admin.</exception>
	Task<ControlUser> SetInstanceAdminAsync(Guid userId, bool isInstanceAdmin, CancellationToken cancellationToken = default);

	/// <summary>
	/// Lists access requests with <paramref name="status"/>, or all non-approved users
	/// (<see cref="ApprovalStatus.Pending"/> and <see cref="ApprovalStatus.Denied"/>) when <paramref name="status"/> is null.
	/// </summary>
	Task<IReadOnlyList<ControlUser>> ListAccessRequestsAsync(ApprovalStatus? status = null, CancellationToken cancellationToken = default);

	/// <summary>
	/// Updates the optional request note of a <see cref="ApprovalStatus.Pending"/> user.
	/// </summary>
	/// <exception cref="ControlStoreException">The user does not exist, is not pending, or the note is invalid.</exception>
	Task<ControlUser> UpdateAccessRequestNoteAsync(Guid userId, string? requestNote, CancellationToken cancellationToken = default);

	/// <summary>
	/// Atomically marks a <see cref="ApprovalStatus.Pending"/> or <see cref="ApprovalStatus.Denied"/> user as
	/// <see cref="ApprovalStatus.Approved"/>, creates their personal tenant, and optionally grants them a role in an
	/// active shared tenant.
	/// </summary>
	/// <exception cref="ControlStoreException">
	/// The user does not exist, is already approved, or the optional shared tenant is unknown, not shared, or archived.
	/// </exception>
	Task<SignInResult> ApproveUserAsync(
		Guid userId,
		Guid? sharedTenantId = null,
		TenantRole? sharedTenantRole = null,
		CancellationToken cancellationToken = default);

	/// <summary>
	/// Marks a <see cref="ApprovalStatus.Pending"/> user as <see cref="ApprovalStatus.Denied"/> without creating a
	/// personal tenant. A denied user can still be approved later with <see cref="ApproveUserAsync"/>.
	/// </summary>
	/// <exception cref="ControlStoreException">The user does not exist or is not pending.</exception>
	Task<ControlUser> DenyUserAsync(Guid userId, CancellationToken cancellationToken = default);

	/// <summary>
	/// The active tenant that <paramref name="tenant"/> names by ID or slug, with the role of the user in it. Null for
	/// <paramref name="tenant"/> means the personal tenant of the user. The result is null when the tenant is unknown,
	/// archived, or not a tenant of the user; there is no fallback to another tenant.
	/// </summary>
	Task<TenantAccess?> ResolveAccessAsync(Guid userId, string? tenant, CancellationToken cancellationToken = default);

	/// <summary>Every user who has signed in.</summary>
	Task<IReadOnlyList<ControlUser>> ListUsersAsync(CancellationToken cancellationToken = default);

	/// <summary>Every tenant with <paramref name="status"/>, or every tenant when it is null.</summary>
	Task<IReadOnlyList<ControlTenant>> ListTenantsAsync(TenantStatus? status = null, CancellationToken cancellationToken = default);

	/// <summary>Creates a shared tenant in the shared data database.</summary>
	/// <exception cref="ControlStoreException">The slug is not valid or is taken, or the first admin is not valid.</exception>
	Task<ControlTenant> CreateSharedTenantAsync(NewTenant tenant, CancellationToken cancellationToken = default);

	/// <summary>
	/// Registers a tenant whose dedicated database an operator created on the same server. The store does not create or
	/// migrate the database.
	/// </summary>
	/// <param name="tenant">The tenant and its first admin.</param>
	/// <param name="databaseName">The database, or null for <see cref="TenantSlug.DefaultDatabaseName"/>.</param>
	/// <exception cref="ControlStoreException">
	/// The slug or the database name is not valid, reserved or taken, or the first admin is not valid.
	/// </exception>
	Task<ControlTenant> RegisterDedicatedTenantAsync(NewTenant tenant, string? databaseName = null, CancellationToken cancellationToken = default);

	/// <summary>
	/// Archives a tenant: it gives no access and no member change until it is enabled again. Its data stays. Archiving an
	/// archived tenant changes nothing.
	/// </summary>
	/// <exception cref="ControlStoreException">The tenant is unknown.</exception>
	Task<ControlTenant> ArchiveTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

	/// <summary>Enables an archived tenant again, with its members and pre-assignments.</summary>
	/// <exception cref="ControlStoreException">The tenant is unknown.</exception>
	Task<ControlTenant> ReenableTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

	/// <summary>
	/// Updates the slug and/or display name of a tenant. An instance admin can update any tenant; a tenant admin can update
	/// their own active tenant (including their own personal tenant).
	/// </summary>
	/// <exception cref="TenantAccessDeniedException">The acting user is not allowed to update this tenant.</exception>
	/// <exception cref="ControlStoreException">The tenant is unknown, no change is provided, the display name is empty, or the slug is invalid or taken.</exception>
	Task<ControlTenant> UpdateTenantAsync(
		Guid actingUserId,
		Guid tenantId,
		string? slug,
		string? displayName,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default);

	/// <summary>The members and pending pre-assignments of a tenant.</summary>
	Task<TenantMembers> ListMembersAsync(Guid tenantId, CancellationToken cancellationToken = default);

	/// <summary>
	/// Gives <paramref name="role"/> to the user that <paramref name="member"/> names. A known user becomes a member at
	/// once, and an existing member gets the new role. When an email or user principal name value matches more than one
	/// known user, a user principal name match wins over an email match. An unknown email, user principal name or object
	/// ID becomes a pre-assignment that activates at the sign-in of that user.
	/// </summary>
	/// <exception cref="TenantAccessDeniedException">The acting user is not an admin of an active tenant.</exception>
	/// <exception cref="ControlStoreException">
	/// The user ID is unknown, the value of the member is not valid, or the change would remove the admin role of the owner
	/// of a personal tenant or of the last admin.
	/// </exception>
	Task<MemberGrant> AddMemberAsync(
		Guid actingUserId,
		Guid tenantId,
		MemberSelector member,
		TenantRole role,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default);

	/// <summary>The active tenants of the user with the role in each, the personal tenant first.</summary>
	Task<IReadOnlyList<TenantAccess>> ListTenantsForUserAsync(Guid userId, CancellationToken cancellationToken = default);

	/// <summary>Changes the role of a member.</summary>
	/// <exception cref="TenantAccessDeniedException">The acting user is not an admin of an active tenant.</exception>
	/// <exception cref="ControlStoreException">
	/// The user is not a member, or the change would remove the admin role of the owner of a personal tenant or of the last
	/// admin.
	/// </exception>
	Task SetMemberRoleAsync(
		Guid actingUserId,
		Guid tenantId,
		Guid userId,
		TenantRole role,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default);

	/// <summary>
	/// Removes a member, so access ends at once. The records that the user created stay in the data database. The result
	/// is false when the user was not a member.
	/// </summary>
	/// <exception cref="TenantAccessDeniedException">The acting user is not an admin of an active tenant.</exception>
	/// <exception cref="ControlStoreException">The user is the owner of a personal tenant or its last admin.</exception>
	Task<bool> RemoveMemberAsync(Guid actingUserId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

	/// <summary>Removes a pending pre-assignment. The result is false when the tenant has no such pre-assignment.</summary>
	/// <exception cref="TenantAccessDeniedException">The acting user is not an admin of an active tenant.</exception>
	Task<bool> RemovePreassignmentAsync(Guid actingUserId, Guid tenantId, Guid preassignmentId, CancellationToken cancellationToken = default);
}
