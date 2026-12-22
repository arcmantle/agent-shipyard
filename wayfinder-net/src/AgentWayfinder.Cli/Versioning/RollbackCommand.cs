using System.CommandLine;
using System.Globalization;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Versioning;

internal static class RollbackCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the published graph",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var versionOption = new Option<ulong?>("--version")
		{
			Description = "Target published graph version to roll back to",
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("rollback", "Roll back a workspace graph to a prior published version");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(versionOption);
		command.Options.Add(dbOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var targetVersion = parseResult.GetValue(versionOption);
				if (targetVersion is null or 0)
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"rollback requires a positive --version value");
				}

				workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);

				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.RollbackAsync(
					new RollbackRequest(workspace, targetVersion.Value),
					cancellationToken).ConfigureAwait(false);

				var payload = new RollbackCommandOutput(
					workspace,
					targetVersion.Value,
					snapshot.Version,
					snapshot.PublishedAt);
				var text = string.Create(
					CultureInfo.InvariantCulture,
					$"Rolled back {workspace} to version {targetVersion.Value} (published as version {snapshot.Version})");

				CliOutput.RenderSnapshot(
					resolvedIo.Out,
					snapshot,
					text,
					payload,
					CliJsonContext.Default.CliSnapshotEnvelopeRollbackCommandOutput,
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
