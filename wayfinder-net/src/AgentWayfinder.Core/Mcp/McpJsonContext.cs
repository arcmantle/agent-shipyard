using System.Text.Json;
using System.Text.Json.Serialization;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Mcp;

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	WriteIndented = false)]
[JsonSerializable(typeof(JsonRpcResponse))]
[JsonSerializable(typeof(JsonRpcError))]
[JsonSerializable(typeof(McpInitializeResult))]
[JsonSerializable(typeof(McpServerCapabilities))]
[JsonSerializable(typeof(McpToolsCapability))]
[JsonSerializable(typeof(McpImplementationInfo))]
[JsonSerializable(typeof(McpPingResult))]
[JsonSerializable(typeof(McpListToolsResult))]
[JsonSerializable(typeof(McpToolDefinition))]
[JsonSerializable(typeof(McpJsonSchema))]
[JsonSerializable(typeof(McpCallToolResult))]
[JsonSerializable(typeof(McpToolContent))]
[JsonSerializable(typeof(McpToolErrorPayload))]
[JsonSerializable(typeof(McpSnapshotInfo))]
[JsonSerializable(typeof(McpLimitsInfo))]
[JsonSerializable(typeof(McpQueryToolOutput))]
[JsonSerializable(typeof(McpQueryResultData))]
[JsonSerializable(typeof(McpAskToolOutput))]
[JsonSerializable(typeof(McpAskResultData))]
[JsonSerializable(typeof(McpPathToolOutput))]
[JsonSerializable(typeof(McpPathResultData))]
[JsonSerializable(typeof(McpInspectToolOutput))]
[JsonSerializable(typeof(McpInspectResultData))]
[JsonSerializable(typeof(McpCatalogSynopsisEvidence))]
[JsonSerializable(typeof(McpIndexToolOutput))]
[JsonSerializable(typeof(McpIndexResultData))]
[JsonSerializable(typeof(McpExportToolOutput))]
[JsonSerializable(typeof(McpExportResultData))]
[JsonSerializable(typeof(McpCatalogStatusToolOutput))]
[JsonSerializable(typeof(McpCatalogStatusResultData))]
[JsonSerializable(typeof(Node))]
[JsonSerializable(typeof(Edge))]
[JsonSerializable(typeof(Facts))]
[JsonSerializable(typeof(FactEvidence))]
[JsonSerializable(typeof(Span))]
[JsonSerializable(typeof(Explanation))]
[JsonSerializable(typeof(GraphQueryDiagnostics))]
[JsonSerializable(typeof(RankedNode))]
[JsonSerializable(typeof(ExecutedAskQuery))]
[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class McpJsonContext : JsonSerializerContext;
