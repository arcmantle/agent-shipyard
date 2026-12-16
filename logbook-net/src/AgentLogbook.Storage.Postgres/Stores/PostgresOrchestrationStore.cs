using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Orchestration;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>The PostgreSQL implementation of <see cref="IOrchestrationStore"/>.</summary>
public sealed class PostgresOrchestrationStore(
	NpgsqlDataSource dataSource,
	TimeProvider? timeProvider = null,
	TimeSpan? staleThreshold = null) : IOrchestrationStore
{
	public Task<OrchestrationRunRecord> StartRunAsync(
		string tenantId, string? projectIdentity, string actorSubject, StartOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.StartRunAsync(dataSource, tenantId, projectIdentity, actorSubject, request, timeProvider, staleThreshold, cancellationToken);

	public Task<OrchestrationRunRecord> UpdateRunAsync(
		string tenantId, string? projectIdentity, string actorSubject, UpdateOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.UpdateRunAsync(dataSource, tenantId, projectIdentity, actorSubject, request, timeProvider, staleThreshold, cancellationToken);

	public Task<OrchestrationRunRecord> FinishRunAsync(
		string tenantId, string? projectIdentity, string actorSubject, FinishOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.FinishRunAsync(dataSource, tenantId, projectIdentity, actorSubject, request, timeProvider, staleThreshold, cancellationToken);

	public Task<OrchestrationRunRecord> StopRunAsync(
		string tenantId, string? projectIdentity, string actorSubject, StopOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.StopRunAsync(dataSource, tenantId, projectIdentity, actorSubject, request, timeProvider, staleThreshold, cancellationToken);

	public Task<OrchestrationSubRunRecord> StartSubRunAsync(
		string tenantId, string? projectIdentity, string actorSubject, StartOrchestrationSubRunRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.StartSubRunAsync(dataSource, tenantId, projectIdentity, actorSubject, request, timeProvider, staleThreshold, cancellationToken);

	public Task<OrchestrationSubRunRecord> FinishSubRunAsync(
		string tenantId, string? projectIdentity, string actorSubject, FinishOrchestrationSubRunRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.FinishSubRunAsync(dataSource, tenantId, projectIdentity, actorSubject, request, timeProvider, staleThreshold, cancellationToken);

	public Task<OrchestrationRunRecord> GetRunAsync(
		string tenantId, string? projectIdentity, string runId, CancellationToken cancellationToken = default) =>
		OrchestrationStore.GetRunAsync(dataSource, tenantId, projectIdentity, runId, timeProvider, staleThreshold, cancellationToken);

	public Task<IReadOnlyList<OrchestrationRunRecord>> ListRunsAsync(
		string tenantId, string? projectIdentity, ListOrchestrationRunsRequest request, CancellationToken cancellationToken = default) =>
		OrchestrationStore.ListRunsAsync(dataSource, tenantId, projectIdentity, request, timeProvider, staleThreshold, cancellationToken);
}
