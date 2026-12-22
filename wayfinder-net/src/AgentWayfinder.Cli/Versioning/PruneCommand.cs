using System.CommandLine;
using System.Globalization;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Versioning;

internal static class PruneCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the published graph",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var beforeVersionOption = new Option<ulong?>("--before-version")
		{
			Description = "Prune graph versions strictly older than this version",
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("prune", "Prune historical graph versions older than a specified version");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(beforeVersionOption);
		command.Options.Add(dbOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var beforeVersion = parseResult.GetValue(beforeVersionOption);
				if (beforeVersion is null or 0)
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"prune requires a positive --before-version value");
				}

				workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);

				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var result = await store.PruneAsync(
					new PruneRequest(workspace, beforeVersion.Value),
					cancellationToken).ConfigureAwait(false);

				var payload = new PruneCommandOutput(
					workspace,
					beforeVersion.Value,
					result.PrunedVersions);
				var text = string.Create(
					CultureInfo.InvariantCulture,
					$"Pruned {result.PrunedVersions} graph version(s) before version {beforeVersion.Value} for {workspace}");

				CliOutput.Render(
					resolvedIo.Out,
					text,
					payload,
					CliJsonContext.Default.CliResultEnvelopePruneCommandOutput,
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
}
