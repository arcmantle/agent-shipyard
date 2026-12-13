using AgentLogbook.Core.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The tenant and instruction-source variants of <c>resource_list</c>.</summary>
internal sealed partial class AgentLogbookTools
{
	private async Task<CallToolResult> ListCatalogAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Resource list failed.";
		try
		{
			if (request.Kind is not null || request.Statuses is not null || request.ParentId is not null || request.Limit is not null || request.IssueId is not null || request.PlanId is not null || request.View is not null)
			{
				throw new ToolInputException($"Invalid resource_list input: {request.Resource} takes no other field.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			if (request.Resource == "tenant")
			{
				var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
				var tenants = await store.ListTenantsAsync(cancellationToken);
				return Result(new JsonObject { ["currentTenantId"] = workspace.TenantId, ["tenants"] = JsonTypes.SerializeToNode(tenants, Json) }, "resource_list", "tenants");
			}

			return Result(await store.ListInstructionSourcesAsync(options.ToolVersion, cancellationToken), "resource_list", "instruction-sources");
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}
}
