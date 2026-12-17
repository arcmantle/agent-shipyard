using AgentLogbook.Core.Json;
using System.Globalization;
using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Migrate;

internal sealed record LegacyImportOutput(
	string Command,
	bool DryRun,
	string InputPath,
	long Bytes,
	MigrationRecordCounts Expected,
	MigrationRecordCounts? Imported,
	IReadOnlyList<string> Mismatched);

/// <summary>The help text of the command <c>import-legacy</c>.</summary>
internal static class LegacyImportSpecs
{
	public static CommandSpec Import { get; } = new(
		"import-legacy",
		"Import the data of the old SQLite tool into the empty tenant of the active login.",
		["alog import-legacy <bundle-file> [--dry-run]"],
		Positionals: [new PositionalSpec("bundle-file", "A migration bundle file that the export script of the old tool wrote.", Required: true)],
		Options: [new OptionSpec("--dry-run", "Check the file and print the record counts. Change nothing.")],
		Examples: ["alog import-legacy ./legacy-bundle.json --dry-run", "alog import-legacy ./legacy-bundle.json"],
		Notes:
		[
			"Write the bundle file with the export script of the old tool: node logbook/scripts/export-migration-bundle.mjs <database> <bundle-file>.",
			"The import keeps IDs, references, the full history of each record, and the project of each record.",
			"The destination tenant must be empty apart from its initial default project and epic. A failure writes nothing.",
			"The records of the old local user, and of the system author, belong to the active login after the import.",
			"After the import, the command compares the record counts of the file with the counts that the host stored. It exits with 1 when a count differs.",
			"The host accepts one request of at most 49 MB.",
		],
		Output: new OutputSpec(
			Human: ["Imported <size> from <bundle-file>.", "One line for each feature with the expected and the stored count"],
			Json: ["command", "dryRun", "inputPath", "bytes", "expected", "imported", "mismatched"]));
}

/// <summary>
/// <c>import-legacy</c>: reads a migration bundle that the old SQLite tool exported and imports it into the empty tenant of the active login.
/// The counts of the file are the reference, so a record that the host did not store shows as a difference.
/// </summary>
internal sealed class LegacyImportCommand : EntityCommand
{
	/// <summary>The JSON-RPC body limit is 50 MiB; this keeps room for the request envelope.</summary>
	public const long MaximumBundleBytes = 49L * 1024 * 1024;

	public override CommandSpec Spec => LegacyImportSpecs.Import;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var dryRun = invocation.Parse.GetValue<bool>("--dry-run");
		var path = Path.GetFullPath(RequirePositional(invocation, "import-legacy <bundle-file>"), invocation.Runtime.WorkingDirectory);
		if (invocation.Positionals.Count != 1)
		{
			throw new CommandInputException("Usage: import-legacy <bundle-file> [--dry-run].");
		}

		using var progress = Rendering.CliProgress.Start(invocation, "Reading the bundle file");
		var bundle = await ReadBundleAsync(path, cancellationToken);
		var bytes = new FileInfo(path).Length;
		var expected = MigrationRecordCounts.Of(bundle);
		if (dryRun)
		{
			progress.Dispose();
			var preview = new LegacyImportOutput("import-legacy", true, path, bytes, expected, null, []);
			Print(invocation, preview, Render(preview));
			return 0;
		}

		// An empty selector keeps the call from registering the workspace project before the empty-tenant check.
		progress.Report("Opening the store");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, projectIdentity: "");
		progress.Report("Writing the records");
		var imported = await store.ImportMigrationBundleAsync(bundle, cancellationToken);
		var result = new LegacyImportOutput("import-legacy", false, path, bytes, expected, imported, MigrationRecordCounts.Differences(expected, imported));
		progress.Dispose();
		PrintInline(invocation, result, Render(result));
		return result.Mismatched.Count == 0 ? 0 : 1;
	}

	private static async Task<MigrationBundle> ReadBundleAsync(string path, CancellationToken cancellationToken)
	{
		byte[] content;
		try
		{
			if (new FileInfo(path).Length > MaximumBundleBytes)
			{
				throw new CommandInputException($"The bundle file is larger than {MaximumBundleBytes / 1024 / 1024} MB. The host accepts at most that much in one request.");
			}

			content = await File.ReadAllBytesAsync(path, cancellationToken);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new CommandInputException($"Cannot read the bundle file {path}: {exception.Message}");
		}

		try
		{
			var bundle = JsonTypes.Deserialize<MigrationBundle>(content, RpcWire.JsonOptions);
			return MigrationBundles.Require(bundle);
		}
		catch (JsonException exception)
		{
			throw new CommandInputException($"The file {path} is not a migration bundle: {exception.Message}");
		}
	}

	private static string Megabytes(long bytes) => (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture);

	private static string Render(LegacyImportOutput result)
	{
		using var expected = JsonDocument.Parse(CliJson.Serialize(result.Expected, pretty: false));
		using var imported = result.Imported is null ? null : JsonDocument.Parse(CliJson.Serialize(result.Imported, pretty: false));
		var rows = expected.RootElement.EnumerateObject().Select(feature =>
			$"  {feature.Name}: {feature.Value.GetInt32()} in the file{(imported is null ? "" : $", {imported.RootElement.GetProperty(feature.Name).GetInt32()} stored")}");
		var size = $"{Megabytes(result.Bytes)} MB";
		if (result.DryRun)
		{
			return string.Join('\n', [$"Dry run: the file {result.InputPath} ({size}) is a valid migration bundle.", .. rows]);
		}

		var verdict = result.Mismatched.Count == 0 ? "All counts agree." : $"Counts differ for: {string.Join(", ", result.Mismatched)}.";
		return string.Join('\n', [$"Imported {size} from {result.InputPath}.", .. rows, verdict]);
	}
}
