using System.Text;
using System.Text.Json;
using AgentLogbook.Cli.Export;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Tests.Export;

/// <summary>
/// The report and the folder of an initiative export without a host. The expected files in <c>Fixtures</c> are the fixed output for the same input
/// and the same clock, so each test compares the .NET text with them.
/// </summary>
public class InitiativeExportTests
{
	private static readonly TimeProvider Clock = new FixedClock(DateTimeOffset.Parse("2026-05-06T07:08:09.123Z", System.Globalization.CultureInfo.InvariantCulture));

	private static string FixturePath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Export", "Fixtures", .. parts]);

	private static InitiativeMarkdownExport LoadInput()
	{
		using var document = JsonDocument.Parse(File.ReadAllText(FixturePath("initiative-input.json")));
		var root = document.RootElement;
		T Read<T>(string name) => root.GetProperty(name).Deserialize<T>(JsonSerializerOptions.Web)!;
		return new InitiativeMarkdownExport(
			Read<AgentLogbook.Core.Rpc.InitiativeBundle>("bundle"),
			Read<AgentLogbook.Core.Rpc.ContextDetails>("context"),
			Read<List<AgentLogbook.Core.Rpc.RelationRecord>>("relations"),
			Read<Dictionary<string, IReadOnlyList<AgentLogbook.Core.Rpc.IssueCommentRecord>>>("commentsByIssueId"),
			Read<List<AgentLogbook.Core.Rpc.PlanEntryRecord>>("planEntries"),
			Read<List<AgentLogbook.Core.Rpc.UserDirectoryRecord>>("users"));
	}

	private static string NewFolder() => Directory.CreateTempSubdirectory("logbook-initiative-export-").FullName;

	[Test]
	public async Task The_report_equals_the_expected_report()
	{
		var report = ExportMarkdown.RenderInitiative(LoadInput(), Clock).TrimEnd() + "\n";

		await Assert.That(report).IsEqualTo(File.ReadAllText(FixturePath("initiative-report.md")));
	}

	[Test]
	public async Task The_creation_order_gives_the_same_report_for_a_shuffled_input()
	{
		var input = LoadInput();
		var shuffled = input with
		{
			Bundle = input.Bundle with { Entities = [.. input.Bundle.Entities.Reverse()], Issues = [.. input.Bundle.Issues.Reverse()] },
			Relations = [.. input.Relations.Reverse()],
		};

		var report = ExportMarkdown.RenderInitiative(ExportMarkdown.InCreationOrder(shuffled), Clock).TrimEnd() + "\n";

		await Assert.That(report).IsEqualTo(File.ReadAllText(FixturePath("initiative-report.md")));
	}

	[Test]
	public async Task The_folder_has_the_expected_files()
	{
		var root = NewFolder();
		var output = Path.Combine(root, "out");

		var result = InitiativeDirectoryExport.Write(LoadInput(), Clock, output, root, force: false);

		var expectedRoot = FixturePath("initiative-folder");
		var expected = Directory.GetFiles(expectedRoot, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(expectedRoot, file)).Order(StringComparer.Ordinal).ToArray();
		var actual = result.Files.Select(file => Path.GetRelativePath(output, file)).ToArray();
		await Assert.That(actual).IsEquivalentTo(expected);
		await Assert.That(result.Files.Select(file => file)).IsEquivalentTo(result.Files.Order(StringComparer.Ordinal));
		await Assert.That(result.Mode).IsEqualTo("directory");
		await Assert.That(result.Scope).IsEqualTo("initiative");
		foreach (var relative in expected)
		{
			await Assert.That(File.ReadAllText(Path.Combine(output, relative))).IsEqualTo(File.ReadAllText(Path.Combine(expectedRoot, relative)));
		}
	}

	[Test]
	public async Task An_existing_output_needs_force_and_force_replaces_it()
	{
		var root = NewFolder();
		var output = Path.Combine(root, "out");
		InitiativeDirectoryExport.Write(LoadInput(), Clock, output, root, force: false);
		File.WriteAllText(Path.Combine(output, "stale.md"), "stale");

		var refused = Assert.Throws<ArchiveException>(() => InitiativeDirectoryExport.Write(LoadInput(), Clock, output, root, force: false));
		await Assert.That(refused.Message).IsEqualTo($"Export output already exists: {output}. Use --force to replace it.");
		await Assert.That(File.Exists(Path.Combine(output, "stale.md"))).IsTrue();

		InitiativeDirectoryExport.Write(LoadInput(), Clock, output, root, force: true);
		await Assert.That(File.Exists(Path.Combine(output, "stale.md"))).IsFalse();
		await Assert.That(File.Exists(Path.Combine(output, "initiative.md"))).IsTrue();
	}

	[Test]
	public async Task A_forced_export_replaces_only_the_folder_of_an_initiative_export()
	{
		var root = NewFolder();
		var other = Path.Combine(root, "other");
		Directory.CreateDirectory(other);
		File.WriteAllText(Path.Combine(other, "keep.md"), "keep");

		var refused = Assert.Throws<ArchiveException>(() => InitiativeDirectoryExport.Write(LoadInput(), Clock, other, root, force: true));

		await Assert.That(refused.Message).Contains("Use --force only to replace an initiative export.");
		await Assert.That(File.ReadAllText(Path.Combine(other, "keep.md"))).IsEqualTo("keep");
	}

	[Test]
	public async Task A_forced_export_does_not_replace_the_current_directory_or_its_parent()
	{
		var root = NewFolder();
		var current = Path.Combine(root, "work");
		InitiativeDirectoryExport.Write(LoadInput(), Clock, current, root, force: false);
		File.WriteAllText(Path.Combine(current, "keep.md"), "keep");

		var sameFolder = Assert.Throws<ArchiveException>(() => InitiativeDirectoryExport.Write(LoadInput(), Clock, current, current, force: true));
		var parent = Assert.Throws<ArchiveException>(() => InitiativeDirectoryExport.Write(LoadInput(), Clock, root, current, force: true));

		await Assert.That(sameFolder.Message).IsEqualTo("An export cannot replace the current directory or its parent.");
		await Assert.That(parent.Message).IsEqualTo("An export cannot replace the current directory or its parent.");
		await Assert.That(File.ReadAllText(Path.Combine(current, "keep.md"))).IsEqualTo("keep");
	}

	[Test]
	[Arguments(@"D:\exports\init", @"C:\repo", false)]
	[Arguments(@"\\server1\share\out", @"\\server2\share\repo", false)]
	[Arguments(@"\\server\share1\out", @"\\server\share2\repo", false)]
	[Arguments(@"C:\repo-export", @"C:\repo", false)]
	[Arguments(@"C:\repo\out", @"C:\repo", false)]
	[Arguments(@"C:\repo", @"C:\repo", true)]
	[Arguments(@"c:\repo", @"C:\REPO\sub", true)]
	[Arguments(@"C:\", @"C:\repo", true)]
	[Arguments(@"\\server\share", @"\\server\share\repo", true)]
	[Arguments(@"\\?\D:\exports\init", @"\\?\C:\repo", false)]
	[Arguments(@"\\?\C:\repo", @"C:\repo\sub", true)]
	public async Task Windows_path_containment_allows_other_roots_and_blocks_same_or_parent_directories(
		string outputPath,
		string currentDirectory,
		bool expectedContained)
	{
		await Assert.That(InitiativeDirectoryExport.ContainsDirectory(outputPath, currentDirectory, isWindows: true)).IsEqualTo(expectedContained);
	}

	[Test]
	public async Task A_front_matter_string_is_quoted_as_JSON_stringify_writes_it()
	{
		await Assert.That(ExportMarkdown.QuoteJavaScript("a \"b\" \\ c\n\t\u0001 é <>&")).IsEqualTo("\"a \\\"b\\\" \\\\ c\\n\\t\\u0001 é <>&\"");
		await Assert.That(ExportMarkdown.QuoteJavaScript("\ud800x\udc00 😀")).IsEqualTo("\"\\ud800x\\udc00 😀\"");
	}

	private sealed class FixedClock(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;
	}
}
