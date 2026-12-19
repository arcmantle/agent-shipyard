using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>
/// Storage operations for generic External-tracker links on initiatives.
/// Enforces at most one link per provider per initiative within a tenant.
/// </summary>
public interface IExternalTrackerLinkStore
{
	Task<ExternalTrackerLinkRecord> CreateAsync(
		string tenantId,
		string? projectIdentity,
		CreateExternalTrackerLinkRequest request,
		CancellationToken cancellationToken = default);

	Task<ExternalTrackerLinkRecord?> GetAsync(
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		string provider,
		CancellationToken cancellationToken = default);

	Task<IReadOnlyList<ExternalTrackerLinkRecord>> ListByInitiativeAsync(
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		CancellationToken cancellationToken = default);

	Task<ExternalTrackerLinkRecord> RelinkAsync(
		string tenantId,
		string? projectIdentity,
		RelinkExternalTrackerLinkRequest request,
		CancellationToken cancellationToken = default);

	Task<ExternalTrackerLinkRecord> UpdatePushMetadataAsync(
		string tenantId,
		string? projectIdentity,
		UpdateExternalTrackerLinkPushRequest request,
		CancellationToken cancellationToken = default);

	Task<bool> DeleteAsync(
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		string provider,
		CancellationToken cancellationToken = default);
}
