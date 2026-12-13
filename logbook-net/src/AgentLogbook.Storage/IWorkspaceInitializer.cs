using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>WorkspaceInitializer</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface IWorkspaceInitializer
{
	/// <summary>Opens the workspace. A project identity that matches no project is an error.</summary>
	Task<InitializedWorkspace> InitializeAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken = default);

	/// <summary>Makes the project that <paramref name="projectIdentity"/> names, or opens it when it exists. The only operation that makes a project.</summary>
	Task<InitializedWorkspace> CreateProjectAsync(string tenantId, string projectIdentity, CancellationToken cancellationToken = default);
}
