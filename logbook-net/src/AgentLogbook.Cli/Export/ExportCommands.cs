using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Export;

internal sealed record ExportOutput(string Mode, string Scope, string OutputPath, IReadOnlyList<string> Files);

internal sealed record ImportOutput(string Mode, string ProjectId, string ProjectReference, string InputPath, MigrationRecordCounts Counts, IReadOnlyList<string> EditedReferences);

/// <summary>The help text of the commands <c>export</c> and <c>import</c>.</summary>
internal static class ExportSpecs
{
	public static CommandSpec Export { get; } = new(
		"export",
		"Export a project archive.",
		["agent-logbook export project [--output <path>] [--include-instructions] [--force]"],
		Positionals: [new PositionalSpec("project", "The word `project`, for the current project.", Required: true)],
		Options:
		[
			new OptionSpec("--output <path>", "Directory path for the project archive."),
			new OptionSpec("--force", "Replace an existing archive. Project export refuses unrelated directories."),
			new OptionSpec("--include-instructions", "Include personal instruction bodies and history in a project archive."),
		],
		Examples: ["agent-logbook export project --output ./tmp/export --force"],
		Notes:
		[
			"Project archives contain editable Markdown, JSON metadata and relations, and complete history. Filenames contain full references and readable titles.",
			"Import accepts project archives only.",
		],
		Output: new OutputSpec(
			Human: ["Export summary with output path and file count"],
			Json: ["mode", "scope", "outputPath", "files"]));

	public static CommandSpec Import { get; } = new(
		"import",
		"Restore a project archive to an empty destination.",
		["agent-logbook import <archive-directory> [--include-instructions]"],
		Positionals: [new PositionalSpec("archive-directory", "A directory created by export project.", Required: true)],
		Options: [new OptionSpec("--include-instructions", "Accept personal instructions from the archive.")],
		Examples: ["agent-logbook import ./project-export"],
		Notes:
		[
			"Import preserves IDs, references, and history. Edited Markdown creates new revisions.",
			"The destination tenant must be empty apart from its initial default project and epic.",
			"Use the returned project reference with --project-identity to select the restored project in another workspace.",
			"Import rejects invalid data and conflicts without partial restoration. Remote import requires the Admin role.",
		],
		Output: new OutputSpec(
			Human: ["Imported project <project-reference> from <archive-directory>.", "Use --project-identity <project-reference> to select the restored project."],
			Json: ["mode", "projectId", "projectReference", "inputPath", "counts", "editedReferences"]));
}

/// <summary>
/// The command <c>export project</c>: it selects the current project out of the migration bundle of the tenant and writes the project archive.
/// The export of an initiative and the single-file report need the snapshot of the project and are not part of this command yet.
/// </summary>
internal sealed class ExportCommand : EntityCommand
{
	/// <summary>The directory that holds the archive when <c>--output</c> is not set, relative to the current folder.</summary>
	public const string DefaultOutputFolder = "agent-logbook-export";

	public override CommandSpec Spec => ExportSpecs.Export;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var target = RequirePositional(invocation, "export project");
		if (target != "project")
		{
			throw new CommandInputException("Only `export project` is available. The export of an initiative is not available yet.");
		}

		var includeInstructions = invocation.Parse.GetValue<bool>("--include-instructions");
		var outputPath = Path.GetFullPath(Option(invocation, "--output") ?? Path.Combine(DefaultOutputFolder, target), invocation.Runtime.WorkingDirectory);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
		var bundle = ProjectBundle.Select(await store.ExportMigrationBundleAsync(cancellationToken), workspace.Project.Id, includeInstructions);
		var result = ProjectArchive.Write(bundle, workspace.Project.Id, outputPath, invocation.Runtime.WorkingDirectory, includeInstructions, invocation.Parse.GetValue<bool>("--force"));
		Print(
			invocation,
			new ExportOutput(result.Mode, result.Scope, result.OutputPath, result.Files),
			$"Exported {result.Scope} to {result.OutputPath}\nFiles: {result.Files.Count}");
		return 0;
	}
}

/// <summary>The command <c>import</c>: it reads a project archive and restores it into the empty tenant of the login.</summary>
internal sealed class ImportCommand : EntityCommand, IHiddenOptionsCommand
{
	// The TypeScript parser accepts --force and then refuses it, so a user gets the reason and not an unknown-option message.
	public IReadOnlyList<OptionSpec> HiddenOptions { get; } = [new("--force", "Refused: an import never replaces records.")];

	public override CommandSpec Spec => ExportSpecs.Import;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		if (invocation.Parse.GetValue<bool>("--force"))
		{
			throw new CommandInputException("Import cannot overwrite existing records. Use an empty destination.");
		}

		var inputPath = Path.GetFullPath(RequirePositional(invocation, "import <archive-directory>"), invocation.Runtime.WorkingDirectory);
		if (invocation.Positionals.Count != 1)
		{
			throw new CommandInputException("Usage: import <archive-directory>.");
		}

		var archive = ProjectArchive.Read(inputPath);
		if (archive.Manifest.InstructionsIncluded && !invocation.Parse.GetValue<bool>("--include-instructions"))
		{
			throw new CommandInputException("This archive includes personal instructions. Use --include-instructions to import them.");
		}

		// An empty selector keeps the call from registering the workspace project before the empty-tenant check.
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, projectIdentity: "");
		var counts = await store.RestoreProjectBundleAsync(archive.Bundle, cancellationToken);
		var projectReference = archive.Bundle.Chains.Entities.First(chain => chain.Head.Id == archive.Manifest.ProjectId).Head.Reference;
		Print(
			invocation,
			new ImportOutput("import", archive.Manifest.ProjectId, projectReference, inputPath, counts, archive.EditedReferences),
			$"Imported project {projectReference} from {inputPath}.\nUse --project-identity {projectReference} to select the restored project.");
		return 0;
	}
}
