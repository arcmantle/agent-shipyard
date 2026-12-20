using AgentLogbook.Storage;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>The PostgreSQL implementations of the stores, on one data source.</summary>
public sealed class PostgresLogbookStores(NpgsqlDataSource dataSource) : ILogbookStores
{
	public IEntityStore Entities { get; } = new PostgresEntityStore(dataSource);
	public ICanonicalChainStore CanonicalChains { get; } = new PostgresCanonicalChainStore(dataSource);
	public IMigrationBundleStore Migrations { get; } = new PostgresMigrationBundleStore(dataSource);
	public IWorkspaceInitializer Workspaces { get; } = new PostgresWorkspaceInitializer(dataSource);
	public IProspectorSettingsStore ProspectorSettings { get; } = new PostgresProspectorSettingsStore(dataSource);
	public IProjectSettingsStore ProjectSettings { get; } = new PostgresProjectSettingsStore(dataSource);
	public IProjectGroupStore ProjectGroups { get; } = new PostgresProjectGroupStore(dataSource);
	public IInstructionStore Instructions { get; } = new PostgresInstructionStore(dataSource);
	public ITenantAdmin Tenants { get; } = new PostgresTenantAdmin(dataSource);
	public IOrchestrationStore Orchestrations { get; } = new PostgresOrchestrationStore(dataSource);
	public IExternalTrackerLinkStore ExternalTrackerLinks { get; } = new PostgresExternalTrackerLinkStore(dataSource);
}
