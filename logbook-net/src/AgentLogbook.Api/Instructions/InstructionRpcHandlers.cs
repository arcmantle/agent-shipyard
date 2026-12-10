using AgentLogbook.Api.Entities;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Instructions;

namespace AgentLogbook.Api.Instructions;

internal static class InstructionRpcHandlers
{
	// The instruction owner is the login: its authentication subject, as for the migration bundle. An instruction read works on the whole tenant,
	// so it resolves no project.
	public static RpcMethodRegistry AddInstructionMethods(this RpcMethodRegistry registry) => registry
		.Add(InstructionRpc.RetrieveMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.RetrieveMethod);
			return await InstructionStore.RetrieveAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.PreviewMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<PreviewInstructionRequest>(call, InstructionRpc.PreviewMethod);
			return await InstructionStore.PreviewAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), request.Changes, call.CancellationToken);
		})
		.Add(InstructionRpc.ListSourcesMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ListInstructionSourcesRequest>(call, InstructionRpc.ListSourcesMethod);
			return await InstructionStore.ListAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), call.CancellationToken);
		})
		.Add(InstructionRpc.ReadSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.ReadSourceMethod);
			return await InstructionStore.ReadSourceAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.SaveSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<SaveInstructionSourceRequest>(call, InstructionRpc.SaveSourceMethod);
			return await InstructionStore.SaveAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.CompareSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.CompareSourceMethod);
			return await InstructionStore.CompareAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.InspectDependenciesMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.InspectDependenciesMethod);
			return await InstructionStore.InspectDependenciesAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.CreateFragmentMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<CreateInstructionFragmentRequest>(call, InstructionRpc.CreateFragmentMethod);
			return await InstructionStore.CreateFragmentAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.RemoveFragmentMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RemoveInstructionFragmentRequest>(call, InstructionRpc.RemoveFragmentMethod);
			return await InstructionStore.RemoveFragmentAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.CommitChangesMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<CommitInstructionChangesRequest>(call, InstructionRpc.CommitChangesMethod);
			return await InstructionStore.CommitChangesAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version") }, call.CancellationToken);
		})
		.Add(InstructionRpc.ListHistoryMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.ListHistoryMethod);
			return await InstructionStore.ListHistoryAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.ReadRevisionMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ReadInstructionRevisionRequest>(call, InstructionRpc.ReadRevisionMethod);
			return await InstructionStore.ReadRevisionAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), request.Revision, call.CancellationToken);
		})
		.Add(InstructionRpc.RestoreRevisionMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RestoreInstructionRevisionRequest>(call, InstructionRpc.RestoreRevisionMethod);
			return await InstructionStore.RestoreRevisionAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.ResetSourceMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ResetInstructionSourceRequest>(call, InstructionRpc.ResetSourceMethod);
			return await InstructionStore.ResetSourceAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version"), Key = Required(request.Key, "key") }, call.CancellationToken);
		})
		.Add(InstructionRpc.InspectResetMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RetrieveInstructionRequest>(call, InstructionRpc.InspectResetMethod);
			return await InstructionStore.InspectResetAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), Required(request.Key, "key"), call.CancellationToken);
		})
		.Add(InstructionRpc.InspectResetAllMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ListInstructionSourcesRequest>(call, InstructionRpc.InspectResetAllMethod);
			return await InstructionStore.InspectResetAllAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, Required(request.Version, "version"), call.CancellationToken);
		})
		.Add(InstructionRpc.ResetAllMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<ResetInstructionAllRequest>(call, InstructionRpc.ResetAllMethod);
			return await InstructionStore.ResetAllAsync(
				call.DataSource, call.Identity.TenantId, call.Identity.UserName, request with { Version = Required(request.Version, "version") }, call.CancellationToken);
		});

	private static string Required(string? value, string name) =>
		value ?? throw new InstructionRpcException($"Instruction request needs {name}.");
}
