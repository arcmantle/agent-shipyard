using System.CommandLine;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Cli.Asking;

internal static class AskCommand
{
	public static Command Build() => Build(io: null, httpMessageHandler: null);

	public static Command Build(CliIo? io, HttpMessageHandler? httpMessageHandler = null)
	{
		var questionArg = new Argument<string>("question")
		{
			Description = "Natural-language architecture question to plan and execute against the graph",
		};
		var workspaceOption = CliOutput.CreateWorkspaceOption();
		var dbOption = CliOutput.CreateDatabaseOption();
		var maxDepthOption = new Option<int>("--max-depth")
		{
			Description = "Maximum traversal depth",
			DefaultValueFactory = _ => 2,
		};
		var maxNodesOption = new Option<int>("--max-nodes")
		{
			Description = "Maximum traversed nodes",
			DefaultValueFactory = _ => 100,
		};
		var diagnosticsOption = new Option<bool>("--diagnostics")
		{
			Description = "Include generated SQL and parameters",
			DefaultValueFactory = _ => false,
		};
		var providerOption = new Option<string?>("--provider")
		{
			Description = "Planner provider override (ollama, claude, copilot, or deterministic)",
		};
		var modelOption = new Option<string?>("--model")
		{
			Description = "Planner model override",
		};
		var endpointOption = new Option<string?>("--endpoint")
		{
			Description = "Planner endpoint URL override",
		};
		var embeddingProviderOption = new Option<string?>("--embedding-provider")
		{
			Description = "Embedding provider override (ollama or openai)",
		};
		var embeddingEndpointOption = new Option<string?>("--embedding-endpoint")
		{
			Description = "Embedding endpoint URL override",
		};
		var embeddingModelOption = new Option<string?>("--embedding-model")
		{
			Description = "Embedding model override",
		};
		var noFallbackOption = new Option<bool>("--no-fallback")
		{
			Description = "Disable deterministic fallback when the configured planner is unavailable",
			DefaultValueFactory = _ => false,
		};
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("ask", "Ask an AI-planned graph question");
		command.Arguments.Add(questionArg);
		command.Options.Add(workspaceOption);
		command.Options.Add(dbOption);
		command.Options.Add(maxDepthOption);
		command.Options.Add(maxNodesOption);
		command.Options.Add(diagnosticsOption);
		command.Options.Add(providerOption);
		command.Options.Add(modelOption);
		command.Options.Add(endpointOption);
		command.Options.Add(embeddingProviderOption);
		command.Options.Add(embeddingEndpointOption);
		command.Options.Add(embeddingModelOption);
		command.Options.Add(noFallbackOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var question = parseResult.GetValue(questionArg);
				if (string.IsNullOrWhiteSpace(question))
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"ask requires one question; use --path or --workspace for the workspace");
				}

				workspace = Path.GetFullPath(parseResult.GetValue(workspaceOption) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				var maxDepth = parseResult.GetValue(maxDepthOption);
				var maxNodes = parseResult.GetValue(maxNodesOption);
				var diagnostics = parseResult.GetValue(diagnosticsOption);
				var noFallback = parseResult.GetValue(noFallbackOption);

				if (maxDepth < 0 || maxNodes <= 0)
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"ask requires non-negative --max-depth and positive --max-nodes");
				}

				var config = WayfinderConfig.Load(workspace);
				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);
				var catalogStore = new SqliteCatalogStore(store);
				var plannerStore = new SqlitePlannerStore(store);

				using var embeddingProvider = WayfinderRuntime.TryCreateEmbeddingProvider(
					config,
					parseResult.GetValue(embeddingProviderOption),
					parseResult.GetValue(embeddingEndpointOption),
					parseResult.GetValue(embeddingModelOption),
					httpMessageHandler);

				var planner = WayfinderRuntime.CreatePlannerProvider(
					config,
					plannerStore,
					parseResult.GetValue(providerOption),
					parseResult.GetValue(modelOption),
					parseResult.GetValue(endpointOption),
					httpMessageHandler);

				try
				{
					var engine = new AskEngine(store, catalogStore, embeddingProvider, planner);
					var result = await engine.AskAsync(
						snapshot,
						new AskRequest
						{
							Question = question,
							MaxDepth = maxDepth,
							MaxNodes = maxNodes,
							IncludeDiagnostics = diagnostics,
							AllowDeterministicFallback = !noFallback,
						},
						cancellationToken).ConfigureAwait(false);

					var payload = new AskCommandOutput(
						result.Question,
						result.Plan.Provider,
						result.Plan.Model,
						result.Plan.UsedFallback,
						result.Plan.SelectedSource,
						result.Plan.Confidence,
						result.Plan.ConfidenceBasis,
						result.Plan.Rationale,
						result.Plan.PlannedQueries,
						result.Warnings,
						result.Truncated,
						result.Rows,
						result.Facts.Nodes,
						result.Facts.Edges,
						result.RankedNodes,
						result.ExecutedQueries,
						result.Diagnostics);

					CliOutput.RenderSnapshot(
						resolvedIo.Out,
						snapshot,
						FormatAskText(result),
						payload,
						CliJsonContext.Default.CliSnapshotEnvelopeAskCommandOutput,
						format);

					return 0;
				}
				finally
				{
					if (planner is IDisposable disposablePlanner)
					{
						disposablePlanner.Dispose();
					}
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex, workspace);
			}
		});

		return command;
	}

	private static string FormatAskText(AskResult result)
	{
		var builder = new StringBuilder();
		builder.AppendLine($"Provider: {result.Plan.Provider} ({result.Plan.Model})");
		builder.AppendLine($"Query: {result.Plan.SelectedSource}");
		builder.AppendLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Confidence: {result.Plan.Confidence:F2}"));
		for (var i = 0; i < result.Plan.ConfidenceBasis.Count; i++)
		{
			builder.AppendLine(result.Plan.ConfidenceBasis[i]);
		}
		if (result.Warnings.Count > 0)
		{
			for (var i = 0; i < result.Warnings.Count; i++)
			{
				builder.AppendLine($"Warning: {result.Warnings[i]}");
			}
		}
		builder.AppendLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Rows: {result.Rows.Count}, Nodes: {result.Facts.Nodes.Count}, Edges: {result.Facts.Edges.Count}, Truncated: {result.Truncated}"));
		for (var i = 0; i < result.RankedNodes.Count; i++)
		{
			var ranked = result.RankedNodes[i];
			builder.AppendLine(string.Create(
				CultureInfo.InvariantCulture,
				$"- [{ranked.Node.Kind}] {ranked.Node.QualifiedName} ({ranked.Node.Evidence.Span.Path}:{ranked.Node.Evidence.Span.StartLine})"));
		}
		if (result.Diagnostics is not null)
		{
			builder.AppendLine();
			builder.AppendLine($"SQL: {result.Diagnostics.Sql}");
			if (result.Diagnostics.Parameters.Count > 0)
			{
				builder.AppendLine($"Parameters: {string.Join(", ", result.Diagnostics.Parameters)}");
			}
		}
		return builder.ToString().TrimEnd();
	}
}
