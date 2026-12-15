using AgentLogbook.Api.Entities;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Instructions;

internal static class InstructionRpcHandlers
{
	// The instruction owner is the login: its authentication subject, as for the migration bundle. An instruction read works on the whole tenant,
	// so it resolves no project.
	public static RpcMethodRegistry AddInstructionMethods(this RpcMethodRegistry registry) => registry
		.Add(InstructionRpc.RetrieveMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.RetrieveMethod);
			var version = Required(request.Version, "version");
			var key = Required(request.Key, "key");
			return request.OmitFragments is { Count: > 0 }
				? await call.Stores.Instructions.RetrieveAsync(call.Identity.TenantId, call.Identity.UserName, version, key, request.OmitFragments, call.CancellationToken)
				: await call.Stores.Instructions.RetrieveAsync(call.Identity.TenantId, call.Identity.UserName, version, key, call.CancellationToken);
		})
		.Add(InstructionRpc.PreviewMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<PreviewInstructionRequest>(call, InstructionRpc.PreviewMethod);
			return await call.Stores.Instructions.PreviewAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), request.Changes, call.CancellationToken);
		})
		.Add(InstructionRpc.ListSourcesMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ListInstructionSourcesRequest>(call, InstructionRpc.ListSourcesMethod);
			return await call.Stores.Instructions.ListAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), call.CancellationToken);
		})
		.Add(InstructionRpc.ReadSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.ReadSourceMethod);
			return await call.Stores.Instructions.ReadSourceAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.SaveSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<SaveInstructionSourceRequest>(call, InstructionRpc.SaveSourceMethod);
			return await call.Stores.Instructions.SaveAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.CompareSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.CompareSourceMethod);
			return await call.Stores.Instructions.CompareAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.InspectDependenciesMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.InspectDependenciesMethod);
			return await call.Stores.Instructions.InspectDependenciesAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.CreateFragmentMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<CreateInstructionFragmentRequest>(call, InstructionRpc.CreateFragmentMethod);
			return await call.Stores.Instructions.CreateFragmentAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.RemoveFragmentMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RemoveInstructionFragmentRequest>(call, InstructionRpc.RemoveFragmentMethod);
			return await call.Stores.Instructions.RemoveFragmentAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.CommitChangesMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<CommitInstructionChangesRequest>(call, InstructionRpc.CommitChangesMethod);
			return await call.Stores.Instructions.CommitChangesAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version") }, call.CancellationToken);
		})
		.Add(InstructionRpc.ListHistoryMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.ListHistoryMethod);
			return await call.Stores.Instructions.ListHistoryAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.ReadRevisionMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ReadInstructionRevisionRequest>(call, InstructionRpc.ReadRevisionMethod);
			return await call.Stores.Instructions.ReadRevisionAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), request.Revision, call.CancellationToken);
		})
		.Add(InstructionRpc.RestoreRevisionMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RestoreInstructionRevisionRequest>(call, InstructionRpc.RestoreRevisionMethod);
			return await call.Stores.Instructions.RestoreRevisionAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.ResetSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ResetInstructionSourceRequest>(call, InstructionRpc.ResetSourceMethod);
			return await call.Stores.Instructions.ResetSourceAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.InspectResetMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.InspectResetMethod);
			return await call.Stores.Instructions.InspectResetAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.InspectResetAllMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ListInstructionSourcesRequest>(call, InstructionRpc.InspectResetAllMethod);
			return await call.Stores.Instructions.InspectResetAllAsync(call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), call.CancellationToken);
		})
		.Add(InstructionRpc.ResetAllMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ResetInstructionAllRequest>(call, InstructionRpc.ResetAllMethod);
			return await call.Stores.Instructions.ResetAllAsync(call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version") }, call.CancellationToken);
		});

	private static string Required(string? value, string name) =>
		value ?? throw new InstructionRpcException($"Instruction request needs {name}.");
}
