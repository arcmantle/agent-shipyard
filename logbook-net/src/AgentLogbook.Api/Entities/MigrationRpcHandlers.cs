using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Api.Entities;

internal static class MigrationRpcHandlers
{
	// These methods work on the whole tenant of the login, so they do not resolve a project. The personal instruction rows belong to the
	// login: its authentication subject is the instruction owner. A bundle that an
	// import takes carries the instructions of the importer, and an export or a count shows only the instructions of the caller.
	public static RpcMethodRegistry AddMigrationMethods(this RpcMethodRegistry registry) => registry
		.Add(MigrationRpc.ExportMigrationBundleMethod, async call => await call.Stores.Migrations.ExportAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
		.Add(MigrationRpc.ExportTenantMigrationBundleMethod, async call => await call.Stores.Migrations.ExportTenantMigrationAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
		.Add(MigrationRpc.CountMigrationRecordsMethod, async call => await call.Stores.Migrations.CountAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
		.Add(MigrationRpc.CheckMigrationTargetMethod, async call => await call.Stores.Migrations.CheckTargetAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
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
		.Add(MigrationRpc.ExportTenantContentMethod, async call => await call.Stores.Migrations.ExportTenantContentAsync(call.Identity.TenantId, call.Identity.UserName, call.CancellationToken))
		.Add(MigrationRpc.CheckTenantContentMethod, async call =>
		{
			var tenant = RelationRpcHandlers.Read<TenantContentRequest>(call, MigrationRpc.CheckTenantContentMethod).Tenant
				?? throw new SynchronizeException($"Invalid parameters for {MigrationRpc.CheckTenantContentMethod}.");
			return await call.Stores.Migrations.CheckTenantContentAsync(call.Identity.TenantId, call.Identity.UserName, tenant, call.CancellationToken);
		})
		.Add(MigrationRpc.RestoreTenantContentMethod, async call =>
		{
			var tenant = RelationRpcHandlers.Read<TenantContentRequest>(call, MigrationRpc.RestoreTenantContentMethod).Tenant
				?? throw new SynchronizeException($"Invalid parameters for {MigrationRpc.RestoreTenantContentMethod}.");
			return await call.Stores.Migrations.RestoreTenantContentAsync(call.Identity.TenantId, call.Identity.UserName, tenant, call.CancellationToken);
		})
		.Add(MigrationRpc.CopyMigrationBundleMethod, async call =>
		{
			var bundle = MigrationBundles.Require(RelationRpcHandlers.Read<MigrationBundleRequest>(call, MigrationRpc.CopyMigrationBundleMethod).Bundle);
			return await call.Stores.Migrations.CopyAsync(call.Identity.TenantId, MigrationBundles.AssignAuthorship(bundle), call.Identity.UserName, call.CancellationToken);
		});
}
