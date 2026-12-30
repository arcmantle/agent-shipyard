using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>
/// The wire contract of hosted tenant and membership management. Only a host with a control database serves these methods.
/// The role in the request tenant does not limit them: each method checks the instance admin role of the login, or the
/// admin role of the login in the target tenant.
/// </summary>
/// <remarks>
/// A tenant kind is <c>personal</c> or <c>shared</c>, a tenant status <c>active</c> or <c>archived</c>, and a role
/// <c>reader</c>, <c>writer</c> or <c>admin</c>.
/// </remarks>
public static class HostedTenantRpc
{
	/// <summary>The active tenants of the caller. Every user.</summary>
	public const string ListAccessibleMethod = "listAccessibleTenants";

	/// <summary>Every tenant of the instance. Instance admin.</summary>
	public const string ListInstanceMethod = "listInstanceTenants";

	/// <summary>Instance admin.</summary>
	public const string CreateSharedMethod = "createSharedTenant";

	/// <summary>Instance admin.</summary>
	public const string RegisterDedicatedMethod = "registerDedicatedTenant";

	/// <summary>Instance admin.</summary>
	public const string ArchiveMethod = "archiveTenant";

	/// <summary>Instance admin.</summary>
	public const string ReenableMethod = "reenableTenant";

	/// <summary>Instance admin, or admin of the target active tenant.</summary>
	public const string UpdateMethod = "updateTenant";

	/// <summary>Every user who has signed in. Admin of the target tenant.</summary>
	public const string ListKnownUsersMethod = "listKnownUsers";

	/// <summary>Admin of the target tenant.</summary>
	public const string ListMembersMethod = "listTenantMembers";

	/// <summary>Admin of the target tenant.</summary>
	public const string AddMemberMethod = "addTenantMember";

	/// <summary>Admin of the target tenant.</summary>
	public const string SetMemberRoleMethod = "setTenantMemberRole";

	/// <summary>Admin of the target tenant.</summary>
	public const string RemoveMemberMethod = "removeTenantMember";

	/// <summary>Admin of the target tenant.</summary>
	public const string RemovePreassignmentMethod = "removeTenantPreassignment";

	/// <summary>The current user's access-request status and optional note. Any authenticated hosted user.</summary>
	public const string GetAccessRequestStatusMethod = "getAccessRequestStatus";

	/// <summary>Updates the optional request note of a pending access request. Pending hosted user.</summary>
	public const string UpdateAccessRequestNoteMethod = "updateAccessRequestNote";

	/// <summary>Lists pending and/or denied access requests. Instance admin.</summary>
	public const string ListAccessRequestsMethod = "listAccessRequests";

	/// <summary>Approves a pending or denied user, creating their personal tenant and optional shared-tenant membership. Instance admin.</summary>
	public const string ApproveUserMethod = "approveUser";

	/// <summary>Denies a pending access request without creating a personal tenant. Instance admin.</summary>
	public const string DenyUserMethod = "denyUser";
}

/// <summary>Names one user. Exactly one property has a value.</summary>
public sealed record TenantMemberSelector(
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UserId = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EmailOrUpn = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ObjectId = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.ListInstanceMethod"/>. Without a status it lists every tenant.</summary>
public sealed record ListInstanceTenantsRequest(
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.CreateSharedMethod"/>. Without a first admin, the caller is the first admin.</summary>
public sealed record CreateSharedTenantRequest(
	string? Slug,
	string? DisplayName,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TenantMemberSelector? FirstAdmin = null);

/// <summary>
/// Wire request for <see cref="HostedTenantRpc.RegisterDedicatedMethod"/>. An operator creates the database first. Without a
/// database name it is <c>agent_logbook_tenant_&lt;slug&gt;</c>, and without a first admin the caller is the first admin.
/// </summary>
public sealed record RegisterDedicatedTenantRequest(
	string? Slug,
	string? DisplayName,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Database = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TenantMemberSelector? FirstAdmin = null);

/// <summary>
/// Wire request that names a tenant by ID or slug. <see cref="HostedTenantRpc.ArchiveMethod"/> and
/// <see cref="HostedTenantRpc.ReenableMethod"/> need it. <see cref="HostedTenantRpc.ListKnownUsersMethod"/> and
/// <see cref="HostedTenantRpc.ListMembersMethod"/> use the tenant of the request without it.
/// </summary>
public sealed record TenantTargetRequest(
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.UpdateMethod"/>. Without a tenant it acts on the tenant of the request.</summary>
public sealed record UpdateTenantRequest(
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Slug = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.AddMemberMethod"/>. Without a tenant it acts on the tenant of the request.</summary>
public sealed record AddTenantMemberRequest(
	TenantMemberSelector? Member,
	string? Role,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.SetMemberRoleMethod"/>. Without a tenant it acts on the tenant of the request.</summary>
public sealed record SetTenantMemberRoleRequest(
	string? UserId,
	string? Role,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.RemoveMemberMethod"/>. Without a tenant it acts on the tenant of the request.</summary>
public sealed record RemoveTenantMemberRequest(
	string? UserId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.RemovePreassignmentMethod"/>. Without a tenant it acts on the tenant of the request.</summary>
public sealed record RemoveTenantPreassignmentRequest(
	string? PreassignmentId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null);

/// <summary>A tenant that the caller can use, with the role of the caller in it.</summary>
public sealed record AccessibleTenant(string Id, string Slug, string DisplayName, string Kind, string Role);

/// <summary>The result of <see cref="HostedTenantRpc.ListAccessibleMethod"/>.</summary>
/// <param name="Tenants">The active tenants of the caller, the own personal tenant first.</param>
/// <param name="CurrentTenantId">The tenant of the request, or empty when the request named no tenant and the personal tenant is archived.</param>
/// <param name="PersonalTenantId">The own personal tenant. It is not in the list when it is archived.</param>
/// <param name="UserId">The ID of the caller in the control database.</param>
/// <param name="IsInstanceAdmin">True when the caller may manage the tenants of the instance.</param>
public sealed record AccessibleTenantsResult(
	IReadOnlyList<AccessibleTenant> Tenants,
	string CurrentTenantId,
	string PersonalTenantId,
	string UserId,
	bool IsInstanceAdmin);

/// <summary>A tenant as an instance admin sees it. <paramref name="DedicatedDatabase"/> is null for the shared data database.</summary>
public sealed record HostedTenantRecord(string Id, string Slug, string DisplayName, string Kind, string Status, string? DedicatedDatabase);

/// <summary>A user who has signed in.</summary>
public sealed record KnownUserRecord(string Id, string ObjectId, string? DisplayName, string? Email, string? Upn);

public sealed record TenantMemberRecord(KnownUserRecord User, string Role);

/// <summary>A role that waits for the first sign-in of a user. Exactly one of the email or user principal name and the object ID has a value.</summary>
public sealed record TenantPreassignmentRecord(string Id, string? EmailOrUpn, string? ObjectId, string Role);

/// <summary>The result of <see cref="HostedTenantRpc.ListMembersMethod"/>.</summary>
public sealed record TenantMembersResult(
	AccessibleTenant Tenant,
	IReadOnlyList<TenantMemberRecord> Members,
	IReadOnlyList<TenantPreassignmentRecord> Preassignments);

/// <summary>The result of <see cref="HostedTenantRpc.AddMemberMethod"/>: a known user is a member, another one is pre-assigned.</summary>
public sealed record AddTenantMemberResult(TenantMemberRecord? Member, TenantPreassignmentRecord? Preassignment);

/// <summary>The result of <see cref="HostedTenantRpc.SetMemberRoleMethod"/>.</summary>
public sealed record TenantMemberRoleResult(string TenantId, string UserId, string Role);

/// <summary>The result of a removal. False when there was nothing to remove.</summary>
public sealed record TenantRemovalResult(bool Removed);

/// <summary>Wire request for <see cref="HostedTenantRpc.UpdateAccessRequestNoteMethod"/>.</summary>
public sealed record UpdateAccessRequestNoteRequest(
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RequestNote = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.ListAccessRequestsMethod"/>. Without a status it lists pending and denied requests.</summary>
public sealed record ListAccessRequestsRequest(
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null);

/// <summary>
/// Wire request for <see cref="HostedTenantRpc.ApproveUserMethod"/>. Optional <paramref name="Tenant"/> (by ID or slug)
/// and <paramref name="Role"/> grant membership in an active shared tenant in the same atomic operation.
/// </summary>
public sealed record ApproveUserRequest(
	string? UserId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null);

/// <summary>Wire request for <see cref="HostedTenantRpc.DenyUserMethod"/>.</summary>
public sealed record DenyUserRequest(string? UserId);

/// <summary>An access-request status record for a hosted user.</summary>
public sealed record AccessRequestRecord(
	string UserId,
	string Subject,
	string? DisplayName,
	string? Email,
	string? Upn,
	string ApprovalStatus,
	string? RequestNote,
	bool IsInstanceAdmin);

/// <summary>The result of <see cref="HostedTenantRpc.ApproveUserMethod"/>.</summary>
public sealed record ApproveUserResult(
	AccessRequestRecord User,
	HostedTenantRecord PersonalTenant,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AccessibleTenant? SharedTenant = null);
