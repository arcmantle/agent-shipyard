using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Core.Mcp;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using AgentWayfinder.Storage.Postgres.Tests.Infrastructure;

namespace AgentWayfinder.Storage.Postgres.Tests.Cli;

public sealed class PostgresCliAndMcpTests
{
	private static readonly string[] ExportNodeKinds = ["typescript:function"];

	[Test]
	public async Task Cli_IndexExportRollbackPruneAndPlannerMetrics_WorkAgainstPostgres()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schema = PostgresContainerFixture.CreateSchemaName("cli_ver");
		using var workspace = new TempWorkspace();
		workspace.SeedTypeScriptAndCSharpSample();

		try
		{
			// 1. Index v1
			var indexV1 = await RunCliAsync(
				[
					"index",
					workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(indexV1, "index v1");
			using (var doc = JsonDocument.Parse(indexV1.Stdout))
			{
				await Assert.That(doc.RootElement.GetProperty("graphVersion").GetUInt64()).IsEqualTo(1UL);
				var result = doc.RootElement.GetProperty("result");
				await Assert.That(result.GetProperty("nodeCount").GetInt32()).IsGreaterThan(0);
				await Assert.That(result.GetProperty("edgeCount").GetInt32()).IsGreaterThan(0);
			}

			// 2. Index v2 and v3 to exercise export, rollback, and prune
			workspace.WriteFile(
				"src/extra.ts",
				"""
				export function extraHelper(): string {
					return "v2";
				}
				""");
			var indexV2 = await RunCliAsync(
				[
					"index",
					workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(indexV2, "index v2");
			using (var doc = JsonDocument.Parse(indexV2.Stdout))
			{
				await Assert.That(doc.RootElement.GetProperty("graphVersion").GetUInt64()).IsEqualTo(2UL);
			}

			workspace.WriteFile(
				"src/extra.ts",
				"""
				export function extraHelper(): string {
					return "v3";
				}
				""");
			var indexV3 = await RunCliAsync(
				[
					"index",
					workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(indexV3, "index v3");
			using (var doc = JsonDocument.Parse(indexV3.Stdout))
			{
				await Assert.That(doc.RootElement.GetProperty("graphVersion").GetUInt64()).IsEqualTo(3UL);
			}

			// 3. export
			var exportResult = await RunCliAsync(
				[
					"export",
					workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--kind", "typescript:function",
					"--format", "json",
				]);
			await AssertExitZeroAsync(exportResult, "export");
			using (var doc = JsonDocument.Parse(exportResult.Stdout))
			{
				var nodes = doc.RootElement.GetProperty("result").GetProperty("nodes");
				await Assert.That(nodes.GetArrayLength()).IsEqualTo(3);
				foreach (var node in nodes.EnumerateArray())
				{
					await Assert.That(node.GetProperty("kind").GetString()).IsEqualTo("typescript:function");
				}
			}

			// 4. rollback to version 2
			var rollbackResult = await RunCliAsync(
				[
					"rollback",
					workspace.Root,
					"--version", "2",
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(rollbackResult, "rollback");
			using (var doc = JsonDocument.Parse(rollbackResult.Stdout))
			{
				await Assert.That(doc.RootElement.GetProperty("graphVersion").GetUInt64()).IsEqualTo(2UL);
				var result = doc.RootElement.GetProperty("result");
				await Assert.That(result.GetProperty("targetVersion").GetUInt64()).IsEqualTo(2UL);
				await Assert.That(result.GetProperty("graphVersion").GetUInt64()).IsEqualTo(2UL);
			}

			// 5. prune versions before 2
			var pruneResult = await RunCliAsync(
				[
					"prune",
					workspace.Root,
					"--before-version", "2",
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(pruneResult, "prune");
			using (var doc = JsonDocument.Parse(pruneResult.Stdout))
			{
				var result = doc.RootElement.GetProperty("result");
				await Assert.That(result.GetProperty("beforeVersion").GetUInt64()).IsEqualTo(2UL);
				await Assert.That(result.GetProperty("prunedVersions").GetInt32()).IsEqualTo(1);
			}

			// 6. planner-metrics (seed one Copilot metric and verify CLI reads it from PostgreSQL)
			var metricDay = new DateTimeOffset(2026, 6, 15, 11, 0, 0, TimeSpan.Zero);
			await using (var bundle = PostgresContainerFixture.OpenBundle(connectionString, schema, dropSchemaOnDispose: false))
			{
				await bundle.PlannerMetrics.RecordCopilotPlannerMetricAsync(
					new CopilotPlannerMetric
					{
						RecordedAt = metricDay,
						Model = "gpt-5.6-luna",
						ActualModel = "gpt-5.6-luna",
						MaxAiCredits = 30,
						Outcome = CopilotPlannerOutcome.Success,
						Duration = TimeSpan.FromMilliseconds(220),
						PromptBytes = 320,
						ResponseBytes = 140,
						InputTokens = MetricValue.Exact(110),
						OutputTokens = MetricValue.Exact(45),
						PremiumRequestCredits = MetricValue.Exact(2),
					},
					CancellationToken.None);
			}

			var metricsResult = await RunCliAsync(
				[
					"planner-metrics",
					workspace.Root,
					"--day", metricDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
					"--provider", "copilot",
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(metricsResult, "planner-metrics");
			using (var doc = JsonDocument.Parse(metricsResult.Stdout))
			{
				var copilot = doc.RootElement.GetProperty("result").GetProperty("copilot");
				await Assert.That(copilot.GetProperty("metrics").GetArrayLength()).IsEqualTo(1);
				await Assert.That(copilot.GetProperty("total").GetProperty("requests").GetInt32()).IsEqualTo(1);
				await Assert.That(copilot.GetProperty("total").GetProperty("premiumRequestCredits").GetProperty("value").GetInt64())
					.IsEqualTo(2L);
			}
		}
		finally
		{
			await PostgresContainerFixture.DropSchemaBestEffortAsync(connectionString, schema);
		}
	}

	[Test]
	public async Task Cli_QueryPathAndExplain_WorkAgainstPostgres()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schema = PostgresContainerFixture.CreateSchemaName("cli_qpe");
		using var workspace = new TempWorkspace();
		workspace.SeedTypeScriptAndCSharpSample();

		try
		{
			var indexResult = await RunCliAsync(
				[
					"index",
					workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(indexResult, "index");

			// 1. query (MATCH and SEARCH LEXICAL)
			var queryMatch = await RunCliAsync(
				[
					"query",
					"""MATCH (node {name: "validateRequest"}) RETURN node LIMIT 10""",
					"--workspace", workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--diagnostics",
					"--format", "json",
				]);
			await AssertExitZeroAsync(queryMatch, "query MATCH");
			using (var doc = JsonDocument.Parse(queryMatch.Stdout))
			{
				await Assert.That(doc.RootElement.GetProperty("graphVersion").GetUInt64()).IsEqualTo(1UL);
				var result = doc.RootElement.GetProperty("result");
				await Assert.That(result.GetProperty("nodes").GetArrayLength()).IsEqualTo(1);
				await Assert.That(result.GetProperty("nodes")[0].GetProperty("label").GetString()).IsEqualTo("validateRequest");
				await Assert.That(result.GetProperty("diagnostics").GetProperty("sql").GetString()).IsNotEmpty();
			}

			var queryLexical = await RunCliAsync(
				[
					"query",
					"""SEARCH LEXICAL "GreetingService" AS node MATCH (node) RETURN node LIMIT 10""",
					"--workspace", workspace.Root,
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(queryLexical, "query SEARCH LEXICAL");
			using (var doc = JsonDocument.Parse(queryLexical.Stdout))
			{
				var nodes = doc.RootElement.GetProperty("result").GetProperty("nodes");
				await Assert.That(nodes.GetArrayLength()).IsGreaterThanOrEqualTo(1);
			}

			// 2. path
			var pathResult = await RunCliAsync(
				[
					"path",
					workspace.Root,
					"src/auth.ts::validateRequest",
					"src/token.ts::verifyToken",
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(pathResult, "path");
			using (var doc = JsonDocument.Parse(pathResult.Stdout))
			{
				var result = doc.RootElement.GetProperty("result");
				await Assert.That(result.GetProperty("nodes").GetArrayLength()).IsEqualTo(2);
				await Assert.That(result.GetProperty("edges").GetArrayLength()).IsEqualTo(1);
				await Assert.That(result.GetProperty("usedUndirectedFallback").GetBoolean()).IsFalse();
			}

			// 3. explain
			var explainResult = await RunCliAsync(
				[
					"explain",
					workspace.Root,
					"src/auth.ts::validateRequest",
					"--storage", "postgres",
					"--connection-string", connectionString,
					"--schema", schema,
					"--format", "json",
				]);
			await AssertExitZeroAsync(explainResult, "explain");
			using (var doc = JsonDocument.Parse(explainResult.Stdout))
			{
				var explanation = doc.RootElement.GetProperty("result").GetProperty("explanation");
				await Assert.That(explanation.GetProperty("node").GetProperty("qualifiedName").GetString())
					.IsEqualTo("src/auth.ts::validateRequest");
				await Assert.That(explanation.GetProperty("supportingFacts").GetProperty("edges").GetArrayLength())
					.IsGreaterThan(0);
			}
		}
		finally
		{
			await PostgresContainerFixture.DropSchemaBestEffortAsync(connectionString, schema);
		}
	}

	[Test]
	public async Task McpServer_EndToEndTools_WorkOverStdioAgainstPostgres()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schema = PostgresContainerFixture.CreateSchemaName("mcp_e2e");
		using var workspace = new TempWorkspace();
		workspace.SeedTypeScriptAndCSharpSample();

		try
		{
			var options = new McpServerOptions
			{
				StorageProviders = StorageProviderRegistry.Create(new PostgresStorageProvider()),
			};

			var requests = string.Join(
				'\n',
				BuildToolCall(
					1,
					"index",
					new
					{
						workspace = workspace.Root,
						storage = "postgres",
						connectionString,
						schema,
					}),
				BuildToolCall(
					2,
					"query",
					new
					{
						workspace = workspace.Root,
						storage = "postgres",
						connectionString,
						schema,
						query = """MATCH (node {name: "validateRequest"}) RETURN node LIMIT 10""",
						diagnostics = true,
					}),
				BuildToolCall(
					3,
					"inspect",
					new
					{
						workspace = workspace.Root,
						storage = "postgres",
						connectionString,
						schema,
						node = "src/token.ts::verifyToken",
					}),
				BuildToolCall(
					4,
					"export",
					new
					{
						workspace = workspace.Root,
						storage = "postgres",
						connectionString,
						schema,
						nodeKinds = ExportNodeKinds,
					}),
				BuildToolCall(
					5,
					"catalog_status",
					new
					{
						workspace = workspace.Root,
						storage = "postgres",
						connectionString,
						schema,
					})) + "\n";

			using var inputStream = new MemoryStream(Encoding.UTF8.GetBytes(requests));
			using var outputStream = new MemoryStream();
			using var server = new McpServer(inputStream, outputStream, options);

			await server.RunAsync();

			var responses = ParseResponseLines(Encoding.UTF8.GetString(outputStream.ToArray()));
			await Assert.That(responses.Count).IsEqualTo(5);

			// 1. index
			using (var doc = responses[0])
			{
				var structured = AssertToolSuccess(doc).GetProperty("structuredContent");
				await Assert.That(structured.GetProperty("graphVersion").GetUInt64()).IsEqualTo(1UL);
				var payload = structured.GetProperty("result");
				await Assert.That(payload.GetProperty("nodes").GetInt32()).IsGreaterThan(0);
				await Assert.That(payload.GetProperty("edges").GetInt32()).IsGreaterThan(0);
			}

			// 2. query
			using (var doc = responses[1])
			{
				var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
				var nodes = payload.GetProperty("graph").GetProperty("nodes");
				await Assert.That(nodes.GetArrayLength()).IsEqualTo(1);
				await Assert.That(nodes[0].GetProperty("label").GetString()).IsEqualTo("validateRequest");
				await Assert.That(payload.GetProperty("diagnostics").GetProperty("sql").GetString()).IsNotEmpty();
			}

			// 3. inspect
			using (var doc = responses[2])
			{
				var explanation = AssertToolSuccess(doc)
					.GetProperty("structuredContent")
					.GetProperty("result")
					.GetProperty("explanation");
				await Assert.That(explanation.GetProperty("node").GetProperty("qualifiedName").GetString())
					.IsEqualTo("src/token.ts::verifyToken");
				await Assert.That(explanation.GetProperty("supportingFacts").GetProperty("edges").GetArrayLength())
					.IsGreaterThan(0);
			}

			// 4. export
			using (var doc = responses[3])
			{
				var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
				var nodes = payload.GetProperty("nodes");
				await Assert.That(nodes.GetArrayLength()).IsEqualTo(2);
				foreach (var node in nodes.EnumerateArray())
				{
					await Assert.That(node.GetProperty("kind").GetString()).IsEqualTo("typescript:function");
				}
			}

			// 5. catalog_status
			using (var doc = responses[4])
			{
				var payload = AssertToolSuccess(doc).GetProperty("structuredContent").GetProperty("result");
				await Assert.That(payload.GetProperty("state").GetString()).IsEqualTo("not_started");
			}
		}
		finally
		{
			await PostgresContainerFixture.DropSchemaBestEffortAsync(connectionString, schema);
		}
	}

	private static async Task AssertExitZeroAsync(CliProcessResult result, string commandLabel)
	{
		if (result.ExitCode != 0)
		{
			throw new InvalidOperationException(
				$"CLI command \"{commandLabel}\" exited with code {result.ExitCode}. Stderr: {result.Stderr.Trim()}");
		}

		await Assert.That(result.ExitCode).IsEqualTo(0);
	}

	private static async Task<CliProcessResult> RunCliAsync(string[] args, CancellationToken cancellationToken = default)
	{
		var cliAssemblyPath = Path.Combine(AppContext.BaseDirectory, "wayfinder.dll");
		var startInfo = new ProcessStartInfo
		{
			FileName = "dotnet",
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};

		startInfo.ArgumentList.Add(cliAssemblyPath);
		for (var i = 0; i < args.Length; i++)
		{
			startInfo.ArgumentList.Add(args[i]);
		}

		// Clear storage env vars in child process so CLI arguments are tested cleanly.
		startInfo.Environment.Remove("WAYFINDER_STORAGE_PROVIDER");
		startInfo.Environment.Remove("WAYFINDER_DATABASE_PATH");
		startInfo.Environment.Remove("WAYFINDER_POSTGRES_CONNECTION_STRING");
		startInfo.Environment.Remove("WAYFINDER_STORAGE_CONNECTION_STRING");
		startInfo.Environment.Remove("WAYFINDER_POSTGRES_SCHEMA");
		startInfo.Environment.Remove("WAYFINDER_STORAGE_SCHEMA");

		using var process = Process.Start(startInfo)
			?? throw new InvalidOperationException("Failed to start wayfinder CLI process.");

		var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
		var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
		await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

		var stdout = await stdoutTask.ConfigureAwait(false);
		var stderr = await stderrTask.ConfigureAwait(false);
		return new CliProcessResult(process.ExitCode, stdout, stderr);
	}

	private static string BuildToolCall(int id, string toolName, object arguments) =>
		JsonSerializer.Serialize(new
		{
			jsonrpc = "2.0",
			id,
			method = "tools/call",
			@params = new
			{
				name = toolName,
				arguments,
			},
		});

	private static List<JsonDocument> ParseResponseLines(string output)
	{
		var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		var results = new List<JsonDocument>(lines.Length);
		for (var i = 0; i < lines.Length; i++)
		{
			results.Add(JsonDocument.Parse(lines[i]));
		}
		return results;
	}

	private static JsonElement AssertToolSuccess(JsonDocument response)
	{
		var root = response.RootElement;
		if (root.TryGetProperty("error", out var error))
		{
			throw new InvalidOperationException($"Unexpected JSON-RPC error: {error}");
		}

		var result = root.GetProperty("result");
		if (result.TryGetProperty("isError", out var isError) && isError.GetBoolean())
		{
			throw new InvalidOperationException($"Unexpected MCP tool error: {result}");
		}

		return result;
	}

	private sealed record CliProcessResult(int ExitCode, string Stdout, string Stderr);

	private sealed class TempWorkspace : IDisposable
	{
		public TempWorkspace()
		{
			Root = Path.Combine(
				AppContext.BaseDirectory,
				"pg-cli-mcp-tests",
				Guid.NewGuid().ToString("N")[..10]);
			Directory.CreateDirectory(Root);
		}

		public string Root { get; }

		public void WriteFile(string relativePath, string content)
		{
			var fullPath = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
			var parent = Path.GetDirectoryName(fullPath);
			if (!string.IsNullOrEmpty(parent))
			{
				Directory.CreateDirectory(parent);
			}
			File.WriteAllText(fullPath, content);
		}

		public void SeedTypeScriptAndCSharpSample()
		{
			WriteFile("package.json", """{"name":"pg-e2e-sample","type":"module"}""");
			WriteFile(
				"src/auth.ts",
				"""
				import { verifyToken } from './token';

				export function validateRequest(rawToken: string): boolean {
					return verifyToken(rawToken);
				}
				""");
			WriteFile(
				"src/token.ts",
				"""
				export function verifyToken(token: string): boolean {
					return token.length > 0;
				}
				""");
			WriteFile(
				"dotnet/Sample.csproj",
				"""
				<Project Sdk="Microsoft.NET.Sdk">
				  <PropertyGroup>
				    <TargetFramework>net11.0</TargetFramework>
				  </PropertyGroup>
				</Project>
				""");
			WriteFile(
				"dotnet/GreetingService.cs",
				"""
				namespace Sample;

				public sealed class GreetingService
				{
					public string BuildGreeting(string name) => $"Hello, {name}";
				}
				""");
		}

		public void Dispose()
		{
			if (Directory.Exists(Root))
			{
				try
				{
					Directory.Delete(Root, recursive: true);
				}
				catch (IOException)
				{
					// Best-effort cleanup.
				}
			}
		}
	}
}
