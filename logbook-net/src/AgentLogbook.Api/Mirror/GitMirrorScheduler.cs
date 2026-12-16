using System.Text.RegularExpressions;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Mirror;

/// <summary>What the daily mirror scheduler needs. Only <see cref="LocalApiHost"/> sets it, and the scheduler exists only with <see cref="LocalNoAuthProvider"/>.</summary>
internal sealed class GitMirrorScheduleOptions
{
	/// <summary>The user settings. The scheduler reads them again on each check, so a change applies without a restart.</summary>
	public required UserSettings Settings { get; init; }

	/// <summary>Runs one mirror for the repository URL and records the result. The URL is a secret: never log it.</summary>
	public required Func<string, CancellationToken, Task<RecordedGitMirrorRun>> Run { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>The wait after the host start before the first check, so a catch-up run does not slow the start.</summary>
	public TimeSpan CatchUpDelay { get; init; } = TimeSpan.FromSeconds(60);

	/// <summary>The time between two checks. Each check reads the settings again.</summary>
	public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>
	/// Tells whether the host has more than one local tenant. The scheduler exports the default tenant only (it runs outside any request),
	/// so it logs a warning once a day when this gives true. Null means one tenant.
	/// </summary>
	public Func<bool>? HasMoreThanOneTenant { get; init; }

	/// <summary>Waits between checks. Null uses <see cref="Clock"/>. A test gives a function that moves its fake clock.</summary>
	public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }

	/// <summary>The options for the Local API host: the run exports the tenant of the single-tenant path and mirrors it with git.</summary>
	public static GitMirrorScheduleOptions ForLocalHost(ShipyardLogbookFolder folder, ILogbookStores stores, ApiIdentity identity)
	{
		var settings = new UserSettings(folder);
		return new GitMirrorScheduleOptions
		{
			Settings = settings,
			HasMoreThanOneTenant = () => MoreThanOneTenant(folder),
			Run = (repo, cancellationToken) =>
			{
				var request = new GitMirrorRequest(
					repo,
					Path.Combine(folder.Path, GitMirror.CloneFolderName),
					identity.TenantId,
					token => stores.Migrations.ExportAsync(identity.TenantId, identity.UserName, token));
				return GitMirrorRecorder.RunAsync(new GitMirror(new ProcessRunner()), request, settings, TimeProvider.System, cancellationToken);
			},
		};
	}

	/// <summary>Reads the tenant list of the Local API settings file, read-only. A file that cannot be read counts as one tenant: the host start already checked it.</summary>
	private static bool MoreThanOneTenant(ShipyardLogbookFolder folder)
	{
		try
		{
			return LocalTenantRegistry.Read(folder, LocalTenantRegistry.DefaultTenantName).Tenants.Count > 1;
		}
		catch (LocalPostgresSettingsException)
		{
			return false;
		}
	}
}

/// <summary>
/// Runs the Git mirror once a day at the local time of the user settings, and catches up after a host start (ADR: scheduler in the Local API host).
/// A run starts when all of these are true: a repository is set, the scheduled time of today has passed, no run succeeded today (local date),
/// and this service has not already tried today at this scheduled time. A failed run is not tried again today, because the mirror already
/// retried and said to wait for the next day. A host restart tries again. A change of the scheduled time allows a new try.
/// </summary>
internal sealed partial class GitMirrorScheduler(GitMirrorScheduleOptions options, ILogger logger) : BackgroundService
{
	private readonly ILogger _logger = logger;
	private static readonly TimeSpan SameProblemLogGap = TimeSpan.FromHours(24);

	private readonly TimeProvider clock = options.Clock;
	private (DateOnly Day, TimeOnly Time)? lastAttempt;
	private bool running;
	private readonly Dictionary<string, DateTimeOffset> problemLoggedAt = [];

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var delay = options.Delay ?? ((time, token) => Task.Delay(time, clock, token));
		try
		{
			await delay(options.CatchUpDelay, stoppingToken);
			while (!stoppingToken.IsCancellationRequested)
			{
				try
				{
					await CheckAsync(stoppingToken);
				}
				catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
				{
					ReportProblem($"The Git mirror check failed and tries again at the next check: {Describe(exception)}");
				}

				await delay(options.CheckInterval, stoppingToken);
			}
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
			// The host stops. The run in progress got the same token, so git is stopped and the lock is released.
		}
	}

	/// <summary>One check: reads the settings and starts a run when one is due. A mirror failure is logged, not thrown.</summary>
	internal async Task CheckAsync(CancellationToken cancellationToken)
	{
		if (running)
		{
			return;
		}

		string? repo;
		TimeOnly time;
		BackupGitRunResult? last;
		try
		{
			repo = options.Settings.BackupGitRepo;
			time = options.Settings.BackupGitTime;
			last = options.Settings.BackupGitLastResult;
		}
		catch (UserSettingsException exception)
		{
			ReportProblem($"The Git mirror is skipped because the user settings are not valid: {Describe(exception)}");
			return;
		}

		if (string.IsNullOrWhiteSpace(repo))
		{
			return;
		}

		var zone = clock.LocalTimeZone;
		var now = clock.GetUtcNow();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
		if (now < ScheduledInstant(today, time, zone))
		{
			return;
		}

		// A record of today or of a later day (the clock went back) counts as done.
		if (last is { Succeeded: true } && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(last.At, zone).DateTime) >= today)
		{
			return;
		}

		if (lastAttempt is { } attempt && attempt.Day >= today && attempt.Time == time)
		{
			return;
		}

		if (options.HasMoreThanOneTenant?.Invoke() == true)
		{
			ReportProblem("More than one local tenant is configured. The daily Git mirror in the host exports the default tenant only. A run of alog backup git --now for another tenant writes to the same clone, and the next run of the other side replaces it.");
		}

		running = true;
		try
		{
			var run = await options.Run(repo, cancellationToken);
			if (run.Result.Outcome == GitMirrorOutcome.Busy)
			{
				return;
			}

			lastAttempt = (today, time);
			Report(run, repo);
		}
		catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
		{
			lastAttempt = (today, time);
			ReportProblem($"The Git mirror run failed: {Describe(exception)}");
		}
		finally
		{
			running = false;
		}
	}

	private void Report(RecordedGitMirrorRun run, string repo)
	{
		// The repository value is never logged: a hand-edited value can hold a secret in a form that no mask knows.
		var message = Scrub(run.Result.Message, repo);
		if (run.Result.Succeeded)
		{
			LogFinished(message);
		}
		else
		{
			LogRunFailed(message);
		}

		if (run.RecordError is not null)
		{
			LogWarning(Scrub(run.RecordError, repo));
		}
	}

	/// <summary>Logs a problem that can repeat at each check. The same text is logged again after one day only.</summary>
	private void ReportProblem(string message)
	{
		var now = clock.GetUtcNow();
		if (problemLoggedAt.TryGetValue(message, out var loggedAt) && now - loggedAt < SameProblemLogGap)
		{
			return;
		}

		problemLoggedAt[message] = now;
		LogWarning(message);
	}

	/// <summary>One line with the exception type and message. The user info of any URL in the text is removed.</summary>
	private static string Describe(Exception exception) => $"{exception.GetType().Name}: {Scrub(exception.Message, null)}";

	/// <summary>
	/// One line for a log. The repository value is replaced, then the text from <c>://</c> up to the last <c>@</c> of the same word (so a password with a
	/// <c>/</c>, an <c>@</c> or a <c>:</c> goes too), then the secret detectors of the mirror run.
	/// </summary>
	internal static string Scrub(string text, string? repo)
	{
		text = text.ReplaceLineEndings(" ");
		if (!string.IsNullOrEmpty(repo))
		{
			text = text.Replace(repo, "<repository>", StringComparison.Ordinal);
		}

		return SecretRedactor.Redact("log", UrlUserInfo().Replace(text, "://***@")).Text;
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "The Git mirror run finished: {Message}")]
	private partial void LogFinished(string message);

	[LoggerMessage(Level = LogLevel.Warning, Message = "The Git mirror run failed: {Message}")]
	private partial void LogRunFailed(string message);

	[LoggerMessage(Level = LogLevel.Warning, Message = "{Message}")]
	private partial void LogWarning(string message);

	[GeneratedRegex(@"://\S*@")]
	private static partial Regex UrlUserInfo();

	/// <summary>
	/// The instant of <paramref name="time"/> on <paramref name="day"/> in <paramref name="zone"/>. A time that does not exist (the clock jumps
	/// forward) moves to the first minute that exists, so the day is not skipped. A time that occurs twice (the clock goes back) is the first one.
	/// </summary>
	internal static DateTimeOffset ScheduledInstant(DateOnly day, TimeOnly time, TimeZoneInfo zone)
	{
		var local = day.ToDateTime(time, DateTimeKind.Unspecified);
		while (zone.IsInvalidTime(local))
		{
			local = local.AddMinutes(1);
		}

		var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
		return new DateTimeOffset(local, offset);
	}
}
