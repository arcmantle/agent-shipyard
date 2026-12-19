using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.ExternalTracker;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>The PostgreSQL implementation of <see cref="IExternalTrackerLinkStore"/>.</summary>
public sealed class PostgresExternalTrackerLinkStore(
	NpgsqlDataSource dataSource,
	TimeProvider? timeProvider = null) : IExternalTrackerLinkStore
{
	public Task<ExternalTrackerLinkRecord> CreateAsync(
		string tenantId, string? projectIdentity, CreateExternalTrackerLinkRequest request, CancellationToken cancellationToken = default) =>
		ExternalTrackerLinkStore.CreateAsync(dataSource, tenantId, projectIdentity, request, timeProvider, cancellationToken);

	public Task<ExternalTrackerLinkRecord?> GetAsync(
		string tenantId, string? projectIdentity, string initiativeId, string provider, CancellationToken cancellationToken = default) =>
		ExternalTrackerLinkStore.GetAsync(dataSource, tenantId, projectIdentity, initiativeId, provider, timeProvider, cancellationToken);

	public Task<IReadOnlyList<ExternalTrackerLinkRecord>> ListByInitiativeAsync(
		string tenantId, string? projectIdentity, string initiativeId, CancellationToken cancellationToken = default) =>
		ExternalTrackerLinkStore.ListByInitiativeAsync(dataSource, tenantId, projectIdentity, initiativeId, timeProvider, cancellationToken);

	public Task<ExternalTrackerLinkRecord> RelinkAsync(
		string tenantId, string? projectIdentity, RelinkExternalTrackerLinkRequest request, CancellationToken cancellationToken = default) =>
		ExternalTrackerLinkStore.RelinkAsync(dataSource, tenantId, projectIdentity, request, timeProvider, cancellationToken);

	public Task<ExternalTrackerLinkRecord> UpdatePushMetadataAsync(
		string tenantId, string? projectIdentity, UpdateExternalTrackerLinkPushRequest request, CancellationToken cancellationToken = default) =>
		ExternalTrackerLinkStore.UpdatePushMetadataAsync(dataSource, tenantId, projectIdentity, request, timeProvider, cancellationToken);

	public Task<bool> DeleteAsync(
		string tenantId, string? projectIdentity, string initiativeId, string provider, CancellationToken cancellationToken = default) =>
		ExternalTrackerLinkStore.DeleteAsync(dataSource, tenantId, projectIdentity, initiativeId, provider, timeProvider, cancellationToken);
}
