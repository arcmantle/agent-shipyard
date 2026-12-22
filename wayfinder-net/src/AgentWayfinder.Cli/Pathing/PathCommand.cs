using System.CommandLine;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Pathing;

internal static class PathCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var firstArg = new Argument<string?>("workspace-or-source")
		{
			Description = "Workspace path (when three arguments are passed) or source node query",
			DefaultValueFactory = _ => null,
		};
		var secondArg = new Argument<string?>("source-or-target")
		{
			Description = "Source node query (when three arguments are passed) or target node query",
			DefaultValueFactory = _ => null,
		};
		var thirdArg = new Argument<string?>("target")
		{
			Description = "Target node query when workspace is passed first",
			DefaultValueFactory = _ => null,
		};
		var workspaceOption = CliOutput.CreateWorkspaceOption();
		var dbOption = CliOutput.CreateDatabaseOption();
		var undirectedOption = new Option<bool>("--undirected")
		{
			Description = "Allow undirected fallback when no directed path exists",
			DefaultValueFactory = _ => false,
		};
		var maxDepthOption = new Option<int>("--max-depth")
		{
			Description = "Maximum path depth",
			DefaultValueFactory = _ => 8,
		};
		var maxNodesOption = new Option<int>("--max-nodes")
		{
			Description = "Maximum traversed nodes",
			DefaultValueFactory = _ => 100,
		};
		var projectOption = new Option<string[]>("--project")
		{
			Description = "Project scope ID filter",
			AllowMultipleArgumentsPerToken = true,
			DefaultValueFactory = _ => [],
		};
		var relationOption = new Option<string[]>("--relation")
		{
			Description = "Allowed relationship type filter",
			AllowMultipleArgumentsPerToken = true,
			DefaultValueFactory = _ => [],
		};
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("path", "Find a shortest path between two graph nodes");
		command.Arguments.Add(firstArg);
		command.Arguments.Add(secondArg);
		command.Arguments.Add(thirdArg);
		command.Options.Add(workspaceOption);
		command.Options.Add(dbOption);
		command.Options.Add(undirectedOption);
		command.Options.Add(maxDepthOption);
		command.Options.Add(maxNodesOption);
		command.Options.Add(projectOption);
		command.Options.Add(relationOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var first = parseResult.GetValue(firstArg);
				var second = parseResult.GetValue(secondArg);
				var third = parseResult.GetValue(thirdArg);

				string source;
				string target;
				if (!string.IsNullOrWhiteSpace(first) &&
					!string.IsNullOrWhiteSpace(second) &&
					!string.IsNullOrWhiteSpace(third))
				{
					workspace = Path.GetFullPath(first);
					source = second;
					target = third;
				}
				else if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second))
				{
					workspace = Path.GetFullPath(parseResult.GetValue(workspaceOption) ?? Directory.GetCurrentDirectory());
					source = first;
					target = second;
				}
				else
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"path requires a source query and target query (or workspace path, source query, and target query)");
				}

				var undirected = parseResult.GetValue(undirectedOption);
				var maxDepth = parseResult.GetValue(maxDepthOption);
				var maxNodes = parseResult.GetValue(maxNodesOption);
				var projectIds = parseResult.GetValue(projectOption) ?? [];
				var relations = parseResult.GetValue(relationOption) ?? [];

				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);

				var pathResult = await GraphPathFinder.FindPathAsync(
					store,
					snapshot,
					new PathRequest
					{
						Source = source,
						Target = target,
						AllowUndirectedFallback = undirected,
						ProjectIds = projectIds,
						Relations = relations,
						MaxDepth = maxDepth,
						MaxNodes = maxNodes,
					},
					cancellationToken).ConfigureAwait(false);

				var payload = new PathCommandOutput(
					pathResult.SourceCandidates,
					pathResult.SourceRemainderCount,
					pathResult.TargetCandidates,
					pathResult.TargetRemainderCount,
					pathResult.Nodes,
					pathResult.Edges,
					pathResult.ScopeBoundary,
					pathResult.UsedUndirectedFallback,
					pathResult.UndirectedFallbackAttempted,
					maxDepth,
					maxNodes);

				CliOutput.RenderSnapshot(
					resolvedIo.Out,
					snapshot,
					FormatPathText(payload),
					payload,
					CliJsonContext.Default.CliSnapshotEnvelopePathCommandOutput,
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

	private static string FormatPathText(PathCommandOutput data)
	{
		if (data.SourceCandidates.Count > 0 || data.TargetCandidates.Count > 0)
		{
			return FormatCandidates(data);
		}
		if (data.Nodes.Count == 0)
		{
			return data.UndirectedFallbackAttempted ? "No path found." : "No directed path found.";
		}

		var builder = new StringBuilder();
		builder.AppendLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Path ({data.Edges.Count} hops):"));
		for (var i = 0; i < data.Nodes.Count; i++)
		{
			var node = data.Nodes[i];
			builder.AppendLine(node.QualifiedName);
			if (i < data.Edges.Count)
			{
				var edge = data.Edges[i];
				if (string.Equals(edge.SourceId, node.Id, StringComparison.Ordinal))
				{
					builder.AppendLine($"  --{edge.Relation}--> ");
				}
				else
				{
					builder.AppendLine($"  <--{edge.Relation}-- ");
				}
			}
		}
		if (data.UsedUndirectedFallback)
		{
			builder.AppendLine("Used undirected fallback.");
		}
		if (data.ScopeBoundary is { } boundary)
		{
			builder.AppendLine($"Scope boundary: {boundary.QualifiedName}");
		}
		return builder.ToString().TrimEnd();
	}

	private static string FormatCandidates(PathCommandOutput data)
	{
		var builder = new StringBuilder();
		builder.AppendLine("Ambiguous path endpoint.");
		AppendCandidates(builder, "Source candidates", data.SourceCandidates, data.SourceRemainderCount);
		AppendCandidates(builder, "Target candidates", data.TargetCandidates, data.TargetRemainderCount);
		return builder.ToString().TrimEnd();
	}

	private static void AppendCandidates(
		StringBuilder builder,
		string label,
		IReadOnlyList<Node> candidates,
		int remainder)
	{
		if (candidates.Count == 0)
		{
			return;
		}
		builder.AppendLine($"{label}:");
		for (var i = 0; i < candidates.Count; i++)
		{
			builder.AppendLine($"- {candidates[i].Id}: {candidates[i].QualifiedName}");
		}
		if (remainder > 0)
		{
			builder.AppendLine(string.Create(
				CultureInfo.InvariantCulture,
				$"- {remainder} additional candidate(s)"));
		}
	}
}
