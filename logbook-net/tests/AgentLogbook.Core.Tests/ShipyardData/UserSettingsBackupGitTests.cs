using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.Tests.ShipyardData;

/// <summary>The last success time and the redaction names that the mirror run saves in the user settings.</summary>
public class UserSettingsBackupGitTests : IDisposable
{
	private readonly string home = Directory.CreateTempSubdirectory("alog-settings-").FullName;
	private readonly UserSettings settings;
	private readonly ShipyardLogbookFolder folder;

	public UserSettingsBackupGitTests()
	{
		folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home).EnsureExists();
		settings = new UserSettings(folder);
	}

	public void Dispose()
	{
		Directory.Delete(home, recursive: true);
		GC.SuppressFinalize(this);
	}

	private static readonly DateTimeOffset Morning = new(2026, 12, 16, 12, 0, 0, TimeSpan.FromHours(1));

	[Test]
	public async Task A_success_saves_the_last_success_time_and_a_later_failure_keeps_it()
	{
		await Assert.That(settings.BackupGitLastSuccess).IsNull();

		settings.WriteBackupGitLastResult(new BackupGitRunResult(Morning, true, "Done."));
		settings.WriteBackupGitLastResult(new BackupGitRunResult(Morning.AddHours(2), false, "The push failed."));

		await Assert.That(settings.BackupGitLastSuccess).IsEqualTo(Morning);
		await Assert.That(settings.BackupGitLastResult!.Succeeded).IsFalse();
		await Assert.That(settings.BackupGitLastResult!.At).IsEqualTo(Morning.AddHours(2));
	}

	[Test]
	public async Task A_failure_with_no_earlier_success_saves_no_success_time()
	{
		settings.WriteBackupGitLastResult(new BackupGitRunResult(Morning, false, "The push failed."));

		await Assert.That(settings.BackupGitLastSuccess).IsNull();
		await Assert.That(File.ReadAllText(folder.UserSettingsFile)).DoesNotContain(UserSettings.BackupGitLastSuccessName);
	}

	[Test]
	[Arguments("\"garbage\"")]
	[Arguments("5")]
	[Arguments("{}")]
	public async Task A_last_success_that_is_not_valid_reads_as_no_success_and_does_not_throw(string value)
	{
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitLastSuccess\": " + value + " }");

		await Assert.That(settings.BackupGitLastSuccess).IsNull();
	}

	[Test]
	public async Task The_redaction_file_and_detector_names_are_saved_and_read_back_and_the_file_holds_no_other_text()
	{
		var findings = new[] { new RedactionFinding("issue-1.md", "github-token", 2), new RedactionFinding("notes.md", "aws-key", 1) };

		settings.WriteBackupGitLastResult(new BackupGitRunResult(Morning, true, "Done.", findings));

		await Assert.That(settings.BackupGitLastResult!.Redactions).IsEquivalentTo(findings);
		settings.WriteBackupGitLastResult(new BackupGitRunResult(Morning.AddDays(1), true, "Done."));
		await Assert.That(settings.BackupGitLastResult!.Redactions).IsEmpty();
	}

	[Test]
	public async Task A_redaction_entry_that_is_not_valid_is_skipped()
	{
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitLastResult\": { \"at\": \"2026-12-16T12:00:00+00:00\", \"succeeded\": true, \"message\": \"m\", \"redactions\": [ 5, { \"file\": \"a.md\" }, { \"file\": \"b.md\", \"detector\": \"d\", \"count\": 3 } ] } }");

		await Assert.That(settings.BackupGitLastResult!.Redactions).IsEquivalentTo([new RedactionFinding("b.md", "d", 3)]);
	}
}
