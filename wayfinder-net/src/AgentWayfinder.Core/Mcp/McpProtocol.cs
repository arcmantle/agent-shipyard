using System.Text.Json;
using System.Text.Json.Serialization;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Mcp;

public sealed class McpServerOptions
{
	public const string DefaultServerName = "agent-wayfinder";
	public const string DefaultServerVersion = "0.1.0";
	public const string DefaultProtocolVersion = "2024-11-05";

	public string? DefaultWorkspace { get; init; }

	public StorageProviderRegistry? StorageProviders { get; init; }

	public string? DefaultStorageProvider { get; init; }

	public string? DefaultDatabasePath { get; init; }

	public string? DefaultConnectionString { get; init; }

	public string? DefaultSchema { get; init; }

	public Func<string, string>? DatabasePathResolver { get; init; }

	public string ServerName { get; init; } = DefaultServerName;

	public string ServerVersion { get; init; } = DefaultServerVersion;

	public string ProtocolVersion { get; init; } = DefaultProtocolVersion;

	public IExtractorRegistry? ExtractorRegistry { get; init; }

	public IWorkspaceDiscoverer? Discoverer { get; init; }

	public Func<string, IGraphStore, ISpendStore?, IPlannerMetricsStore?, IPlannerProvider?>? PlannerProviderFactory { get; init; }

	public Func<string, IEmbeddingProvider?>? EmbeddingProviderFactory { get; init; }
}

internal sealed record JsonRpcError(
	int Code,
	string Message);

internal sealed record JsonRpcResponse(
	string Jsonrpc,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Id,
	JsonElement? Result = null,
	JsonRpcError? Error = null);

internal sealed record McpImplementationInfo(
	string Name,
	string Version);

internal sealed record McpToolsCapability;

internal sealed record McpServerCapabilities(
	McpToolsCapability Tools);

internal sealed record McpInitializeResult(
	string ProtocolVersion,
	McpServerCapabilities Capabilities,
	McpImplementationInfo ServerInfo);

internal sealed record McpPingResult;

internal sealed record McpJsonSchema
{
	public required string Type { get; init; }

	public string? Description { get; init; }

	public int? MinLength { get; init; }

	public int? Minimum { get; init; }

	public Dictionary<string, McpJsonSchema>? Properties { get; init; }

	public IReadOnlyList<string>? Required { get; init; }

	public McpJsonSchema? Items { get; init; }

	public bool? AdditionalProperties { get; init; }
}

internal sealed record McpToolDefinition(
	string Name,
	string Description,
	McpJsonSchema InputSchema);

internal sealed record McpListToolsResult(
	IReadOnlyList<McpToolDefinition> Tools);

internal sealed record McpToolContent(
	string Type,
	string Text);

internal sealed record McpCallToolResult(
	IReadOnlyList<McpToolContent> Content,
	JsonElement? StructuredContent,
	bool IsError);

internal sealed record McpToolErrorPayload(
	string Code,
	string Message);

internal sealed record McpSnapshotInfo(
	string Workspace,
	ulong Version,
	string PublishedAt);

internal sealed record McpLimitsInfo(
	int MaxDepth,
	int MaxNodes);

internal sealed record McpQueryResultData(
	McpSnapshotInfo Snapshot,
	McpLimitsInfo Limits,
	IReadOnlyList<IReadOnlyList<string>> Rows,
	Facts Graph,
	IReadOnlyList<FactEvidence> Evidence,
	IReadOnlyList<string> Warnings,
	bool Truncated,
	GraphQueryDiagnostics? Diagnostics = null);

internal sealed record McpQueryToolOutput(
	ulong GraphVersion,
	string PublishedAt,
	McpQueryResultData Result);

internal sealed record McpAskResultData(
	string Question,
	McpSnapshotInfo Snapshot,
	McpLimitsInfo Limits,
	string SelectedSource,
	double Confidence,
	IReadOnlyList<string> ConfidenceBasis,
	string Provider,
	string Model,
	bool UsedFallback,
	string Rationale,
	IReadOnlyList<RankedNode> RankedNodes,
	IReadOnlyList<IReadOnlyList<string>> Rows,
	Facts Graph,
	IReadOnlyList<FactEvidence> Evidence,
	IReadOnlyList<ExecutedAskQuery> ExecutedQueries,
	IReadOnlyList<string> Warnings,
	bool Truncated,
	GraphQueryDiagnostics? Diagnostics = null);

internal sealed record McpAskToolOutput(
	ulong GraphVersion,
	string PublishedAt,
	McpAskResultData Result);

internal sealed record McpPathResultData(
	IReadOnlyList<Node> SourceCandidates,
	int SourceRemainderCount,
	IReadOnlyList<Node> TargetCandidates,
	int TargetRemainderCount,
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges,
	Node? ScopeBoundary,
	bool UsedUndirectedFallback,
	bool UndirectedFallbackAttempted,
	int MaxDepth,
	int MaxNodes);

internal sealed record McpPathToolOutput(
	ulong GraphVersion,
	string PublishedAt,
	McpPathResultData Result);

internal sealed record McpCatalogSynopsisEvidence(
	string Generator,
	string Synopsis);

internal sealed record McpInspectResultData(
	IReadOnlyList<Node> Candidates,
	int RemainderCount,
	Explanation? Explanation,
	IReadOnlyList<McpCatalogSynopsisEvidence> CatalogEvidence);

internal sealed record McpInspectToolOutput(
	ulong GraphVersion,
	string PublishedAt,
	McpInspectResultData Result);

internal sealed record McpIndexResultData(
	string Workspace,
	string Database,
	ulong GraphVersion,
	string PublishedAt,
	int Nodes,
	int Edges,
	int Diagnostics);

internal sealed record McpIndexToolOutput(
	ulong GraphVersion,
	string PublishedAt,
	McpIndexResultData Result);

internal sealed record McpExportResultData(
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges);

internal sealed record McpExportToolOutput(
	ulong GraphVersion,
	string PublishedAt,
	McpExportResultData Result);

internal sealed record McpCatalogStatusResultData(
	string Workspace,
	string State,
	ulong? GraphVersion = null,
	int? ProcessId = null,
	string? StartedAt = null,
	string? FinishedAt = null,
	double? ElapsedMs = null,
	int? CompletedUnits = null,
	int? TotalUnits = null,
	string? Stage = null,
	IReadOnlyList<string>? ChangedPaths = null,
	string? Failure = null);

internal sealed record McpCatalogStatusToolOutput(
	McpCatalogStatusResultData Result);
