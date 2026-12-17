using System.Text.Json;
using AgentLogbook.Cli.Export;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Testing;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The commands <c>export</c> and <c>import</c> against a Local API host that serves fixed records: the archive of
/// <c>tests/Shared/Fixtures/project-archive.json</c>, and the initiative and the project snapshot of <c>Export/Fixtures</c>. The tests check the files that the commands
/// write, the data that they send to the store, and their refusals.
/// </summary>
public class ExportImportCommandTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-archive-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static JsonElement Printed((int Exit, string Out, string Err) run) =>
		run.Exit == 0 ? JsonElement.Parse(run.Out) : throw new InvalidOperationException($"The command exited with {run.Exit}: {run.Err}");

	private static string[] RelativeFiles(JsonElement export)
	{
		var root = export.GetProperty("outputPath").GetString()!;
		return [.. export.GetProperty("files").EnumerateArray().Select(file => Path.GetRelativePath(root, file.GetString()!)).Order(StringComparer.Ordinal)];
	}

	private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Export", "Fixtures", name);

	/// <summary>The bundle of the fixture archive, and the project that the archive names.</summary>
	private static (MigrationBundle Bundle, ArchiveManifest Manifest) FixtureArchive()
	{
		var archive = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		return (archive.Bundle, archive.Manifest);
	}

	private static ScriptedStores ArchiveStores(MigrationBundle bundle, string projectId)
	{
		var stores = new ScriptedStores();
		stores.WorkspaceScript.On(nameof(IWorkspaceInitializer.InitializeAsync), arguments => InitializedFor(bundle, projectId, (string)arguments[0]!));
		stores.MigrationScript
			.Returns(nameof(IMigrationBundleStore.ExportAsync), bundle)
			.On(nameof(IMigrationBundleStore.RestoreProjectAsync), arguments => ProjectBundle.ExpectedCounts((MigrationBundle)arguments[1]!));
		return stores;
	}

	/// <summary>The stores for the initiative export: the fixture input of the initiative export, served as the store answers it.</summary>
	private static ScriptedStores InitiativeStores(out EntityRecord initiative, out EntityRecord issue)
	{
		using var input = JsonDocument.Parse(File.ReadAllText(FixturePath("initiative-input.json")));
		var root = input.RootElement;
		T Read<T>(string name) => root.GetProperty(name).Deserialize<T>(JsonSerializerOptions.Web)!;
		var bundle = Read<InitiativeBundle>("bundle");
		var context = Read<ContextDetails>("context");
		var comments = Read<Dictionary<string, List<IssueCommentRecord>>>("commentsByIssueId").ToDictionary(pair => pair.Key, pair => new IssueCommentPage(pair.Value, [], pair.Value.Count, null));
		initiative = bundle.Initiative;
		issue = bundle.Issues[0];
		using var project = JsonDocument.Parse(File.ReadAllText(FixturePath("project-snapshot.json")));
		var snapshot = project.RootElement.GetProperty("snapshot").Deserialize<DatabaseSnapshot>(JsonSerializerOptions.Web)! with
		{
			Relations = Read<List<RelationRecord>>("relations"),
			PlanEntries = Read<List<PlanEntryRecord>>("planEntries"),
			Users = Read<List<UserDirectoryRecord>>("users"),
		};
		var stores = new ScriptedStores();
		stores.EntityScript
			.Returns(nameof(IEntityStore.GetDatabaseSnapshotAsync), snapshot)
			.On(nameof(IEntityStore.GetInitiativeBundleAsync), arguments => (string?)arguments[2] == bundle.Initiative.Reference || (string?)arguments[2] == bundle.Initiative.Id
				? bundle
				: throw new EntityException($"Entity not found: {arguments[2]}"))
			.On(nameof(IEntityStore.ListIssueCommentsAsync), arguments => comments.GetValueOrDefault(((ListIssueCommentsRequest)arguments[2]!).IssueId!) ?? new IssueCommentPage([], [], 0, null))
			.Returns(nameof(IEntityStore.GetContextDetailsAsync), context);
		return stores;
	}

	[Test]
	public async Task An_archive_that_the_export_wrote_is_sent_whole_to_the_store_by_the_import()
	{
		var (bundle, manifest) = FixtureArchive();
		await using var source = await FakeLocalHost.StartAsync(ArchiveStores(bundle, manifest.ProjectId));
		var workspace = NewWorkspace("archive-source");
		var exported = Printed(Run(workspace, source, "export", "project", "--output", "archive", "--json"));
		var archiveFolder = exported.GetProperty("outputPath").GetString()!;

		var destinationStores = ArchiveStores(bundle, manifest.ProjectId);
		await using var destination = await FakeLocalHost.StartAsync(destinationStores);
		var imported = Printed(Run(NewWorkspace("archive-destination"), destination, "import", archiveFolder, "--json"));

		var expected = ProjectBundle.ExpectedCounts(ProjectArchive.Read(archiveFolder).Bundle);
		var counts = imported.GetProperty("counts");
		await Assert.That(counts.GetProperty("entities").GetInt32()).IsEqualTo(expected.Entities).And.IsEqualTo(4);
		await Assert.That(counts.GetProperty("relations").GetInt32()).IsEqualTo(expected.Relations);
		await Assert.That(counts.GetProperty("issueComments").GetInt32()).IsEqualTo(expected.IssueComments);
		await Assert.That(counts.GetProperty("revisionEntries").GetInt32()).IsEqualTo(expected.RevisionEntries);
		await Assert.That(imported.GetProperty("editedReferences").GetArrayLength()).IsEqualTo(0);
		await Assert.That(imported.GetProperty("projectId").GetString()).IsEqualTo(manifest.ProjectId);
		var sent = (MigrationBundle)destinationStores.MigrationScript.CallsOf(nameof(IMigrationBundleStore.RestoreProjectAsync)).Single()[1]!;
		await Assert.That(sent.Chains.Entities.Count).IsEqualTo(bundle.Chains.Entities.Count);
		await Assert.That(sent.Chains.Entities.Select(chain => chain.Head.Id)).IsEquivalentTo(bundle.Chains.Entities.Select(chain => chain.Head.Id));
	}

	[Test]
	public async Task An_import_of_an_archive_with_an_edited_file_names_the_edited_records_and_the_cut_history()
	{
		var (bundle, manifest) = FixtureArchive();
		await using var source = await FakeLocalHost.StartAsync(ArchiveStores(bundle, manifest.ProjectId));
		var archiveFolder = Printed(Run(NewWorkspace("edit-source"), source, "export", "project", "--output", "archive", "--json")).GetProperty("outputPath").GetString()!;
		var term = Directory.GetFiles(Path.Combine(archiveFolder, "contextTerms"), "*.md").Single();
		File.WriteAllText(term, "An edited definition.\n");
		var reference = Path.GetFileName(term).Split("--")[0];

		await using var destination = await FakeLocalHost.StartAsync(ArchiveStores(bundle, manifest.ProjectId));
		var text = Run(NewWorkspace("edit-destination"), destination, "import", archiveFolder);

		await Assert.That(text.Exit).IsEqualTo(0);
		await Assert.That(text.Out).Contains($"1 records edited; their older history is cut: {reference}");
	}

	[Test]
	public async Task A_refusal_of_the_store_for_an_import_is_printed_and_the_command_fails()
	{
		var (bundle, manifest) = FixtureArchive();
		var stores = ArchiveStores(bundle, manifest.ProjectId);
		stores.MigrationScript.On(nameof(IMigrationBundleStore.RestoreProjectAsync), _ => throw new EntityException("The destination already contains records."));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("archive-twice");
		var exported = Printed(Run(workspace, host, "export", "project", "--output", "archive", "--json"));

		var refused = Run(workspace, host, "import", exported.GetProperty("outputPath").GetString()!, "--json");

		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Out).IsEmpty();
		await Assert.That(refused.Err).Contains("already contains records");
	}

	[Test]
	public async Task The_export_refuses_a_missing_target_an_unknown_initiative_and_an_existing_archive_without_force()
	{
		var stores = InitiativeStores(out _, out _);
		var (bundle, manifest) = FixtureArchive();
		stores.MigrationScript.Returns(nameof(IMigrationBundleStore.ExportAsync), bundle);
		stores.WorkspaceScript.On(nameof(IWorkspaceInitializer.InitializeAsync), arguments => InitializedFor(bundle, manifest.ProjectId, (string)arguments[0]!));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("archive-refusals");

		var initiative = Run(workspace, host, "export", "INIT_0000", "--json");
		var missing = Run(workspace, host, "export", "--json");
		Printed(Run(workspace, host, "export", "project", "--output", "archive", "--json"));
		var existing = Run(workspace, host, "export", "project", "--output", "archive", "--json");
		var forced = Run(workspace, host, "export", "project", "--output", "archive", "--force", "--json");

		await Assert.That(initiative.Exit).IsEqualTo(1);
		await Assert.That(initiative.Err).Contains("Entity not found: INIT_0000");
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Err).Contains("Missing argument. Usage: export <initiativeId|project>");
		await Assert.That(existing.Exit).IsEqualTo(1);
		await Assert.That(existing.Err).Contains("Export output already exists: ");
		await Assert.That(forced.Exit).IsEqualTo(0);
	}

	private static InitializedWorkspace InitializedFor(MigrationBundle bundle, string projectId, string tenantId)
	{
		var chain = bundle.Chains.Entities.Single(chain => chain.Head.Id == projectId).Head;
		var project = new WorkspaceEntity(chain.Id, chain.Reference, chain.ShortReference ?? chain.Reference, chain.Title);
		return new InitializedWorkspace(tenantId, project, project, false, project, project);
	}

	[Test]
	public async Task An_initiative_export_writes_the_folder_and_the_single_file_report_from_the_records_of_the_store()
	{
		var stores = InitiativeStores(out var initiative, out var issue);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("initiative-export");

		var folder = Printed(Run(workspace, host, "export", initiative.Reference, "--output", "out", "--json"));
		var report = Printed(Run(workspace, host, "export", initiative.Reference, "--single-file", "--json"));
		var written = Printed(Run(workspace, host, "export", initiative.Reference, "--single-file", "--output", "reports/initiative.md", "--json"));
		var human = Run(workspace, host, "export", initiative.Reference, "--single-file");

		await Assert.That(folder.GetProperty("mode").GetString()).IsEqualTo("directory");
		await Assert.That(folder.GetProperty("scope").GetString()).IsEqualTo("initiative");
		await Assert.That(RelativeFiles(folder)).Contains("initiative.md").And.Contains("context.md").And.Contains(Path.Combine("issues", $"{issue.Id}.md")).And.Contains(Path.Combine("relations", "tracks.md"));
		var markdown = report.GetProperty("markdown").GetString()!;
		await Assert.That(report.GetProperty("initiativeId").GetString()).IsEqualTo(initiative.Id);
		await Assert.That(report.GetProperty("mode").GetString()).IsEqualTo("single-file");
		await Assert.That(report.GetProperty("scope").GetString()).IsEqualTo("initiative");
		await Assert.That(markdown).Contains("type: \"initiative-export\"").And.Contains(issue.Title).And.Contains("--tracks-->");
		var outputPath = written.GetProperty("outputPath").GetString()!;
		var file = File.ReadAllText(outputPath);
		await Assert.That(file).StartsWith("---\ntype: \"initiative-export\"").And.EndsWith("\n").And.Contains(issue.Title);
		await Assert.That(written.GetProperty("markdown").GetString()!.TrimEnd() + "\n").IsEqualTo(file);
		await Assert.That(human.Out).Contains("type: \"initiative-export\"");
	}

	[Test]
	public async Task The_project_single_file_report_lists_the_records_of_the_project()
	{
		using var project = JsonDocument.Parse(File.ReadAllText(FixturePath("project-snapshot.json")));
		var snapshot = project.RootElement.GetProperty("snapshot").Deserialize<DatabaseSnapshot>(JsonSerializerOptions.Web)!;
		var comments = project.RootElement.GetProperty("commentsByIssueId").Deserialize<Dictionary<string, List<IssueCommentRecord>>>(JsonSerializerOptions.Web)!.ToDictionary(pair => pair.Key, pair => new IssueCommentPage(pair.Value, [], pair.Value.Count, null));
		var stores = new ScriptedStores();
		stores.EntityScript
			.Returns(nameof(IEntityStore.GetDatabaseSnapshotAsync), snapshot)
			.On(nameof(IEntityStore.ListIssueCommentsAsync), arguments => comments.GetValueOrDefault(((ListIssueCommentsRequest)arguments[2]!).IssueId!) ?? new IssueCommentPage([], [], 0, null));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("project-report");

		var report = Printed(Run(workspace, host, "export", "project", "--single-file", "--json"));
		var written = Printed(Run(workspace, host, "export", "project", "--single-file", "--output", "reports/project.md", "--json"));
		var refused = Run(workspace, host, "export", "project", "--single-file", "--include-instructions", "--json");

		var markdown = report.GetProperty("markdown").GetString()!;
		await Assert.That(report.GetProperty("scope").GetString()).IsEqualTo("project");
		await Assert.That(report.GetProperty("mode").GetString()).IsEqualTo("single-file");
		await Assert.That(report.TryGetProperty("initiativeId", out _)).IsFalse();
		await Assert.That(report.GetProperty("generatedAt").GetString()).IsNotNull();
		await Assert.That(markdown).StartsWith("---\ntype: \"project-export\"").And.Contains("# Project Export").And.Contains("## User Directory");
		await Assert.That(File.ReadAllText(written.GetProperty("outputPath").GetString()!)).StartsWith("---\ntype: \"project-export\"").And.EndsWith("\n");
		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Err).Contains("--include-instructions requires a project directory export.");
	}

	[Test]
	public async Task The_personal_instructions_of_the_login_travel_in_the_archive_only_with_include_instructions()
	{
		var (fixture, manifest) = FixtureArchive();
		static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
		var instructions = new MigrationInstructions(
			[new("skill/review", "skill", "Override.\n", 2, Hash("Override.\n"), "1.0.0")],
			[new("fragment/note", 1, "Note.\n", Hash("Note.\n"), false)],
			[new("skill/review", 1, "skill", "Default.\n", Hash("Default.\n"), "1.0.0", true)]);
		var bundle = fixture with { Instructions = instructions };
		var sourceStores = ArchiveStores(bundle, manifest.ProjectId);
		await using var source = await FakeLocalHost.StartAsync(sourceStores);
		var workspace = NewWorkspace("archive-owner");

		var withInstructions = Printed(Run(workspace, source, "export", "project", "--output", "with", "--include-instructions", "--json"));
		var without = Printed(Run(workspace, source, "export", "project", "--output", "without", "--json"));

		var again = ProjectArchive.Read(withInstructions.GetProperty("outputPath").GetString()!);
		await Assert.That(again.Manifest.InstructionsIncluded).IsTrue();
		await Assert.That(again.Bundle.Instructions.Overrides.Single().Body).IsEqualTo("Override.\n");
		await Assert.That(again.Bundle.Instructions.PersonalFragments.Single().ItemKey).IsEqualTo("fragment/note");
		await Assert.That(again.Bundle.Instructions.History.Single().IsDefault).IsTrue();
		await Assert.That(ProjectArchive.Read(without.GetProperty("outputPath").GetString()!).Bundle.Instructions.Count).IsEqualTo(0);
		await Assert.That(RelativeFiles(without).Any(file => file.StartsWith("instructions", StringComparison.Ordinal))).IsFalse();
		await Assert.That(RelativeFiles(withInstructions).Count(file => file.StartsWith("instructions", StringComparison.Ordinal))).IsEqualTo(3);

		var destinationStores = ArchiveStores(bundle, manifest.ProjectId);
		await using var destination = await FakeLocalHost.StartAsync(destinationStores);
		var destinationWorkspace = NewWorkspace("archive-owner-destination");
		var refused = Run(destinationWorkspace, destination, "import", withInstructions.GetProperty("outputPath").GetString()!, "--json");
		var imported = Printed(Run(destinationWorkspace, destination, "import", withInstructions.GetProperty("outputPath").GetString()!, "--include-instructions", "--json"));

		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Err).Contains("Use --include-instructions to import them.");
		await Assert.That(imported.GetProperty("counts").GetProperty("instructionOverrides").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("counts").GetProperty("instructionPersonalFragments").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("counts").GetProperty("instructionHistory").GetInt32()).IsEqualTo(1);
		await Assert.That(destinationStores.MigrationScript.CallsOf(nameof(IMigrationBundleStore.RestoreProjectAsync)).Count).IsEqualTo(1);
	}
}
