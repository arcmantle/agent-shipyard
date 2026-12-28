using System.Text.RegularExpressions;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Tenants;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;
using AgentLogbook.Storage.ControlDatabase;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentLogbook.Api.Mirror;

/// <summary>What the daily mirror scheduler needs. Only <see cref="LocalApiHost"/> sets it, and the scheduler exists only on loopback local auth.</summary>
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

	/// <summary>Waits between checks. Null uses <see cref="Clock"/>. A test gives a function that moves its fake clock.</summary>
	public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }

	/// <summary>
	/// The options for the Local API host: each run queries active tenants from <paramref name="control"/> (<c>agent_logbook_control</c>)
	/// and mirrors them with git in one commit. The list of tenants is read at the start of each run, so a tenant that was created or
	/// archived between two runs counts at once. Without a <paramref name="control"/> store (a test host with fake stores), the run
	/// mirrors the single default tenant.
	/// </summary>
	public static GitMirrorScheduleOptions ForLocalHost(
		ShipyardLogbookFolder folder,
		ILogbookStores stores,
		ApiIdentity identity,
		IControlStore? control = null,
		HostedTenantRouter? router = null,
		IProcessRunner? runner = null)
	{
		if (control is null || router is null)
		{
			return ForLocalHost(
				folder,
				stores,
				identity,
				() => [RpcWire.DefaultTenantName],
				ensureReady: null,
				runner);
		}

		var settings = new UserSettings(folder);
		return new GitMirrorScheduleOptions
		{
			Settings = settings,
			Run = async (repo, cancellationToken) =>
			{
				var activeTenants = await control.ListTenantsAsync(TenantStatus.Active, cancellationToken);
				var request = CreateControlRequest(
					repo,
					Path.Combine(folder.Path, GitMirror.CloneFolderName),
					identity,
					stores,
					activeTenants,
					(tenant, token) => router.EnsureDatabaseAsync(tenant, NullLogger.Instance, token));
				return await GitMirrorRecorder.RunAsync(new GitMirror(runner ?? new ProcessRunner()), request, settings, TimeProvider.System, cancellationToken);
			},
		};
	}

	/// <summary>
	/// Builds a mirror request from active <see cref="ControlTenant"/> rows in <c>agent_logbook_control</c>.
	/// Each tenant exports under its own <see cref="ControlTenant.DataTenantId"/> with forced RLS isolation.
	/// </summary>
	internal static GitMirrorRequest CreateControlRequest(
		string repo,
		string cloneFolder,
		ApiIdentity identity,
		ILogbookStores stores,
		IReadOnlyList<ControlTenant> activeTenants,
		Func<ControlTenant, CancellationToken, Task>? ensureReady)
	{
		var tenants = activeTenants.Select(tenant => new MirrorTenant(
			tenant.Slug,
			tenant.DataTenantId,
			async token =>
			{
				if (ensureReady is not null)
				{
					await ensureReady(tenant, token);
				}

				using (TenantRouteContext.Enter(tenant.DataTenantId))
				{
					return await stores.Migrations.ExportAsync(tenant.DataTenantId, identity.UserName, token);
				}
			},
			async token =>
			{
				if (ensureReady is not null)
				{
					await ensureReady(tenant, token);
				}

				using (TenantRouteContext.Enter(tenant.DataTenantId))
				{
					return await stores.Migrations.ExportTenantContentAsync(tenant.DataTenantId, identity.UserName, token);
				}
			})).ToList();
		return new GitMirrorRequest(repo, cloneFolder, tenants);
	}

	/// <summary><paramref name="tenantNames"/> is called at the start of every run, never once for the host. <paramref name="runner"/> starts git; a test gives its own.</summary>
	internal static GitMirrorScheduleOptions ForLocalHost(
		ShipyardLogbookFolder folder,
		ILogbookStores stores,
		ApiIdentity identity,
		Func<IReadOnlyList<string>> tenantNames,
		Func<string, CancellationToken, Task>? ensureReady,
		IProcessRunner? runner = null)
	{
		var settings = new UserSettings(folder);
		return new GitMirrorScheduleOptions
		{
			Settings = settings,
			Run = (repo, cancellationToken) =>
			{
				var request = CreateRequest(repo, Path.Combine(folder.Path, GitMirror.CloneFolderName), identity, stores, tenantNames(), ensureReady);
				return GitMirrorRecorder.RunAsync(new GitMirror(runner ?? new ProcessRunner()), request, settings, TimeProvider.System, cancellationToken);
			},
		};
	}

	/// <summary>
	/// The request for one run: one <see cref="MirrorTenant"/> for each name. The scheduler runs outside any request, so each read enters the tenant scope
	/// (the same scope that a request header sets) and first makes the tenant database ready. A database that cannot open fails its own tenant only.
	/// </summary>
	internal static GitMirrorRequest CreateRequest(
		string repo,
		string cloneFolder,
		ApiIdentity identity,
		ILogbookStores stores,
		IReadOnlyList<string> tenantNames,
		Func<string, CancellationToken, Task>? ensureReady)
	{
		var tenants = tenantNames.Select(name => new MirrorTenant(
			name,
			TenantMirror.FolderFor(identity.TenantId, name),
			async token =>
			{
				await EnsureAsync(name, ensureReady, token);
				using (TenantRouteContext.Enter(name))
				{
					return await stores.Migrations.ExportAsync(identity.TenantId, identity.UserName, token);
				}
			},
			async token =>
			{
				await EnsureAsync(name, ensureReady, token);
				using (TenantRouteContext.Enter(name))
				{
					return await stores.Migrations.ExportTenantContentAsync(identity.TenantId, identity.UserName, token);
				}
			})).ToList();
		return new GitMirrorRequest(repo, cloneFolder, tenants);
	}

	private static Task EnsureAsync(string name, Func<string, CancellationToken, Task>? ensureReady, CancellationToken token) =>
		ensureReady is null ? Task.CompletedTask : ensureReady(name, token);
}

/// <summary>
/// Runs the Git mirror once a day at the local time of the user settings, and catches up after a host start (ADR: scheduler in the Local API host).
/// A run starts when all of these are true: a repository is set, the scheduled time of today has passed, no run is done today (a success, or a partial run that pushed something; local date),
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
		DateTimeOffset? lastDone;
		try
		{
			repo = options.Settings.BackupGitRepo;
			time = options.Settings.BackupGitTime;
			lastDone = options.Settings.BackupGitLastDone;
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
		var today = GitMirrorSchedule.LocalDay(now, zone);
		// The last done time decides, not the last result: a failed run by hand does not hide a run of today.
		// A success, or a partial run that pushed something, counts as done for its day (also a later day, when the clock went back).
		if (!GitMirrorSchedule.IsDue(now, time, lastDone, zone))
		{
			return;
		}

		if (lastAttempt is { } attempt && attempt.Day >= today && attempt.Time == time)
		{
			return;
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
}
