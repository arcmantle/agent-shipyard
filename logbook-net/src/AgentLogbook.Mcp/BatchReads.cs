using AgentLogbook.Client;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>
/// The batch form of the read tools: <c>request.requests</c> holds from 1 to 20 reads, and the result is an inline <c>{results:[...]}</c> array with one item for each read,
/// in the same order. Each read is the single-read tool with the same fields.
/// </summary>
internal sealed partial class AgentLogbookTools
{
	private const int MaxBatchReads = 20;

	/// <summary>
	/// Runs each read and collects the items. A failed read is an item with <c>ok: false</c> and an <c>error</c>; it does not fail the others.
	/// The call is an error only when the input is invalid or every item failed. A large result is a file of its own, as for every tool result.
	/// </summary>
	private static async Task<CallToolResult> BatchAsync<T>(string tool, List<T>? requests, Func<T, Task<CallToolResult>> read, Func<T, string?>? resourceOf = null)
	{
		if (requests is not { Count: > 0 and <= MaxBatchReads })
		{
			return Failure($"Invalid {tool} input: requests must hold from 1 to {MaxBatchReads} items.", "Read failed.", "Read failed.");
		}

		var items = new JsonArray();
		// The reads of one call share the scope and the store: the host is asked for its roots once, and the route to the host is resolved once.
		using var shared = new SharedBatch();
		batch.Value = shared;
		foreach (var item in requests)
		{
			var resource = resourceOf?.Invoke(item);
			var node = new JsonObject();
			CallToolResult result;
			try
			{
				result = await read(item);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				result = new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = exception.Message }] };
			}

			var text = result.Content.OfType<TextContentBlock>().Select(block => block.Text).ToArray();
			node["ok"] = result.IsError != true;
			if (resource is not null)
			{
				node["resource"] = resource;
			}

			if (result.IsError == true)
			{
				node["error"] = text.FirstOrDefault() ?? "Read failed.";
			}
			else
			{
				node["result"] = JsonNode.Parse(text[0]);
				if (text.Length > 1)
				{
					// A text document: the metadata block, then the text.
					node["text"] = text[1];
				}
			}

			items.Add((JsonNode)node);
		}

		batch.Value = null;
		var response = ToResult(new JsonObject { ["results"] = items });
		response.IsError = items.All(node => node!["ok"]!.GetValue<bool>() is false) ? true : null;
		return response;
	}

	/// <summary>The scope and the store that the reads of one batch share. They are opened by the first read that needs them and closed when the batch ends.</summary>
	private sealed class SharedBatch : IDisposable
	{
		public Scope? Scope { get; set; }

		public HttpStore? Store { get; set; }

		public void Dispose() => Store?.Dispose();
	}

	private static readonly AsyncLocal<SharedBatch?> batch = new();

	/// <summary>A store of the scope, and whether the caller must dispose it. A read in a batch gets the store of the batch, which the batch disposes.</summary>
	private sealed class StoreLease(HttpStore store, bool owned) : IDisposable
	{
		public HttpStore Store { get; } = store;

		public void Dispose()
		{
			if (owned)
			{
				Store.Dispose();
			}
		}
	}

	private async Task<StoreLease> OpenStoreAsync(Scope scope, CancellationToken cancellationToken)
	{
		var open = () => WorkspaceStore.OpenAsync(
			scope.WorkspaceRoot,
			options.GetEnvironmentVariable,
			projectIdentity: scope.Alias ?? scope.ProjectIdentity,
			tenant: scope.Tenant,
			login: scope.Login,
			cancellationToken: cancellationToken);
		if (batch.Value is not { } shared)
		{
			return new StoreLease(await open(), owned: true);
		}

		return new StoreLease(shared.Store ??= await open(), owned: false);
	}

	/// <summary>The arguments of a read tool with one item: the batch form.</summary>
	private static JsonObject BatchArguments(JsonObject item) => new() { ["request"] = new JsonObject { ["requests"] = new JsonArray((JsonNode)item) } };

	private static JsonObject ShowReadArguments(JsonObject item) => BatchArguments(item);

	public Task<CallToolResult> ResourceShowAsync(McpServer server, ResourceShowBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("resource_show", request.Requests, item => ShowOneAsync(server, item, cancellationToken), item => item.Resource);

	public Task<CallToolResult> InstructionRetrieveAsync(McpServer server, InstructionRetrieveBatchRequest request, CancellationToken cancellationToken)
	{
		var seenFragments = request.Requests is { Count: > 1 } ? new HashSet<string>(StringComparer.Ordinal) : null;
		var guidanceState = request.Requests is { Count: > 1 } ? new RepositoryGuidanceBatchState() : null;
		return BatchAsync("instruction_retrieve", request.Requests, item => InstructionRetrieveOneAsync(server, item.Key, seenFragments, guidanceState, cancellationToken));
	}

	public Task<CallToolResult> InstructionInspectAsync(McpServer server, InstructionInspectBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("instruction_inspect", request.Requests, item => InstructionInspectOneAsync(server, item, cancellationToken));

	public Task<CallToolResult> ResourceHistoryAsync(McpServer server, ResourceHistoryBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("resource_history", request.Requests, item => ResourceHistoryOneAsync(server, item, cancellationToken), item => item.Resource);

	public Task<CallToolResult> ResourceListAsync(McpServer server, ResourceListBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("resource_list", request.Requests, item => ResourceListOneAsync(server, item, cancellationToken), item => item.Resource);

	public Task<CallToolResult> RelationQueryAsync(McpServer server, RelationQueryBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("relation_query", request.Requests, item => RelationQueryOneAsync(server, item.EntityId, cancellationToken, item.Direction, item.Types));

	public Task<CallToolResult> EntityNextWorkAsync(McpServer server, EntityNextWorkBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("entity_next_work", request.Requests, item => EntityNextWorkOneAsync(server, item.ScopeId, cancellationToken, item.Limit ?? 5, item.Waves ?? false));

	public Task<CallToolResult> ContextSearchAsync(McpServer server, ContextSearchBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("context_search", request.Requests, item => ContextSearchOneAsync(server, cancellationToken, item.Query, item.View, item.TermsOnly ?? false));

	public Task<CallToolResult> ContextConflictsAsync(McpServer server, ContextConflictsBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("context_conflicts", request.Requests, item => ContextConflictsOneAsync(server, cancellationToken, item.Query, item.View));

	public Task<CallToolResult> InitiativeBundleAsync(McpServer server, InitiativeBundleBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("initiative_bundle", request.Requests, item => InitiativeBundleOneAsync(server, item.InitiativeId, cancellationToken));
}

/// <summary>The input of <c>instruction_retrieve</c>: the instructions to retrieve.</summary>
public sealed record InstructionRetrieveBatchRequest
{
	[System.ComponentModel.Description("The instructions to retrieve, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<InstructionRetrieveItem> Requests { get; init; }
}

/// <summary>One instruction to retrieve.</summary>
public sealed record InstructionRetrieveItem
{
	[System.ComponentModel.Description("The key of the skill or agent, for example skill/plan.")]
	[NonEmpty]
	public required string Key { get; init; }
}

/// <summary>The input of <c>instruction_inspect</c>: the reads to make.</summary>
public sealed record InstructionInspectBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<InstructionInspectRequest> Requests { get; init; }
}

/// <summary>The input of <c>resource_history</c>: the reads to make.</summary>
public sealed record ResourceHistoryBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<ResourceHistoryRequest> Requests { get; init; }
}

/// <summary>The input of <c>resource_list</c>: the reads to make.</summary>
public sealed record ResourceListBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<ResourceListRequest> Requests { get; init; }
}

/// <summary>The input of <c>relation_query</c>: the reads to make.</summary>
public sealed record RelationQueryBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<RelationQueryItem> Requests { get; init; }
}

/// <summary>One read of <c>relation_query</c>.</summary>
public sealed record RelationQueryItem
{
	[System.ComponentModel.Description("The ID, reference, or short reference of the entity.")]
	[NonEmpty]
	public required string EntityId { get; init; }

	[System.ComponentModel.Description("incoming, outgoing, or both. Default: both.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("incoming", "outgoing", "both")]
	public string? Direction { get; init; }

	[System.ComponentModel.Description("Only these relation types. Default: every type.")]
	public string[]? Types { get; init; }
}

/// <summary>The input of <c>entity_next_work</c>: the reads to make.</summary>
public sealed record EntityNextWorkBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<EntityNextWorkItem> Requests { get; init; }
}

/// <summary>One read of <c>entity_next_work</c>.</summary>
public sealed record EntityNextWorkItem
{
	[System.ComponentModel.Description("The ID, reference, or short reference of the scope.")]
	[NonEmpty]
	public required string ScopeId { get; init; }

	[System.ComponentModel.Description("The most available candidates to return, 1 to 20. Default: 5.")]
	[System.ComponentModel.DataAnnotations.Range(1, 20)]
	public int? Limit { get; init; }

	[System.ComponentModel.Description("Also return the order of work: waves (lists of issue references; wave 1 is every available issue, a later wave holds the issues whose blockers are all in earlier waves) and unplaced (issues that wait for a blocker outside the initiative or in a cycle). Default: false.")]
	public bool? Waves { get; init; }
}

/// <summary>The input of <c>context_search</c>: the reads to make.</summary>
public sealed record ContextSearchBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<ContextSearchItem> Requests { get; init; }
}

/// <summary>One read of <c>context_search</c>.</summary>
public sealed record ContextSearchItem
{
	[System.ComponentModel.Description("The text to search for. Default: every section.")]
	[NonEmpty]
	public string? Query { get; init; }

	[System.ComponentModel.Description("all, global, or initiatives. Default: all.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("all", "global", "initiatives")]
	public string? View { get; init; }

	[System.ComponentModel.Description("Return only the terms and the duplicate terms.")]
	public bool? TermsOnly { get; init; }
}

/// <summary>The input of <c>context_conflicts</c>: the reads to make.</summary>
public sealed record ContextConflictsBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<ContextConflictsItem> Requests { get; init; }
}

/// <summary>One read of <c>context_conflicts</c>.</summary>
public sealed record ContextConflictsItem
{
	[System.ComponentModel.Description("The text to search for. Default: every term.")]
	[NonEmpty]
	public string? Query { get; init; }

	[System.ComponentModel.Description("all or initiatives. Default: all.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("all", "initiatives")]
	public string? View { get; init; }
}

/// <summary>The input of <c>initiative_bundle</c>: the reads to make.</summary>
public sealed record InitiativeBundleBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<InitiativeBundleItem> Requests { get; init; }
}

/// <summary>One read of <c>initiative_bundle</c>.</summary>
public sealed record InitiativeBundleItem
{
	[System.ComponentModel.Description("The ID, reference, or short reference of the initiative.")]
	[NonEmpty]
	public required string InitiativeId { get; init; }
}
