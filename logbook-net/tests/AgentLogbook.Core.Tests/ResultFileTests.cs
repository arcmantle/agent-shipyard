using AgentLogbook.Core.Output;

namespace AgentLogbook.Core.Tests;

public class ResultFileTests
{
	private static string NewWorkspace() => Directory.CreateTempSubdirectory("result-file-").FullName;

	[Test]
	public async Task Small_text_is_not_written_to_a_file()
	{
		var workspace = NewWorkspace();

		var file = ResultFile.WriteIfLarge(workspace, "show", "short", "json");

		await Assert.That(file).IsNull();
		await Assert.That(Directory.Exists(Path.Combine(workspace, ".agent-logbook"))).IsFalse();
	}

	[Test]
	public async Task Large_text_is_written_under_the_out_folder_and_described()
	{
		var workspace = NewWorkspace();
		var text = string.Join("\n", Enumerable.Range(0, 400).Select(index => $"line {index}"));

		var file = ResultFile.WriteIfLarge(workspace, "show", text, "json");

		await Assert.That(file).IsNotNull();
		await Assert.That(file!.Path).StartsWith(Path.Combine(workspace, ".agent-logbook", "out"));
		await Assert.That(file.Path).EndsWith(".json");
		await Assert.That(file.Lines).IsEqualTo(400);
		await Assert.That(file.Bytes).IsEqualTo(System.Text.Encoding.UTF8.GetByteCount(text));
		await Assert.That(await File.ReadAllTextAsync(file.Path)).IsEqualTo(text);
	}

	[Test]
	public async Task The_subject_is_in_the_file_name_and_is_safe_as_a_file_name()
	{
		var workspace = NewWorkspace();
		var text = new string('a', ResultFile.InlineThresholdBytes + 1);

		var named = ResultFile.WriteIfLarge(workspace, "show", text, "json", "ISS53");
		var unsafeName = ResultFile.WriteIfLarge(workspace, "show", text, "json", "../../etc/passwd");
		var other = ResultFile.WriteIfLarge(workspace, "show", text, "json", "ISS54");

		await Assert.That(Path.GetFileName(named!.Path)).StartsWith("show-ISS53-");
		await Assert.That(Path.GetDirectoryName(unsafeName!.Path)).IsEqualTo(Path.GetDirectoryName(named.Path));
		await Assert.That(Path.GetFileName(unsafeName.Path)).StartsWith("show-");
		await Assert.That(other!.Path).IsNotEqualTo(named.Path);
	}

	[Test]
	public async Task The_same_text_gives_the_same_file_and_other_text_gives_another_file()
	{
		var workspace = NewWorkspace();
		var first = new string('a', ResultFile.InlineThresholdBytes + 1);
		var second = new string('b', ResultFile.InlineThresholdBytes + 1);

		var one = ResultFile.WriteIfLarge(workspace, "show", first, "txt")!;
		var again = ResultFile.WriteIfLarge(workspace, "show", first, "txt")!;
		var other = ResultFile.WriteIfLarge(workspace, "show", second, "txt")!;

		await Assert.That(again.Path).IsEqualTo(one.Path);
		await Assert.That(other.Path).IsNotEqualTo(one.Path);
	}

	[Test]
	public async Task Files_older_than_the_retention_are_removed_when_a_new_file_is_written()
	{
		var workspace = NewWorkspace();
		var outFolder = Path.Combine(workspace, ".agent-logbook", "out");
		Directory.CreateDirectory(outFolder);
		var stale = Path.Combine(outFolder, "old.json");
		await File.WriteAllTextAsync(stale, "{}");
		File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - ResultFile.Retention - TimeSpan.FromMinutes(1));

		ResultFile.WriteIfLarge(workspace, "show", new string('a', ResultFile.InlineThresholdBytes + 1), "txt");

		await Assert.That(File.Exists(stale)).IsFalse();
	}

	[Test]
	public async Task A_command_name_cannot_leave_the_out_folder()
	{
		var workspace = NewWorkspace();

		var file = ResultFile.WriteIfLarge(workspace, "../../evil", new string('a', ResultFile.InlineThresholdBytes + 1), "txt")!;

		await Assert.That(Path.GetDirectoryName(file.Path)).IsEqualTo(Path.Combine(workspace, ".agent-logbook", "out"));
	}

	[Test]
	public async Task A_workspace_that_cannot_be_written_gives_no_file_so_the_caller_returns_the_text_inline()
	{
		var workspace = NewWorkspace();
		await File.WriteAllTextAsync(Path.Combine(workspace, ".agent-logbook"), "a file where the folder should be");

		var file = ResultFile.WriteIfLarge(workspace, "show", new string('a', ResultFile.InlineThresholdBytes + 1), "txt");

		await Assert.That(file).IsNull();
	}

	[Test]
	public async Task The_out_folder_ignores_itself_and_the_cleanup_keeps_the_ignore_file()
	{
		var workspace = NewWorkspace();
		var text = new string('a', ResultFile.InlineThresholdBytes + 1);
		ResultFile.WriteIfLarge(workspace, "show", text, "txt");
		var ignoreFile = Path.Combine(ResultFile.OutFolder(workspace), ".gitignore");
		File.SetLastWriteTimeUtc(ignoreFile, DateTime.UtcNow - ResultFile.Retention - TimeSpan.FromMinutes(1));

		ResultFile.WriteIfLarge(workspace, "show", text + "b", "txt");

		await Assert.That(await File.ReadAllTextAsync(ignoreFile)).IsEqualTo("*\n");
	}
}
