using System.Text;
using System.Text.Json;
using AgentWayfinder.Cli.Mcp;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Mcp;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;

namespace AgentWayfinder.Tests.Mcp;

public sealed class McpServerTests
{
	private static readonly string[] ExportNodeKinds = ["typescript:function"];
	private static readonly string[] ExportRelations = ["typescript:calls"];
	[Test]
	public async Task ProtocolHandshake_InitializeNotificationPingAndListTools_MatchesContract()
	{
		var inputLines = string.Join(
			'\n',
			"""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"test-client","version":"1.0.0"}}}""",
			"""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{}}""",
			"""{"jsonrpc":"2.0","method":"notifications/initialized"}""",
			"""{"jsonrpc":"2.0","id":"ping-1","method":"ping"}""",
			"""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");

		using var input = new StringReader(inputLines);
		using var output = new StringWriter();
		using var server = new McpServer(input, output);

		await server.RunAsync();

		var responses = ParseResponseLines(output.ToString());
		// notifications/initialized must emit no response, so 4 responses total.
		await Assert.That(responses.Count).IsEqualTo(4);

		using (var init1 = responses[0])
		{
			var root = init1.RootElement;
			await Assert.That(root.GetProperty("jsonrpc").GetString()).IsEqualTo("2.0");
			await Assert.That(root.GetProperty("id").GetInt32()).IsEqualTo(1);
			var result = root.GetProperty("result");
			await Assert.That(result.GetProperty("protocolVersion").GetString()).IsEqualTo("2025-03-26");
			await Assert.That(result.GetProperty("capabilities").GetProperty("tools").ValueKind).IsEqualTo(JsonValueKind.Object);
			await Assert.That(result.GetProperty("serverInfo").GetProperty("name").GetString()).IsEqualTo("agent-wayfinder");
			await Assert.That(result.GetProperty("serverInfo").GetProperty("version").GetString()).IsEqualTo("0.1.0");
		}

		using (var init2 = responses[1])
		{
			var result = init2.RootElement.GetProperty("result");
			await Assert.That(result.GetProperty("protocolVersion").GetString()).IsEqualTo("2024-11-05");
		}

		using (var ping = responses[2])
		{
			await Assert.That(ping.RootElement.GetProperty("id").GetString()).IsEqualTo("ping-1");
			await Assert.That(ping.RootElement.GetProperty("result").ValueKind).IsEqualTo(JsonValueKind.Object);
			await Assert.That(ping.RootElement.GetProperty("result").EnumerateObject().Any()).IsFalse();
		}

		using (var list = responses[3])
		{
			await Assert.That(list.RootElement.GetProperty("id").GetInt32()).IsEqualTo(3);
			var tools = list.RootElement.GetProperty("result").GetProperty("tools");
			var toolNames = new List<string>();
			foreach (var tool in tools.EnumerateArray())
			{
				var name = tool.GetProperty("name").GetString()!;
				toolNames.Add(name);
				await Assert.That(tool.GetProperty("description").GetString()).IsNotEmpty();
				var schema = tool.GetProperty("inputSchema");
				await Assert.That(schema.GetProperty("type").GetString()).IsEqualTo("object");
				await Assert.That(schema.GetProperty("properties").ValueKind).IsEqualTo(JsonValueKind.Object);
				await Assert.That(schema.GetProperty("additionalProperties").GetBoolean()).IsFalse();
			}

			toolNames.Sort(StringComparer.Ordinal);
			string[] expected = ["ask", "catalog_status", "export", "index", "inspect", "path", "query"];
			await Assert.That(toolNames.ToArray()).IsEquivalentTo(expected);
		}
	}

	[Test]
	public async Task EndToEndTools_IndexQueryPathInspectAskExportAndCatalogStatus_WorkOverStdioStreams()
	{
		using var fixture = await CreateWorkspaceFixtureAsync();
		var stubPlanner = new StubPlannerProvider(
			"""MATCH (node {name: "validateAccessToken"}) RETURN node LIMIT 10""");

		var options = new McpServerOptions
		{
			StorageProviders = StorageProviderRegistry.Create(new SqliteStorageProvider()),
			PlannerProviderFactory = (_, _, _, _) => stubPlanner,
		};

		// Use Stream constructor to validate UTF-8 stream transport too.
		using var inputStream = new MemoryStream(Encoding.UTF8.GetBytes(
			BuildToolCall(1, "index", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath }) + "\n" +
			BuildToolCall(2, "query", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, query = """MATCH (node {name: "validateAccessToken"}) RETURN node LIMIT 10""", diagnostics = true }) + "\n" +
			BuildToolCall(3, "query", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath, query = """SEARCH LEXICAL "validateAccessToken" AS n MATCH (n) RETURN n LIMIT 10""" }) + "\n" +
			BuildToolCall(4, "path", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, source = "src/auth.ts::handleLogin", target = "src/token.ts::validateAccessToken" }) + "\n" +
			BuildToolCall(5, "path", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, source = "src/token.ts::validateAccessToken", target = "src/auth.ts::handleLogin" }) + "\n" +
			BuildToolCall(6, "path", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, source = "src/token.ts::validateAccessToken", target = "src/auth.ts::handleLogin", undirected = true }) + "\n" +
			BuildToolCall(7, "inspect", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, node = "src/token.ts::validateAccessToken" }) + "\n" +
			BuildToolCall(8, "explain", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, node = "src/token.ts::validateAccessToken" }) + "\n" +
			BuildToolCall(9, "ask", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, question = "Which function validates access tokens?", diagnostics = true }) + "\n" +
			BuildToolCall(10, "export", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath }) + "\n" +
			BuildToolCall(11, "export", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath, nodeKinds = ExportNodeKinds, relations = ExportRelations }) + "\n" +
			BuildToolCall(12, "catalog_status", new { workspace = fixture.WorkspaceRoot, database = fixture.DatabasePath }) + "\n"));
		using var outputStream = new MemoryStream();
		using var server = new McpServer(inputStream, outputStream, options);

		await server.RunAsync();

		var responses = ParseResponseLines(Encoding.UTF8.GetString(outputStream.ToArray()));
		await Assert.That(responses.Count).IsEqualTo(12);

		// 1. index
		string tokenNodeId;
		using (var doc = responses[0])
		{
			var toolResult = AssertToolSuccess(doc);
			var structured = toolResult.GetProperty("structuredContent");
			await Assert.That(structured.GetProperty("graphVersion").GetUInt64()).IsGreaterThan(0UL);
			var payload = structured.GetProperty("result");
			await Assert.That(payload.GetProperty("nodes").GetInt32()).IsGreaterThan(0);
			await Assert.That(payload.GetProperty("edges").GetInt32()).IsGreaterThan(0);
		}

		// 2. query (MATCH + diagnostics)
		using (var doc = responses[1])
		{
			var structured = AssertToolSuccess(doc).GetProperty("structuredContent");
			var payload = structured.GetProperty("result");
			var nodes = payload.GetProperty("graph").GetProperty("nodes");
			await Assert.That(nodes.GetArrayLength()).IsEqualTo(1);
			await Assert.That(nodes[0].GetProperty("label").GetString()).IsEqualTo("validateAccessToken");
			tokenNodeId = nodes[0].GetProperty("id").GetString()!;
			await Assert.That(payload.GetProperty("evidence").GetArrayLength()).IsEqualTo(1);
			await Assert.That(payload.GetProperty("diagnostics").GetProperty("sql").GetString()).IsNotEmpty();
		}

		// 3. query (SEARCH LEXICAL)
		using (var doc = responses[2])
		{
			var structured = AssertToolSuccess(doc).GetProperty("structuredContent");
			var nodes = structured.GetProperty("result").GetProperty("graph").GetProperty("nodes");
			await Assert.That(nodes.GetArrayLength()).IsGreaterThanOrEqualTo(1);
		}

		// 4. path (directed)
		using (var doc = responses[3])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("nodes").GetArrayLength()).IsEqualTo(2);
			await Assert.That(payload.GetProperty("edges").GetArrayLength()).IsEqualTo(1);
			await Assert.That(payload.GetProperty("usedUndirectedFallback").GetBoolean()).IsFalse();
		}

		// 5. path (reverse without undirected -> empty)
		using (var doc = responses[4])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("nodes").GetArrayLength()).IsEqualTo(0);
			await Assert.That(payload.GetProperty("undirectedFallbackAttempted").GetBoolean()).IsFalse();
		}

		// 6. path (reverse with undirected -> found)
		using (var doc = responses[5])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("nodes").GetArrayLength()).IsEqualTo(2);
			await Assert.That(payload.GetProperty("usedUndirectedFallback").GetBoolean()).IsTrue();
			await Assert.That(payload.GetProperty("undirectedFallbackAttempted").GetBoolean()).IsTrue();
		}

		// 7. inspect
		using (var doc = responses[6])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			var explanation = payload.GetProperty("explanation");
			await Assert.That(explanation.GetProperty("node").GetProperty("id").GetString()).IsEqualTo(tokenNodeId);
			await Assert.That(explanation.GetProperty("supportingFacts").GetProperty("edges").GetArrayLength()).IsGreaterThan(0);
		}

		// 8. explain alias
		using (var doc = responses[7])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("explanation").GetProperty("node").GetProperty("id").GetString()).IsEqualTo(tokenNodeId);
		}

		// 9. ask (with custom planner + diagnostics)
		using (var doc = responses[8])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(stubPlanner.Calls).IsEqualTo(1);
			await Assert.That(payload.GetProperty("selectedSource").GetString() ?? string.Empty).Contains("validateAccessToken");
			await Assert.That(payload.GetProperty("confidence").GetDouble()).IsGreaterThan(0.0);
			await Assert.That(payload.GetProperty("evidence").GetArrayLength()).IsGreaterThan(0);
			await Assert.That(payload.GetProperty("diagnostics").GetProperty("sql").GetString()).IsNotEmpty();
		}

		// 10. export (unfiltered)
		int unfilteredNodeCount;
		using (var doc = responses[9])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			unfilteredNodeCount = payload.GetProperty("nodes").GetArrayLength();
			await Assert.That(unfilteredNodeCount).IsGreaterThan(2);
			await Assert.That(payload.GetProperty("edges").GetArrayLength()).IsGreaterThan(0);
		}

		// 11. export (filtered by nodeKinds + relations)
		using (var doc = responses[10])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			var filteredNodes = payload.GetProperty("nodes");
			await Assert.That(filteredNodes.GetArrayLength()).IsLessThan(unfilteredNodeCount);
			await Assert.That(filteredNodes.GetArrayLength()).IsGreaterThan(0);
			foreach (var node in filteredNodes.EnumerateArray())
			{
				await Assert.That(node.GetProperty("kind").GetString()).IsEqualTo("typescript:function");
			}
			foreach (var edge in payload.GetProperty("edges").EnumerateArray())
			{
				await Assert.That(edge.GetProperty("relation").GetString()).IsEqualTo("typescript:calls");
			}
		}

		// 12. catalog_status (not started)
		using (var doc = responses[11])
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("state").GetString()).IsEqualTo("not_started");
		}

		// Seed a catalog entry + catalog task and verify inspect catalogEvidence & catalog_status
		using (var store = SqliteContributionSessionStore.Open(fixture.DatabasePath))
		{
			var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(fixture.WorkspaceRoot), CancellationToken.None);
			var catalogStore = new SqliteCatalogStore(store);
			await catalogStore.WriteCatalogAsync(
				snapshot,
				new CatalogWriteRequest([
					new CatalogEntry
					{
						NodeId = tokenNodeId,
						Name = "validateAccessToken",
						InputFingerprint = "fp-1",
						DeterministicSynopsis = "Validates non-empty access tokens.",
					},
				]),
				CancellationToken.None);
			await catalogStore.WriteCatalogTaskAsync(
				new CatalogTask
				{
					Workspace = fixture.WorkspaceRoot,
					GraphVersion = snapshot.Version,
					State = CatalogTaskState.Complete,
					ProcessId = 4242,
					StartedAt = DateTimeOffset.UtcNow.AddSeconds(-2),
					FinishedAt = DateTimeOffset.UtcNow,
					CompletedUnits = 2,
					TotalUnits = 2,
					Stage = "embeddings",
				},
				CancellationToken.None);
		}

		using var verifyServer = new McpServer(
			TextReader.Null,
			TextWriter.Null,
			new McpServerOptions
			{
				DefaultWorkspace = fixture.WorkspaceRoot,
				DefaultDatabasePath = fixture.DatabasePath,
				StorageProviders = StorageProviderRegistry.Create(new SqliteStorageProvider()),
			});

		// Verify DefaultWorkspace & DefaultDatabasePath allow omitting workspace and db!
		var inspectWithCatalogLine = await verifyServer.ProcessLineAsync(
			BuildToolCall(20, "inspect", new { node = "src/token.ts::validateAccessToken" }));
		using (var doc = JsonDocument.Parse(inspectWithCatalogLine!))
		{
			var catalogEvidence = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result").GetProperty("catalogEvidence");
			await Assert.That(catalogEvidence.GetArrayLength()).IsEqualTo(1);
			await Assert.That(catalogEvidence[0].GetProperty("generator").GetString()).IsEqualTo("deterministic");
			await Assert.That(catalogEvidence[0].GetProperty("synopsis").GetString()).IsEqualTo("Validates non-empty access tokens.");
		}

		var statusLine = await verifyServer.ProcessLineAsync(BuildToolCall(21, "catalog_status", new { }));
		using (var doc = JsonDocument.Parse(statusLine!))
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("state").GetString()).IsEqualTo(CatalogTaskState.Complete);
			await Assert.That(payload.GetProperty("completedUnits").GetInt32()).IsEqualTo(2);
			await Assert.That(payload.GetProperty("totalUnits").GetInt32()).IsEqualTo(2);
			await Assert.That(payload.GetProperty("stage").GetString()).IsEqualTo("embeddings");
		}

		// Verify ask works with default deterministic fallback (no custom planner configured).
		var fallbackAskLine = await verifyServer.ProcessLineAsync(
			BuildToolCall(22, "ask", new { question = "validateAccessToken" }));
		using (var doc = JsonDocument.Parse(fallbackAskLine!))
		{
			var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
			await Assert.That(payload.GetProperty("usedFallback").GetBoolean()).IsTrue();
			await Assert.That(payload.GetProperty("graph").GetProperty("nodes").GetArrayLength()).IsGreaterThan(0);
		}
	}

	[Test]
	public async Task ProtocolAndToolErrors_ReturnStructuredJsonRpcAndMcpErrorCodes()
	{
		using var fixture = await CreateWorkspaceFixtureAsync();
		using var server = new McpServer(
			TextReader.Null,
			TextWriter.Null,
			new McpServerOptions
			{
				StorageProviders = StorageProviderRegistry.Create(new SqliteStorageProvider()),
			});

		// Malformed JSON -> -32700
		var malformed = await server.ProcessLineAsync("{not-valid-json");
		using (var doc = JsonDocument.Parse(malformed!))
		{
			await Assert.That(doc.RootElement.GetProperty("id").ValueKind).IsEqualTo(JsonValueKind.Null);
			await Assert.That(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(McpErrorCodes.ParseError);
		}

		// Invalid JSON-RPC version -> -32600
		var badVersion = await server.ProcessLineAsync("""{"jsonrpc":"1.0","id":1,"method":"ping"}""");
		using (var doc = JsonDocument.Parse(badVersion!))
		{
			await Assert.That(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(McpErrorCodes.InvalidRequest);
		}

		// Unknown method -> -32601
		var unknownMethod = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":2,"method":"resources/list"}""");
		using (var doc = JsonDocument.Parse(unknownMethod!))
		{
			await Assert.That(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(McpErrorCodes.MethodNotFound);
		}

		// Unknown tool -> -32602
		var unknownTool = await server.ProcessLineAsync(BuildToolCall(3, "nonexistent_tool", new { }));
		using (var doc = JsonDocument.Parse(unknownTool!))
		{
			await Assert.That(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(McpErrorCodes.InvalidParams);
			await Assert.That(doc.RootElement.GetProperty("error").GetProperty("message").GetString() ?? string.Empty).Contains("nonexistent_tool");
		}

		// Missing required arguments -> MCP tool error invalid_argument
		var missingQuery = await server.ProcessLineAsync(
			BuildToolCall(4, "query", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath }));
		using (var doc = JsonDocument.Parse(missingQuery!))
		{
			var errorCode = AssertToolError(doc);
			await Assert.That(errorCode).IsEqualTo(McpErrorCodes.InvalidArgument);
		}

		var missingQuestion = await server.ProcessLineAsync(
			BuildToolCall(5, "ask", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath }));
		using (var doc = JsonDocument.Parse(missingQuestion!))
		{
			await Assert.That(AssertToolError(doc)).IsEqualTo(McpErrorCodes.InvalidArgument);
		}

		var missingPathWorkspace = await server.ProcessLineAsync(
			BuildToolCall(6, "path", new { source = "a", target = "b" }));
		using (var doc = JsonDocument.Parse(missingPathWorkspace!))
		{
			await Assert.That(AssertToolError(doc)).IsEqualTo(McpErrorCodes.InvalidArgument);
		}

		// Missing snapshot (unindexed workspace) -> index_unavailable
		var unindexedQuery = await server.ProcessLineAsync(
			BuildToolCall(7, "query", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath, query = "MATCH (n) RETURN n LIMIT 5" }));
		using (var doc = JsonDocument.Parse(unindexedQuery!))
		{
			await Assert.That(AssertToolError(doc)).IsEqualTo(McpErrorCodes.IndexUnavailable);
		}

		// Index workspace, then test invalid query syntax & node_not_found
		var indexResponse = await server.ProcessLineAsync(
			BuildToolCall(8, "index", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath }));
		using (var doc = JsonDocument.Parse(indexResponse!))
		{
			AssertToolSuccess(doc);
		}

		var badSyntax = await server.ProcessLineAsync(
			BuildToolCall(9, "query", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath, query = "SELECT * FROM nodes" }));
		using (var doc = JsonDocument.Parse(badSyntax!))
		{
			await Assert.That(AssertToolError(doc)).IsEqualTo(McpErrorCodes.InvalidArgument);
		}

		var unknownKind = await server.ProcessLineAsync(
			BuildToolCall(10, "query", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath, query = "MATCH (n:unknown_kind) RETURN n LIMIT 5" }));
		using (var doc = JsonDocument.Parse(unknownKind!))
		{
			await Assert.That(AssertToolError(doc)).IsEqualTo(McpErrorCodes.InvalidArgument);
		}

		var missingNode = await server.ProcessLineAsync(
			BuildToolCall(11, "inspect", new { workspace = fixture.WorkspaceRoot, db = fixture.DatabasePath, node = "doesNotExistSymbol" }));
		using (var doc = JsonDocument.Parse(missingNode!))
		{
			await Assert.That(AssertToolError(doc)).IsEqualTo(McpErrorCodes.NodeNotFound);
		}
	}

	[Test]
	public async Task McpCommand_BuildsWithWorkspaceAndDbOptions()
	{
		var command = McpCommand.Build();

		await Assert.That(command.Name).IsEqualTo("mcp");
		var optionNames = command.Options.Select(static option => option.Name).ToArray();
		await Assert.That(optionNames).Contains("--workspace");
		await Assert.That(optionNames).Contains("--db");
	}

	private static JsonElement AssertToolSuccess(JsonDocument doc)
	{
		var root = doc.RootElement;
		if (root.TryGetProperty("error", out var rpcError))
		{
			throw new InvalidOperationException($"Unexpected JSON-RPC error: {rpcError.GetRawText()}");
		}
		var result = root.GetProperty("result");
		if (result.GetProperty("isError").GetBoolean())
		{
			throw new InvalidOperationException($"Unexpected MCP tool error: {result.GetRawText()}");
		}
		return result;
	}

	private static string AssertToolError(JsonDocument doc)
	{
		var root = doc.RootElement;
		if (root.TryGetProperty("error", out var rpcError))
		{
			throw new InvalidOperationException($"Expected MCP tool error, got JSON-RPC error: {rpcError.GetRawText()}");
		}
		var result = root.GetProperty("result");
		if (!result.GetProperty("isError").GetBoolean())
		{
			throw new InvalidOperationException($"Expected isError=true, got: {result.GetRawText()}");
		}
		var code = result.GetProperty("structuredContent").GetProperty("code").GetString();
		var textPayload = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
		using (textPayload)
		{
			var textCode = textPayload.RootElement.GetProperty("code").GetString();
			if (!string.Equals(code, textCode, StringComparison.Ordinal))
			{
				throw new InvalidOperationException($"Mismatched error codes: structured={code}, text={textCode}");
			}
		}
		return code!;
	}

	private static readonly char[] LineSeparators = ['\r', '\n'];

	private static List<JsonDocument> ParseResponseLines(string output)
	{
		var lines = output.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries);
		var docs = new List<JsonDocument>(lines.Length);
		for (var i = 0; i < lines.Length; i++)
		{
			docs.Add(JsonDocument.Parse(lines[i]));
		}
		return docs;
	}

	private static string BuildToolCall(int id, string name, object arguments)
	{
		var argsJson = JsonSerializer.Serialize(arguments);
		return string.Concat(
			"{\"jsonrpc\":\"2.0\",\"id\":",
			id.ToString(System.Globalization.CultureInfo.InvariantCulture),
			",\"method\":\"tools/call\",\"params\":{\"name\":\"",
			name,
			"\",\"arguments\":",
			argsJson,
			"}}");
	}

	private static async Task<WorkspaceFixture> CreateWorkspaceFixtureAsync()
	{
		var root = Path.Combine(AppContext.BaseDirectory, ".test-workspaces", $"mcp-{Guid.NewGuid():N}");
		var workspace = Path.Combine(root, "ws");
		var dbPath = Path.Combine(root, "state", "wayfinder.db");
		Directory.CreateDirectory(Path.Combine(workspace, "src"));

		await File.WriteAllTextAsync(
			Path.Combine(workspace, "package.json"),
			"""{"name":"mcp-fixture","type":"module"}""");
		await File.WriteAllTextAsync(
			Path.Combine(workspace, "src", "token.ts"),
			"""
			export function validateAccessToken(token: string): boolean {
				return token.length > 0;
			}
			""");
		await File.WriteAllTextAsync(
			Path.Combine(workspace, "src", "auth.ts"),
			"""
			import { validateAccessToken } from './token';
			export function handleLogin(token: string): boolean {
				return validateAccessToken(token);
			}
			""");

		return new WorkspaceFixture(root, workspace, dbPath);
	}

	private sealed class WorkspaceFixture(string root, string workspaceRoot, string databasePath) : IDisposable
	{
		public string WorkspaceRoot { get; } = workspaceRoot;

		public string DatabasePath { get; } = databasePath;

		public void Dispose()
		{
			if (Directory.Exists(root))
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}

	private sealed class StubPlannerProvider(string query) : IPlannerProvider
	{
		public int Calls { get; private set; }

		public string Name => "stub";

		public ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken)
		{
			Calls++;
			return ValueTask.FromResult(new PlanResult
			{
				Provider = Name,
				Model = "stub-1",
				Queries = [query],
				SearchTerms = ["validateAccessToken"],
				Rationale = "Direct token validation lookup",
			});
		}
	}
}
