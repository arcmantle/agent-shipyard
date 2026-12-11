using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>WorkspaceInitializer</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface IWorkspaceInitializer
{
	Task<InitializedWorkspace> InitializeAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken = default);
}
