namespace AgentLogbook.Mcp;

/// <summary>The schema of the request field of the instruction tools. A request is a union of shapes that the parameter types cannot express, so the schema is set as a whole.</summary>
internal static partial class McpSchemas
{
	private const string InstructionInspectRequestSchema = """
		{"oneOf":[{"properties":{"action":{"const":"compare","type":"string"},"key":{"minLength":1,"type":"string"}},"required":["action","key"],"type":"object"},{"properties":{"action":{"const":"dependencies","type":"string"},"key":{"minLength":1,"type":"string"}},"required":["action","key"],"type":"object"},{"properties":{"action":{"const":"preview","type":"string"},"changes":{"items":{"properties":{"body":{"type":"string"},"key":{"minLength":1,"type":"string"}},"required":["key","body"],"type":"object"},"minItems":1,"type":"array"},"key":{"minLength":1,"type":"string"}},"required":["action","key","changes"],"type":"object"}]}
		""";

	private const string InstructionUpdateRequestSchema = """
		{"oneOf":[{"properties":{"action":{"const":"save","type":"string"},"body":{"type":"string"},"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"}},"required":["action","key","body","expectedRevision"],"type":"object"},{"properties":{"action":{"const":"commit","type":"string"},"changes":{"items":{"oneOf":[{"properties":{"body":{"type":"string"},"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"},"operation":{"const":"save","type":"string"}},"required":["operation","key","body","expectedRevision"],"type":"object"},{"properties":{"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"},"operation":{"const":"remove","type":"string"}},"required":["operation","key","expectedRevision"],"type":"object"}]},"minItems":1,"type":"array"}},"required":["action","changes"],"type":"object"},{"properties":{"action":{"const":"restore","type":"string"},"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"},"revision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"}},"required":["action","key","revision","expectedRevision"],"type":"object"},{"properties":{"action":{"const":"create_fragment","type":"string"},"body":{"type":"string"},"key":{"minLength":1,"type":"string"}},"required":["action","key","body"],"type":"object"},{"properties":{"action":{"const":"remove_fragment","type":"string"},"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"}},"required":["action","key","expectedRevision"],"type":"object"}]}
		""";

	private const string InstructionResetRequestSchema = """
		{"anyOf":[{"properties":{"key":{"minLength":1,"type":"string"},"phase":{"const":"inspect","type":"string"},"scope":{"const":"one","type":"string"}},"required":["scope","phase","key"],"type":"object"},{"properties":{"phase":{"const":"inspect","type":"string"},"scope":{"const":"all","type":"string"}},"required":["scope","phase"],"type":"object"},{"properties":{"confirmationToken":{"format":"uuid","pattern":"__UUID__","type":"string"},"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"},"phase":{"const":"apply","type":"string"},"scope":{"const":"one","type":"string"}},"required":["scope","phase","key","expectedRevision","confirmationToken"],"type":"object"},{"properties":{"confirmationToken":{"format":"uuid","pattern":"__UUID__","type":"string"},"expectedRevisions":{"items":{"properties":{"expectedRevision":{"exclusiveMinimum":0,"maximum":9007199254740991,"type":"integer"},"key":{"minLength":1,"type":"string"},"sourceType":{"enum":["override","personal"],"type":"string"}},"required":["key","sourceType","expectedRevision"],"type":"object"},"type":"array"},"phase":{"const":"apply","type":"string"},"scope":{"const":"all","type":"string"}},"required":["scope","phase","expectedRevisions","confirmationToken"],"type":"object"}]}
		""";

	/// <summary>Sets the schema of one item of <c>request.requests</c>, for a tool that takes a batch of the union.</summary>
	private static void SetRequestsSchema(System.Text.Json.Nodes.JsonObject schema, string itemSchema)
	{
		var items = System.Text.Json.Nodes.JsonNode.Parse(itemSchema.Replace("__UUID__", UuidPattern));
		schema["properties"]!["request"] = new System.Text.Json.Nodes.JsonObject
		{
			["type"] = "object",
			["properties"] = new System.Text.Json.Nodes.JsonObject { ["requests"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 20, ["items"] = items } },
			["required"] = new System.Text.Json.Nodes.JsonArray("requests"),
		};
	}

	private static void SetRequestSchema(System.Text.Json.Nodes.JsonObject schema, string requestSchema) =>
		schema["properties"]!["request"] = System.Text.Json.Nodes.JsonNode.Parse(requestSchema.Replace("__UUID__", UuidPattern));
}
