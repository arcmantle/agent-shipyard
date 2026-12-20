using AgentLogbook.Core.ProjectGroups;

namespace AgentLogbook.Storage;

/// <summary>
/// Storage operations for tenant-scoped project groups and single-group project memberships.
/// </summary>
public interface IProjectGroupStore
{
	Task<IReadOnlyList<ProjectGroupRecord>> ListAsync(
		string tenantId,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupRecord?> GetAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupRecord> CreateAsync(
		string tenantId,
		CreateProjectGroupRequest request,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupRecord> EditAsync(
		string tenantId,
		string groupId,
		EditProjectGroupRequest request,
		CancellationToken cancellationToken = default);

	Task<bool> DeleteAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupRecord> AssignProjectAsync(
		string tenantId,
		string groupId,
		string projectIdentity,
		CancellationToken cancellationToken = default);

	Task<bool> UnassignProjectAsync(
		string tenantId,
		string projectIdentity,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupCustomIcon?> GetCustomIconAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupRecord> SetCustomIconAsync(
		string tenantId,
		string groupId,
		string contentType,
		byte[] bytes,
		CancellationToken cancellationToken = default);

	Task<ProjectGroupCustomIconDeleteResult> DeleteCustomIconAsync(
		string tenantId,
		string groupId,
		CancellationToken cancellationToken = default);
}
