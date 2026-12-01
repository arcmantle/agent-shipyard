using System.Text.Json;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Api.Entities;

internal static class EntityLifecycleRpcHandlers
{
	public static RpcMethodRegistry AddEntityLifecycleMethods(this RpcMethodRegistry registry) => registry
		.Add(EntityLifecycleRpc.UpdateMethod, async call => await EntityStore.UpdateAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, ReadUpdateRequest(call), call.CancellationToken))
		.Add(EntityLifecycleRpc.SetBodyMethod, async call => await EntityStore.SetBodyAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			Read<SetEntityBodyRequest>(call, EntityLifecycleRpc.SetBodyMethod), call.CancellationToken))
		.Add(EntityLifecycleRpc.UpdateStatusMethod, async call =>
		{
			var request = Read<UpdateEntityStatusRequest>(call, EntityLifecycleRpc.UpdateStatusMethod);
			JsonElement? observation = call.Params is { ValueKind: JsonValueKind.Object } raw && raw.TryGetProperty("workspaceObservation", out var value) ? value : null;
			return await EntityStore.UpdateStatusAsync(
				call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, request.EntityId ?? "undefined", request.Status, observation, call.CancellationToken);
		})
		.Add(EntityLifecycleRpc.ArchiveMethod, async call => await EntityStore.ArchiveAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			Read<EntityIdRequest>(call, EntityLifecycleRpc.ArchiveMethod).EntityId ?? "undefined", call.CancellationToken))
		.Add(EntityLifecycleRpc.MoveMethod, async call => await EntityStore.MoveAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			Read<MoveEntityRequest>(call, EntityLifecycleRpc.MoveMethod), call.CancellationToken))
		.Add(EntityLifecycleRpc.DeleteMethod, async call => await EntityStore.DeleteAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			Read<EntityIdRequest>(call, EntityLifecycleRpc.DeleteMethod).EntityId ?? "undefined", call.CancellationToken))
		.Add(EntityLifecycleRpc.ListHistoryMethod, async call => await EntityStore.ListHistoryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			Read<EntityIdRequest>(call, EntityLifecycleRpc.ListHistoryMethod).EntityId ?? "undefined", call.CancellationToken))
		.Add(EntityLifecycleRpc.MaterializeMethod, async call => await EntityStore.MaterializeAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			Read<MaterializeEntityRevisionRequest>(call, EntityLifecycleRpc.MaterializeMethod), call.CancellationToken))
		.Add(EntityLifecycleRpc.RestoreMethod, async call => await EntityStore.RestoreAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			Read<RestoreEntityRevisionRequest>(call, EntityLifecycleRpc.RestoreMethod), call.CancellationToken));

	/// <summary>An <c>updateEntity</c> request. A <c>type</c> member that is set to null clears the type; an absent one keeps it.</summary>
	private static UpdateEntityRequest ReadUpdateRequest(RpcCall call)
	{
		if (call.Params is { ValueKind: JsonValueKind.Object } raw)
		{
			foreach (var field in new[] { "category", "priority" })
			{
				if (raw.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Null)
				{
					throw new EntityException($"Invalid entity {field}: null");
				}
			}
		}

		var request = Read<UpdateEntityRequest>(call, EntityLifecycleRpc.UpdateMethod);
		return call.Params is { ValueKind: JsonValueKind.Object } parameters && parameters.TryGetProperty("type", out _)
			? request with { TypeIsSet = true }
			: request;
	}

	private static T Read<T>(RpcCall call, string method)
	{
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
