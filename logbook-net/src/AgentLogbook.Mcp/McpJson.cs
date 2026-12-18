using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgentLogbook.Core.Json;

namespace AgentLogbook.Mcp;

/// <summary>The JSON settings of the tool results, and the generated metadata that they use. The native client has no reflection-based JSON.</summary>
internal static class McpJson
{
	/// <summary>The tool results: camelCase names, and a null stays a JSON <c>null</c>.</summary>
	public static JsonSerializerOptions Result { get; } = Create(new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.Never,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	});

	/// <summary>
	/// What the tools use to read their arguments and write their result: the settings of the MCP library, with the generated metadata of this assembly and of the Core library first.
	/// </summary>
	public static JsonSerializerOptions Tool { get; } = CreateTool();

	/// <summary>Plain settings: member names as in the code. The tokens and their input hashes use them, so they must not change.</summary>
	public static JsonSerializerOptions Plain { get; } = Create(new JsonSerializerOptions());

	/// <summary>An object with the members in this order. A value is written through the metadata of its own type. Use it where the code once returned an anonymous type.</summary>
	public static JsonObject Object(params (string Name, object? Value)[] members)
	{
		var result = new JsonObject();
		foreach (var (name, value) in members)
		{
			result[name] = ToNode(value);
		}

		return result;
	}

	/// <summary>An array of the values. Each one is written through the metadata of its own type.</summary>
	public static JsonArray List<T>(IEnumerable<T> values) => new([.. values.Select(value => ToNode(value))]);

	private static JsonNode? ToNode(object? value) => value switch
	{
		null => null,
		JsonNode node => node,
		// A collection expression has a compiler type that has no metadata. The array of the same strings writes the same JSON.
		IEnumerable<string> strings when value is not string => JsonTypes.SerializeToNode(strings.ToArray(), Result),
		_ => JsonTypes.SerializeToNode(value, Result),
	};

	private static JsonSerializerOptions CreateTool()
	{
		var options = new JsonSerializerOptions(ModelContextProtocol.McpJsonUtilities.DefaultOptions);
		options.TypeInfoResolverChain.Insert(0, McpJsonContext.Default);
		options.TypeInfoResolverChain.Insert(1, CoreJsonContext.Default);
		return options;
	}

	private static JsonSerializerOptions Create(JsonSerializerOptions options)
	{
		return JsonTypes.WithMetadata(options, McpJsonContext.Default, CoreJsonContext.Default);
	}
}

/// <summary>The generated JSON metadata of the types that the MCP tools write or hash. The settings come from the options in <see cref="McpJson"/>.</summary>
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.CommandRead))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.EntityReads))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.EntityRevisionRead))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.EntityShown))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.PlanPreview))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.ProjectIdentityResult))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.RevisionReads))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.Scope))]
[JsonSerializable(typeof(AgentLogbook.Mcp.AgentLogbookTools.ToolRead))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ConfirmationTokens.Confirmation))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionChangeInput))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionInspectRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionResetRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionResetRevisionInput))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionUpdateRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceBodyReadRequest))]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.ResourceBodyReadRequest>), TypeInfoPropertyName = "ListResourceBodyReadRequest")]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceBodyBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceCreateRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceDeleteRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceEditRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceHistoryRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceListRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceShowRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceShowBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionRetrieveBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InstructionInspectBatchRequest))]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.InstructionRetrieveItem>), TypeInfoPropertyName = "ListInstructionRetrieveItem")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.InstructionInspectRequest>), TypeInfoPropertyName = "ListInstructionInspectRequest")]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceHistoryBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ResourceListBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.RelationQueryBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.EntityNextWorkBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ContextSearchBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.ContextConflictsBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.InitiativeBundleBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.OrchestrationRunRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.OrchestrationReadBatchRequest))]
[JsonSerializable(typeof(AgentLogbook.Mcp.OrchestrationReadRequest))]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.OrchestrationReadRequest>), TypeInfoPropertyName = "ListOrchestrationReadRequest")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.ResourceHistoryRequest>), TypeInfoPropertyName = "ListResourceHistoryRequest")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.ResourceListRequest>), TypeInfoPropertyName = "ListResourceListRequest")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.RelationQueryItem>), TypeInfoPropertyName = "ListRelationQueryItem")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.EntityNextWorkItem>), TypeInfoPropertyName = "ListEntityNextWorkItem")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.ContextSearchItem>), TypeInfoPropertyName = "ListContextSearchItem")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.ContextConflictsItem>), TypeInfoPropertyName = "ListContextConflictsItem")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.InitiativeBundleItem>), TypeInfoPropertyName = "ListInitiativeBundleItem")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.ResourceShowRequest>), TypeInfoPropertyName = "ListResourceShowRequest")]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonArray))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, object>))]
// <collections>
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.CommandRead>), TypeInfoPropertyName = "ListCommandRead")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.CommandRead>), TypeInfoPropertyName = "IReadOnlyListCommandRead")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.EntityReads>), TypeInfoPropertyName = "ListEntityReads")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.EntityReads>), TypeInfoPropertyName = "IReadOnlyListEntityReads")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.EntityRevisionRead>), TypeInfoPropertyName = "ListEntityRevisionRead")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.EntityRevisionRead>), TypeInfoPropertyName = "IReadOnlyListEntityRevisionRead")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.EntityShown>), TypeInfoPropertyName = "ListEntityShown")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.EntityShown>), TypeInfoPropertyName = "IReadOnlyListEntityShown")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.PlanPreview>), TypeInfoPropertyName = "ListPlanPreview")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.PlanPreview>), TypeInfoPropertyName = "IReadOnlyListPlanPreview")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.ProjectIdentityResult>), TypeInfoPropertyName = "ListProjectIdentityResult")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.ProjectIdentityResult>), TypeInfoPropertyName = "IReadOnlyListProjectIdentityResult")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.RevisionReads>), TypeInfoPropertyName = "ListRevisionReads")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.RevisionReads>), TypeInfoPropertyName = "IReadOnlyListRevisionReads")]
[JsonSerializable(typeof(List<AgentLogbook.Mcp.AgentLogbookTools.ToolRead>), TypeInfoPropertyName = "ListToolRead")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.AgentLogbookTools.ToolRead>), TypeInfoPropertyName = "IReadOnlyListToolRead")]
[JsonSerializable(typeof(List<JsonNode>), TypeInfoPropertyName = "ListJsonNode")]
[JsonSerializable(typeof(IReadOnlyList<JsonNode>), TypeInfoPropertyName = "IReadOnlyListJsonNode")]
[JsonSerializable(typeof(List<JsonObject>), TypeInfoPropertyName = "ListJsonObject")]
[JsonSerializable(typeof(IReadOnlyList<JsonObject>), TypeInfoPropertyName = "IReadOnlyListJsonObject")]
[JsonSerializable(typeof(List<JsonArray>), TypeInfoPropertyName = "ListJsonArray")]
[JsonSerializable(typeof(IReadOnlyList<JsonArray>), TypeInfoPropertyName = "IReadOnlyListJsonArray")]
[JsonSerializable(typeof(List<JsonElement>), TypeInfoPropertyName = "ListJsonElement")]
[JsonSerializable(typeof(IReadOnlyList<JsonElement>), TypeInfoPropertyName = "IReadOnlyListJsonElement")]
// </collections>
[JsonSerializable(typeof(AgentLogbook.Mcp.CodeMode.CodeModeCallRecord))]
[JsonSerializable(typeof(AgentLogbook.Mcp.CodeMode.CodeModeConsoleEntry))]
[JsonSerializable(typeof(AgentLogbook.Mcp.CodeMode.CodeModeError))]
[JsonSerializable(typeof(AgentLogbook.Mcp.CodeMode.CodeModeExecutionResult))]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.CodeMode.CodeModeCallRecord>), TypeInfoPropertyName = "IReadOnlyListCodeModeCallRecord")]
[JsonSerializable(typeof(IReadOnlyList<AgentLogbook.Mcp.CodeMode.CodeModeConsoleEntry>), TypeInfoPropertyName = "IReadOnlyListCodeModeConsoleEntry")]
internal sealed partial class McpJsonContext : JsonSerializerContext;
