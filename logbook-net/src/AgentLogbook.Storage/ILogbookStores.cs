namespace AgentLogbook.Storage;

/// <summary>
/// The stores that the API handlers use. A host builds one set and the handlers get it with each call, so a test can start the host
/// with other implementations and no database.
/// </summary>
public interface ILogbookStores
{
	IEntityStore Entities { get; }
	ICanonicalChainStore CanonicalChains { get; }
	IMigrationBundleStore Migrations { get; }
	IWorkspaceInitializer Workspaces { get; }
	IProspectorSettingsStore ProspectorSettings { get; }
	IProjectSettingsStore ProjectSettings { get; }
	IProjectGroupStore ProjectGroups { get; }
	IInstructionStore Instructions { get; }
	ITenantAdmin Tenants { get; }
	IOrchestrationStore Orchestrations { get; }
	IExternalTrackerLinkStore ExternalTrackerLinks { get; }
}
