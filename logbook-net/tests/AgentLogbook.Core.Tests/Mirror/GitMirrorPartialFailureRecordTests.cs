using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>What the recorder saves for a run in which one tenant failed and the others were pushed. Real git, a temporary bare repository, and an isolated git environment.</summary>
public class GitMirrorPartialFailureRecordTests
{
	private static readonly string IsolatedHome = Directory.CreateTempSubdirectory("logbook-partial-home-").FullName;

	[After(Class)]
	public static void DeleteIsolatedHome() => Directory.Delete(IsolatedHome, recursive: true);

	private sealed class IsolatedRunner : IProcessRunner
	{
		private readonly ProcessRunner real = new();

		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken) =>
			real.RunAsync(request with
			{
				Environment = new Dictionary<string, string?>
				{
					["HOME"] = IsolatedHome,
					["XDG_CONFIG_HOME"] = Path.Combine(IsolatedHome, "xdg"),
					["GIT_CONFIG_NOSYSTEM"] = "1",
					["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
					["GIT_CONFIG_COUNT"] = "1",
					["GIT_CONFIG_KEY_0"] = "credential.helper",
					["GIT_CONFIG_VALUE_0"] = string.Empty,
					["GIT_TERMINAL_PROMPT"] = "0",
					["GCM_INTERACTIVE"] = "never",
					["GIT_ASKPASS"] = "echo",
					["SSH_ASKPASS"] = "echo",
				},
			}, cancellationToken);
	}

	private sealed class FixedClock(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;

		public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
	}

	[Test]
	public async Task A_partial_run_that_pushed_is_done_for_the_day_without_a_success_a_failed_run_is_not_done_and_a_clean_run_sets_the_success_and_clears_the_skipped_list()
	{
		var root = Directory.CreateTempSubdirectory("logbook-partial-").FullName;
		try
		{
			var bare = Path.Combine(root, "remote.git");
			var init = await new IsolatedRunner().RunAsync(new ProcessRequest("git", ["init", "--bare", "--quiet", "-b", "main", bare]), CancellationToken.None);
			await Assert.That(init.ExitCode).IsEqualTo(0);
			var settings = new UserSettings(ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? Path.Combine(root, "home") : null, root).EnsureExists());
			var noon = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
			var clock = new FixedClock(noon);
			var good = TenantMirrorTests.Merge(TenantMirrorTests.Tenant(), TenantMirrorTests.Copy(TenantMirrorTests.Fixture(), "c1"), reverse: false);
			var ids = TenantMirrorTests.ProjectIdsOf(good);
			var oneBroken = TenantMirrorTests.WithBrokenChain(good, ids[1], out _);
			var allBroken = ids.Aggregate(good, (bundle, id) => TenantMirrorTests.WithBrokenChain(bundle, id, out _));
			GitMirrorRequest Request(MigrationBundle bundle) => new(bare, Path.Combine(root, "backup-repo"), [new MirrorTenant("default", TenantMirror.FolderFor("tenant-1", "default"), _ => Task.FromResult(bundle))]);
			var mirror = new GitMirror(new IsolatedRunner(), clock, (_, _) => Task.CompletedTask);

			// A failed run (no project can be exported, git does not start) is not done: the schedule runs it again.
			var failed = await GitMirrorRecorder.RunAsync(mirror, Request(allBroken), settings, clock, CancellationToken.None);
			await Assert.That(failed.Result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
			await Assert.That(settings.BackupGitLastDone).IsNull();
			await Assert.That(GitMirrorSchedule.IsDue(noon.AddHours(1), new TimeOnly(12, 0), settings.BackupGitLastDone, TimeZoneInfo.Utc)).IsTrue();

			// A partial run that pushed is done for the day, and it is not a success.
			var partial = await GitMirrorRecorder.RunAsync(mirror, Request(oneBroken), settings, clock, CancellationToken.None);
			await Assert.That(partial.Result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
			await Assert.That(settings.BackupGitLastSuccess).IsNull();
			await Assert.That(settings.BackupGitLastDone).IsEqualTo(noon);
			await Assert.That(settings.BackupGitLastResult!.Partial).IsTrue();
			await Assert.That(settings.BackupGitLastResult!.SkippedProjects).IsEquivalentTo([ids[1]]);
			await Assert.That(GitMirrorSchedule.IsDue(noon.AddHours(5), new TimeOnly(12, 0), settings.BackupGitLastDone, TimeZoneInfo.Utc)).IsFalse();
			await Assert.That(GitMirrorSchedule.IsDue(noon.AddDays(1), new TimeOnly(12, 0), settings.BackupGitLastDone, TimeZoneInfo.Utc)).IsTrue();

			// The project is good again: the next run is a success and names no skipped project.
			var later = new FixedClock(noon.AddDays(1));
			var clean = await GitMirrorRecorder.RunAsync(mirror, Request(good), settings, later, CancellationToken.None);
			await Assert.That(clean.Result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
			await Assert.That(settings.BackupGitLastSuccess).IsEqualTo(noon.AddDays(1));
			await Assert.That(settings.BackupGitLastResult!.Partial).IsFalse();
			await Assert.That(settings.BackupGitLastResult!.SkippedProjects).IsEmpty();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task A_partial_failure_is_saved_as_not_succeeded_and_keeps_no_success_time_and_a_later_full_success_saves_one()
	{
		var root = Directory.CreateTempSubdirectory("logbook-partial-").FullName;
		try
		{
			var bare = Path.Combine(root, "remote.git");
			var init = await new IsolatedRunner().RunAsync(new ProcessRequest("git", ["init", "--bare", "--quiet", "-b", "main", bare]), CancellationToken.None);
			await Assert.That(init.ExitCode).IsEqualTo(0);
			var settings = new UserSettings(ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? Path.Combine(root, "home") : null, root).EnsureExists());
			var clock = new FixedClock(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
			var bundle = ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;
			MirrorTenant Good(string name) => new(name, TenantMirror.FolderFor("tenant-1", name), _ => Task.FromResult(bundle));
			MirrorTenant Down(string name) => new(name, TenantMirror.FolderFor("tenant-1", name), _ => throw new InvalidOperationException("The database is down."));
			GitMirrorRequest Request(params MirrorTenant[] tenants) => new(bare, Path.Combine(root, "backup-repo"), tenants);
			var mirror = new GitMirror(new IsolatedRunner(), clock, (_, _) => Task.CompletedTask);

			var partial = await GitMirrorRecorder.RunAsync(mirror, Request(Good("default"), Down("work")), settings, clock, CancellationToken.None);

			await Assert.That(partial.Result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
			await Assert.That(partial.RecordError).IsNull();
			await Assert.That(settings.BackupGitLastResult!.Succeeded).IsFalse();
			await Assert.That(settings.BackupGitLastResult!.Message).Contains("Tenant work:");
			await Assert.That(settings.BackupGitLastSuccess).IsNull();

			var full = await GitMirrorRecorder.RunAsync(mirror, Request(Good("default"), Good("work")), settings, clock, CancellationToken.None);
			await Assert.That(full.Result.Succeeded).IsTrue();
			await Assert.That(settings.BackupGitLastSuccess).IsNotNull();
			var success = settings.BackupGitLastSuccess;

			await GitMirrorRecorder.RunAsync(mirror, Request(Good("default"), Down("work")), settings, new FixedClock(clock.GetUtcNow().AddDays(1)), CancellationToken.None);
			await Assert.That(settings.BackupGitLastResult!.Succeeded).IsFalse();
			await Assert.That(settings.BackupGitLastSuccess).IsEqualTo(success);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
