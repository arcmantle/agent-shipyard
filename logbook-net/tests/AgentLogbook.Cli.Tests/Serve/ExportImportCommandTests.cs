using System.Text.Json;
using AgentLogbook.Cli.Export;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The commands <c>export project</c> and <c>import</c> against real Local API hosts and real PostgreSQL. Each host has its own database, so a
/// second host is the empty tenant that an archive restores into. The TypeScript local store answers an import into a tenant that holds records
/// with a message about the project identity, so that refusal has no Parity corpus case and is checked here.
/// </summary>
[NotInParallel]
public class ExportImportCommandTests
{
	private static Func<string, string?> Environment(string shipyardHome, string? projectIdentity = null) =>
		name => name == ShipyardLogbookFolder.HomeVariable ? shipyardHome : name == "AGENT_SHIPYARD_PROJECT_IDENTITY" ? projectIdentity : null;

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-archive-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, ServeProcess host, string? projectIdentity, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, Environment(host.ShipyardHome, projectIdentity));
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task<ServeProcess> StartHostAsync()
	{
		var process = ServeProcess.Start(ServeProcess.NewShipyardHome(), await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await process.WaitForDiscoveryAsync()).IsNotNull();
		return process;
	}

	private static JsonElement Printed((int Exit, string Out, string Err) run) =>
		run.Exit == 0 ? JsonElement.Parse(run.Out) : throw new InvalidOperationException($"The command exited with {run.Exit}: {run.Err}");

	private static string Reference(JsonElement element) => element.GetProperty("reference").GetString()!;

	private static string[] RelativeFiles(JsonElement export)
	{
		var root = export.GetProperty("outputPath").GetString()!;
		return [.. export.GetProperty("files").EnumerateArray().Select(file => Path.GetRelativePath(root, file.GetString()!)).Order(StringComparer.Ordinal)];
	}

	[Test]
	public async Task An_archive_that_the_export_wrote_restores_into_an_empty_tenant_with_equal_record_counts()
	{
		await using var source = await StartHostAsync();
		var workspace = NewWorkspace("archive-source");
		var bodyFile = Path.Combine(workspace, "body.md");
		File.WriteAllText(bodyFile, "The issue body.\n");
		var initiative = Printed(Run(workspace, source, null, "create", "initiative", "--title", "Archived initiative", "--json"));
		var issue = Printed(Run(workspace, source, null, "create", "issue", "--title", "Archived issue", "--parent", Reference(initiative), "--body-file", bodyFile, "--json"));
		Printed(Run(workspace, source, null, "comment", "add", Reference(issue), "--body-file", bodyFile, "--json"));
		var exported = Printed(Run(workspace, source, null, "export", "project", "--output", "archive", "--json"));
		var archiveFolder = exported.GetProperty("outputPath").GetString()!;

		await using var destination = await StartHostAsync();
		var destinationWorkspace = NewWorkspace("archive-destination");
		var imported = Printed(Run(destinationWorkspace, destination, null, "import", archiveFolder, "--json"));

		var expected = ProjectBundle.ExpectedCounts(ProjectArchive.Read(archiveFolder).Bundle);
		var counts = imported.GetProperty("counts");
		await Assert.That(counts.GetProperty("entities").GetInt32()).IsEqualTo(expected.Entities).And.IsEqualTo(4);
		await Assert.That(counts.GetProperty("relations").GetInt32()).IsEqualTo(expected.Relations);
		await Assert.That(counts.GetProperty("issueComments").GetInt32()).IsEqualTo(expected.IssueComments).And.IsEqualTo(1);
		await Assert.That(counts.GetProperty("revisionEntries").GetInt32()).IsEqualTo(expected.RevisionEntries);
		await Assert.That(imported.GetProperty("editedReferences").GetArrayLength()).IsEqualTo(0);

		// Selecting the restored project shows the same records: an export of it lists the same archive files. The test names the project by its ID,
		// because the project identity input of the environment is sanitized to lower case and a reference would not match.
		var projectId = imported.GetProperty("projectId").GetString()!;
		var again = Printed(Run(destinationWorkspace, destination, projectId, "export", "project", "--output", "again", "--json"));
		await Assert.That(RelativeFiles(again)).IsEquivalentTo(RelativeFiles(exported));
		var shown = Printed(Run(destinationWorkspace, destination, projectId, "show", Reference(issue), "--json"));
		await Assert.That(shown.GetProperty("entity").GetProperty("body").GetString()).IsEqualTo("The issue body.\n");
		await Assert.That(shown.GetProperty("comments").GetProperty("total").GetInt32()).IsEqualTo(1);
	}

	[Test]
	public async Task An_import_into_a_tenant_that_holds_records_fails_and_changes_nothing()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("archive-twice");
		Printed(Run(workspace, host, null, "create", "initiative", "--title", "Archived initiative", "--json"));
		var exported = Printed(Run(workspace, host, null, "export", "project", "--output", "archive", "--json"));
		var before = Printed(Run(workspace, host, null, "list", "initiative", "--json")).GetProperty("total").GetInt32();

		var refused = Run(workspace, host, null, "import", exported.GetProperty("outputPath").GetString()!, "--json");

		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Err).Contains("already contains records");
		await Assert.That(Printed(Run(workspace, host, null, "list", "initiative", "--json")).GetProperty("total").GetInt32()).IsEqualTo(before);
	}

	[Test]
	public async Task The_export_refuses_a_missing_target_an_unknown_initiative_and_an_existing_archive_without_force()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("archive-refusals");

		var initiative = Run(workspace, host, null, "export", "INIT_0000", "--json");
		var missing = Run(workspace, host, null, "export", "--json");
		Printed(Run(workspace, host, null, "export", "project", "--output", "archive", "--json"));
		var existing = Run(workspace, host, null, "export", "project", "--output", "archive", "--json");
		var forced = Run(workspace, host, null, "export", "project", "--output", "archive", "--force", "--json");

		await Assert.That(initiative.Exit).IsEqualTo(1);
		await Assert.That(initiative.Err).Contains("Entity not found: INIT_0000");
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Err).Contains("Missing argument. Usage: export <initiativeId|project>");
		await Assert.That(existing.Exit).IsEqualTo(1);
		await Assert.That(existing.Err).Contains("Export output already exists: ");
		await Assert.That(forced.Exit).IsEqualTo(0);
	}

	[Test]
	public async Task An_initiative_export_writes_the_folder_and_the_single_file_report_from_the_records_of_the_tenant()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("initiative-export");
		var bodyFile = Path.Combine(workspace, "body.md");
		File.WriteAllText(bodyFile, "The issue body.\n");
		var initiative = Printed(Run(workspace, host, null, "create", "initiative", "--title", "Reported initiative", "--json"));
		var issue = Printed(Run(workspace, host, null, "create", "issue", "--title", "Reported issue", "--parent", Reference(initiative), "--body-file", bodyFile, "--json"));
		Printed(Run(workspace, host, null, "comment", "add", Reference(issue), "--body-file", bodyFile, "--json"));
		Printed(Run(workspace, host, null, "context", "define", "Order", "--scope", Reference(initiative), "--body-file", bodyFile, "--avoid", "Purchase", "--json"));

		var folder = Printed(Run(workspace, host, null, "export", Reference(initiative), "--output", "out", "--json"));
		var report = Printed(Run(workspace, host, null, "export", Reference(initiative), "--single-file", "--json"));
		var written = Printed(Run(workspace, host, null, "export", Reference(initiative), "--single-file", "--output", "reports/initiative.md", "--json"));
		var human = Run(workspace, host, null, "export", Reference(initiative), "--single-file");

		await Assert.That(folder.GetProperty("mode").GetString()).IsEqualTo("directory");
		await Assert.That(folder.GetProperty("scope").GetString()).IsEqualTo("initiative");
		await Assert.That(RelativeFiles(folder)).Contains("initiative.md").And.Contains("context.md").And.Contains(Path.Combine("issues", $"{issue.GetProperty("id").GetString()}.md")).And.Contains(Path.Combine("relations", "tracks.md"));
		var markdown = report.GetProperty("markdown").GetString()!;
		await Assert.That(report.GetProperty("initiativeId").GetString()).IsEqualTo(initiative.GetProperty("id").GetString());
		await Assert.That(report.GetProperty("mode").GetString()).IsEqualTo("single-file");
		await Assert.That(report.GetProperty("scope").GetString()).IsEqualTo("initiative");
		await Assert.That(markdown).Contains("type: \"initiative-export\"").And.Contains("Reported issue").And.Contains("The issue body.").And.Contains("#### Conversation").And.Contains("- Order: ").And.Contains("Avoid: Purchase.");
		await Assert.That(markdown).Contains("--tracks-->");
		var outputPath = written.GetProperty("outputPath").GetString()!;
		var file = File.ReadAllText(outputPath);
		await Assert.That(file).StartsWith("---\ntype: \"initiative-export\"").And.EndsWith("\n").And.Contains("Reported issue");
		await Assert.That(written.GetProperty("markdown").GetString()!.TrimEnd() + "\n").IsEqualTo(file);
		await Assert.That(human.Out).Contains("type: \"initiative-export\"");
	}

	[Test]
	public async Task The_project_single_file_report_lists_the_records_of_the_project()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("project-report");
		var bodyFile = Path.Combine(workspace, "body.md");
		File.WriteAllText(bodyFile, "The issue body.\n");
		var initiative = Printed(Run(workspace, host, null, "create", "initiative", "--title", "Reported initiative", "--json"));
		var issue = Printed(Run(workspace, host, null, "create", "issue", "--title", "Reported issue", "--parent", Reference(initiative), "--body-file", bodyFile, "--json"));
		Printed(Run(workspace, host, null, "comment", "add", Reference(issue), "--body-file", bodyFile, "--json"));

		var report = Printed(Run(workspace, host, null, "export", "project", "--single-file", "--json"));
		var written = Printed(Run(workspace, host, null, "export", "project", "--single-file", "--output", "reports/project.md", "--json"));
		var refused = Run(workspace, host, null, "export", "project", "--single-file", "--include-instructions", "--json");

		var markdown = report.GetProperty("markdown").GetString()!;
		await Assert.That(report.GetProperty("scope").GetString()).IsEqualTo("project");
		await Assert.That(report.GetProperty("mode").GetString()).IsEqualTo("single-file");
		await Assert.That(report.TryGetProperty("initiativeId", out _)).IsFalse();
		await Assert.That(report.GetProperty("generatedAt").GetString()).IsNotNull();
		await Assert.That(markdown).StartsWith("---\ntype: \"project-export\"").And.Contains("# Project Export").And.Contains("## User Directory").And.Contains("Reported issue").And.Contains("#### Conversation").And.Contains("## Reported initiative".Replace("## Reported initiative", "Reported initiative"));
		await Assert.That(File.ReadAllText(written.GetProperty("outputPath").GetString()!)).StartsWith("---\ntype: \"project-export\"").And.EndsWith("\n");
		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Err).Contains("--include-instructions requires a project directory export.");
	}

	[Test]
	public async Task The_personal_instructions_of_the_login_travel_in_the_archive_only_with_include_instructions()
	{
		await using var source = await StartHostAsync();
		var sourceWorkspace = NewWorkspace("archive-owner-source");
		Printed(Run(sourceWorkspace, source, null, "create", "initiative", "--title", "With instructions", "--json"));
		var plain = Printed(Run(sourceWorkspace, source, null, "export", "project", "--output", "plain", "--json"));
		var read = ProjectArchive.Read(plain.GetProperty("outputPath").GetString()!);
		static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
		var instructions = new MigrationInstructions(
			[new("skill/review", "skill", "Override.\n", 2, Hash("Override.\n"), "1.0.0")],
			[new("fragment/note", 1, "Note.\n", Hash("Note.\n"), false)],
			[new("skill/review", 1, "skill", "Default.\n", Hash("Default.\n"), "1.0.0", true)]);
		var archiveFolder = Path.Combine(sourceWorkspace, "with-instructions");
		ProjectArchive.Write(read.Bundle with { Instructions = instructions }, read.Manifest.ProjectId, archiveFolder, sourceWorkspace, includeInstructions: true, force: false);

		await using var destination = await StartHostAsync();
		var destinationWorkspace = NewWorkspace("archive-owner-destination");
		var imported = Printed(Run(destinationWorkspace, destination, null, "import", archiveFolder, "--include-instructions", "--json"));
		var projectId = imported.GetProperty("projectId").GetString()!;
		var withInstructions = Printed(Run(destinationWorkspace, destination, projectId, "export", "project", "--output", "again", "--include-instructions", "--json"));
		var without = Printed(Run(destinationWorkspace, destination, projectId, "export", "project", "--output", "again-plain", "--json"));

		await Assert.That(imported.GetProperty("counts").GetProperty("instructionOverrides").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("counts").GetProperty("instructionPersonalFragments").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("counts").GetProperty("instructionHistory").GetInt32()).IsEqualTo(1);
		var again = ProjectArchive.Read(withInstructions.GetProperty("outputPath").GetString()!);
		await Assert.That(again.Manifest.InstructionsIncluded).IsTrue();
		await Assert.That(again.Bundle.Instructions.Overrides.Single().Body).IsEqualTo("Override.\n");
		await Assert.That(again.Bundle.Instructions.PersonalFragments.Single().ItemKey).IsEqualTo("fragment/note");
		await Assert.That(again.Bundle.Instructions.History.Single().IsDefault).IsTrue();
		await Assert.That(ProjectArchive.Read(without.GetProperty("outputPath").GetString()!).Bundle.Instructions.Count).IsEqualTo(0);
		await Assert.That(RelativeFiles(without).Any(file => file.StartsWith("instructions", StringComparison.Ordinal))).IsFalse();
		await Assert.That(RelativeFiles(withInstructions).Count(file => file.StartsWith("instructions", StringComparison.Ordinal))).IsEqualTo(3);
	}

	[Test]
	public async Task An_archive_with_the_instruction_flag_needs_include_instructions_to_import()
	{
		await using var source = await StartHostAsync();
		var workspace = NewWorkspace("archive-instructions");
		var exported = Printed(Run(workspace, source, null, "export", "project", "--output", "archive", "--include-instructions", "--json"));
		var archiveFolder = exported.GetProperty("outputPath").GetString()!;
		await using var destination = await StartHostAsync();
		var destinationWorkspace = NewWorkspace("archive-instructions-destination");

		var refused = Run(destinationWorkspace, destination, null, "import", archiveFolder, "--json");
		var accepted = Run(destinationWorkspace, destination, null, "import", archiveFolder, "--include-instructions", "--json");

		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Err).Contains("Use --include-instructions to import them.");
		await Assert.That(accepted.Exit).IsEqualTo(0);
	}
}
