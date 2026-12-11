using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>
/// The answers of the host that the fake <c>serve</c> process starts. A process cannot take a test's lambdas, so this set is fixed: one
/// workspace, one initiative, and a query that can wait. <see cref="DelayVariable"/> sets the wait in milliseconds.
/// </summary>
public static class FixedAnswers
{
	/// <summary>The wait of every <c>queryEntities</c> call of the fake <c>serve</c> process, in milliseconds.</summary>
	public const string DelayVariable = "AGENT_LOGBOOK_FAKE_QUERY_DELAY_MS";

	/// <summary>When set, the fake <c>serve</c> process fails to start with this text, as a host whose database is unreachable does.</summary>
	public const string StartErrorVariable = "AGENT_LOGBOOK_FAKE_START_ERROR";

	public static readonly EntityRecord Initiative = Fixtures.Record("initiative", "Started on demand", "draft", serial: 1);

	public static ScriptedStores Create(Func<string, string?> getEnvironmentVariable)
	{
		var delay = int.TryParse(getEnvironmentVariable(DelayVariable), out var milliseconds) ? milliseconds : 0;
		var stores = new ScriptedStores();
		var project = new WorkspaceEntity("p-id", "PRJ_FIXED", "PRJ_FIXED", "Project");
		var epic = new WorkspaceEntity("e-id", "EPIC_FIXED", "EPIC_FIXED", "Epic");
		stores.WorkspaceScript.On(
			nameof(AgentLogbook.Storage.IWorkspaceInitializer.InitializeAsync),
			arguments => new InitializedWorkspace((string)arguments[0]!, project, epic, true, project, epic));
		stores.TenantScript.On(
			nameof(AgentLogbook.Storage.ITenantAdmin.ListAsync),
			arguments => (IReadOnlyList<TenantSummary>)[new TenantSummary(new TenantRecordCounts(0, 0, 1, 0, 0), (string)arguments[0]!, (string)arguments[0]!)]);
		stores.EntityScript
			.OnAsync(
				nameof(AgentLogbook.Storage.IEntityStore.QueryAsync),
				async _ =>
				{
					await Task.Delay(delay);
					return new QueryEntitiesResult([Initiative.ToSummary()], 1);
				})
			.Returns(nameof(AgentLogbook.Storage.IEntityStore.CreateAsync), Initiative.ToSummary())
			.On(
				nameof(AgentLogbook.Storage.IEntityStore.GetDetailsAsync),
				arguments => (string?)arguments[2] == Initiative.Reference || (string?)arguments[2] == Initiative.Id
					? Fixtures.Details(Initiative)
					: throw new Core.Entities.EntityException($"Entity not found: {arguments[2]}"));
		return stores;
	}
}
