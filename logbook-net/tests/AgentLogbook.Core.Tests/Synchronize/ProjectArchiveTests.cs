using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Testing;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Tests.Synchronize;

/// <summary>
/// The project archive files without a host. The fixture is the archive in <c>tests/Shared/Fixtures/project-archive.json</c>. Every test checks
/// that the .NET reader accepts the files of this archive.
/// </summary>
public class ProjectArchiveTests
{
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	private static string Section(string archive, string folder) => Directory.GetFiles(Path.Combine(archive, folder), "*.md", SearchOption.AllDirectories).Single();

	private static string Json(MigrationBundle bundle) => JsonSerializer.Serialize(bundle, RpcWire.JsonOptions);

	[Test]
	public async Task Reads_the_fixture_archive()
	{
		var archive = ProjectArchive.Read(ProjectArchiveFixture.Unpack());

		var chains = archive.Bundle.Chains;
		await Assert.That(chains.Entities.Count).IsEqualTo(4);
		await Assert.That(chains.Contexts.Count).IsEqualTo(1);
		await Assert.That(chains.ContextTerms.Count).IsEqualTo(1);
		await Assert.That(chains.IssueComments.Count).IsEqualTo(1);
		await Assert.That(archive.EditedReferences).IsEmpty();
		await Assert.That(archive.Manifest.InstructionsIncluded).IsFalse();
		await Assert.That(archive.Manifest.Documents.Count).IsEqualTo(7);
		await Assert.That(chains.Entities.Single(chain => chain.Head.Id == archive.Manifest.ProjectId).Head.Kind).IsEqualTo("project");
		// The texts come from the Markdown files, not from the structure file.
		await Assert.That(chains.Entities.Single(chain => chain.Head.Kind == "initiative").Head.Body).IsEqualTo("The initiative body.\n");
	}

	[Test]
	public async Task A_written_archive_reads_back_as_the_same_bundle_and_has_the_files_of_the_format()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-archive-out-").FullName, "written");

		var result = ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false);
		var again = ProjectArchive.Read(output);

		await Assert.That(Json(again.Bundle)).IsEqualTo(Json(source.Bundle));
		await Assert.That(result.Mode).IsEqualTo("directory");
		await Assert.That(result.Scope).IsEqualTo("project");
		await Assert.That(result.Files).IsEquivalentTo(result.Files.Order(StringComparer.Ordinal));
		await Assert.That(result.Files.Count).IsEqualTo(7 + 2);
		await Assert.That(Directory.Exists(Path.Combine(output, "history"))).IsFalse();
		var manifestDocuments = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")))!["documents"]!.AsArray();
		await Assert.That(manifestDocuments.All(document => document!["originalFile"] is null && document["originalHash"]!.GetValue<string>().Length == 64)).IsTrue();
		await Assert.That(File.Exists(Path.Combine(output, "manifest.json"))).IsTrue();
		var structure = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "structure.json")))!;
		// The structure file holds no text: the head texts are empty and the Markdown files hold them.
		await Assert.That(structure["chains"]!["entities"]![0]!["head"]!["body"]!.GetValue<string>()).IsEqualTo("");
		await Assert.That(structure["chains"]!["entities"]![0]!["head"]!["shortReference"]).IsNotNull();
		await Assert.That(Directory.GetFiles(Path.GetDirectoryName(output)!).Concat(Directory.GetDirectories(Path.GetDirectoryName(output)!)).Count()).IsEqualTo(1);
	}

	[Test]
	public async Task An_edited_Markdown_file_becomes_a_new_revision_of_the_archive_editor_and_cuts_the_older_history()
	{
		var folder = ProjectArchiveFixture.Unpack();
		var issueFile = Section(folder, "entities/issue");
		var termFile = Section(folder, "contextTerms");
		File.WriteAllText(issueFile, "# Edited\n\n---\n\nExact body.\n\n", Utf8);
		File.WriteAllText(termFile, "The new definition.\n", Utf8);

		var archive = ProjectArchive.Read(folder);

		var issue = archive.Bundle.Chains.Entities.Single(chain => chain.Head.Kind == "issue");
		await Assert.That(archive.EditedReferences.Count).IsEqualTo(2);
		await Assert.That(archive.EditedReferences).Contains(issue.Head.Reference);
		await Assert.That(issue.Head.Body).IsEqualTo("# Edited\n\n---\n\nExact body.\n\n");
		await Assert.That(issue.Head.Revision).IsEqualTo(2);
		await Assert.That(issue.Head.BodySource).IsEqualTo("authored");
		// The older text is not in the archive, so the steps below the edit are cut.
		await Assert.That(issue.Deltas).IsEmpty();
		await Assert.That(archive.Bundle.UsersNamed("Archive Markdown edit")).IsEqualTo(1);
		await Assert.That(archive.Bundle.Chains.ContextTerms.Single().Head.Definition).IsEqualTo("The new definition.\n");
	}

	[Test]
	[Arguments("entities/issue")]
	[Arguments("entities/initiative")]
	[Arguments("contexts")]
	[Arguments("contextTerms")]
	[Arguments("issueComments")]
	public async Task An_unchanged_file_is_no_edit_and_a_changed_file_is_one_edit_by_its_hash(string folder)
	{
		var unchanged = ProjectArchiveFixture.Unpack();
		await Assert.That(ProjectArchive.Read(unchanged).EditedReferences).IsEmpty();

		var changed = ProjectArchiveFixture.Unpack();
		var file = Section(changed, folder);
		File.WriteAllText(file, File.ReadAllText(file) + "More.\n", Utf8);
		var archive = ProjectArchive.Read(changed);

		await Assert.That(archive.EditedReferences.Count).IsEqualTo(1);
		await Assert.That(Path.GetFileName(file).StartsWith(archive.EditedReferences[0], StringComparison.Ordinal)).IsTrue();
	}

	[Test]
	public async Task An_originalHash_that_hides_an_edit_is_caught_by_the_content_hash_of_the_head()
	{
		var folder = ProjectArchiveFixture.Unpack();
		var file = Section(folder, "contextTerms");
		var text = "Hidden edit.\n";
		File.WriteAllText(file, text, Utf8);
		var manifestPath = Path.Combine(folder, "manifest.json");
		var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
		var document = manifest["documents"]!.AsArray().Single(item => item!["section"]!.GetValue<string>() == "contextTerms")!;
		document["originalHash"] = Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(text)));
		File.WriteAllText(manifestPath, manifest.ToJsonString());

		var failure = Assert.Throws<SynchronizeException>(() => ProjectArchive.Read(folder));

		await Assert.That(failure.Message).StartsWith("Archive content hash mismatch: ");
	}

	[Test]
	public async Task An_unsupported_version_is_refused_before_the_version_files_are_read()
	{
		var root = Directory.CreateTempSubdirectory("logbook-archive-version-").FullName;
		File.WriteAllText(Path.Combine(root, "manifest.json"), """{"format":"agent-logbook-project","version":4,"futureMetadata":{"layout":"another-format"}}""");

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(root));

		await Assert.That(failure.Message).IsEqualTo("Unsupported project archive version: 4. Supported version: 3.");
	}

	[Test]
	[Arguments("../outside.md", "Invalid archive path: ../outside.md.")]
	[Arguments("/etc/passwd", "Invalid archive path: /etc/passwd.")]
	[Arguments("entities\\x.md", "Invalid archive path: entities\\x.md.")]
	[Arguments("entities//x.md", "Invalid archive path: entities//x.md.")]
	public async Task A_document_path_outside_the_archive_rules_is_refused(string file, string message)
	{
		var folder = ProjectArchiveFixture.Unpack();
		var manifestPath = Path.Combine(folder, "manifest.json");
		var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
		manifest["documents"]![0]!["file"] = file;
		File.WriteAllText(manifestPath, manifest.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(folder));

		await Assert.That(failure.Message).IsEqualTo(message);
	}

	[Test]
	public async Task A_symbolic_link_that_leaves_the_archive_is_refused()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		var folder = ProjectArchiveFixture.Unpack();
		var outside = Path.Combine(Path.GetDirectoryName(folder)!, "outside.md");
		File.WriteAllText(outside, "Outside text.");
		var issueFile = Section(folder, "entities/issue");
		File.Delete(issueFile);
		File.CreateSymbolicLink(issueFile, outside);

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(folder));

		await Assert.That(failure.Message).StartsWith("Archive path leaves the archive: entities/issue/");
	}

	[Test]
	public async Task A_missing_document_file_and_an_old_originalFile_member_are_refused()
	{
		var missing = ProjectArchiveFixture.Unpack();
		File.Delete(Section(missing, "entities/issue"));
		var old = ProjectArchiveFixture.Unpack();
		var manifestPath = Path.Combine(old, "manifest.json");
		var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
		manifest["documents"]![0]!["originalFile"] = "history/X/r1.md";
		File.WriteAllText(manifestPath, manifest.ToJsonString());

		var missingFailure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(missing));
		var oldFailure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(old));

		await Assert.That(missingFailure.Message).StartsWith("The archive file cannot be read: entities/issue/");
		await Assert.That(oldFailure.Message).Contains("originalFile: unrecognized member");
	}

	[Test]
	[Arguments("""{"chains":{}}""", "structure.json.chains.entities")]
	[Arguments("""[]""", "structure.json: expected an object")]
	public async Task A_structure_file_that_breaks_the_schema_names_the_member(string structure, string path)
	{
		var folder = ProjectArchiveFixture.Unpack();
		File.WriteAllText(Path.Combine(folder, "structure.json"), structure);

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(folder));

		await Assert.That(failure.Message).Contains(path);
	}

	[Test]
	public async Task The_structure_schema_refuses_an_unknown_member_a_bad_hash_and_a_bad_time()
	{
		var folder = ProjectArchiveFixture.Unpack();
		var structurePath = Path.Combine(folder, "structure.json");
		var original = File.ReadAllText(structurePath);

		string Damage(Action<JsonNode> change)
		{
			var node = JsonNode.Parse(original)!;
			change(node);
			File.WriteAllText(structurePath, node.ToJsonString());
			return Assert.Throws<ArchiveException>(() => ProjectArchive.Read(folder)).Message;
		}

		await Assert.That(Damage(node => node["extra"] = 1)).Contains("structure.json.extra: unrecognized member");
		await Assert.That(Damage(node => node["chains"]!["entities"]![0]!["head"]!["contentHash"] = "ABC")).Contains("contentHash: expected a SHA-256 hash");
		await Assert.That(Damage(node => node["chains"]!["entities"]![0]!["head"]!["createdAt"] = "yesterday")).Contains("createdAt: expected a UTC date and time");
		await Assert.That(Damage(node => node["chains"]!["entities"]![0]!["head"]!["createdAt"] = "2026-13-45T99:99:99Z")).Contains("createdAt: expected a UTC date and time");
		await Assert.That(Damage(node => node["chains"]!["entities"]![0]!["head"]!["kind"] = "nonsense")).Contains("kind: unknown value");
		await Assert.That(Damage(node => node["chains"]!["entities"]![0]!["deltas"] = JsonNode.Parse("""[{"x":1}]"""))).Contains("deltas[0]");
	}

	[Test]
	public async Task A_manifest_with_duplicate_member_names_is_an_archive_error()
	{
		var folder = ProjectArchiveFixture.Unpack();
		File.WriteAllText(Path.Combine(folder, "manifest.json"), """{"format":"agent-logbook-project","version":1,"version":1}""");

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(folder));

		await Assert.That(failure.Message).StartsWith("Invalid project archive: manifest.json");
	}

	[Test]
	public async Task A_document_index_that_does_not_match_the_records_is_refused()
	{
		var folder = ProjectArchiveFixture.Unpack();
		var manifestPath = Path.Combine(folder, "manifest.json");
		var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
		manifest["documents"]!.AsArray().RemoveAt(0);
		File.WriteAllText(manifestPath, manifest.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(folder));

		await Assert.That(failure.Message).IsEqualTo("Archive document index does not match its records.");
	}

	[Test]
	public async Task An_archive_with_instructions_needs_the_manifest_flag_and_keeps_every_instruction_row()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(text)));
		var instructions = new MigrationInstructions(
			[new MigrationInstructionOverride("skill/review", "skill", "Override text.\n", 2, Hash("Override text.\n"), "1.0.0")],
			[new MigrationInstructionFragment("fragment/personal", 1, "Fragment text.\n", Hash("Fragment text.\n"), false)],
			[new MigrationInstructionHistoryEntry("skill/review", 1, "skill", "Default text.\n", Hash("Default text.\n"), "1.0.0", true)]);
		var bundle = source.Bundle with { Instructions = instructions };
		var root = Directory.CreateTempSubdirectory("logbook-archive-instructions-").FullName;
		var current = Path.GetTempPath();

		var refused = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(bundle, source.Manifest.ProjectId, Path.Combine(root, "refused"), current, includeInstructions: false, force: false));
		var output = Path.Combine(root, "with");
		var result = ProjectArchive.Write(bundle, source.Manifest.ProjectId, output, current, includeInstructions: true, force: false);
		var again = ProjectArchive.Read(output);

		await Assert.That(refused.Message).IsEqualTo("Personal instructions require --include-instructions.");
		await Assert.That(result.Files.Count(file => file.Contains($"{Path.DirectorySeparatorChar}instructions{Path.DirectorySeparatorChar}"))).IsEqualTo(3);
		await Assert.That(again.Manifest.InstructionsIncluded).IsTrue();
		await Assert.That(Json(again.Bundle)).IsEqualTo(Json(bundle));

		// An archive that holds instruction files but whose manifest does not say so is refused.
		var manifestPath = Path.Combine(output, "manifest.json");
		var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
		manifest["instructionsIncluded"] = false;
		File.WriteAllText(manifestPath, manifest.ToJsonString());
		var unselected = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));
		await Assert.That(unselected.Message).IsEqualTo("Archive contains unselected personal instructions.");
	}

	[Test]
	public async Task A_write_replaces_a_recognized_archive_only_with_force_and_keeps_unrelated_folders()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var root = Directory.CreateTempSubdirectory("logbook-archive-force-").FullName;
		var current = Path.GetTempPath();
		var unrelated = Path.Combine(root, "unrelated");
		Directory.CreateDirectory(unrelated);
		File.WriteAllText(Path.Combine(unrelated, "keep.txt"), "Keep this file.");
		var archive = Path.Combine(root, "archive");

		var refusedUnrelated = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, unrelated, current, false, force: true));
		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, archive, current, false, force: false);
		File.WriteAllText(Path.Combine(archive, "stale.txt"), "Stale.");
		var refusedExisting = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, archive, current, false, force: false));
		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, archive, current, false, force: true);

		await Assert.That(refusedUnrelated.Message).StartsWith("Export output already exists: ").And.EndsWith("Use --force only to replace a project archive.");
		await Assert.That(refusedExisting.Message).StartsWith("Export output already exists: ");
		await Assert.That(File.ReadAllText(Path.Combine(unrelated, "keep.txt"))).IsEqualTo("Keep this file.");
		await Assert.That(File.Exists(Path.Combine(archive, "stale.txt"))).IsFalse();
		await Assert.That(Json(ProjectArchive.Read(archive).Bundle)).IsEqualTo(Json(source.Bundle));
		await Assert.That(Directory.GetDirectories(root).Length).IsEqualTo(2);
	}

	[Test]
	public async Task A_write_refuses_to_replace_the_current_directory_or_its_parent()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var root = Directory.CreateTempSubdirectory("logbook-archive-cwd-").FullName;
		var archive = Path.Combine(root, "archive");
		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, archive, root, false, force: false);
		var inside = Path.Combine(archive, "entities");

		var same = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, archive, archive, false, force: true));
		var parent = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, archive, inside, false, force: true));

		await Assert.That(same.Message).IsEqualTo("An export cannot replace the current directory or its parent.");
		await Assert.That(parent.Message).IsEqualTo("An export cannot replace the current directory or its parent.");
		await Assert.That(File.Exists(Path.Combine(archive, "manifest.json"))).IsTrue();
	}

	[Test]
	[Arguments("Archive initiative", "archive-initiative")]
	[Arguments("../../ A : readable title", "a-readable-title")]
	[Arguments("Café Ångström", "cafe-angstrom")]
	[Arguments("日本語", "record")]
	[Arguments("", "record")]
	public async Task A_title_becomes_a_safe_readable_file_name_part(string title, string expected)
	{
		await Assert.That(ProjectArchive.Slug(title)).IsEqualTo(expected);
	}

	[Test]
	public async Task A_long_title_is_cut_to_64_characters_without_a_trailing_dash()
	{
		var slug = ProjectArchive.Slug(new string('a', 63) + " b");

		await Assert.That(slug).IsEqualTo(new string('a', 63));
	}
}

internal static class BundleTestExtensions
{
	/// <summary>The number of users with the display name, as a check that the archive editor user is present once.</summary>
	public static int UsersNamed(this MigrationBundle bundle, string displayName) => bundle.Chains.Users.Count(user => user.DisplayName == displayName);
}
