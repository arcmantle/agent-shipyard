using AgentLogbook.Cli;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests;

public class BackupGitCommandTests
{
	private static (int Exit, string Out, string Err) Run(string home, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, home, name => name == "AGENT_SHIPYARD_HOME" ? home : null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task WithHome(Func<string, Task> body)
	{
		var home = Directory.CreateTempSubdirectory("logbook-backup-").FullName;
		try
		{
			await body(home);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public Task Set_stores_the_repository_and_the_time_and_status_shows_them() => WithHome(async home =>
	{
		var set = Run(home, "backup", "git", "set", "--repo", "git@github.com:me/logbook-backup.git", "--time", "07:30");
		var status = Run(home, "backup", "git", "status");
		var json = Run(home, "backup", "git", "status", "--json");

		await Assert.That(set.Exit).IsEqualTo(0);
		await Assert.That(status.Out).Contains("git@github.com:me/logbook-backup.git").And.Contains("07:30").And.Contains("on");
		await Assert.That(status.Out).Contains("no run yet");
		await Assert.That(json.Out).Contains("\"repo\":\"git@github.com:me/logbook-backup.git\"").And.Contains("\"time\":\"07:30\"").And.Contains("\"enabled\":true");
		await Assert.That(File.ReadAllText(Path.Combine(home, "logbook", "user-settings.json"))).Contains("\"backupGitTime\": \"07:30\"");
	});

	[Test]
	public Task The_time_is_12_00_until_the_user_sets_it_and_a_later_set_keeps_the_other_value() => WithHome(async home =>
	{
		Run(home, "backup", "git", "set", "--repo", "https://example.com/a.git");
		await Assert.That(Run(home, "backup", "git", "status").Out).Contains("12:00");

		Run(home, "backup", "git", "set", "--time", "23:05");
		var status = Run(home, "backup", "git", "status").Out;
		await Assert.That(status).Contains("https://example.com/a.git").And.Contains("23:05");
	});

	[Test]
	[Arguments("25:00")]
	[Arguments("7:30")]
	[Arguments("noon")]
	[Arguments("12:60")]
	[Arguments("24:00")]
	[Arguments(" 12:00")]
	[Arguments("12:00 ")]
	public Task An_invalid_time_is_rejected_and_changes_nothing(string time) => WithHome(async home =>
	{
		var (exit, output, error) = Run(home, "backup", "git", "set", "--repo", "https://example.com/a.git", "--time", time);

		await Assert.That(exit).IsNotEqualTo(0);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).Contains("HH:mm");
		await Assert.That(File.Exists(Path.Combine(home, "logbook", "user-settings.json"))).IsFalse();
	});

	[Test]
	public Task Without_a_repository_status_says_the_mirror_is_off_and_suggests_gh_repo_create() => WithHome(async home =>
	{
		var human = Run(home, "backup", "git", "status");
		var json = Run(home, "backup", "git", "status", "--json");

		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Out).Contains("off").And.Contains("gh repo create").And.Contains("--private");
		await Assert.That(json.Out).Contains("\"enabled\":false").And.Contains("gh repo create");
	});

	[Test]
	public Task Set_needs_a_value_and_refuses_a_repository_that_git_could_read_as_an_option() => WithHome(async home =>
	{
		await Assert.That(Run(home, "backup", "git", "set").Exit).IsNotEqualTo(0);
		var bad = Run(home, "backup", "git", "set", "--repo", "--upload-pack=x");
		await Assert.That(bad.Exit).IsNotEqualTo(0);
		await Assert.That(File.Exists(Path.Combine(home, "logbook", "user-settings.json"))).IsFalse();
	});

	[Test]
	public Task Status_shows_the_last_result_that_the_mirror_run_wrote_and_the_other_settings_still_work() => WithHome(async home =>
	{
		Run(home, "settings", "set", "skillImprovement", "off");
		Run(home, "backup", "git", "set", "--repo", "https://example.com/a.git");
		var settings = new UserSettings(ShipyardLogbookFolder.Resolve(name => name == "AGENT_SHIPYARD_HOME" ? home : null, home));
		settings.WriteBackupGitLastResult(new BackupGitRunResult(new DateTimeOffset(2026, 12, 16, 12, 0, 5, TimeSpan.Zero), false, "push rejected"));

		var status = Run(home, "backup", "git", "status");

		await Assert.That(status.Out).Contains("failed").And.Contains("push rejected").And.Contains("2026-12-16");
		await Assert.That(Run(home, "settings", "get").Out).IsEqualTo("skillImprovement: off\n");
		await Assert.That(Run(home, "backup", "git", "status").Out).Contains("https://example.com/a.git");
	});

	[Test]
	[Arguments("00:00")]
	[Arguments("23:59")]
	public Task The_first_and_last_minute_of_the_day_are_valid(string time) => WithHome(async home =>
	{
		await Assert.That(Run(home, "backup", "git", "set", "--time", time).Exit).IsEqualTo(0);
		await Assert.That(Run(home, "backup", "git", "status").Out).Contains(time);
	});

	[Test]
	public Task A_hand_edited_bad_time_gives_a_clear_error() => WithHome(async home =>
	{
		Directory.CreateDirectory(Path.Combine(home, "logbook"));
		File.WriteAllText(Path.Combine(home, "logbook", "user-settings.json"), "{\"backupGitTime\": \"24:00\"}");

		var (exit, _, error) = Run(home, "backup", "git", "status");

		await Assert.That(exit).IsNotEqualTo(0);
		await Assert.That(error).Contains("HH:mm");
	});

	private static readonly string[] Rejected =
	[
		"https://user:pw@host", "https://ghp_SECRET@host", "ssh://git:pw@host", "ssh://git:@host", "HTTPS://u:p@host", "HTTPS://tok@host",
		"http://tok@host", "ftp://u:SECRET@host", "https://us%65r:p%40ss@host", "https://ghp%5FSECRET@host", "https://tok%40x@host",
		"https://:SECRET@host", "https://a@b:SECRET@host", "https://host:SECRET@host2", "https://user:SEC#RET@host", "https://user:SEC?RET@host",
		"https://host\\@evil", "https://host\\:SECRET@evil", "https://u:SE@CRET@host/x", "user:SECRET@host:path",
		"https://user:tok123/SECRET@host/x", "https://host/a:b@c", "https://host/x?u=a:b@c", "https://host/x#a:b@c", "https://@host", "http://host/x/SECRET@y", "HTTPS://host/SECRET@y",
		"https://tok/x:SECRET@host",
	];

	private static readonly string[] Leaks = ["SECRET", "SEC#RET", "SEC?RET", "CRET@", "pw@", "p%40ss", "ghp", "tok@", "tok%40", "u:p@", "evil", "tok123", "a:b@c", "a:b"];

	private static readonly string[] Accepted =
	[
		"git@host:path", "git@github.com:me/x.git", "ssh://git@host/x", "https://host/x", "https://host:8443/x", "file:///tmp/x.git", "/tmp/x.git",
		"rel/x.git", "git://tok@host/x", "git://host/a@b", "ssh://git@host/a:b@c", "https://host/a:b", "C:\\repos\\x.git", "\\\\server\\share\\x.git",
	];

	private static readonly (string Stored, string Shown)[] Masked =
	[
		("https://u:SECRET@host/x", "https://u:***@host/x"), ("https://SECRETTOK@host/x", "https://***@host/x"), ("ssh://git:SECRET@host/x", "ssh://git:***@host/x"),
		("HTTPS://u:SECRET@host/x", "HTTPS://u:***@host/x"), ("https://u:SE@CRET@host/x", "https://u:***@host/x"), ("https://tok#x@host", "https://***@host"),
		("user:SE@CRET@host:path", "***@host:path"), ("https://user:tok123/SECRET@host/x", "https://user:***@host/x"), ("https://tok/x:SECRET@host/x", "https://***@host/x"),
		("https://host/x/SECRET@y", "https://***@y"),
	];

	[Test]
	public Task The_repository_URL_rule_rejects_credentials_keeps_plain_URLs_and_masks_a_hand_edited_secret() => WithHome(async home =>
	{
		var file = Path.Combine(home, "logbook", "user-settings.json");
		foreach (var url in Rejected)
		{
			var (exit, output, error) = Run(home, "backup", "git", "set", "--repo", url);
			await Assert.That(exit).IsNotEqualTo(0).Because(url);
			foreach (var secret in Leaks)
			{
				await Assert.That(output + error).DoesNotContain(secret).Because(url);
			}

			await Assert.That(File.Exists(file)).IsFalse().Because(url);
		}

		foreach (var url in Accepted)
		{
			await Assert.That(Run(home, "backup", "git", "set", "--repo", url).Exit).IsEqualTo(0).Because(url);
			await Assert.That(Run(home, "backup", "git", "status").Out).Contains($"Repository: {url}\n").Because(url);
		}

		foreach (var (stored, shown) in Masked)
		{
			File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["backupGitRepo"] = stored }));
			var human = Run(home, "backup", "git", "status").Out;
			var json = Run(home, "backup", "git", "status", "--json").Out;
			await Assert.That(human).Contains(shown).Because(stored);
			await Assert.That(json).Contains(shown).Because(stored);
			await Assert.That(human + json).DoesNotContain("SECRET").And.DoesNotContain("CRET@").And.DoesNotContain("tok#").Because(stored);
		}
	});

	[Test]
	public async Task A_one_megabyte_value_is_masked_fast_and_a_plain_observation_identity_stays_readable()
	{
		var big = "https://" + new string('a', 1_000_000) + "@host/x";
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var masked = AgentLogbook.Core.ShipyardData.UserSettings.MaskRepo(big);
		var bigAt = "https://" + string.Concat(Enumerable.Repeat("@:/", 333_333)) + "host";
		_ = AgentLogbook.Core.ShipyardData.UserSettings.MaskRepo(bigAt);
		watch.Stop();

		await Assert.That(watch.ElapsedMilliseconds).IsLessThan(1000);
		await Assert.That(masked).IsEqualTo("https://***@host/x");
		await Assert.That(AgentLogbook.Core.ShipyardData.UserSettings.MaskRepo("https://github.com/x/y.git")).IsEqualTo("https://github.com/x/y.git");
	}
}
