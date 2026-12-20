using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgentLogbook.Core.Search;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of search over entities, contexts, glossary terms, issue comments and Plan entries.</summary>
public static class SearchRpc
{
	public const string SearchMethod = "search";
	public const string CapabilityMethod = "getSearchCapability";
	public const string DiagnosticsMethod = "getSearchDiagnostics";

	/// <summary>The most results of one search, and the most candidates that ranking keeps before the limit applies.</summary>
	public const int MaximumResults = 20;

	public const int MaximumCandidates = 100;

	/// <summary>The kinds of record that a search finds. A source type is also the <c>sourceTypes</c> filter value.</summary>
	public static readonly IReadOnlyList<string> SourceTypes = ["entity", "context", "context-term", "issue-comment", "plan-entry"];
}

/// <summary>
/// One search request. <see cref="Query"/> is the text as sent. A request that the host cannot read is not an error of the call: search answers
/// <c>operational-error</c> for it, so <see cref="TryRead"/> returns null for it.
/// </summary>
public sealed record SearchRequest(
	string Query,
	bool CurrentProject,
	string? ProjectId,
	IReadOnlyList<string>? SourceTypes,
	double? Limit,
	WorkspaceRetrievalContext? RetrievalContext,
	JsonArray? RetrievalDiagnostics)
{
	public static SearchRequest? TryRead(JsonElement? parameters)
	{
		if (parameters is not { ValueKind: JsonValueKind.Object } request
			|| !request.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.String)
		{
			return null;
		}

		request.TryGetProperty("retrievalContext", out var contextElement);
		var retrievalContext = ReadRetrievalContext(contextElement, out var diagnostics);

		// The filter and the empty query are answered before the scope is read, so a request that has one of them may have no scope.
		var hasScope = request.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object;
		var scopeType = hasScope && scope.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;
		var currentProject = scopeType == "current-project";
		var currentGroup = scopeType == "current-group";
		var projectId = hasScope && scope.TryGetProperty("projectId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
		return new SearchRequest(query.GetString()!, currentProject, projectId, ReadSourceTypes(request), ReadLimit(request), retrievalContext, diagnostics)
		{
			CurrentGroup = currentGroup,
			ScopeMissing = !hasScope,
		};
	}

	/// <summary>True when the request searches all projects in the active project's group.</summary>
	public bool CurrentGroup { get; init; }

	/// <summary>True when the request has no scope object. Such a request fails when it reaches the scope.</summary>
	public bool ScopeMissing { get; init; }

	private static List<string>? ReadSourceTypes(JsonElement request) =>
		request.TryGetProperty("filters", out var filters) && filters.ValueKind == JsonValueKind.Object
			&& filters.TryGetProperty("sourceTypes", out var sourceTypes) && sourceTypes.ValueKind == JsonValueKind.Array
			? sourceTypes.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
			: null;

	private static double? ReadLimit(JsonElement request) =>
		request.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Number ? limit.GetDouble() : null;

	/// <summary>Reads the retrieval context of a search or an entity query. A missing or null context gives null.</summary>
	public static WorkspaceRetrievalContext? ReadRetrievalContext(JsonElement context, out JsonArray? diagnostics)
	{
		diagnostics = null;
		if (context.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
		{
			return null;
		}

		// The host reads the diagnostics of the context only where it needs them, so a context without a list is a context without diagnostics.
		if (context.ValueKind == JsonValueKind.Object && context.TryGetProperty("diagnostics", out var list) && list.ValueKind == JsonValueKind.Array)
		{
			diagnostics = (JsonArray)JsonNode.Parse(list.GetRawText())!;
		}

		string? Text(string name) => context.ValueKind == JsonValueKind.Object && context.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
		return new WorkspaceRetrievalContext(Text("repositoryIdentity"), Text("commitSha"), Text("calculatedVersion"), diagnostics?.Count > 0);
	}
}

/// <summary>Where a result opens. Only the properties of its <see cref="Type"/> are set.</summary>
public sealed record SearchNavigationTarget(
	string Type,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EntityId = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScopeRef = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Term = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IssueId = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CommentId = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PlanId = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EntryId = null);

public sealed record SearchResultIdentity(string SourceType, string SourceId, string Reference, string ShortReference);

public sealed record SearchMatch(string Field);

public sealed record SearchHighlight(int Start, int End);

public sealed record SearchSnippet(string Text, IReadOnlyList<SearchHighlight> Highlights);

public sealed record SearchResult(
	string Id,
	SearchResultIdentity Identity,
	string Title,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ParentLabel,
	string ProjectId,
	string ProjectLabel,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatusOrRole,
	string UpdatedAt,
	SearchNavigationTarget NavigationTarget,
	SearchMatch Match,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CodeCompatibility,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SearchSnippet? Snippet);

/// <summary>
/// The answer of a search. <see cref="State"/> is <c>available</c> (with <see cref="Results"/>), <c>parse-error</c> (with <see cref="Error"/>),
/// or <c>operational-error</c>. The host answers <c>unsupported</c> and <c>rebuilding</c> only on the website route of a tenant it does not serve.
/// </summary>
public sealed record SearchResponse(
	string State,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SearchResult>? Results = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonArray? RetrievalDiagnostics = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SearchQueryParseError? Error = null);

public sealed record SearchCapability(string State);
