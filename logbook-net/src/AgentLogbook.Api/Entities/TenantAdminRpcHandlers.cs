using System.Collections.Concurrent;
using System.Globalization;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Entities;

internal static class TenantAdminRpcHandlers
{
	private static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromMinutes(5);

	private sealed record PendingProjectDeleteConfirmation(string TenantRoute, string TenantId, string ProjectId, DateTimeOffset ExpiresAt);

	// Each method acts on the tenant of the login only. A request that names another tenant gets the "own tenant" error.
	public static RpcMethodRegistry AddTenantAdminMethods(this RpcMethodRegistry registry)
	{
		var confirmations = new ConcurrentDictionary<string, PendingProjectDeleteConfirmation>(StringComparer.Ordinal);
		return registry
			.Add(TenantAdminRpc.ListMethod, async call => await call.Stores.Tenants.ListAsync(call.Identity.TenantId, call.CancellationToken))
			.Add(TenantAdminRpc.DeleteMethod, async call => await call.Stores.Tenants.DeleteAsync(call.Identity.TenantId, RelationRpcHandlers.Read<DeleteTenantRequest>(call, TenantAdminRpc.DeleteMethod).TenantId, call.CancellationToken))
			.Add(TenantAdminRpc.RenameMethod, async call =>
			{
				var request = RelationRpcHandlers.Read<RenameTenantRequest>(call, TenantAdminRpc.RenameMethod);
				return await call.Stores.Tenants.RenameAsync(call.Identity.TenantId, request.PreviousTenantId, request.NewTenantId, call.CancellationToken);
			})
			.Add(TenantAdminRpc.InspectProjectDeleteMethod, async call =>
			{
				var request = RelationRpcHandlers.Read<InspectProjectDeleteRequest>(call, TenantAdminRpc.InspectProjectDeleteMethod);
				var preview = await call.Stores.Tenants.InspectProjectDeleteAsync(call.Identity.TenantId, request.Project, call.CancellationToken);
				var now = DateTimeOffset.UtcNow;
				PruneExpired(confirmations, now);
				var token = Guid.NewGuid().ToString("D");
				var expiresAt = now + ConfirmationLifetime;
				confirmations[token] = new PendingProjectDeleteConfirmation(TenantRouteContext.Current, call.Identity.TenantId, preview.ProjectId, expiresAt);
				return new InspectProjectDeleteResult(
					preview.ProjectId,
					preview.ProjectReference,
					preview.ProjectTitle,
					preview.Counts,
					token,
					expiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
			})
			.Add(TenantAdminRpc.DeleteProjectMethod, async call =>
			{
				var request = RelationRpcHandlers.Read<DeleteProjectRequest>(call, TenantAdminRpc.DeleteProjectMethod);
				var token = request.ConfirmationToken?.Trim();
				if (string.IsNullOrEmpty(token))
				{
					throw new TenantAdminException("Missing confirmation token. Run the inspect step first.");
				}

				var preview = await call.Stores.Tenants.InspectProjectDeleteAsync(call.Identity.TenantId, request.Project, call.CancellationToken);
				var now = DateTimeOffset.UtcNow;
				if (!confirmations.TryRemove(token, out var pending))
				{
					throw new TenantAdminException("Invalid confirmation token.");
				}

				if (pending.ExpiresAt <= now)
				{
					throw new TenantAdminException("Confirmation token has expired.");
				}

				if (!string.Equals(pending.TenantRoute, TenantRouteContext.Current, StringComparison.Ordinal)
					|| !string.Equals(pending.TenantId, call.Identity.TenantId, StringComparison.Ordinal)
					|| !string.Equals(pending.ProjectId, preview.ProjectId, StringComparison.Ordinal))
				{
					throw new TenantAdminException("Confirmation token does not authorize this project delete request.");
				}

				return await call.Stores.Tenants.DeleteProjectAsync(call.Identity.TenantId, preview.ProjectId, call.CancellationToken);
			})
			.Add(TenantAdminRpc.InspectInitiativeMoveMethod, async call =>
			{
				var request = RelationRpcHandlers.Read<InspectInitiativeMoveRequest>(call, TenantAdminRpc.InspectInitiativeMoveMethod);
				return await call.Stores.Tenants.InspectInitiativeMoveAsync(call.Identity.TenantId, request, call.CancellationToken);
			})
			.Add(TenantAdminRpc.MoveInitiativesMethod, async call =>
			{
				var request = RelationRpcHandlers.Read<MoveInitiativesRequest>(call, TenantAdminRpc.MoveInitiativesMethod);
				return await call.Stores.Tenants.MoveInitiativesAsync(call.Identity.TenantId, call.Identity.UserName, request, call.CancellationToken);
			});
	}

	private static void PruneExpired(ConcurrentDictionary<string, PendingProjectDeleteConfirmation> confirmations, DateTimeOffset now)
	{
		foreach (var (key, value) in confirmations)
		{
			if (value.ExpiresAt <= now)
			{
				confirmations.TryRemove(key, out _);
			}
		}
	}
}
