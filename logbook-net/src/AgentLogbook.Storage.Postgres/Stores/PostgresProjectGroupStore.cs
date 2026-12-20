using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>The PostgreSQL implementation of <see cref="IProjectGroupStore"/>.</summary>
public sealed class PostgresProjectGroupStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : IProjectGroupStore
{
	public Task<IReadOnlyList<ProjectGroupRecord>> ListAsync(
		string tenantId,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.ListAsync(dataSource, tenantId, timeProvider, cancellationToken);

	public Task<ProjectGroupRecord?> GetAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.GetAsync(dataSource, tenantId, groupId, timeProvider, cancellationToken);

	public Task<ProjectGroupRecord> CreateAsync(
		string tenantId,
		CreateProjectGroupRequest request,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.CreateAsync(dataSource, tenantId, request, timeProvider, cancellationToken);

	public Task<ProjectGroupRecord> EditAsync(
		string tenantId,
		string groupId,
		EditProjectGroupRequest request,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.EditAsync(dataSource, tenantId, groupId, request, timeProvider, cancellationToken);

	public Task<bool> DeleteAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.DeleteAsync(dataSource, tenantId, groupId, timeProvider, cancellationToken);

	public Task<ProjectGroupRecord> AssignProjectAsync(
		string tenantId,
		string groupId,
		string projectIdentity,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.AssignProjectAsync(dataSource, tenantId, groupId, projectIdentity, timeProvider, cancellationToken);

	public Task<bool> UnassignProjectAsync(
		string tenantId,
		string projectIdentity,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.UnassignProjectAsync(dataSource, tenantId, projectIdentity, timeProvider, cancellationToken);

	public Task<ProjectGroupCustomIcon?> GetCustomIconAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.GetCustomIconAsync(dataSource, tenantId, groupId, timeProvider, cancellationToken);

	public Task<ProjectGroupRecord> SetCustomIconAsync(
		string tenantId,
		string groupId,
		string contentType,
		byte[] bytes,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.SetCustomIconAsync(dataSource, tenantId, groupId, contentType, bytes, timeProvider, cancellationToken);

	public Task<ProjectGroupCustomIconDeleteResult> DeleteCustomIconAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default) =>
		ProjectGroupStore.DeleteCustomIconAsync(dataSource, tenantId, groupId, timeProvider, cancellationToken);
}
