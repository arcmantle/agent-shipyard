using AgentLogbook.Api.Entities;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The members of a tenant. Each method needs the admin role of the caller in the target tenant: the tenant that the request
/// names in <c>tenant</c>, or the tenant of the request. Each method acts on that authorized tenant only.
/// </summary>
internal static class TenantMembershipRpcHandlers
{
	public static RpcMethodRegistry AddTenantMembershipMethods(this RpcMethodRegistry registry, IControlStore control) => registry
		.Add(HostedTenantRpc.ListKnownUsersMethod, async call =>
		{
			await RequireKnownUserListAccessAsync(control, call);
			var users = await control.ListUsersAsync(call.CancellationToken);
			return users.Select(TenantWire.User).ToList();
		})
		.Add(HostedTenantRpc.ListMembersMethod, async call =>
		{
			var access = await RequireTenantAdminAsync(control, call, HostedTenantRpc.ListMembersMethod, allowInstanceAdminOnShared: true);
			var members = await control.ListMembersAsync(access.Tenant.Id, call.CancellationToken);
			return new TenantMembersResult(
				TenantWire.Accessible(access),
				members.Members.Select(TenantWire.Member).ToList(),
				members.Preassignments.Select(TenantWire.Preassignment).ToList());
		})
		.Add(HostedTenantRpc.AddMemberMethod, async call =>
		{
			var access = await RequireTenantAdminAsync(control, call, HostedTenantRpc.AddMemberMethod, allowInstanceAdminOnShared: true);
			var request = Read<AddTenantMemberRequest>(call, HostedTenantRpc.AddMemberMethod);
			var grant = await control.AddMemberAsync(
				TenantWire.Caller(call),
				access.Tenant.Id,
				TenantWire.Selector(request.Member),
				TenantWire.Role(request.Role),
				actingIsInstanceAdmin: call.Identity.IsInstanceAdmin,
				call.CancellationToken);
			return new AddTenantMemberResult(
				grant.Member is { } member ? TenantWire.Member(member) : null,
				grant.Preassignment is { } preassignment ? TenantWire.Preassignment(preassignment) : null);
		})
		.Add(HostedTenantRpc.SetMemberRoleMethod, async call =>
		{
			var access = await RequireTenantAdminAsync(control, call, HostedTenantRpc.SetMemberRoleMethod, allowInstanceAdminOnShared: true);
			var request = Read<SetTenantMemberRoleRequest>(call, HostedTenantRpc.SetMemberRoleMethod);
			var userId = TenantWire.Id(request.UserId, "a userId");
			var role = TenantWire.Role(request.Role);
			await control.SetMemberRoleAsync(
				TenantWire.Caller(call),
				access.Tenant.Id,
				userId,
				role,
				actingIsInstanceAdmin: call.Identity.IsInstanceAdmin,
				call.CancellationToken);
			return new TenantMemberRoleResult(access.Tenant.DataTenantId, userId.ToString("D"), TenantWire.Text(role));
		})
		.Add(HostedTenantRpc.RemoveMemberMethod, async call =>
		{
			var access = await RequireTenantAdminAsync(control, call, HostedTenantRpc.RemoveMemberMethod);
			var request = Read<RemoveTenantMemberRequest>(call, HostedTenantRpc.RemoveMemberMethod);
			var userId = TenantWire.Id(request.UserId, "a userId");
			return new TenantRemovalResult(await control.RemoveMemberAsync(TenantWire.Caller(call), access.Tenant.Id, userId, call.CancellationToken));
		})
		.Add(HostedTenantRpc.RemovePreassignmentMethod, async call =>
		{
			var access = await RequireTenantAdminAsync(control, call, HostedTenantRpc.RemovePreassignmentMethod);
			var request = Read<RemoveTenantPreassignmentRequest>(call, HostedTenantRpc.RemovePreassignmentMethod);
			var preassignmentId = TenantWire.Id(request.PreassignmentId, "a preassignmentId");
			return new TenantRemovalResult(
				await control.RemovePreassignmentAsync(TenantWire.Caller(call), access.Tenant.Id, preassignmentId, call.CancellationToken));
		});

	private static T Read<T>(RpcCall call, string method) => RelationRpcHandlers.Read<T>(call, method);

	/// <summary>
	/// The first check of each method, so a caller without the role learns nothing from the answer to the other values. The
	/// store repeats it in the transaction of a member change.
	/// </summary>
	private static async Task RequireKnownUserListAccessAsync(IControlStore control, RpcCall call)
	{
		if (call.Identity.IsInstanceAdmin)
		{
			_ = TenantWire.Caller(call);
			return;
		}

		var access = await RequireTenantAdminAsync(control, call, HostedTenantRpc.ListKnownUsersMethod);
		if (access.Tenant.Kind != TenantKind.Shared)
		{
			throw new RpcAccessDeniedException("Listing known users requires the instance admin role or the admin role in a shared tenant.");
		}
	}

	private static async Task<TenantAccess> RequireTenantAdminAsync(
		IControlStore control, RpcCall call, string method, bool allowInstanceAdminOnShared = false)
	{
		var target = TenantWire.Storable(Read<TenantTargetRequest>(call, method).Tenant) ?? call.Identity.TenantId;
		var access = await control.ResolveAccessAsync(TenantWire.Caller(call), target, call.CancellationToken);
		if (access is not null)
		{
			if (access.Role == TenantRole.Admin)
			{
				return access;
			}

			if (allowInstanceAdminOnShared && call.Identity.IsInstanceAdmin && access.Tenant.Kind == TenantKind.Shared)
			{
				return access;
			}

			throw TenantAccessDeniedException.NotAdmin();
		}

		if (allowInstanceAdminOnShared && call.Identity.IsInstanceAdmin)
		{
			var tenant = await FindActiveSharedTenantAsync(control, target, call.CancellationToken);
			if (tenant is not null)
			{
				return new TenantAccess(tenant, TenantRole.Admin);
			}
		}

		throw TenantAccessDeniedException.NoAccess();
	}

	private static async Task<ControlTenant?> FindActiveSharedTenantAsync(IControlStore control, string target, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(target))
		{
			return null;
		}

		var id = Guid.TryParse(target, out var parsed) ? parsed : (Guid?)null;
		var tenants = await control.ListTenantsAsync(TenantStatus.Active, cancellationToken);
		return tenants.FirstOrDefault(tenant => tenant.Kind == TenantKind.Shared && (tenant.Id == id || tenant.Slug == target));
	}
}
