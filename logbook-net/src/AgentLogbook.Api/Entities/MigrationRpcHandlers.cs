using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Api.Entities;

internal static class MigrationRpcHandlers
{
	// The four methods work on the whole tenant of the login, so they do not resolve a project. The personal instruction rows belong to the
	// login: its authentication subject is the instruction owner. A bundle that an
	// import takes carries the instructions of the importer, and an export or a count shows only the instructions of the caller.
	public static RpcMethodRegistry AddMigrationMethods(this RpcMethodRegistry registry) => registry
		.Add(MigrationRpc.ExportMigrationBundleMethod, async call => await call.Stores.Migrations.ExportAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
		.Add(MigrationRpc.CountMigrationRecordsMethod, async call => await call.Stores.Migrations.CountAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
		.Add(MigrationRpc.ImportMigrationBundleMethod, async call =>
		{
			var bundle = MigrationBundles.Require(RelationRpcHandlers.Read<MigrationBundleRequest>(call, MigrationRpc.ImportMigrationBundleMethod).Bundle);
			var owned = MigrationBundles.AssignAuthorship(bundle, StableIdentity.DeriveUser(call.Identity.UserName), call.Identity.DisplayName);
			return await call.Stores.Migrations.ImportAsync(call.Identity.TenantId, owned, call.Identity.UserName, call.CancellationToken);
		})
		.Add(MigrationRpc.RestoreProjectBundleMethod, async call =>
		{
			var bundle = MigrationBundles.Require(RelationRpcHandlers.Read<MigrationBundleRequest>(call, MigrationRpc.RestoreProjectBundleMethod).Bundle);
			return await call.Stores.Migrations.RestoreProjectAsync(call.Identity.TenantId, MigrationBundles.AssignAuthorship(bundle), call.Identity.UserName, call.CancellationToken);
		})
		.Add(MigrationRpc.CopyMigrationBundleMethod, async call =>
		{
			var bundle = MigrationBundles.Require(RelationRpcHandlers.Read<MigrationBundleRequest>(call, MigrationRpc.CopyMigrationBundleMethod).Bundle);
			return await call.Stores.Migrations.CopyAsync(call.Identity.TenantId, MigrationBundles.AssignAuthorship(bundle), call.Identity.UserName, call.CancellationToken);
		});
}
