using AgentLogbook.Core.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>
/// The input schema of a tool. A tool parameter with a default value or a null value is optional: the schema lists it under
/// <c>properties</c> with its plain type, without <c>null</c> in the type and without a <c>default</c> of null, and not under <c>required</c>.
/// </summary>
internal static partial class McpSchemas
{
	/// <summary>The largest integer that a JSON number holds exactly. The schemas of a positive integer use it as the maximum.</summary>
	public const double MaxSafeInteger = 9007199254740991;

	/// <summary>The pattern of a UUID string in the schemas.</summary>
	public const string UuidPattern = "^([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[1-8][0-9a-fA-F]{3}-[89abAB][0-9a-fA-F]{3}-[0-9a-fA-F]{12}|00000000-0000-0000-0000-000000000000|ffffffff-ffff-ffff-ffff-ffffffffffff)$";

	/// <summary>Creates a tool that reads its arguments through the generated metadata of <see cref="McpJson.Tool"/>.</summary>
	public static McpServerTool Create(Delegate method, McpServerToolCreateOptions options)
	{
		options.SerializerOptions ??= McpJson.Tool;
		return McpServerTool.Create(method, options);
	}

	/// <summary>Creates a tool and rewrites its input schema to the published form. A shape that the parameter types cannot express is set in <see cref="Refinements"/>.</summary>
	public static McpServerTool CreateTool(Delegate method, McpServerToolCreateOptions options)
	{
		var tool = Create(method, options);
		var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!.AsObject();
		Normalize(schema);
		if (Refinements.TryGetValue(options.Name!, out var refine))
		{
			refine(schema);
		}

		tool.ProtocolTool.InputSchema = JsonTypes.SerializeToElement(schema, McpJson.Result);
		return tool;
	}

	private static readonly Dictionary<string, Action<JsonObject>> Refinements = new()
	{
		["entity_restore"] = schema => Property(schema, "confirmationToken")["format"] = "uuid",
		["context_term_define"] = schema => NonEmptyStringItems(schema, "avoid"),
		["instruction_inspect"] = schema => SetRequestsSchema(schema, InstructionInspectRequestSchema),
		["instruction_update"] = schema => SetRequestSchema(schema, InstructionUpdateRequestSchema),
		["instruction_reset"] = schema => SetRequestSchema(schema, InstructionResetRequestSchema),
		["issue_breakdown_create"] = schema => schema["properties"]!["issues"] = JsonNode.Parse(IssueListSchema),
		["orchestration_run"] = schema => SetRequestSchema(schema, OrchestrationRunRequestSchema),
		["orchestration_read"] = schema => SetRequestsSchema(schema, OrchestrationReadRequestSchema),
	};

	/// <summary>The issues of a breakdown draft: the keys, outcome, scope and work mode of each issue, and its relations.</summary>
	private const string IssueListSchema = """
		{"type":"array","minItems":1,"items":{"type":"object","properties":{"key":{"type":"string","minLength":1},"title":{"type":"string","minLength":1},"outcome":{"type":"string","minLength":1},"scope":{"type":"array","items":{"type":"string","minLength":1}},"workMode":{"type":"string","minLength":1},"acceptanceCriteria":{"type":"array","items":{"type":"string","minLength":1}},"parentKey":{"type":"string","minLength":1},"planEntryIds":{"type":"array","items":{"type":"string","minLength":1}},"relationReferences":{"type":"array","items":{"type":"object","properties":{"relationType":{"type":"string","minLength":1},"targetId":{"type":"string","minLength":1},"targetKey":{"type":"string","minLength":1},"targetReference":{"type":"string","minLength":1}},"required":["relationType"]}}},"required":["key","title","outcome","scope","workMode","acceptanceCriteria","relationReferences"]}}
		""";

	private static JsonObject Property(JsonObject schema, string name) => schema["properties"]![name]!.AsObject();

	private static void NonEmptyStringItems(JsonObject schema, string property) =>
		Property(schema, property)["items"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 };

	private static void Normalize(JsonNode? node)
	{
		switch (node)
		{
			case JsonObject obj:
				if (obj["type"] is JsonArray types)
				{
					var kept = types.Where(type => type?.GetValue<string>() != "null").Select(type => type!.DeepClone()).ToList();
					obj["type"] = kept.Count == 1 ? kept[0] : new JsonArray([.. kept]);
				}

				if (obj.TryGetPropertyValue("default", out var value) && value is null)
				{
					obj.Remove("default");
				}

				if (obj["type"]?.GetValue<string>() == "integer" && obj["minimum"]?.GetValue<double>() == 1 && obj["maximum"]?.GetValue<double>() == MaxSafeInteger)
				{
					obj.Remove("minimum");
					obj["exclusiveMinimum"] = 0;
				}

				foreach (var child in obj.Select(pair => pair.Value).ToList())
				{
					Normalize(child);
				}

				break;
			case JsonArray array:
				foreach (var child in array)
				{
					Normalize(child);
				}

				break;
		}
	}
}
