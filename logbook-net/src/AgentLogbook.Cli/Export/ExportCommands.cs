using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using System.Text;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Export;

internal sealed record ExportOutput(string Mode, string Scope, string OutputPath, IReadOnlyList<string> Files);

/// <summary>The JSON of <c>--single-file</c> without <c>--output</c>. A null <see cref="InitiativeId"/> or <see cref="GeneratedAt"/> is left out: the project report has no initiative ID, and the initiative report has no snapshot time.</summary>
internal sealed record SingleFileExport(string? InitiativeId, string? GeneratedAt, string Markdown, string Mode, string Scope);

internal sealed record SingleFileExportToFile(string? InitiativeId, string? GeneratedAt, string Markdown, string Mode, string Scope, string OutputPath);

internal sealed record ImportOutput(string Mode, string ProjectId, string ProjectReference, string InputPath, MigrationRecordCounts Counts, IReadOnlyList<string> EditedReferences);

/// <summary>The help text of the commands <c>export</c> and <c>import</c>.</summary>
internal static class ExportSpecs
{
	public static CommandSpec Export { get; } = new(
		"export",
		"Export a project archive, or an initiative Markdown report.",
		[
			"alog export <initiativeId> [--output <path>] [--tenant <name>] [--force]",
			"alog export project [--output <path>] [--tenant <name>] [--include-instructions] [--force]",
			"alog export <initiativeId|project> --single-file [--output <file>] [--tenant <name>]",
		],
		Positionals: [new PositionalSpec("initiativeId|project", "One initiative ID, or `project` for the current project.", Required: true)],
		Options:
		[
			new OptionSpec("--output <path>", "Directory path for grouped export output, or a file path when used with `--single-file`."),
			new OptionSpec("--single-file", "Emit one markdown document instead of a grouped folder export. Without `--output`, prints to stdout."),
			new OptionSpec("--force", "Replace an existing archive. Project export refuses unrelated directories."),
			new OptionSpec("--include-instructions", "Include personal instruction bodies and history in a project archive."),
			new OptionSpec("--tenant <name>", "Target this registered local tenant instead of the default tenant."),
		],
		Examples:
		[
			"alog export INIT1",
			"alog export project --output ./tmp/export --force",
			"alog export INIT1 --single-file",
			"alog export INIT1 --single-file --output ./tmp/init1.md",
			"alog export INIT1 --json",
		],
		Notes:
		[
			"Grouped export is the default: it creates a folder tree that mirrors entity-kind and relation groupings in the database.",
			"Single-file export remains available with `--single-file` for piping or ad hoc capture.",
			"Project archives contain editable Markdown, JSON metadata and relations, and complete history. Filenames contain full references and readable titles.",
			"Import accepts project archives only. Single-file and initiative reports are not import formats.",
		],
		Output: new OutputSpec(
			Human:
			[
				"Default: export summary with output path and file count for a grouped folder export",
				"With `--single-file`: one markdown document with YAML frontmatter, entity sections, relation summaries, and context sections",
			],
			Json: ["mode", "scope", "initiativeId", "generatedAt", "markdown", "outputPath", "files"]));

	public static CommandSpec Import { get; } = new(
		"import",
		"Restore a project archive to an empty destination.",
		["alog import <archive-directory> [--tenant <name>] [--include-instructions]"],
		Positionals: [new PositionalSpec("archive-directory", "A directory created by export project.", Required: true)],
		Options:
		[
			new OptionSpec("--include-instructions", "Accept personal instructions from the archive."),
			new OptionSpec("--tenant <name>", "Target this registered local tenant instead of the default tenant."),
		],
		Examples: ["alog import ./project-export"],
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
/// The command <c>export</c>. <c>export project</c> selects the current project out of the migration bundle of the tenant and writes the project archive.
/// <c>export &lt;initiativeId&gt;</c> writes the folder of an initiative, and <c>--single-file</c> prints or writes one Markdown report.
/// </summary>
internal sealed class ExportCommand : EntityCommand
{
	/// <summary>The directory that holds the export when <c>--output</c> is not set, relative to the current folder.</summary>
	public const string DefaultOutputFolder = "agent-logbook-export";

	public override CommandSpec Spec => ExportSpecs.Export;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var target = RequirePositional(invocation, "export <initiativeId|project>");
		var singleFile = invocation.Parse.GetValue<bool>("--single-file");
		var includeInstructions = invocation.Parse.GetValue<bool>("--include-instructions");
		if (includeInstructions && (target != "project" || singleFile))
		{
			throw new CommandInputException("--include-instructions requires a project directory export.");
		}

		var workingDirectory = invocation.Runtime.WorkingDirectory;
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, tenant: Option(invocation, "--tenant"));
		if (target == "project")
		{
			if (singleFile)
			{
				var projectSnapshot = await store.GetDatabaseSnapshotAsync(cancellationToken);
				var projectComments = await CollectCommentsAsync(store, projectSnapshot.Entities, cancellationToken);
				var projectMarkdown = ProjectMarkdown.Render(projectSnapshot, projectComments, TimeProvider.System);
				return PrintSingleFile(invocation, new SingleFileExport(null, projectSnapshot.GeneratedAt, projectMarkdown, "single-file", "project"), target);
			}

			var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
			var outputPath = Path.GetFullPath(Option(invocation, "--output") ?? Path.Combine(DefaultOutputFolder, target), workingDirectory);
			var bundle = ProjectBundle.Select(await store.ExportMigrationBundleAsync(cancellationToken), workspace.Project.Id, includeInstructions);
			var result = ProjectArchive.Write(bundle, workspace.Project.Id, outputPath, workingDirectory, includeInstructions, invocation.Parse.GetValue<bool>("--force"));
			PrintDirectory(invocation, new ExportOutput(result.Mode, result.Scope, result.OutputPath, result.Files));
			return 0;
		}

		var snapshot = await store.GetDatabaseSnapshotAsync(cancellationToken);
		var initiativeBundle = await store.GetInitiativeBundleAsync(target, cancellationToken);
		var comments = await CollectCommentsAsync(store, initiativeBundle.Issues, cancellationToken);
		var context = await store.GetContextDetailsAsync(new GetContextDetailsRequest(target), cancellationToken);
		var input = ExportMarkdown.InCreationOrder(new InitiativeMarkdownExport(initiativeBundle, context, snapshot.Relations, comments, snapshot.PlanEntries, snapshot.Users));
		if (singleFile)
		{
			var markdown = ExportMarkdown.RenderInitiative(input, TimeProvider.System);
			return PrintSingleFile(invocation, new SingleFileExport(initiativeBundle.Initiative.Id, null, markdown, "single-file", "initiative"), target);
		}

		var written = InitiativeDirectoryExport.Write(input, TimeProvider.System, Path.GetFullPath(Option(invocation, "--output") ?? Path.Combine(DefaultOutputFolder, target), workingDirectory), workingDirectory, invocation.Parse.GetValue<bool>("--force"));
		PrintDirectory(invocation, new ExportOutput(written.Mode, written.Scope, written.OutputPath, written.Files));
		return 0;
	}

	private static async Task<IReadOnlyDictionary<string, IReadOnlyList<IssueCommentRecord>>> CollectCommentsAsync(HttpStore store, IReadOnlyList<EntityRecord> entities, CancellationToken cancellationToken)
	{
		var issues = entities.Where(entity => entity.Kind == "issue").ToList();
		var pages = await Task.WhenAll(issues.Select(issue => store.ListIssueCommentsAsync(new ListIssueCommentsRequest { IssueId = issue.Id, All = true }, cancellationToken)));
		return issues.Zip(pages).ToDictionary(pair => pair.First.Id, pair => pair.Second.Comments, StringComparer.Ordinal);
	}

	private static void PrintDirectory(CliInvocation invocation, ExportOutput output) =>
		PrintInline(invocation, output, $"Exported {output.Scope} to {output.OutputPath}\nFiles: {output.Files.Count}");

	private static int PrintSingleFile(CliInvocation invocation, SingleFileExport export, string target)
	{
		if (Option(invocation, "--output") is not { } output)
		{
			PrintInline(invocation, export, export.Markdown);
			return 0;
		}

		var outputPath = Path.GetFullPath(output, invocation.Runtime.WorkingDirectory);
		Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
		File.WriteAllText(outputPath, export.Markdown.TrimEnd() + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		PrintInline(invocation, new SingleFileExportToFile(export.InitiativeId, export.GeneratedAt, export.Markdown, export.Mode, export.Scope, outputPath), $"Exported {export.Scope} {target} to {outputPath}");
		return 0;
	}
}

/// <summary>The command <c>import</c>: it reads a project archive and restores it into the empty tenant of the login.</summary>
internal sealed class ImportCommand : EntityCommand, IHiddenOptionsCommand
{
	// The parser accepts --force and then refuses it, so a user gets the reason and not an unknown-option message.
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
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, projectIdentity: "", tenant: Option(invocation, "--tenant"));
		var counts = await store.RestoreProjectBundleAsync(archive.Bundle, cancellationToken);
		var projectReference = archive.Bundle.Chains.Entities.First(chain => chain.Head.Id == archive.Manifest.ProjectId).Head.Reference;
		PrintInline(
			invocation,
			new ImportOutput("import", archive.Manifest.ProjectId, projectReference, inputPath, counts, archive.EditedReferences),
			$"Imported project {projectReference} from {inputPath}.\nUse --project-identity {projectReference} to select the restored project.");
		return 0;
	}
}
