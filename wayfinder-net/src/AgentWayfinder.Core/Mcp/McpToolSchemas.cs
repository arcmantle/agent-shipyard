namespace AgentWayfinder.Core.Mcp;

internal static class McpToolSchemas
{
	public const string AskTool = "ask";
	public const string QueryTool = "query";
	public const string PathTool = "path";
	public const string InspectTool = "inspect";
	public const string ExplainToolAlias = "explain";
	public const string IndexTool = "index";
	public const string ExportTool = "export";
	public const string CatalogStatusTool = "catalog_status";
	public const string CatalogStatusAlias = "catalog-status";

	public static McpToolDefinition[] BuildToolDefinitions(bool hasDefaultWorkspace) =>
	[
		BuildAskTool(),
		BuildQueryTool(),
		BuildPathTool(hasDefaultWorkspace),
		BuildInspectTool(hasDefaultWorkspace),
		BuildIndexTool(),
		BuildExportTool(hasDefaultWorkspace),
		BuildCatalogStatusTool(),
	];

	private static McpToolDefinition BuildAskTool() =>
		new(
			AskTool,
			"Ask a natural-language graph question and return validated source-backed evidence.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Workspace path; defaults to the configured workspace or current directory."),
					["question"] = RequiredStringSchema("Natural-language graph question."),
					["diagnostics"] = BooleanSchema("Include generated SQL and parameters."),
					["maxDepth"] = IntegerSchema("Maximum relationship traversal depth.", minimum: 0),
					["maxNodes"] = IntegerSchema("Maximum number of traversed nodes.", minimum: 1),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = ["question"],
				AdditionalProperties = false,
			});

	private static McpToolDefinition BuildQueryTool() =>
		new(
			QueryTool,
			"Execute a direct constrained graph query against a published snapshot without AI planning.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Workspace path; defaults to the configured workspace or current directory."),
					["query"] = RequiredStringSchema("Constrained graph-query source."),
					["diagnostics"] = BooleanSchema("Include generated SQL and parameters."),
					["maxDepth"] = IntegerSchema("Maximum relationship traversal depth.", minimum: 0),
					["maxNodes"] = IntegerSchema("Maximum number of traversed nodes.", minimum: 1),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = ["query"],
				AdditionalProperties = false,
			});

	private static McpToolDefinition BuildPathTool(bool hasDefaultWorkspace) =>
		new(
			PathTool,
			"Find a directed relationship path between two code graph nodes, with optional undirected fallback.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Absolute or relative workspace path."),
					["source"] = RequiredStringSchema("Source node identifier or name."),
					["target"] = RequiredStringSchema("Target node identifier or name."),
					["undirected"] = BooleanSchema("Allow an undirected fallback when no directed path exists."),
					["maxDepth"] = IntegerSchema("Maximum path depth.", minimum: 0),
					["maxNodes"] = IntegerSchema("Maximum number of traversed nodes.", minimum: 1),
					["projects"] = StringArraySchema("Optional project scope IDs."),
					["relations"] = StringArraySchema("Optional allowed relationship kinds."),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = hasDefaultWorkspace ? ["source", "target"] : ["workspace", "source", "target"],
				AdditionalProperties = false,
			});

	private static McpToolDefinition BuildInspectTool(bool hasDefaultWorkspace) =>
		new(
			InspectTool,
			"Inspect one exact or unambiguous code graph node with direct edges and catalog evidence.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Absolute or relative workspace path."),
					["node"] = RequiredStringSchema("Exact node ID, qualified name, or unambiguous lookup text."),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = hasDefaultWorkspace ? ["node"] : ["workspace", "node"],
				AdditionalProperties = false,
			});

	private static McpToolDefinition BuildIndexTool() =>
		new(
			IndexTool,
			"Index a workspace into a published code graph.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Workspace directory to index; defaults to the configured workspace or current directory."),
					["fts"] = BooleanSchema("Enable node lexical full-text index (default true)."),
					["retainCatalogUnits"] = BooleanSchema("Retain extracted catalog units for cataloging."),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = [],
				AdditionalProperties = false,
			});

	private static McpToolDefinition BuildExportTool(bool hasDefaultWorkspace) =>
		new(
			ExportTool,
			"Export nodes and edges from a published code graph, with optional node kind and relation filters.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Absolute or relative workspace path."),
					["nodeKinds"] = StringArraySchema("Optional node kind filters."),
					["relations"] = StringArraySchema("Optional edge relation filters."),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = hasDefaultWorkspace ? [] : ["workspace"],
				AdditionalProperties = false,
			});

	private static McpToolDefinition BuildCatalogStatusTool() =>
		new(
			CatalogStatusTool,
			"Show the latest capability catalog pass status for a workspace.",
			new McpJsonSchema
			{
				Type = "object",
				Properties = new Dictionary<string, McpJsonSchema>(StringComparer.Ordinal)
				{
					["workspace"] = OptionalWorkspaceSchema("Workspace path; defaults to the configured workspace or current directory."),
					["storage"] = StorageSchema(),
					["database"] = DatabaseSchema(),
					["db"] = DatabaseSchema(),
					["connectionString"] = ConnectionStringSchema(),
					["schema"] = SchemaNameSchema(),
				},
				Required = [],
				AdditionalProperties = false,
			});

	private static McpJsonSchema OptionalWorkspaceSchema(string description) =>
		new()
		{
			Type = "string",
			MinLength = 1,
			Description = description,
		};

	private static McpJsonSchema RequiredStringSchema(string description) =>
		new()
		{
			Type = "string",
			MinLength = 1,
			Description = description,
		};

	private static McpJsonSchema StorageSchema() =>
		new()
		{
			Type = "string",
			MinLength = 1,
			Description = "Optional storage provider (sqlite or postgres).",
		};

	private static McpJsonSchema DatabaseSchema() =>
		new()
		{
			Type = "string",
			MinLength = 1,
			Description = "Optional SQLite database path.",
		};

	private static McpJsonSchema ConnectionStringSchema() =>
		new()
		{
			Type = "string",
			MinLength = 1,
			Description = "Optional storage connection string.",
		};

	private static McpJsonSchema SchemaNameSchema() =>
		new()
		{
			Type = "string",
			MinLength = 1,
			Description = "Optional storage schema name.",
		};

	private static McpJsonSchema BooleanSchema(string description) =>
		new()
		{
			Type = "boolean",
			Description = description,
		};

	private static McpJsonSchema IntegerSchema(string description, int minimum) =>
		new()
		{
			Type = "integer",
			Minimum = minimum,
			Description = description,
		};

	private static McpJsonSchema StringArraySchema(string description) =>
		new()
		{
			Type = "array",
			Description = description,
			Items = new McpJsonSchema
			{
				Type = "string",
				MinLength = 1,
			},
		};
}
