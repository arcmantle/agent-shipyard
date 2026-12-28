using AgentLogbook.Storage;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>The store set of a test host: each store answers the calls that the test scripted and nothing else.</summary>
public sealed class ScriptedStores : ILogbookStores
{
	public ScriptedStores()
	{
		(Entities, EntityScript) = ScriptedStore.Create<IEntityStore>();
		(CanonicalChains, ChainScript) = ScriptedStore.Create<ICanonicalChainStore>();
		(Migrations, MigrationScript) = ScriptedStore.Create<IMigrationBundleStore>();
		(Workspaces, WorkspaceScript) = ScriptedStore.Create<IWorkspaceInitializer>();
		(ProspectorSettings, ProspectorScript) = ScriptedStore.Create<IProspectorSettingsStore>();
		(Instructions, InstructionScript) = ScriptedStore.Create<IInstructionStore>();
		(Tenants, TenantScript) = ScriptedStore.Create<ITenantAdmin>();
		(Orchestrations, OrchestrationScript) = ScriptedStore.Create<IOrchestrationStore>();
		(ExternalTrackerLinks, ExternalTrackerLinkScript) = ScriptedStore.Create<IExternalTrackerLinkStore>();
		(ProjectSettings, ProjectSettingsScript) = ScriptedStore.Create<IProjectSettingsStore>();
		(ProjectGroups, ProjectGroupScript) = ScriptedStore.Create<IProjectGroupStore>();
		(DirectQuery, DirectQueryScript) = ScriptedStore.Create<IDirectQueryStore>();

		// Every command that reads the login tenant opens the workspace first: answer it with one fixed project.
		var project = new Core.Rpc.WorkspaceEntity("project-id", "PRJ_FIXED", "PRJ_FIXED", "Project");
		var epic = new Core.Rpc.WorkspaceEntity("epic-id", "EPIC_FIXED", "EPIC_FIXED", "Epic");
		WorkspaceScript.On(
			nameof(IWorkspaceInitializer.InitializeAsync),
			arguments => new Core.Rpc.InitializedWorkspace((string)arguments[0]!, project, epic, true, project, epic));
		WorkspaceScript.On(
			nameof(IWorkspaceInitializer.CreateProjectAsync),
			arguments => new Core.Rpc.InitializedWorkspace((string)arguments[0]!, project, epic, true, project, epic));
		EntityScript.On(
			nameof(IEntityStore.UpsertUserAsync),
			arguments => new Core.Rpc.UserDirectoryRecord(
				Guid.Empty.ToString("D"),
				(string)arguments[2]!,
				(string?)arguments[3],
				DateTimeOffset.UtcNow.ToString("O")));
	}

	public IEntityStore Entities { get; }

	public ICanonicalChainStore CanonicalChains { get; }

	public IMigrationBundleStore Migrations { get; }

	public IWorkspaceInitializer Workspaces { get; }

	public IProspectorSettingsStore ProspectorSettings { get; }

	public IInstructionStore Instructions { get; }

	public ITenantAdmin Tenants { get; }

	public IOrchestrationStore Orchestrations { get; }

	public IExternalTrackerLinkStore ExternalTrackerLinks { get; }

	public IProjectSettingsStore ProjectSettings { get; }

	public IProjectGroupStore ProjectGroups { get; }

	public IDirectQueryStore DirectQuery { get; }

	public ScriptedStore<IEntityStore> EntityScript { get; }

	public ScriptedStore<ICanonicalChainStore> ChainScript { get; }

	public ScriptedStore<IMigrationBundleStore> MigrationScript { get; }

	public ScriptedStore<IWorkspaceInitializer> WorkspaceScript { get; }

	public ScriptedStore<IProspectorSettingsStore> ProspectorScript { get; }

	public ScriptedStore<IInstructionStore> InstructionScript { get; }

	public ScriptedStore<ITenantAdmin> TenantScript { get; }

	public ScriptedStore<IOrchestrationStore> OrchestrationScript { get; }

	public ScriptedStore<IExternalTrackerLinkStore> ExternalTrackerLinkScript { get; }

	public ScriptedStore<IProjectSettingsStore> ProjectSettingsScript { get; }

	public ScriptedStore<IProjectGroupStore> ProjectGroupScript { get; }

	public ScriptedStore<IDirectQueryStore> DirectQueryScript { get; }
}
