using AgentLogbook.Api.Entities;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The tenant list of the caller, and the tenant management of an instance admin. The instance admin role gives no access
/// to the data or the members of a tenant.
/// </summary>
internal static class TenantManagementRpcHandlers
{
	public static RpcMethodRegistry AddTenantManagementMethods(this RpcMethodRegistry registry, HostedTenantAdministration administration)
	{
		var control = administration.Control;
		return registry
			.Add(HostedTenantRpc.ListAccessibleMethod, async call =>
			{
				var userId = TenantWire.Caller(call);
				var tenants = await control.ListTenantsForUserAsync(userId, call.CancellationToken);
				return new AccessibleTenantsResult(
					tenants.Select(TenantWire.Accessible).ToList(),
					call.Identity.TenantId,
					call.Identity.PersonalTenantId?.ToString("D") ?? string.Empty,
					userId.ToString("D"),
					call.Identity.IsInstanceAdmin);
			})
			.Add(HostedTenantRpc.ListInstanceMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var request = Read<ListInstanceTenantsRequest>(call, HostedTenantRpc.ListInstanceMethod);
				var tenants = await control.ListTenantsAsync(TenantWire.StatusFilter(request.Status), call.CancellationToken);
				return tenants.Select(TenantWire.Hosted).ToList();
			})
			.Add(HostedTenantRpc.CreateSharedMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var request = Read<CreateSharedTenantRequest>(call, HostedTenantRpc.CreateSharedMethod);
				var tenant = New(call, request.Slug, request.DisplayName, request.FirstAdmin);
				return TenantWire.Hosted(await control.CreateSharedTenantAsync(tenant, call.CancellationToken));
			})
			.Add(HostedTenantRpc.RegisterDedicatedMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var request = Read<RegisterDedicatedTenantRequest>(call, HostedTenantRpc.RegisterDedicatedMethod);
				var tenant = New(call, request.Slug, request.DisplayName, request.FirstAdmin);
				return TenantWire.Hosted(await administration.RegisterDedicatedTenant(tenant, request.Database, call.CancellationToken));
			})
			.Add(HostedTenantRpc.ArchiveMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var tenant = await FindAsync(control, call, HostedTenantRpc.ArchiveMethod);
				// Without it, the caller could end every request that names no tenant, this API included.
				if (tenant.Id == call.Identity.PersonalTenantId)
				{
					throw new ControlStoreException("You cannot archive your own personal tenant. Your requests use it when they name no tenant.");
				}

				return TenantWire.Hosted(await control.ArchiveTenantAsync(tenant.Id, call.CancellationToken));
			})
			.Add(HostedTenantRpc.ReenableMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var tenant = await FindAsync(control, call, HostedTenantRpc.ReenableMethod);
				return TenantWire.Hosted(await control.ReenableTenantAsync(tenant.Id, call.CancellationToken));
			})
			.Add(HostedTenantRpc.UpdateMethod, async call =>
			{
				var caller = TenantWire.Caller(call);
				var request = Read<UpdateTenantRequest>(call, HostedTenantRpc.UpdateMethod);
				var target = TenantWire.Storable(request.Tenant) ?? call.Identity.TenantId;
				Guid tenantId;
				if (call.Identity.IsInstanceAdmin)
				{
					var tenant = await FindByNameAsync(control, target, call.CancellationToken);
					tenantId = tenant.Id;
				}
				else
				{
					var access = await control.ResolveAccessAsync(caller, target, call.CancellationToken)
						?? throw TenantAccessDeniedException.NoAccess();
					if (access.Role != TenantRole.Admin)
					{
						throw TenantAccessDeniedException.NotAdmin();
					}

					tenantId = access.Tenant.Id;
				}

				return TenantWire.Hosted(await control.UpdateTenantAsync(
					caller,
					tenantId,
					request.Slug,
					request.DisplayName,
					actingIsInstanceAdmin: call.Identity.IsInstanceAdmin,
					call.CancellationToken));
			})
			.Add(HostedTenantRpc.GetAccessRequestStatusMethod, call =>
				Task.FromResult<object?>(TenantWire.AccessRequest(TenantWire.CallerUser(call))))
			.Add(HostedTenantRpc.UpdateAccessRequestNoteMethod, async call =>
			{
				var caller = TenantWire.Caller(call);
				var request = Read<UpdateAccessRequestNoteRequest>(call, HostedTenantRpc.UpdateAccessRequestNoteMethod);
				var updated = await control.UpdateAccessRequestNoteAsync(caller, request.RequestNote, call.CancellationToken);
				return TenantWire.AccessRequest(updated);
			})
			.Add(HostedTenantRpc.ListAccessRequestsMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var request = Read<ListAccessRequestsRequest>(call, HostedTenantRpc.ListAccessRequestsMethod);
				var requests = await control.ListAccessRequestsAsync(
					TenantWire.AccessRequestStatusFilter(request.Status),
					call.CancellationToken);
				return requests.Select(TenantWire.AccessRequest).ToList();
			})
			.Add(HostedTenantRpc.ApproveUserMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var request = Read<ApproveUserRequest>(call, HostedTenantRpc.ApproveUserMethod);
				var userId = TenantWire.Id(request.UserId, "userId");
				var tenantName = string.IsNullOrWhiteSpace(request.Tenant) ? null : TenantWire.Storable(request.Tenant.Trim());
				var roleName = string.IsNullOrWhiteSpace(request.Role) ? null : request.Role.Trim();
				if ((tenantName is null) != (roleName is null))
				{
					throw new ControlStoreException("Provide both a shared tenant and a role, or neither.");
				}

				ControlTenant? sharedTenant = null;
				TenantRole? sharedRole = null;
				if (tenantName is not null)
				{
					sharedTenant = await FindByNameAsync(control, tenantName, call.CancellationToken);
					sharedRole = TenantWire.Role(roleName);
				}

				var approved = await control.ApproveUserAsync(userId, sharedTenant?.Id, sharedRole, call.CancellationToken);
				var grantedShared = sharedTenant is not null && sharedRole is not null
					? TenantWire.Accessible(new TenantAccess(sharedTenant, sharedRole.Value))
					: null;
				return new ApproveUserResult(
					TenantWire.AccessRequest(approved.User),
					TenantWire.Hosted(approved.PersonalTenant!),
					grantedShared);
			})
			.Add(HostedTenantRpc.DenyUserMethod, async call =>
			{
				RequireInstanceAdmin(call);
				var request = Read<DenyUserRequest>(call, HostedTenantRpc.DenyUserMethod);
				var userId = TenantWire.Id(request.UserId, "userId");
				return TenantWire.AccessRequest(await control.DenyUserAsync(userId, call.CancellationToken));
			});
	}

	private static void RequireInstanceAdmin(RpcCall call)
	{
		if (!call.Identity.IsInstanceAdmin)
		{
			throw new RpcAccessDeniedException("This operation requires the instance admin role.");
		}
	}

	private static T Read<T>(RpcCall call, string method) => RelationRpcHandlers.Read<T>(call, method);

	private static NewTenant New(RpcCall call, string? slug, string? displayName, TenantMemberSelector? firstAdmin) => new(
		slug ?? string.Empty,
		TenantWire.Storable(displayName) ?? string.Empty,
		firstAdmin is null ? MemberSelector.User(TenantWire.Caller(call)) : TenantWire.Selector(firstAdmin));

	/// <summary>The tenant that the request names by ID or slug, whatever its status.</summary>
	private static Task<ControlTenant> FindAsync(IControlStore control, RpcCall call, string method) =>
		FindByNameAsync(control, Read<TenantTargetRequest>(call, method).Tenant, call.CancellationToken);

	private static async Task<ControlTenant> FindByNameAsync(IControlStore control, string? name, CancellationToken cancellationToken)
	{
		var id = Guid.TryParse(name, out var parsed) ? parsed : (Guid?)null;
		var tenants = await control.ListTenantsAsync(status: null, cancellationToken);
		return tenants.FirstOrDefault(tenant => tenant.Id == id || tenant.Slug == name)
			?? throw new ControlStoreException($"Tenant '{name}' does not exist.");
	}
}
