using System.Text.Json;
using AgentLogbook.Api.ExternalTracker;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class EntityRpcHandlers
{
	public static RpcMethodRegistry AddEntityMethods(
		this RpcMethodRegistry registry,
		Func<IAsanaApiClient>? resolveAsanaClient = null) => registry
		.Add(EntityRpc.CreateMethod, async call =>
		{
			var created = await call.Stores.Entities.CreateAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
				ReadParameters<CreateEntityRequest>(call, EntityRpc.CreateMethod), call.CancellationToken);
			if (resolveAsanaClient is not null)
			{
				await ExternalTrackerAutoSync.TryAutoPushOnCreateAsync(call, created, resolveAsanaClient);
			}

			return created;
		})
		.Add(EntityRpc.GetDetailsMethod, async call => await call.Stores.Entities.GetDetailsAsync(call.Identity.TenantId, call.ProjectIdentity,
			ReadParameters<GetEntityDetailsRequest>(call, EntityRpc.GetDetailsMethod).EntityId ?? "undefined", call.CancellationToken))
		.Add(EntityRpc.ListMethod, async call => await call.Stores.Entities.ListAsync(call.Identity.TenantId, call.ProjectIdentity,
			ReadParameters<ListEntitiesRequest>(call, EntityRpc.ListMethod).Kind, call.CancellationToken))
		.Add(EntityRpc.QueryMethod, async call => await call.Stores.Entities.QueryAsync(call.Identity.TenantId, call.ProjectIdentity,
			ReadParameters<QueryEntitiesRequest>(call, EntityRpc.QueryMethod), call.CancellationToken))
		.Add(EntityRpc.GetInitiativeBundleMethod, async call => await call.Stores.Entities.GetInitiativeBundleAsync(call.Identity.TenantId, call.ProjectIdentity,
			ReadParameters<GetInitiativeBundleRequest>(call, EntityRpc.GetInitiativeBundleMethod).InitiativeId ?? "undefined", call.CancellationToken))
		.Add(EntityRpc.ListOrphansMethod, async call => await call.Stores.Entities.ListOrphansAsync(call.Identity.TenantId, call.ProjectIdentity,
			ReadParameters<ListOrphansRequest>(call, EntityRpc.ListOrphansMethod).Kind, call.CancellationToken));

	/// <summary>The parameters of a call. A call without <c>params</c> has all fields unset.</summary>
	private static T ReadParameters<T>(RpcCall call, string method)
	{
		// A JSON null for these is not "not set": the host refuses it as a value.
		if (method == EntityRpc.CreateMethod && call.Params is { ValueKind: JsonValueKind.Object } raw)
		{
			foreach (var field in new[] { "category", "priority" })
			{
				if (raw.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Null)
				{
					throw new EntityException($"Invalid entity {field}: null");
				}
			}
		}

		try
		{
			return (call.Params is { ValueKind: not JsonValueKind.Null } parameters
				? parameters.Deserialize<T>(RpcWire.JsonOptions)
				: JsonSerializer.Deserialize<T>("{}", RpcWire.JsonOptions))
				?? throw new EntityException($"Invalid parameters for {method}.");
		}
		catch (JsonException)
		{
			throw new EntityException($"Invalid parameters for {method}.");
		}
	}
}
