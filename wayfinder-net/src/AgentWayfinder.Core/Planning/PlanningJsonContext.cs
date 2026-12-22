using System.Text.Json;
using System.Text.Json.Serialization;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Planning;

internal sealed record GraphPlanningSchemaPayload
{
	public required IReadOnlyList<string> NodeKinds { get; init; }

	public required IReadOnlyList<string> Relations { get; init; }
}

internal sealed record GraphPlanningCapabilitiesPayload
{
	public bool Lexical { get; init; }

	public bool Vector { get; init; }
}

internal sealed record GraphPlanningLimitsPayload
{
	public int MaxDepth { get; init; }

	public int MaxNodes { get; init; }
}

internal sealed record GraphPlanningMetadataPayload
{
	public required string Question { get; init; }

	public required string Grammar { get; init; }

	public required GraphPlanningSchemaPayload Schema { get; init; }

	public required GraphPlanningCapabilitiesPayload Capabilities { get; init; }

	public required GraphPlanningLimitsPayload Limits { get; init; }

	public int MaxCandidates { get; init; }
}

internal sealed record OllamaChatMessage
{
	[JsonPropertyName("role")]
	public required string Role { get; init; }

	[JsonPropertyName("content")]
	public required string Content { get; init; }
}

internal sealed record OllamaChatOptions
{
	[JsonPropertyName("num_ctx")]
	public int NumCtx { get; init; }

	[JsonPropertyName("num_predict")]
	public int NumPredict { get; init; }

	[JsonPropertyName("num_thread")]
	public int NumThread { get; init; }
}

internal sealed record OllamaChatRequest
{
	[JsonPropertyName("model")]
	public required string Model { get; init; }

	[JsonPropertyName("messages")]
	public required IReadOnlyList<OllamaChatMessage> Messages { get; init; }

	[JsonPropertyName("format")]
	public JsonElement Format { get; init; }

	[JsonPropertyName("options")]
	public required OllamaChatOptions Options { get; init; }

	[JsonPropertyName("think")]
	public bool Think { get; init; }

	[JsonPropertyName("keep_alive")]
	public required string KeepAlive { get; init; }

	[JsonPropertyName("stream")]
	public bool Stream { get; init; }
}

internal sealed record OllamaChatResponseMessage
{
	[JsonPropertyName("content")]
	public string Content { get; init; } = string.Empty;
}

internal sealed record OllamaChatResponse
{
	[JsonPropertyName("message")]
	public OllamaChatResponseMessage? Message { get; init; }

	[JsonPropertyName("response")]
	public string? Response { get; init; }

	[JsonPropertyName("prompt_eval_count")]
	public long? PromptEvalCount { get; init; }

	[JsonPropertyName("eval_count")]
	public long? EvalCount { get; init; }
}

internal sealed record ClaudeUsageTokens
{
	[JsonPropertyName("input_tokens")]
	public long InputTokens { get; init; }

	[JsonPropertyName("output_tokens")]
	public long OutputTokens { get; init; }
}

internal sealed record ClaudeModelUsageTokens
{
	[JsonPropertyName("inputTokens")]
	public long InputTokens { get; init; }

	[JsonPropertyName("outputTokens")]
	public long OutputTokens { get; init; }
}

internal sealed record ClaudeCliOutput
{
	[JsonPropertyName("structured_output")]
	public JsonElement? StructuredOutput { get; init; }

	[JsonPropertyName("result")]
	public string? Result { get; init; }

	[JsonPropertyName("is_error")]
	public bool IsError { get; init; }

	[JsonPropertyName("model")]
	public string? Model { get; init; }

	[JsonPropertyName("duration_api_ms")]
	public long DurationApiMs { get; init; }

	[JsonPropertyName("total_cost_usd")]
	public double? TotalCostUsd { get; init; }

	[JsonPropertyName("usage")]
	public ClaudeUsageTokens? Usage { get; init; }

	[JsonPropertyName("modelUsage")]
	public Dictionary<string, ClaudeModelUsageTokens>? ModelUsage { get; init; }
}

internal sealed record CopilotEventData
{
	[JsonPropertyName("content")]
	public string? Content { get; init; }

	[JsonPropertyName("outputTokens")]
	public long? OutputTokens { get; init; }

	[JsonPropertyName("totalNanoAiu")]
	public long? TotalNanoAiu { get; init; }
}

internal sealed record CopilotEventEnvelope
{
	[JsonPropertyName("type")]
	public string? Type { get; init; }

	[JsonPropertyName("data")]
	public CopilotEventData? Data { get; init; }
}

internal sealed record CopilotModelUsageTokens
{
	[JsonPropertyName("inputTokens")]
	public long InputTokens { get; init; }

	[JsonPropertyName("outputTokens")]
	public long OutputTokens { get; init; }

	[JsonPropertyName("cacheReadTokens")]
	public long CacheReadTokens { get; init; }

	[JsonPropertyName("cacheWriteTokens")]
	public long CacheWriteTokens { get; init; }

	[JsonPropertyName("reasoningTokens")]
	public long ReasoningTokens { get; init; }
}

internal sealed record CopilotModelMetricsEntry
{
	[JsonPropertyName("usage")]
	public CopilotModelUsageTokens? Usage { get; init; }
}

internal sealed record CopilotUsageReport
{
	[JsonPropertyName("currentModel")]
	public string? CurrentModel { get; init; }

	[JsonPropertyName("totalNanoAiu")]
	public long TotalNanoAiu { get; init; }

	[JsonPropertyName("totalPremiumRequestCost")]
	public long TotalPremiumRequestCost { get; init; }

	[JsonPropertyName("totalUserRequests")]
	public long TotalUserRequests { get; init; }

	[JsonPropertyName("totalApiDurationMs")]
	public long TotalApiDurationMs { get; init; }

	[JsonPropertyName("modelMetrics")]
	public Dictionary<string, CopilotModelMetricsEntry>? ModelMetrics { get; init; }
}

internal readonly record struct CandidateEdgeKey(string SourceId, string TargetId, string Relation);

internal sealed record CandidateKeyPayload(
	IReadOnlyList<string> Rows,
	IReadOnlyList<string> Nodes,
	IReadOnlyList<CandidateEdgeKey> Edges);

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GraphPlanningMetadataPayload))]
[JsonSerializable(typeof(OllamaChatRequest))]
[JsonSerializable(typeof(OllamaChatResponse))]
[JsonSerializable(typeof(ClaudeCliOutput))]
[JsonSerializable(typeof(CopilotEventEnvelope))]
[JsonSerializable(typeof(CopilotUsageReport))]
[JsonSerializable(typeof(CandidateKeyPayload))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(AskRequest))]
[JsonSerializable(typeof(AskPlanSummary))]
[JsonSerializable(typeof(ExecutedAskQuery))]
[JsonSerializable(typeof(RankedNode))]
[JsonSerializable(typeof(AskResult))]
[JsonSerializable(typeof(Node))]
[JsonSerializable(typeof(Edge))]
[JsonSerializable(typeof(Facts))]
[JsonSerializable(typeof(FactEvidence))]
[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(GraphQueryDiagnostics))]
internal sealed partial class PlanningJsonContext : JsonSerializerContext;
