using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Mcp.CodeMode;

namespace AgentLogbook.Cli.Tests.Mcp;

public class CodeModeSearchApiTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-search-api-").FullName, name);
		Directory.CreateDirectory(root);
		return root;
	}

	private static JsonNode Text(JsonNode result) => JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!;

	[Test]
	public async Task Search_api_with_no_filters_returns_compact_overview_of_all_namespaces_and_methods()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("overview"), ServeProcess.NewShipyardHome(), ["--code-mode"]);
		await mcp.InitializeAsync();

		var rawResult = await mcp.CallToolAsync("search_api", new JsonObject());
		var text = rawResult["content"]![0]!["text"]!.GetValue<string>();
		var payload = JsonNode.Parse(text)!;

		await Assert.That(rawResult["isError"]?.GetValue<bool>() ?? false).IsFalse();
		await Assert.That(payload["mode"]!.GetValue<string>()).IsEqualTo("overview");
		await Assert.That(Encoding.UTF8.GetByteCount(text)).IsLessThan(2048);

		var namespaces = payload["namespaces"]!.AsArray();
		await Assert.That(namespaces.Select(ns => ns!["namespace"]!.GetValue<string>()).ToArray())
			.IsEquivalentTo(["entities", "plans", "context", "relations", "instructions", "orchestration"]);

		var totalFromNamespaces = 0;
		foreach (var ns in namespaces)
		{
			var read = ns!["read"]!.AsArray();
			var write = ns["write"]!.AsArray();
			await Assert.That(ns["description"]!.GetValue<string>()).IsNotEmpty();
			await Assert.That(read.Count).IsGreaterThan(0);
			await Assert.That(write.Count).IsGreaterThan(0);
			totalFromNamespaces += read.Count + write.Count;
		}

		await Assert.That(payload["totalOperations"]!.GetValue<int>()).IsEqualTo(totalFromNamespaces);
		await Assert.That(totalFromNamespaces).IsEqualTo(CodeModeApiCatalog.Operations.Count);
	}

	[Test]
	public async Task Search_api_filters_accurately_by_namespace_mode_and_query()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("filters"), ServeProcess.NewShipyardHome(), ["--code-mode"]);
		await mcp.InitializeAsync();

		var plansAll = Text(await mcp.CallToolAsync("search_api", new JsonObject { ["namespace"] = "plans" }));
		var plansRead = Text(await mcp.CallToolAsync("search_api", new JsonObject { ["namespace"] = "plans", ["mode"] = "read" }));
		var plansWrite = Text(await mcp.CallToolAsync("search_api", new JsonObject { ["namespace"] = "plans", ["mode"] = "write" }));
		var tokenWrites = Text(await mcp.CallToolAsync("search_api", new JsonObject { ["query"] = "confirmationToken", ["mode"] = "write" }));
		var emptyQuery = Text(await mcp.CallToolAsync("search_api", new JsonObject { ["query"] = "nonexistent_operation_xyz" }));

		var plansAllOps = plansAll["operations"]!.AsArray();
		var plansReadOps = plansRead["operations"]!.AsArray();
		var plansWriteOps = plansWrite["operations"]!.AsArray();
		var tokenWriteOps = tokenWrites["operations"]!.AsArray();

		await Assert.That(plansAll["mode"]!.GetValue<string>()).IsEqualTo("detail");
		await Assert.That(plansAllOps.All(op => op!["namespace"]!.GetValue<string>() == "plans")).IsTrue();
		await Assert.That(plansReadOps.Count).IsGreaterThan(0);
		await Assert.That(plansWriteOps.Count).IsGreaterThan(0);
		await Assert.That(plansReadOps.All(op => op!["namespace"]!.GetValue<string>() == "plans" && op["mode"]!.GetValue<string>() == "read")).IsTrue();
		await Assert.That(plansWriteOps.All(op => op!["namespace"]!.GetValue<string>() == "plans" && op["mode"]!.GetValue<string>() == "write")).IsTrue();
		await Assert.That(plansReadOps.Count + plansWriteOps.Count).IsEqualTo(plansAllOps.Count);

		await Assert.That(tokenWriteOps.Select(op => op!["operation"]!.GetValue<string>()).ToArray())
			.IsEquivalentTo(["entities.delete", "entities.restore", "entities.bodyBackfill", "instructions.reset"]);

		await Assert.That(emptyQuery["count"]!.GetValue<int>()).IsEqualTo(0);
		await Assert.That(emptyQuery["operations"]!.AsArray()).IsEmpty();
		await Assert.That(emptyQuery["sharedTypes"]!.AsArray()).IsEmpty();

		var projectGroups = Text(await mcp.CallToolAsync("search_api", new JsonObject { ["query"] = "ProjectGroup" }));
		var projectGroupOps = projectGroups["operations"]!.AsArray();
		await Assert.That(projectGroupOps.Select(op => op!["operation"]!.GetValue<string>()).ToArray())
			.IsEquivalentTo([
				"entities.listProjectGroups",
				"entities.createProjectGroup",
				"entities.editProjectGroup",
				"entities.deleteProjectGroup",
				"entities.assignProjectGroup",
				"entities.unassignProjectGroup",
			]);
		await Assert.That(projectGroups["sharedTypes"]!.AsArray().Select(item => item!.GetValue<string>()).Any(t => t.Contains("interface ProjectGroupRecord"))).IsTrue();
	}

	[Test]
	public async Task Search_api_rejects_invalid_namespace_and_mode_filters()
	{
		await using var mcp = McpProcess.Start(NewWorkspace("invalid"), ServeProcess.NewShipyardHome(), ["--code-mode"]);
		await mcp.InitializeAsync();

		var badNamespace = await mcp.CallToolAsync("search_api", new JsonObject { ["namespace"] = "unknown" });
		var badMode = await mcp.CallToolAsync("search_api", new JsonObject { ["mode"] = "delete" });

		await Assert.That(badNamespace["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(badNamespace["content"]![0]!["text"]!.GetValue<string>()).Contains("namespace");
		await Assert.That(badMode["isError"]!.GetValue<bool>()).IsTrue();
		await Assert.That(badMode["content"]![0]!["text"]!.GetValue<string>()).Contains("mode");
	}

	[Test]
	public async Task Search_api_covers_all_classic_tools_and_returns_valid_TypeScript_declarations()
	{
		await using var classicMcp = McpProcess.Start(NewWorkspace("classic-tools"), ServeProcess.NewShipyardHome(), ["--no-code-mode"]);
		await classicMcp.InitializeAsync();
		var classicTools = (await classicMcp.RequestAsync("tools/list", new JsonObject()))["result"]!["tools"]!.AsArray()
			.Select(tool => tool!["name"]!.GetValue<string>())
			.ToArray();

		await using var codeMcp = McpProcess.Start(NewWorkspace("code-tools"), ServeProcess.NewShipyardHome(), ["--code-mode"]);
		await codeMcp.InitializeAsync();
		var detail = Text(await codeMcp.CallToolAsync("search_api", new JsonObject { ["mode"] = "all" }));
		var operations = detail["operations"]!.AsArray();
		var sharedTypes = detail["sharedTypes"]!.AsArray().Select(item => item!.GetValue<string>()).ToList();

		await Assert.That(detail["count"]!.GetValue<int>()).IsEqualTo(CodeModeApiCatalog.Operations.Count);
		await Assert.That(operations.Count).IsEqualTo(CodeModeApiCatalog.Operations.Count);

		// Every classic MCP tool must be represented by at least one logbook.* operation.
		var coveredClassicTools = CodeModeApiCatalog.Operations
			.Select(op => op.ClassicTool)
			.ToHashSet(StringComparer.Ordinal);
		foreach (var classicTool in classicTools)
		{
			await Assert.That(coveredClassicTools.Contains(classicTool)).IsTrue();
		}

		// Verify every operation's metadata and build a complete TypeScript declaration bundle to parse.
		var tsBuilder = new StringBuilder();
		foreach (var shared in sharedTypes)
		{
			tsBuilder.AppendLine(shared);
		}

		foreach (var op in operations)
		{
			var ns = op!["namespace"]!.GetValue<string>();
			var method = op["method"]!.GetValue<string>();
			var operation = op["operation"]!.GetValue<string>();
			var mode = op["mode"]!.GetValue<string>();
			var summary = op["summary"]!.GetValue<string>();
			var signature = op["signature"]!.GetValue<string>();
			var inputType = op["inputType"]?.GetValue<string>();
			var outputType = op["outputType"]!.GetValue<string>();

			await Assert.That(operation).IsEqualTo($"{ns}.{method}");
			await Assert.That(mode is "read" or "write").IsTrue();
			await Assert.That(summary).IsNotEmpty();
			await Assert.That(signature).StartsWith($"logbook.{ns}.{method}(");
			await Assert.That(signature).Contains("): Promise<");
			await Assert.That(outputType).IsNotEmpty();

			if (inputType is not null)
			{
				tsBuilder.AppendLine(inputType);
			}

			tsBuilder.AppendLine(outputType);
		}

		// Parse the assembled TypeScript declarations using Bun's TypeScript transpiler when bun is available.
		if (CodeModeRuntimeResolver.TryResolve(null, out var runtime) && runtime.Kind == CodeModeRuntimeKind.Bun)
		{
			var startInfo = new ProcessStartInfo(runtime.ExecutablePath)
			{
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
			};
			startInfo.ArgumentList.Add("-e");
			startInfo.ArgumentList.Add("""
				const source = await new Response(Bun.stdin.stream()).text();
				const transpiler = new Bun.Transpiler({ loader: "ts" });
				transpiler.transformSync(source);
				""");
			using var process = Process.Start(startInfo)!;
			await process.StandardInput.WriteAsync(tsBuilder.ToString());
			process.StandardInput.Close();
			var stderr = await process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync();

			await Assert.That(process.ExitCode).IsEqualTo(0);
			await Assert.That(stderr).IsEqualTo(string.Empty);
		}
	}
}
