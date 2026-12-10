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
	public async Task The_export_refuses_a_target_other_than_the_project_and_an_existing_archive_without_force()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("archive-refusals");

		var initiative = Run(workspace, host, null, "export", "INIT_0000", "--json");
		var missing = Run(workspace, host, null, "export", "--json");
		Printed(Run(workspace, host, null, "export", "project", "--output", "archive", "--json"));
		var existing = Run(workspace, host, null, "export", "project", "--output", "archive", "--json");
		var forced = Run(workspace, host, null, "export", "project", "--output", "archive", "--force", "--json");

		await Assert.That(initiative.Exit).IsEqualTo(1);
		await Assert.That(initiative.Err).Contains("Only `export project` is available.");
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Err).Contains("Missing argument. Usage: export project");
		await Assert.That(existing.Exit).IsEqualTo(1);
		await Assert.That(existing.Err).Contains("Export output already exists: ");
		await Assert.That(forced.Exit).IsEqualTo(0);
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
