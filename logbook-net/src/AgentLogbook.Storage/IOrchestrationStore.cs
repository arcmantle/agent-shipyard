using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>
/// The storage operations for live orchestration runs and sub-runs. Every operation acts for one tenant and project identity.
/// </summary>
public interface IOrchestrationStore
{
	Task<OrchestrationRunRecord> StartRunAsync(
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		StartOrchestrationRunRequest request,
		CancellationToken cancellationToken = default);

	Task<OrchestrationRunRecord> UpdateRunAsync(
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		UpdateOrchestrationRunRequest request,
		CancellationToken cancellationToken = default);

	Task<OrchestrationRunRecord> FinishRunAsync(
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		FinishOrchestrationRunRequest request,
		CancellationToken cancellationToken = default);

	Task<OrchestrationRunRecord> StopRunAsync(
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		StopOrchestrationRunRequest request,
		CancellationToken cancellationToken = default);

	Task<OrchestrationSubRunRecord> StartSubRunAsync(
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		StartOrchestrationSubRunRequest request,
		CancellationToken cancellationToken = default);

	Task<OrchestrationSubRunRecord> FinishSubRunAsync(
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		FinishOrchestrationSubRunRequest request,
		CancellationToken cancellationToken = default);

	Task<OrchestrationRunRecord> GetRunAsync(
		string tenantId,
		string? projectIdentity,
		string runId,
		CancellationToken cancellationToken = default);

	Task<IReadOnlyList<OrchestrationRunRecord>> ListRunsAsync(
		string tenantId,
		string? projectIdentity,
		ListOrchestrationRunsRequest request,
		CancellationToken cancellationToken = default);
}
