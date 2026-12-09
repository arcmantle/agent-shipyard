using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

internal sealed partial class AgentLogbookTools
{
	/// <summary>Renames the tenant of the login. The API host refuses another previous tenant ID and a target tenant that has rows.</summary>
	public Task<CallToolResult> TenantRenameAsync(McpServer server, [MinLength(1)] string previousTenantId, [MinLength(1)] string newTenantId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Tenant rename failed.",
			store => !string.IsNullOrEmpty(previousTenantId) && !string.IsNullOrEmpty(newTenantId)
				? store.RenameTenantAsync(previousTenantId, newTenantId, cancellationToken)
				: throw new ToolInputException("Invalid tenant_rename input: previousTenantId and newTenantId must not be empty."),
			cancellationToken);
}
