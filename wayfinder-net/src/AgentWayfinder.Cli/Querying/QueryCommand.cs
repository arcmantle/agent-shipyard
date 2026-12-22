using System.CommandLine;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Cli.Querying;

internal static class QueryCommand
{
	public static Command Build() => Build(io: null, httpMessageHandler: null);

	public static Command Build(CliIo? io, HttpMessageHandler? httpMessageHandler = null)
	{
		var queryArg = new Argument<string?>("query")
		{
			Description = "Constrained graph query (e.g. MATCH (node {name: \"foo\"}) RETURN node LIMIT 100)",
			DefaultValueFactory = _ => null,
		};
		var queryOption = new Option<string?>("--query")
		{
			Description = "Constrained graph-query source",
		};
		var fileOption = new Option<string?>("--file")
		{
			Description = "File containing constrained graph-query source",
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
			Description = "Maximum nodes returned",
			DefaultValueFactory = _ => 100,
		};
		var diagnosticsOption = new Option<bool>("--diagnostics")
		{
			Description = "Include generated SQL and parameters",
			DefaultValueFactory = _ => false,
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
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("query", "Execute a direct graph query against a published snapshot");
		command.Arguments.Add(queryArg);
		command.Options.Add(queryOption);
		command.Options.Add(fileOption);
		command.Options.Add(workspaceOption);
		command.Options.Add(dbOption);
		command.Options.Add(maxDepthOption);
		command.Options.Add(maxNodesOption);
		command.Options.Add(diagnosticsOption);
		command.Options.Add(embeddingProviderOption);
		command.Options.Add(embeddingEndpointOption);
		command.Options.Add(embeddingModelOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var queryText = await ResolveQuerySourceAsync(
					parseResult.GetValue(queryArg),
					parseResult.GetValue(queryOption),
					parseResult.GetValue(fileOption),
					resolvedIo.In,
					cancellationToken).ConfigureAwait(false);

				workspace = Path.GetFullPath(parseResult.GetValue(workspaceOption) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				var maxDepth = parseResult.GetValue(maxDepthOption);
				var maxNodes = parseResult.GetValue(maxNodesOption);
				var diagnostics = parseResult.GetValue(diagnosticsOption);

				if (maxDepth < 0 || maxNodes <= 0)
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"query requires non-negative --max-depth and positive --max-nodes");
				}

				var config = WayfinderConfig.Load(workspace);
				using var embeddingProvider = WayfinderRuntime.TryCreateEmbeddingProvider(
					config,
					parseResult.GetValue(embeddingProviderOption),
					parseResult.GetValue(embeddingEndpointOption),
					parseResult.GetValue(embeddingModelOption),
					httpMessageHandler);

				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);
				var catalogStore = new SqliteCatalogStore(store);
				var executor = new SemanticGraphQueryExecutor(store, catalogStore);

				var result = await executor.ExecuteAsync(
					snapshot,
					queryText,
					new GraphQueryLimits(maxDepth, maxNodes),
					new SemanticGraphQueryOptions
					{
						EmbeddingProvider = embeddingProvider,
						Diagnostics = diagnostics,
					},
					cancellationToken).ConfigureAwait(false);

				var payload = new QueryCommandOutput(
					workspace,
					snapshot.Version,
					result.Truncated,
					result.Rows,
					result.Facts.Nodes,
					result.Facts.Edges,
					result.Diagnostics);

				CliOutput.RenderSnapshot(
					resolvedIo.Out,
					snapshot,
					FormatQueryText(result),
					payload,
					CliJsonContext.Default.CliSnapshotEnvelopeQueryCommandOutput,
					format);

				return 0;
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

	internal static string FormatQueryText(GraphQueryResult result)
	{
		var builder = new StringBuilder();
		builder.AppendLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Rows: {result.Rows.Count}, Nodes: {result.Facts.Nodes.Count}, Edges: {result.Facts.Edges.Count}, Truncated: {result.Truncated}"));
		for (var i = 0; i < result.Facts.Nodes.Count; i++)
		{
			var node = result.Facts.Nodes[i];
			builder.AppendLine(string.Create(
				CultureInfo.InvariantCulture,
				$"- [{node.Kind}] {node.QualifiedName} ({node.Evidence.Span.Path}:{node.Evidence.Span.StartLine})"));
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

	private static async ValueTask<string> ResolveQuerySourceAsync(
		string? positionalQuery,
		string? optionQuery,
		string? filePath,
		TextReader inputReader,
		CancellationToken cancellationToken)
	{
		var sourceCount = 0;
		if (!string.IsNullOrWhiteSpace(positionalQuery))
		{
			sourceCount++;
		}
		if (!string.IsNullOrWhiteSpace(optionQuery))
		{
			sourceCount++;
		}
		if (!string.IsNullOrWhiteSpace(filePath))
		{
			sourceCount++;
		}
		if (sourceCount > 1)
		{
			throw new CliCommandException(
				CliErrorKind.InvalidArgument,
				"provide only one query source: positional argument, --query, or --file");
		}
		if (!string.IsNullOrWhiteSpace(positionalQuery))
		{
			return positionalQuery;
		}
		if (!string.IsNullOrWhiteSpace(optionQuery))
		{
			return optionQuery;
		}
		if (!string.IsNullOrWhiteSpace(filePath))
		{
			var content = await File.ReadAllTextAsync(Path.GetFullPath(filePath), cancellationToken).ConfigureAwait(false);
			if (string.IsNullOrWhiteSpace(content))
			{
				throw new CliCommandException(CliErrorKind.InvalidArgument, "query file is empty");
			}
			return content;
		}

		if (ReferenceEquals(inputReader, Console.In) && !Console.IsInputRedirected)
		{
			throw new CliCommandException(
				CliErrorKind.InvalidArgument,
				"query requires a graph query argument, --query, --file, or standard input");
		}

		var stdin = await inputReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
		if (string.IsNullOrWhiteSpace(stdin))
		{
			throw new CliCommandException(
				CliErrorKind.InvalidArgument,
				"query requires a non-empty graph query");
		}
		return stdin;
	}
}
