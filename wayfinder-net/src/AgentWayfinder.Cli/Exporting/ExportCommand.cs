using System.CommandLine;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Exporting;

internal static class ExportCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the published graph",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var kindOption = new Option<string[]>("--kind")
		{
			Description = "Filter exported nodes by kind",
			AllowMultipleArgumentsPerToken = true,
			DefaultValueFactory = _ => [],
		};
		var relationOption = new Option<string[]>("--relation")
		{
			Description = "Filter exported edges by relation",
			AllowMultipleArgumentsPerToken = true,
			DefaultValueFactory = _ => [],
		};
		var outputOption = new Option<string?>("--output")
		{
			Description = "Write export output to a file instead of standard output",
		};
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("export", "Export nodes and edges from a published graph snapshot");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(dbOption);
		command.Options.Add(kindOption);
		command.Options.Add(relationOption);
		command.Options.Add(outputOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				var kinds = parseResult.GetValue(kindOption) ?? [];
				var relations = parseResult.GetValue(relationOption) ?? [];
				var outputPath = parseResult.GetValue(outputOption);

				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);

				var collector = new FactCollector();
				await store.ExportAsync(
					snapshot,
					new ExportRequest
					{
						NodeKinds = kinds,
						Relations = relations,
					},
					collector,
					cancellationToken).ConfigureAwait(false);

				var payload = new ExportCommandOutput(collector.Nodes, collector.Edges);
				var text = FormatExportText(payload);

				if (!string.IsNullOrWhiteSpace(outputPath))
				{
					var fullOutputPath = Path.GetFullPath(outputPath);
					var parent = Path.GetDirectoryName(fullOutputPath);
					if (!string.IsNullOrEmpty(parent))
					{
						Directory.CreateDirectory(parent);
					}
					await using var fileWriter = new StreamWriter(
						fullOutputPath,
						append: false,
						new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
					CliOutput.RenderSnapshot(
						fileWriter,
						snapshot,
						text,
						payload,
						CliJsonContext.Default.CliSnapshotEnvelopeExportCommandOutput,
						format);
					await fileWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
				}
				else
				{
					CliOutput.RenderSnapshot(
						resolvedIo.Out,
						snapshot,
						text,
						payload,
						CliJsonContext.Default.CliSnapshotEnvelopeExportCommandOutput,
						format);
				}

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

	private static string FormatExportText(ExportCommandOutput data)
	{
		var builder = new StringBuilder();
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Nodes: {data.Nodes.Count}"));
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Edges: {data.Edges.Count}"));
		for (var i = 0; i < data.Nodes.Count; i++)
		{
			var node = data.Nodes[i];
			builder.AppendLine($"N [{node.Kind}] {node.Id} {node.QualifiedName}");
		}
		for (var i = 0; i < data.Edges.Count; i++)
		{
			var edge = data.Edges[i];
			builder.AppendLine($"E [{edge.Relation}] {edge.SourceId} -> {edge.TargetId}");
		}
		return builder.ToString().TrimEnd();
	}

	private sealed class FactCollector : IExportSink
	{
		public List<Node> Nodes { get; } = [];

		public List<Edge> Edges { get; } = [];

		public void WriteNode(Node node) => Nodes.Add(node);

		public void WriteEdge(Edge edge) => Edges.Add(edge);
	}
}
