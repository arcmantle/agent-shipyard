using System.Net;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Mirror;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Tests;

/// <summary>The daily mirror scheduler of the Local API host, with a fake clock and a fake run. No test starts git.</summary>
public class GitMirrorSchedulerTests : IDisposable
{
	private const string Repo = "https://example.invalid/backup.git";

	/// <summary>A user can edit the file by hand and put a secret in the URL. The scheduler must still not log it.</summary>
	private const string SecretRepo = "https://user:topsecret@example.invalid/backup.git";

	private sealed class FakeClock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
	{
		public DateTimeOffset Now { get; set; } = now;

		public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

		public override TimeZoneInfo LocalTimeZone { get; } = zone ?? TimeZoneInfo.Utc;
	}

	private sealed class MemoryLogger : ILogger
	{
		public List<string> Lines { get; } = [];

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Lines.Add($"{logLevel}: {formatter(state, exception)}");
	}

	private readonly string folderPath = Path.Combine(Path.GetTempPath(), "alog-mirror-sched-" + Guid.NewGuid().ToString("N"));
	private readonly MemoryLogger logger = new();
	private readonly List<string> runs = [];
	private readonly UserSettings settings;
	private readonly ShipyardLogbookFolder folder;

	public GitMirrorSchedulerTests()
	{
		folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? folderPath : null, folderPath).EnsureExists();
		settings = new UserSettings(folder);
	}

	public void Dispose()
	{
		Directory.Delete(folderPath, recursive: true);
		GC.SuppressFinalize(this);
	}

	private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

	private GitMirrorScheduler Create(FakeClock clock, Func<string, CancellationToken, Task<RecordedGitMirrorRun>>? run = null, Func<TimeSpan, CancellationToken, Task>? delay = null) =>
		new(new GitMirrorScheduleOptions { Settings = settings, Clock = clock, Run = run ?? Succeed(clock), Delay = delay }, logger);

	/// <summary>A clock that fails when the scheduler reads the time zone. The scheduler reads it in each check that finds a repository.</summary>
	private sealed class BrokenClock(Action onRead) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => At(16, 12, 0);

		public override TimeZoneInfo LocalTimeZone
		{
			get
			{
				onRead();
				throw new IOException("The time zone data is broken.");
			}
		}
	}

	private const string RawSlashRepo = "https://user:tok123/SECRET@example.invalid/backup.git";

	/// <summary>A run that saves its result as the real recorder does.</summary>
	private Func<string, CancellationToken, Task<RecordedGitMirrorRun>> Succeed(FakeClock clock, GitMirrorOutcome outcome = GitMirrorOutcome.Pushed) => (repo, _) =>
	{
		runs.Add(repo);
		var result = new GitMirrorResult(outcome, outcome == GitMirrorOutcome.Failed ? "The push failed." : "Done.", 1, [])
		{
			ProjectFailures = outcome == GitMirrorOutcome.PartialFailure ? [new MirrorTenantProjectFailure("default", "project-1", "Project project-1 cannot be mirrored: broken.")] : [],
		};
		if (outcome != GitMirrorOutcome.Busy)
		{
			settings.WriteBackupGitLastResult(BackupGitRunResult.From(result, clock.GetLocalNow()));
		}

		return Task.FromResult(new RecordedGitMirrorRun(result, null));
	};

	[Test]
	public async Task A_run_starts_at_the_scheduled_time_and_not_before()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 11, 59));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).IsEmpty();

		clock.Now = At(16, 12, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_host_that_starts_after_the_time_with_no_run_that_day_catches_up_after_the_catch_up_delay()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 15, 0));
		var firstDelay = (TimeSpan?)null;
		using var stopped = new CancellationTokenSource();
		var run = Succeed(clock);
		using var scheduler = Create(clock, async (repo, token) =>
		{
			var done = await run(repo, token);
			await stopped.CancelAsync();
			return done;
		}, (time, _) =>
		{
			firstDelay ??= time;
			clock.Now += time;
			return Task.CompletedTask;
		});

		await scheduler.StartAsync(stopped.Token);
		await scheduler.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

		await Assert.That(firstDelay).IsEqualTo(TimeSpan.FromSeconds(60));
		await Assert.That(runs).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_day_with_a_successful_run_has_no_second_run_and_the_next_day_has_one()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);
		clock.Now = At(16, 23, 59);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);

		// A new host process on the same day also finds the saved success.
		using var restarted = Create(clock);
		await restarted.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);

		clock.Now = At(17, 12, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(2);
	}

	[Test]
	public async Task No_run_starts_without_a_repository_and_the_check_does_not_log()
	{
		var clock = new FakeClock(At(16, 15, 0));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).IsEmpty();
		await Assert.That(logger.Lines).IsEmpty();
	}

	[Test]
	public async Task A_failed_run_is_not_tried_again_that_day_but_a_host_restart_and_the_next_day_try_again()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock, Succeed(clock, GitMirrorOutcome.Failed));

		await scheduler.CheckAsync(CancellationToken.None);
		clock.Now = At(16, 18, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);

		using var restarted = Create(clock, Succeed(clock, GitMirrorOutcome.Failed));
		await restarted.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(2);

		clock.Now = At(17, 12, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(3);
		await Assert.That(logger.Lines.Any(line => line.StartsWith("Warning: The Git mirror run failed: ", StringComparison.Ordinal) && line.Contains("The push failed."))).IsTrue();
	}

	[Test]
	public async Task A_time_or_repository_change_while_the_host_runs_applies_at_the_next_check()
	{
		var clock = new FakeClock(At(16, 13, 0));
		using var scheduler = Create(clock);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).IsEmpty();

		settings.SetBackupGit(Repo, "14:00");
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).IsEmpty();

		clock.Now = At(16, 14, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_time_change_after_a_failed_run_allows_one_new_try_today()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock, Succeed(clock, GitMirrorOutcome.Failed));
		await scheduler.CheckAsync(CancellationToken.None);

		settings.SetBackupGit(null, "12:30");
		clock.Now = At(16, 12, 30);
		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(2);
	}

	[Test]
	public async Task A_failed_try_of_a_later_day_after_the_clock_went_back_blocks_a_run()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(17, 12, 0));
		using var scheduler = Create(clock, Succeed(clock, GitMirrorOutcome.Failed));
		await scheduler.CheckAsync(CancellationToken.None);
		settings.WriteBackupGitLastResult(new BackupGitRunResult(At(15, 12, 0), false, "Old."));

		clock.Now = At(16, 13, 0);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_failed_run_by_hand_after_a_success_of_the_same_day_gives_no_second_scheduled_run_that_day()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);

		// alog backup git --now fails in the CLI process and writes the file.
		new UserSettings(folder).WriteBackupGitLastResult(new BackupGitRunResult(At(16, 14, 0), false, "The push failed."));
		clock.Now = At(16, 14, 1);
		using var restarted = Create(clock);
		await restarted.CheckAsync(CancellationToken.None);
		clock.Now = At(17, 12, 0);
		await restarted.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(2);
		await Assert.That(settings.BackupGitLastSuccess).IsEqualTo(At(17, 12, 0));
	}

	[Test]
	public async Task A_damaged_last_result_does_not_stop_the_host()
	{
		settings.SetBackupGit(Repo, "12:00");
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitRepo\": \"" + Repo + "\", \"backupGitLastResult\": 5, \"backupGitLastSuccess\": \"garbage\" }");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(1);
		await Assert.That(logger.Lines.Any(line => line.StartsWith("Warning", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task A_record_from_a_later_day_after_the_clock_went_back_blocks_a_run()
	{
		settings.SetBackupGit(Repo, "12:00");
		settings.WriteBackupGitLastResult(new BackupGitRunResult(At(17, 12, 0), true, "Done."));
		var clock = new FakeClock(At(16, 13, 0));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).IsEmpty();
	}

	[Test]
	public async Task The_local_date_of_the_zone_decides_the_day_not_the_UTC_date()
	{
		var zone = TimeZoneInfo.CreateCustomTimeZone("plus10", TimeSpan.FromHours(10), "plus10", "plus10");
		settings.SetBackupGit(Repo, "12:00");
			// 20:00 UTC on the 16th is 06:00 local on the 17th. The scheduled time of the 17th (12:00 local) has not come.
		var clock = new FakeClock(At(16, 20, 0), zone);
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).IsEmpty();

		clock.Now = At(17, 2, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_time_in_the_spring_forward_gap_runs_once_at_the_first_valid_minute_and_a_repeated_time_runs_once()
	{
		var zone = FindNewYork();
		settings.SetBackupGit(Repo, "02:30");

		// 2026-03-08: the clock jumps from 02:00 to 03:00 at 07:00 UTC. 02:30 does not exist.
		var spring = new FakeClock(new DateTimeOffset(2026, 3, 8, 6, 59, 0, TimeSpan.Zero), zone);
		using var gap = Create(spring);
		await gap.CheckAsync(CancellationToken.None);
		await Assert.That(runs).IsEmpty();
		spring.Now = new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero);
		await gap.CheckAsync(CancellationToken.None);
		await gap.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);

		// 2026-11-01: 01:30 occurs twice (05:30 UTC and 06:30 UTC). The run starts at the first one, once.
		settings.SetBackupGit(null, "01:30");
		settings.WriteBackupGitLastResult(new BackupGitRunResult(new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero), true, "Done."));
		var fall = new FakeClock(new DateTimeOffset(2026, 11, 1, 5, 29, 0, TimeSpan.Zero), zone);
		using var twice = Create(fall);
		await twice.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);
		fall.Now = new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero);
		await twice.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(2);
		fall.Now = new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero);
		await twice.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(2);
	}

	private static TimeZoneInfo FindNewYork()
	{
		try
		{
			return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
		}
		catch (TimeZoneNotFoundException)
		{
			return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
		}
	}

	[Test]
	public async Task A_busy_clone_is_tried_again_at_the_next_check_without_a_log_line()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		var busy = true;
		var run = Succeed(clock);
		var busyRun = Succeed(clock, GitMirrorOutcome.Busy);
		using var scheduler = Create(clock, (repo, token) => busy ? busyRun(repo, token) : run(repo, token));

		await scheduler.CheckAsync(CancellationToken.None);
		busy = false;
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(2);
		await Assert.That(logger.Lines.Any(line => line.StartsWith("Warning", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task Invalid_settings_do_not_stop_the_service_and_are_logged_once()
	{
		settings.SetBackupGit(Repo, "12:00");
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitRepo\": \"" + SecretRepo + "\", \"backupGitTime\": \"24:00\" }");
		var clock = new FakeClock(At(16, 13, 0));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).IsEmpty();
		await Assert.That(logger.Lines).Count().IsEqualTo(1);
		await Assert.That(logger.Lines[0]).DoesNotContain("topsecret");
	}

	[Test]
	public async Task A_run_that_throws_is_logged_without_the_secret_and_not_tried_again_that_day()
	{
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitRepo\": \"" + SecretRepo + "\", \"backupGitTime\": \"12:00\" }");
		var clock = new FakeClock(At(16, 12, 0));
		var calls = 0;
		using var scheduler = Create(clock, (repo, _) =>
		{
			calls++;
			throw new InvalidOperationException($"The remote {repo} refused. Also see https://other:pw@123@example.invalid/x.");
		});

		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(calls).IsEqualTo(1);
		await Assert.That(logger.Lines).Count().IsEqualTo(1);
		await Assert.That(logger.Lines[0]).Contains("InvalidOperationException");
		await Assert.That(logger.Lines[0]).DoesNotContain("topsecret");
		await Assert.That(logger.Lines[0]).DoesNotContain("123@");
	}

	[Test]
	public async Task A_cancel_that_does_not_come_from_the_host_is_logged_and_does_not_stop_the_service()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock, (_, _) => throw new OperationCanceledException("The store cancelled."));

		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).IsEmpty();
		await Assert.That(logger.Lines).Count().IsEqualTo(1);
	}


	[Test]
	public async Task The_repository_value_is_never_logged_also_when_a_message_or_an_error_repeats_it()
	{
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitRepo\": \"" + RawSlashRepo + "\", \"backupGitTime\": \"12:00\" }");
		var clock = new FakeClock(At(16, 12, 0));
		using var failing = Create(clock, (repo, _) => Task.FromResult(new RecordedGitMirrorRun(
			new GitMirrorResult(GitMirrorOutcome.Failed, $"The push to {repo} failed. Token ghp_abcdefghijklmnopqrstuvwxyz0123456789 and https://a:b/c@host/x", 1, []),
			$"The result could not be saved: {repo} and https://u:p@example.invalid/x")));

		await failing.CheckAsync(CancellationToken.None);

		var text = string.Join("\n", logger.Lines);
		await Assert.That(text).Contains("The Git mirror run failed");
		foreach (var secret in new[] { "tok123", "SECRET", "ghp_abcdefghijklmnop", "b/c@", "u:p@", "example.invalid/backup.git" })
		{
			await Assert.That(text).DoesNotContain(secret);
		}
	}

	[Test]
	public async Task The_run_uses_the_check_interval_of_30_seconds_after_the_catch_up_delay()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 15, 0));
		var delays = new List<TimeSpan>();
		using var stop = new CancellationTokenSource();
		using var scheduler = Create(clock, delay: (time, _) =>
		{
			delays.Add(time);
			if (delays.Count == 4)
			{
				stop.Cancel();
			}

			return Task.CompletedTask;
		});

		await scheduler.StartAsync(stop.Token);
		await scheduler.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

		await Assert.That(delays).IsEquivalentTo([TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)]);
	}

	[Test]
	public async Task The_same_problem_is_logged_again_only_after_24_hours()
	{
		File.WriteAllText(folder.UserSettingsFile, "{ \"backupGitRepo\": \"" + Repo + "\", \"backupGitTime\": \"24:00\" }");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock);

		await scheduler.CheckAsync(CancellationToken.None);
		clock.Now = At(17, 11, 59);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(logger.Lines).Count().IsEqualTo(1);

		clock.Now = At(17, 12, 0);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(logger.Lines).Count().IsEqualTo(2);
	}

	[Test]
	public async Task An_exception_in_a_check_is_logged_and_the_loop_goes_on()
	{
		settings.SetBackupGit(Repo, "12:00");
		var checks = 0;
		using var stop = new CancellationTokenSource();
		using var scheduler = new GitMirrorScheduler(new GitMirrorScheduleOptions
		{
			Settings = settings,
			Clock = new BrokenClock(() => checks++),
			Run = Succeed(new FakeClock(At(16, 12, 0))),
			Delay = (_, _) =>
			{
				if (checks == 3)
				{
					stop.Cancel();
				}

				return Task.CompletedTask;
			},
		}, logger);

		await scheduler.StartAsync(stop.Token);
		await scheduler.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

		await Assert.That(checks).IsEqualTo(3);
		await Assert.That(scheduler.ExecuteTask!.IsCompletedSuccessfully).IsTrue();
		await Assert.That(logger.Lines).Count().IsEqualTo(1);
		await Assert.That(logger.Lines[0]).Contains("IOException");
	}

	[Test]
	public async Task A_result_that_another_process_writes_during_the_host_run_is_seen_at_the_next_check()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		settings.WriteBackupGitLastResult(new BackupGitRunResult(At(15, 12, 0), false, "Old failure."));
		using var scheduler = Create(clock, Succeed(clock, GitMirrorOutcome.Busy));
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);

		// alog backup git --now runs in the CLI process and writes the file.
		new UserSettings(folder).WriteBackupGitLastResult(new BackupGitRunResult(At(16, 12, 1), true, "Done."));
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(1);
	}

	[Test]
	public async Task The_local_host_run_exports_the_tenant_of_the_local_user_under_the_clone_folder_and_records_the_result()
	{
		var seen = new List<(string Tenant, string? User, bool CloneLockHeld)>();
		var stores = new FakeStores();
		stores.Migration.On("ExportAsync", arguments =>
		{
			seen.Add(((string)arguments[0]!, (string?)arguments[1], File.Exists(Path.Combine(folder.Path, GitMirror.CloneFolderName + ".lock"))));
			throw new InvalidOperationException("Stop before git.");
		});
		var options = GitMirrorScheduleOptions.ForLocalHost(folder, stores, new ApiIdentity("local-alice", "alice"));
		settings.SetBackupGit(Repo, "00:00");
		using var scheduler = new GitMirrorScheduler(new GitMirrorScheduleOptions
		{
			Settings = options.Settings,
			Run = options.Run,
		}, logger);

		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(seen).Count().IsEqualTo(1);
		await Assert.That(seen[0].Tenant).IsEqualTo("local-alice");
		await Assert.That(seen[0].User).IsEqualTo("alice");
		await Assert.That(seen[0].CloneLockHeld).IsTrue();
		var recorded = settings.BackupGitLastResult;
		await Assert.That(recorded is { Succeeded: false }).IsTrue();
		await Assert.That(recorded!.Message).Contains("could not be read");
	}

	[Test]
	public async Task The_local_host_run_reads_the_tenant_data_for_the_same_tenant_and_user_as_the_bundle()
	{
		var seen = new List<(string Tenant, string? User)>();
		var stores = new FakeStores();
		stores.Migration.Returns("ExportAsync", new MigrationBundle(new CanonicalChainBundle([], [], [], [], [], null, []), [], [], [], MigrationInstructions.Empty));
		stores.Migration.On("ExportTenantContentAsync", arguments =>
		{
			seen.Add(((string)arguments[0]!, (string?)arguments[1]));
			// The seam is read before the first git step, so a failure here stops the run before git starts.
			throw new InvalidOperationException("Stop before git.");
		});
		var options = GitMirrorScheduleOptions.ForLocalHost(folder, stores, new ApiIdentity("local-alice", "alice"));
		settings.SetBackupGit(Repo, "00:00");
		using var scheduler = new GitMirrorScheduler(new GitMirrorScheduleOptions { Settings = options.Settings, Run = options.Run }, logger);

		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(seen).Count().IsEqualTo(1);
		await Assert.That(seen[0].Tenant).IsEqualTo("local-alice");
		await Assert.That(seen[0].User).IsEqualTo("alice");
		await Assert.That(settings.BackupGitLastResult!.Message).Contains("could not be read");
		await Assert.That(Directory.Exists(Path.Combine(folder.Path, GitMirror.CloneFolderName, ".git"))).IsFalse();
	}

	private static MigrationBundle EmptyBundle() => new(new CanonicalChainBundle([], [], [], [], [], null, []), [], [], [], MigrationInstructions.Empty);

	[Test]
	public async Task The_run_request_has_one_tenant_for_each_registered_name_with_its_own_folder_and_reads_each_in_its_own_tenant_scope()
	{
		var scopes = new List<string>();
		var stores = new FakeStores();
		stores.Migration.On("ExportAsync", _ =>
		{
			scopes.Add("bundle:" + TenantRouteContext.Current);
			return EmptyBundle();
		});
		stores.Migration.On("ExportTenantContentAsync", _ =>
		{
			scopes.Add("content:" + TenantRouteContext.Current);
			throw new InvalidOperationException("No tenant content in this test.");
		});
		var ready = new List<string>();

		var request = GitMirrorScheduleOptions.CreateRequest(
			Repo,
			Path.Combine(folderPath, "backup-repo"),
			new ApiIdentity("local-alice", "alice"),
			stores,
			["default", "work"],
			(name, _) =>
			{
				ready.Add(name);
				return Task.CompletedTask;
			});
		await request.Tenants[0].Bundle(CancellationToken.None);
		await request.Tenants[1].Bundle(CancellationToken.None);
		await Assert.ThrowsAsync<InvalidOperationException>(async () => await request.Tenants[1].TenantContent!(CancellationToken.None));

		await Assert.That(request.Tenants.Select(tenant => tenant.Folder)).IsEquivalentTo(["local-alice", "local-alice.work"]);
		await Assert.That(request.Tenants.Select(tenant => tenant.Label)).IsEquivalentTo(["default", "work"]);
		await Assert.That(scopes).IsEquivalentTo(["bundle:default", "bundle:work", "content:work"]);
		await Assert.That(ready).IsEquivalentTo(["default", "work", "work"]);
		await Assert.That(TenantRouteContext.Current).IsEqualTo("default");
	}

	[Test]
	public async Task A_tenant_database_that_cannot_open_fails_its_own_tenant_with_a_message_that_holds_no_connection_string()
	{
		var stores = new FakeStores();
		stores.Migration.Returns("ExportAsync", EmptyBundle());
		var runner = new NoGitRunner();
		var request = GitMirrorScheduleOptions.CreateRequest(
			Repo,
			Path.Combine(folderPath, "backup-repo"),
			new ApiIdentity("local-alice", "alice"),
			stores,
			["default", "work"],
			(name, _) => Task.FromException(new InvalidOperationException($"Cannot open {name}: Host=db.internal;Port=5432;Database=agent_logbook_{name};Username=alice;Password=hunter2hunter2;")));

		var result = await new GitMirror(runner, delay: (_, _) => Task.CompletedTask).RunAsync(request, CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Message).Contains("Tenant default:").And.Contains("Tenant work:");
		await Assert.That(result.Message).DoesNotContain("hunter2").And.DoesNotContain("db.internal").And.DoesNotContain("agent_logbook_work");
		await Assert.That(result.TenantFailures.Select(failure => failure.Label)).IsEquivalentTo(["default", "work"]);
		await Assert.That(runner.Calls).IsEqualTo(0);
	}

	[Test]
	public async Task A_partial_run_that_pushed_is_not_a_success_but_is_done_for_the_day_so_neither_the_service_nor_a_host_restart_runs_it_again_that_day_and_the_next_day_runs()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock, Succeed(clock, GitMirrorOutcome.PartialFailure));

		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(1);
		await Assert.That(settings.BackupGitLastSuccess).IsNull();
		await Assert.That(settings.BackupGitLastDone).IsEqualTo(At(16, 12, 0));
		await Assert.That(settings.BackupGitLastResult!.Succeeded).IsFalse();
		await Assert.That(settings.BackupGitLastResult!.SkippedProjects).IsEquivalentTo(["project-1"]);

		using var restarted = Create(clock, Succeed(clock, GitMirrorOutcome.PartialFailure));
		await restarted.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);
		clock.Now = At(17, 12, 0);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(2);
		await Assert.That(settings.BackupGitLastSuccess).IsNull();
	}

	[Test]
	public async Task A_failed_run_is_not_done_so_a_host_restart_runs_again_that_day()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		using var scheduler = Create(clock, Succeed(clock, GitMirrorOutcome.Failed));

		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);
		await Assert.That(runs).Count().IsEqualTo(1);
		await Assert.That(settings.BackupGitLastDone).IsNull();

		using var restarted = Create(clock, Succeed(clock, GitMirrorOutcome.Failed));
		await restarted.CheckAsync(CancellationToken.None);

		await Assert.That(runs).Count().IsEqualTo(2);
	}

	private sealed class StopGitRunner : IProcessRunner
	{
		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken) =>
			throw new ProcessStartException("Could not run git: stopped by the test.");
	}

	[Test]
	public async Task The_local_host_run_reads_the_tenant_list_at_every_run_so_a_tenant_added_between_two_runs_is_in_the_second_request()
	{
		var stores = new FakeStores();
		stores.Migration.Returns("ExportAsync", EmptyBundle());
		stores.Migration.On("ExportTenantContentAsync", _ => throw new InvalidOperationException("No tenant content in this test."));
		List<string> registry = ["default"];
		var readyByRun = new List<List<string>> { new(), new() };
		var run = 0;
		var options = GitMirrorScheduleOptions.ForLocalHost(
			folder,
			stores,
			new ApiIdentity("local-alice", "alice"),
			() => [.. registry],
			(name, _) =>
			{
				readyByRun[run].Add(name);
				return Task.CompletedTask;
			},
			new StopGitRunner());

		await options.Run(Repo, CancellationToken.None);
		registry.Add("work");
		run = 1;
		await options.Run(Repo, CancellationToken.None);

		await Assert.That(readyByRun[0].Distinct()).IsEquivalentTo(["default"]);
		await Assert.That(readyByRun[1].Distinct()).IsEquivalentTo(["default", "work"]);
	}

	[Test]
	public async Task A_check_during_a_run_starts_no_second_run()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		var release = new TaskCompletionSource();
		var calls = 0;
		var inner = Succeed(clock);
		using var scheduler = Create(clock, async (repo, token) =>
		{
			calls++;
			await release.Task;
			return await inner(repo, token);
		});

		var first = scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);
		release.SetResult();
		await first;

		await Assert.That(calls).IsEqualTo(1);
	}

	[Test]
	public async Task Stopping_the_host_cancels_the_run_in_progress_and_the_service_ends_cleanly()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		var started = new TaskCompletionSource();
		var cancelled = new TaskCompletionSource();
		using var scheduler = Create(clock, async (_, token) =>
		{
			started.SetResult();
			try
			{
				await Task.Delay(Timeout.Infinite, token);
			}
			catch (OperationCanceledException)
			{
				cancelled.SetResult();
				throw;
			}

			return null!;
		}, (_, _) => Task.CompletedTask);

		await scheduler.StartAsync(CancellationToken.None);
		await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
		await scheduler.StopAsync(CancellationToken.None);

		await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
		await Assert.That(scheduler.ExecuteTask!.IsCompletedSuccessfully).IsTrue();
	}

	private sealed class DeploymentAuthProvider : IAuthProvider
	{
		public object Metadata => new { provider = "entra" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) => ValueTask.FromResult<ApiIdentity?>(new ApiIdentity("tenant", "admin"));
	}

	[Test]
	public async Task Only_the_local_no_auth_host_registers_the_scheduler()
	{
		ApiHostOptions Options(IAuthProvider auth) => new()
		{
			AuthProvider = auth,
			Stores = new FakeStores(),
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
			GitMirror = new GitMirrorScheduleOptions { Settings = settings, Run = Succeed(new FakeClock(At(16, 12, 0))) },
		};

		await using var local = await ApiHost.StartAsync(Options(LocalNoAuthProvider.Enable("tester")));
		await using var deployment = await ApiHost.StartAsync(Options(new DeploymentAuthProvider()));

		await Assert.That(local.Services.GetServices<IHostedService>().OfType<GitMirrorScheduler>().Count()).IsEqualTo(1);
		await Assert.That(deployment.Services.GetServices<IHostedService>().OfType<GitMirrorScheduler>().Count()).IsEqualTo(0);
	}

	[Test]
	public async Task The_Local_API_host_registers_the_scheduler_and_stops_cleanly()
	{
		await using var host = await LocalApiHost.StartWithStoresAsync(
			"9.9.9",
			name => name == ShipyardLogbookFolder.HomeVariable ? folderPath : null,
			"tester",
			new StoreBackend(new FakeStores()));

		await Assert.That(host.Services.GetServices<IHostedService>().OfType<GitMirrorScheduler>().Count()).IsEqualTo(1);
		await host.StopAsync();
	}

	private sealed class NoGitRunner : IProcessRunner
	{
		public int Calls { get; private set; }

		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			Calls++;
			throw new ProcessStartException($"Could not run git: No such file or directory ({Repo})");
		}
	}

	[Test]
	public async Task A_missing_git_stores_a_failed_result_logs_no_stack_trace_and_the_service_keeps_running()
	{
		settings.SetBackupGit(Repo, "12:00");
		var clock = new FakeClock(At(16, 12, 0));
		var runner = new NoGitRunner();
		using var scheduler = Create(clock, (repo, token) => GitMirrorRecorder.RunAsync(
			new GitMirror(runner, clock, (_, _) => Task.CompletedTask),
			new GitMirrorRequest(repo, Path.Combine(folderPath, "backup-repo"), "tenant-1", _ => Task.FromResult(EmptyBundle())),
			settings,
			clock,
			token));

		await scheduler.CheckAsync(CancellationToken.None);
		await scheduler.CheckAsync(CancellationToken.None);
		var saved = settings.BackupGitLastResult!;
		clock.Now = At(17, 12, 0);
		await scheduler.CheckAsync(CancellationToken.None);

		await Assert.That(saved.Succeeded).IsFalse();
		await Assert.That(saved.Message).Contains("Git could not be started").And.Contains("Install git");
		await Assert.That(runner.Calls).IsEqualTo(2);
		await Assert.That(logger.Lines.Count).IsEqualTo(2);
		await Assert.That(logger.Lines.All(line => line.Contains("Git could not be started", StringComparison.Ordinal) && !line.Contains("   at ", StringComparison.Ordinal) && !line.Contains("Exception", StringComparison.Ordinal) && !line.Contains(Repo, StringComparison.Ordinal))).IsTrue();
	}
}
