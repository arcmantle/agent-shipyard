using System.Text.Json;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Daemon;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Planning;

namespace AgentWayfinder.Tests.Cli;

public sealed class CliCommandsIntegrationTests
{
	[Test]
	public async Task Index_And_Query_MatchAndLexical_RenderTextAndJson()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexText = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(indexText.ExitCode).IsEqualTo(0);
		await Assert.That(indexText.Stdout).Contains("Graph version: 1");
		await Assert.That(indexText.Stdout).Contains("Indexed");

		var indexJson = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(indexJson.ExitCode).IsEqualTo(0);
		var indexEnvelope = JsonSerializer.Deserialize(
			indexJson.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeIndexCommandOutput);
		await Assert.That(indexEnvelope).IsNotNull();
		await Assert.That(indexEnvelope!.GraphVersion).IsEqualTo(2UL);
		await Assert.That(indexEnvelope.Result.NodeCount).IsGreaterThan(0);

		var matchQuery = """MATCH (node {name: "validateRequest"}) RETURN node LIMIT 10""";
		var queryText = await CliTestHarness.InvokeAsync(
			["query", matchQuery, "--workspace", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(queryText.ExitCode).IsEqualTo(0);
		await Assert.That(queryText.Stdout).Contains("Graph version: 2");
		await Assert.That(queryText.Stdout).Contains("validateRequest");

		var lexicalQuery = """SEARCH LEXICAL "verifyToken" AS node MATCH (node) RETURN node LIMIT 10""";
		var queryJson = await CliTestHarness.InvokeAsync(
			["query", "--query", lexicalQuery, "--path", workspace.Root, "--database", workspace.DatabasePath, "--diagnostics", "--format", "json"]);
		await Assert.That(queryJson.ExitCode).IsEqualTo(0);
		var queryEnvelope = JsonSerializer.Deserialize(
			queryJson.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeQueryCommandOutput);
		await Assert.That(queryEnvelope).IsNotNull();
		await Assert.That(queryEnvelope!.Result.Nodes.Count).IsGreaterThan(0);
		await Assert.That(queryEnvelope.Result.Diagnostics).IsNotNull();
	}

	[Test]
	public async Task Query_SearchVector_WorksWithEmbeddingProvider_AndFailsWithoutProvider()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexResult = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(indexResult.ExitCode).IsEqualTo(0);

		using var embeddingHandler = new StubOllamaEmbeddingHandler();
		var catalogResult = await CliTestHarness.InvokeAsync(
			[
				"catalog",
				workspace.Root,
				"--database", workspace.DatabasePath,
				"--embedding-provider", "ollama",
				"--embedding-endpoint", "http://127.0.0.1:11434",
				"--embedding-model", "test-embed",
				"--format", "json",
			],
			embeddingHandler);
		await Assert.That(catalogResult.ExitCode).IsEqualTo(0);
		var catalogEnvelope = JsonSerializer.Deserialize(
			catalogResult.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeCatalogCommandOutput);
		await Assert.That(catalogEnvelope).IsNotNull();
		await Assert.That(catalogEnvelope!.Result.WrittenEmbeddings).IsGreaterThan(0);

		var vectorQuery = """SEARCH VECTOR "verify token" AS node MATCH (node) RETURN node LIMIT 5""";
		var noProviderResult = await CliTestHarness.InvokeAsync(
			["query", vectorQuery, "--workspace", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(noProviderResult.ExitCode).IsEqualTo(2);
		await Assert.That(noProviderResult.Stderr).Contains("error:");

		var vectorResult = await CliTestHarness.InvokeAsync(
			[
				"query",
				vectorQuery,
				"--workspace", workspace.Root,
				"--database", workspace.DatabasePath,
				"--embedding-provider", "ollama",
				"--embedding-endpoint", "http://127.0.0.1:11434",
				"--embedding-model", "test-embed",
				"--format", "json",
			],
			embeddingHandler);
		await Assert.That(vectorResult.ExitCode).IsEqualTo(0);
		var vectorEnvelope = JsonSerializer.Deserialize(
			vectorResult.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeQueryCommandOutput);
		await Assert.That(vectorEnvelope).IsNotNull();
		await Assert.That(vectorEnvelope!.Result.Nodes.Count).IsGreaterThan(0);
	}

	[Test]
	public async Task Ask_UsesDeterministicFallback_InTextAndJson()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexResult = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(indexResult.ExitCode).IsEqualTo(0);

		var askText = await CliTestHarness.InvokeAsync(
			["ask", "How does validateRequest call verifyToken?", "--path", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(askText.ExitCode).IsEqualTo(0);
		await Assert.That(askText.Stdout).Contains("Graph version: 1");
		await Assert.That(askText.Stdout).Contains("Provider: deterministic");
		await Assert.That(askText.Stdout).Contains("Confidence:");

		var askJson = await CliTestHarness.InvokeAsync(
			["ask", "What calls verifyToken?", "--workspace", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(askJson.ExitCode).IsEqualTo(0);
		var askEnvelope = JsonSerializer.Deserialize(
			askJson.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeAskCommandOutput);
		await Assert.That(askEnvelope).IsNotNull();
		await Assert.That(askEnvelope!.Result.Provider).IsEqualTo(DeterministicFallbackPlanner.ProviderName);
		await Assert.That(askEnvelope.Result.UsedFallback).IsTrue();
		await Assert.That(askEnvelope.Result.Nodes.Count).IsGreaterThan(0);
	}

	[Test]
	public async Task Explain_And_InspectAlias_RenderMetadataEdgesAndCatalogEvidence()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexResult = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(indexResult.ExitCode).IsEqualTo(0);

		var catalogResult = await CliTestHarness.InvokeAsync(
			["catalog", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(catalogResult.ExitCode).IsEqualTo(0);

		var explainText = await CliTestHarness.InvokeAsync(
			["explain", workspace.Root, "src/auth.ts::validateRequest", "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(explainText.ExitCode).IsEqualTo(0);
		await Assert.That(explainText.Stdout).Contains("Name: src/auth.ts::validateRequest");
		await Assert.That(explainText.Stdout).Contains("Direct edges:");
		await Assert.That(explainText.Stdout).Contains("Catalog evidence:");

		var inspectJson = await CliTestHarness.InvokeAsync(
			["inspect", workspace.Root, "src/token.ts::verifyToken", "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(inspectJson.ExitCode).IsEqualTo(0);
		var envelope = JsonSerializer.Deserialize(
			inspectJson.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeExplainCommandOutput);
		await Assert.That(envelope).IsNotNull();
		await Assert.That(envelope!.Result.Explanation).IsNotNull();
		await Assert.That(envelope.Result.Explanation!.Node.QualifiedName).IsEqualTo("src/token.ts::verifyToken");
		await Assert.That(envelope.Result.Explanation.SupportingFacts.Edges.Count).IsGreaterThan(0);
		await Assert.That(envelope.Result.CatalogEvidence.Count).IsGreaterThan(0);

		var missingText = await CliTestHarness.InvokeAsync(
			["explain", "NonExistentSymbolXYZ", "--workspace", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(missingText.ExitCode).IsEqualTo(0);
		await Assert.That(missingText.Stdout).Contains("No matching node.");
	}

	[Test]
	public async Task Path_FindsDirectedAndUndirectedPaths_InTextAndJson()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexResult = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(indexResult.ExitCode).IsEqualTo(0);

		var directedText = await CliTestHarness.InvokeAsync(
			[
				"path",
				workspace.Root,
				"src/auth.ts::validateRequest",
				"src/token.ts::verifyToken",
				"--database", workspace.DatabasePath,
				"--format", "text",
			]);
		await Assert.That(directedText.ExitCode).IsEqualTo(0);
		await Assert.That(directedText.Stdout).Contains("Path (1 hops):");
		await Assert.That(directedText.Stdout).Contains("src/auth.ts::validateRequest");
		await Assert.That(directedText.Stdout).Contains("src/token.ts::verifyToken");

		var reverseUndirectedJson = await CliTestHarness.InvokeAsync(
			[
				"path",
				workspace.Root,
				"src/token.ts::verifyToken",
				"src/auth.ts::validateRequest",
				"--undirected",
				"--max-depth", "4",
				"--max-nodes", "50",
				"--database", workspace.DatabasePath,
				"--format", "json",
			]);
		await Assert.That(reverseUndirectedJson.ExitCode).IsEqualTo(0);
		var envelope = JsonSerializer.Deserialize(
			reverseUndirectedJson.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopePathCommandOutput);
		await Assert.That(envelope).IsNotNull();
		await Assert.That(envelope!.Result.Nodes.Count).IsEqualTo(2);
		await Assert.That(envelope.Result.Edges.Count).IsEqualTo(1);
		await Assert.That(envelope.Result.UsedUndirectedFallback).IsTrue();
		await Assert.That(envelope.Result.UndirectedFallbackAttempted).IsTrue();
	}

	[Test]
	public async Task Export_StreamsFilteredAndFullGraph_ToStdoutAndFile()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexResult = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(indexResult.ExitCode).IsEqualTo(0);

		var textResult = await CliTestHarness.InvokeAsync(
			["export", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(textResult.ExitCode).IsEqualTo(0);
		await Assert.That(textResult.Stdout).Contains("Nodes:");
		await Assert.That(textResult.Stdout).Contains("Edges:");

		var outputFile = Path.Combine(workspace.Root, "exported", "graph.json");
		var jsonFileResult = await CliTestHarness.InvokeAsync(
			[
				"export",
				workspace.Root,
				"--database", workspace.DatabasePath,
				"--kind", "typescript:function",
				"--output", outputFile,
				"--format", "json",
			]);
		await Assert.That(jsonFileResult.ExitCode).IsEqualTo(0);
		await Assert.That(File.Exists(outputFile)).IsTrue();

		var fileContents = await File.ReadAllTextAsync(outputFile);
		var envelope = JsonSerializer.Deserialize(
			fileContents,
			CliJsonContext.Default.CliSnapshotEnvelopeExportCommandOutput);
		await Assert.That(envelope).IsNotNull();
		await Assert.That(envelope!.Result.Nodes.Count).IsEqualTo(2);
		await Assert.That(envelope.Result.Nodes.All(static n => n.Kind == "typescript:function")).IsTrue();
	}

	[Test]
	public async Task Rollback_And_Prune_ManagePublishedVersions_InTextAndJson()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var v1 = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(v1.ExitCode).IsEqualTo(0);

		workspace.WriteFile(
			"src/extra.ts",
			"""
			export function extraHelper(): string { return "v2"; }
			""");
		var v2 = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(v2.ExitCode).IsEqualTo(0);

		workspace.WriteFile(
			"src/extra.ts",
			"""
			export function extraHelper(): string { return "v3"; }
			""");
		var v3 = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(v3.ExitCode).IsEqualTo(0);

		var rollbackJson = await CliTestHarness.InvokeAsync(
			["rollback", workspace.Root, "--version", "2", "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(rollbackJson.ExitCode).IsEqualTo(0);
		var rollbackEnvelope = JsonSerializer.Deserialize(
			rollbackJson.Stdout,
			CliJsonContext.Default.CliSnapshotEnvelopeRollbackCommandOutput);
		await Assert.That(rollbackEnvelope).IsNotNull();
		await Assert.That(rollbackEnvelope!.Result.TargetVersion).IsEqualTo(2UL);
		await Assert.That(rollbackEnvelope.Result.GraphVersion).IsEqualTo(2UL);

		var rollbackText = await CliTestHarness.InvokeAsync(
			["rollback", workspace.Root, "--version", "1", "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(rollbackText.ExitCode).IsEqualTo(0);
		await Assert.That(rollbackText.Stdout).Contains("Rolled back");

		// Publish versions 2 and 3 again, then prune versions prior to 2 and 3.
		await Assert.That((await CliTestHarness.InvokeAsync(["index", workspace.Root, "--database", workspace.DatabasePath])).ExitCode).IsEqualTo(0);
		await Assert.That((await CliTestHarness.InvokeAsync(["index", workspace.Root, "--database", workspace.DatabasePath])).ExitCode).IsEqualTo(0);

		var pruneJson = await CliTestHarness.InvokeAsync(
			["prune", workspace.Root, "--before-version", "2", "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(pruneJson.ExitCode).IsEqualTo(0);
		var pruneEnvelope = JsonSerializer.Deserialize(
			pruneJson.Stdout,
			CliJsonContext.Default.CliResultEnvelopePruneCommandOutput);
		await Assert.That(pruneEnvelope).IsNotNull();
		await Assert.That(pruneEnvelope!.Result.BeforeVersion).IsEqualTo(2UL);
		await Assert.That(pruneEnvelope.Result.PrunedVersions).IsEqualTo(1);

		var pruneText = await CliTestHarness.InvokeAsync(
			["prune", workspace.Root, "--before-version", "3", "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(pruneText.ExitCode).IsEqualTo(0);
		await Assert.That(pruneText.Stdout).Contains("Pruned");

		var invalidRollback = await CliTestHarness.InvokeAsync(
			["rollback", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(invalidRollback.ExitCode).IsEqualTo(2);

		var invalidPrune = await CliTestHarness.InvokeAsync(
			["prune", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(invalidPrune.ExitCode).IsEqualTo(2);
	}

	[Test]
	public async Task Catalog_CatalogStatus_And_CatalogStop_WorkEndToEnd()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var indexResult = await CliTestHarness.InvokeAsync(
			["index", workspace.Root, "--database", workspace.DatabasePath]);
		await Assert.That(indexResult.ExitCode).IsEqualTo(0);

		var initialStatusJson = await CliTestHarness.InvokeAsync(
			["catalog-status", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(initialStatusJson.ExitCode).IsEqualTo(0);
		var initialEnvelope = JsonSerializer.Deserialize(
			initialStatusJson.Stdout,
			CliJsonContext.Default.CliResultEnvelopeCatalogStatusCommandOutput);
		await Assert.That(initialEnvelope).IsNotNull();
		await Assert.That(initialEnvelope!.Result.State).IsEqualTo("not_started");

		var catalogText = await CliTestHarness.InvokeAsync(
			["catalog", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(catalogText.ExitCode).IsEqualTo(0);
		await Assert.That(catalogText.Stdout).Contains("Catalog units:");
		await Assert.That(catalogText.Stdout).Contains("Retrieval methods: lexical");

		var completeStatusText = await CliTestHarness.InvokeAsync(
			["catalog-status", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(completeStatusText.ExitCode).IsEqualTo(0);
		await Assert.That(completeStatusText.Stdout).Contains("State: Complete");

		// Seed a running catalog task and verify catalog-stop marks it interrupted.
		using (var store = WayfinderRuntime.OpenSqliteStore(workspace.DatabasePath))
		{
			var catalogStore = new SqliteCatalogStore(store);
			await catalogStore.WriteCatalogTaskAsync(
				new CatalogTask
				{
					Workspace = workspace.Root,
					GraphVersion = 1,
					State = CatalogTaskState.Running,
					ProcessId = 0,
					StartedAt = DateTimeOffset.UtcNow,
					CompletedUnits = 1,
					TotalUnits = 2,
					Stage = "Running test pass",
				},
				CancellationToken.None);
		}

		var stopJson = await CliTestHarness.InvokeAsync(
			["catalog-stop", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(stopJson.ExitCode).IsEqualTo(0);
		var stopEnvelope = JsonSerializer.Deserialize(
			stopJson.Stdout,
			CliJsonContext.Default.CliResultEnvelopeCatalogStopCommandOutput);
		await Assert.That(stopEnvelope).IsNotNull();
		await Assert.That(stopEnvelope!.Result.State).IsEqualTo(CatalogTaskState.Interrupted);

		var afterStopText = await CliTestHarness.InvokeAsync(
			["catalog-status", workspace.Root, "--database", workspace.DatabasePath, "--format", "text"]);
		await Assert.That(afterStopText.ExitCode).IsEqualTo(0);
		await Assert.That(afterStopText.Stdout).Contains("State: Interrupted");
	}

	[Test]
	public async Task Indexer_Status_And_Stop_ReportStoppedAndRunningDaemonState()
	{
		using var workspace = new CliTestWorkspace();
		workspace.SeedTypeScriptSample();

		var stoppedText = await CliTestHarness.InvokeAsync(
			["indexer", "status", workspace.Root, "--format", "text"]);
		await Assert.That(stoppedText.ExitCode).IsEqualTo(0);
		await Assert.That(stoppedText.Stdout).Contains("State: stopped");
		await Assert.That(stoppedText.Stdout).Contains("Running: False");

		var stoppedJson = await CliTestHarness.InvokeAsync(
			["indexer", "status", workspace.Root, "--format", "json"]);
		await Assert.That(stoppedJson.ExitCode).IsEqualTo(0);
		var stoppedEnvelope = JsonSerializer.Deserialize(
			stoppedJson.Stdout,
			CliJsonContext.Default.CliResultEnvelopeIndexerStatus);
		await Assert.That(stoppedEnvelope).IsNotNull();
		await Assert.That(stoppedEnvelope!.Result.Running).IsFalse();
		await Assert.That(stoppedEnvelope.Result.State).IsEqualTo(IndexerStates.Stopped);

		await using var coordinator = new IndexerCoordinator(
			new IndexerCoordinatorOptions
			{
				WorkspaceRoot = workspace.Root,
				EnableFileWatcher = false,
				PublishBatchOverride = (_, _) => ValueTask.FromResult(new Snapshot(workspace.Root, 1UL, DateTimeOffset.UtcNow)),
			});
		await using var server = new IndexerControlServer(coordinator, idleTimeout: TimeSpan.FromMinutes(1));
		await server.StartAsync(CancellationToken.None);

		var runningJson = await CliTestHarness.InvokeAsync(
			["indexer", "status", workspace.Root, "--format", "json"]);
		await Assert.That(runningJson.ExitCode).IsEqualTo(0);
		var runningEnvelope = JsonSerializer.Deserialize(
			runningJson.Stdout,
			CliJsonContext.Default.CliResultEnvelopeIndexerStatus);
		await Assert.That(runningEnvelope).IsNotNull();
		await Assert.That(runningEnvelope!.Result.Running).IsTrue();

		var stopText = await CliTestHarness.InvokeAsync(
			["indexer", "stop", workspace.Root, "--format", "text"]);
		await Assert.That(stopText.ExitCode).IsEqualTo(0);
		await Assert.That(stopText.Stdout).Contains("State: stopped");
		await Assert.That(stopText.Stdout).Contains("Running: False");
	}

	[Test]
	public async Task PlannerMetrics_ReadsCopilotAndClaudeDailyAndMonthlyMetrics_InTextAndJson()
	{
		using var workspace = new CliTestWorkspace();
		var recordedAt = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

		using (var store = WayfinderRuntime.OpenSqliteStore(workspace.DatabasePath))
		{
			var plannerStore = new SqlitePlannerStore(store);
			await plannerStore.RecordCopilotPlannerMetricAsync(
				new CopilotPlannerMetric
				{
					RecordedAt = recordedAt,
					Model = "gpt-5.6-luna",
					ActualModel = "gpt-5.6-luna",
					MaxAiCredits = 30,
					Outcome = CopilotPlannerOutcome.Success,
					Duration = TimeSpan.FromMilliseconds(420),
					PromptBytes = 1200,
					ResponseBytes = 340,
					InputTokens = MetricValue.Exact(300),
					OutputTokens = MetricValue.Exact(85),
					PremiumRequestCredits = MetricValue.Exact(10),
				},
				CancellationToken.None);

			await plannerStore.RecordClaudePlannerMetricAsync(
				new ClaudePlannerMetric
				{
					RecordedAt = recordedAt,
					Model = "sonnet",
					ActualModel = "claude-sonnet-4-5",
					MaxBudgetUsd = 0.50,
					Outcome = ClaudePlannerOutcome.Success,
					Duration = TimeSpan.FromMilliseconds(610),
					PromptBytes = 1500,
					ResponseBytes = 410,
					InputTokens = MetricValue.Exact(400),
					OutputTokens = MetricValue.Exact(120),
					CostUsd = DollarValue.Exact(0.05),
				},
				CancellationToken.None);
		}

		var dailyText = await CliTestHarness.InvokeAsync(
			[
				"planner-metrics",
				workspace.Root,
				"--database", workspace.DatabasePath,
				"--day", "2026-06-15",
				"--verbose",
				"--format", "text",
			]);
		await Assert.That(dailyText.ExitCode).IsEqualTo(0);
		await Assert.That(dailyText.Stdout).Contains("Copilot planner metrics: 2026-06-15");
		await Assert.That(dailyText.Stdout).Contains("Claude planner metrics: 2026-06-15");
		await Assert.That(dailyText.Stdout).Contains("gpt-5.6-luna");
		await Assert.That(dailyText.Stdout).Contains("claude-sonnet-4-5");

		var monthlyJson = await CliTestHarness.InvokeAsync(
			[
				"planner-metrics",
				workspace.Root,
				"--database", workspace.DatabasePath,
				"--month", "2026-06",
				"--provider", "claude",
				"--format", "json",
			]);
		await Assert.That(monthlyJson.ExitCode).IsEqualTo(0);
		var envelope = JsonSerializer.Deserialize(
			monthlyJson.Stdout,
			CliJsonContext.Default.CliResultEnvelopePlannerMetricsCommandOutput);
		await Assert.That(envelope).IsNotNull();
		await Assert.That(envelope!.Result.Provider).IsEqualTo("claude");
		await Assert.That(envelope.Result.Copilot).IsNull();
		await Assert.That(envelope.Result.Claude).IsNotNull();
		await Assert.That(envelope.Result.Claude!.Total.Requests).IsEqualTo(1);
		await Assert.That(envelope.Result.Claude.Total.CostUsd.Value).IsEqualTo(0.05);

		var invalidConflict = await CliTestHarness.InvokeAsync(
			[
				"planner-metrics",
				workspace.Root,
				"--database", workspace.DatabasePath,
				"--day", "2026-06-15",
				"--month", "2026-06",
			]);
		await Assert.That(invalidConflict.ExitCode).IsEqualTo(2);
	}

	[Test]
	public async Task Install_WritesSkillAssetsToTargetDirectory_InTextAndJson()
	{
		using var workspace = new CliTestWorkspace();

		var textResult = await CliTestHarness.InvokeAsync(
			["install", "--target", workspace.Root, "--format", "text"]);
		await Assert.That(textResult.ExitCode).IsEqualTo(0);
		await Assert.That(textResult.Stdout).Contains("Skill installed:");

		var expectedDir = Path.Combine(workspace.Root, ".agents", "skills", "agent-wayfinder");
		var skillFile = Path.Combine(expectedDir, "SKILL.md");
		var commandsFile = Path.Combine(expectedDir, "references", "commands.md");
		await Assert.That(File.Exists(skillFile)).IsTrue();
		await Assert.That(File.Exists(commandsFile)).IsTrue();

		var skillContent = await File.ReadAllTextAsync(skillFile);
		await Assert.That(skillContent).Contains("name: agent-wayfinder");

		var jsonResult = await CliTestHarness.InvokeAsync(
			["install", "--project", "--target", workspace.Root, "--format", "json"]);
		await Assert.That(jsonResult.ExitCode).IsEqualTo(0);
		var envelope = JsonSerializer.Deserialize(
			jsonResult.Stdout,
			CliJsonContext.Default.CliResultEnvelopeInstallCommandOutput);
		await Assert.That(envelope).IsNotNull();
		await Assert.That(envelope!.Result.Destination).IsEqualTo(expectedDir);
		await Assert.That(envelope.Result.Scope).IsEqualTo("project");
		await Assert.That(envelope.Result.Files.Count).IsEqualTo(2);
	}

	[Test]
	public async Task CliOutput_EnforcesStructuredExitCodes_ForInvalidFormatAndMissingGraph()
	{
		using var workspace = new CliTestWorkspace();

		var badFormat = await CliTestHarness.InvokeAsync(
			["export", workspace.Root, "--database", workspace.DatabasePath, "--format", "yaml"]);
		await Assert.That(badFormat.ExitCode).IsEqualTo(2);
		await Assert.That(badFormat.Stderr).Contains("error:");

		var missingIndex = await CliTestHarness.InvokeAsync(
			["export", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(missingIndex.ExitCode).IsEqualTo(1);
		await Assert.That(missingIndex.Stderr).Contains("no published graph is available");
		await Assert.That(File.Exists(workspace.DatabasePath)).IsFalse();

		var statusMissing = await CliTestHarness.InvokeAsync(
			["catalog-status", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(statusMissing.ExitCode).IsEqualTo(0);
		await Assert.That(File.Exists(workspace.DatabasePath)).IsFalse();

		var metricsMissing = await CliTestHarness.InvokeAsync(
			["planner-metrics", workspace.Root, "--database", workspace.DatabasePath, "--format", "json"]);
		await Assert.That(metricsMissing.ExitCode).IsEqualTo(0);
		await Assert.That(File.Exists(workspace.DatabasePath)).IsFalse();
	}
}
