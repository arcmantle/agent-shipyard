using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The entity variant of <c>resource_list</c>: the entities of one kind, as the CLI command <c>list</c> read them before the <c>tool</c> command.</summary>
internal sealed partial class AgentLogbookTools
{
	/// <summary>The entities of a kind in ascending entity ID order, with their reads. A large result is a result file.</summary>
	private async Task<CallToolResult> ListEntitiesAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Entity list failed.";
		const string oversized = "Entity list failed. Check the kind and the filters.";
		try
		{
			if (string.IsNullOrEmpty(request.Kind) || request.IssueId is not null || request.PlanId is not null || request.View is not null)
			{
				throw new ToolInputException("Invalid resource_list input: an entity list needs kind and nothing from the other resources.");
			}

			if (!EntityRules.IsKind(request.Kind))
			{
				throw new ToolInputException($"Unknown entity kind: {request.Kind}");
			}

			var statuses = request.Statuses ?? [];
			if (statuses.FirstOrDefault(status => !EntityRules.IsValidStatus(request.Kind, status)) is { } invalid)
			{
				throw new ToolInputException($"Invalid {request.Kind} status: {invalid}");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var result = await store.QueryEntitiesAsync(
				new QueryEntitiesRequest { Kind = request.Kind, Statuses = statuses, ParentId = request.ParentId, Limit = request.Limit },
				cancellationToken);
			var entities = result.Entities.OrderBy(entity => entity.Id, StringComparer.Ordinal).Select(entity => (JsonNode)WithReads(entity));
			return Result(new JsonObject { ["entities"] = new JsonArray([.. entities]), ["total"] = result.Total }, "resource_list", request.Kind);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}
}
