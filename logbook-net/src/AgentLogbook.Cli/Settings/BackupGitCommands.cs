using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Settings;

internal sealed record BackupGitStatusView(string Command, bool Enabled, string? Repo, string Time, string LastResult, string? LastSuccess, string? NextRun, IReadOnlyList<RedactionFinding> Redactions, string? Suggestion);

internal sealed record BackupGitRunView(string Command, string Outcome, bool Succeeded, string Message, int Attempts, IReadOnlyList<RedactionFinding> Redactions, string? RecordError);

/// <summary>The help text of the Git mirror commands: backup git --now, backup git set and backup git status.</summary>
internal static class BackupGitSpecs
{
	public static CommandSpec Run { get; } = new(
		"backup git",
		"Run the Git mirror now: copy all projects to your private Git repository.",
		["alog backup git --now"],
		Options: [new OptionSpec("--now", "Run the mirror once, now. Required.")],
		Examples: ["alog backup git --now", "alog backup git --now --json"],
		Notes:
		[
			"Set the repository first with `alog backup git set --repo <url>`. The clone is in the logbook folder of the Shipyard data folder, in backup-repo.",
			"The run mirrors every registered local tenant (see `alog tenant list`). The default tenant writes to <login>/ and another tenant writes to <login>.<tenant name>/. A tenant that fails does not stop the others: the run still pushes them, shows the failed tenants in the message, and exits with a code that is not 0. A folder of a tenant that you removed stays in the mirror.",
			"One run makes at most one commit for all tenants, and none when nothing changed. The push never forces. A network failure is tried again 3 times with growing waits. Secret-like text is redacted in the mirror.",
			"The exit code is not 0 when the run fails, for example when the push is rejected, and also when the run is partial (it pushed what it could and skipped a project or a tenant). A partial run still counts as done for the day in the schedule. `alog backup git status` shows the last run.",
		],
		Output: new OutputSpec(
			Human: ["The result of the run, and the redactions (file names and detector names)"],
			Json: ["command", "outcome", "succeeded", "message", "attempts", "redactions", "recordError"]));

	public static CommandSpec Set { get; } = new(
		"backup git set",
		"Set the Git repository and the daily time of the local data mirror.",
		["alog backup git set [--repo <url>] [--time <HH:mm>]"],
		Options:
		[
			new OptionSpec("--repo <url>", "The URL of your private Git repository. The tool never creates it."),
			new OptionSpec("--time <HH:mm>", $"The local time of the daily run, 24 hours. Default {UserSettings.DefaultBackupGitTime}."),
		],
		Examples: ["alog backup git set --repo git@github.com:me/logbook-backup.git --time 12:00", "alog backup git set --time 07:30"],
		Notes:
		[
			"Give at least one option. A value that you leave out stays as it is. The values are in user-settings.json, and the Local API host reads the file on each check.",
			"A URL with a password or token in it is not accepted. For a github.com https URL with no credential helper in your git config, the run uses the helper of `gh auth login` (gh auth git-credential). An ssh URL uses your ssh key.",
		],
		Output: new OutputSpec(
			Human: ["The status of the mirror after the change"],
			Json: ["command", "enabled", "repo", "time", "lastResult", "lastSuccess", "nextRun", "redactions", "suggestion"]));

	public static CommandSpec Status { get; } = new(
		"backup git status",
		"Show the Git mirror settings and the result of the last run.",
		["alog backup git status"],
		Examples: ["alog backup git status", "alog backup git status --json"],
		Notes:
		[
			"The mirror is off until a repository is set. Without a repository, the output has a suggested `gh repo create --private` line.",
			"The last run line shows the latest run. A run that skipped projects says `succeeded with N skipped projects` and names them. The last success time is set only by a run with no skipped project and no failed tenant. The times and the next run are in local time.",
			"The next run follows the rules of the host scheduler: after a run that is done today it is tomorrow, and `due now` means the host starts the run at its next check. A run is done when it succeeded, or when it pushed something and skipped some projects. A run that pushed nothing (all projects failed, or git failed) is not done and is tried again.",
			"The redactions are the file names and detector names of the last run, never the secret text.",
		],
		Output: new OutputSpec(
			Human: ["Mirror on or off, repository, time, last result, last success, next run, the redactions of the last run, and the suggested line when no repository is set"],
			Json: ["command", "enabled", "repo", "time", "lastResult", "lastSuccess", "nextRun", "redactions", "suggestion"]));
}

internal abstract class BackupGitCommand : EntityCommand
{
	private static string FormatLocal(DateTimeOffset instant, TimeZoneInfo zone) =>
		TimeZoneInfo.ConvertTime(instant, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>The folder of the persistent clone, in the logbook folder of the Shipyard data folder.</summary>
	public const string CloneFolderName = GitMirror.CloneFolderName;

	protected static UserSettings Open(CliInvocation invocation) =>
		new(ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

	protected static void PrintStatus(CliInvocation invocation, string command, UserSettings settings, bool hint = false)
	{
		var repo = settings.BackupGitRepo is { } stored ? UserSettings.MaskRepo(stored) : null;
		var damaged = false;
		var time = settings.BackupGitTime.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
		// The mirror run writes the last result (UserSettings.WriteBackupGitLastResult). Until then there is no run.
		// A damaged last result must not stop status: it is shown as not readable, and the next run replaces it.
		BackupGitRunResult? result;
		try
		{
			result = settings.BackupGitLastResult;
		}
		catch (UserSettingsException)
		{
			result = null;
			damaged = true;
		}

		var skipped = result?.SkippedProjects ?? [];
		var state = result switch
		{
			null => string.Empty,
			{ Succeeded: true } => "succeeded",
			{ Partial: true } when skipped.Count > 0 => $"succeeded with {skipped.Count} skipped {(skipped.Count == 1 ? "project" : "projects")} ({string.Join(", ", skipped)})",
			{ Partial: true } => "done with failures",
			_ => "failed",
		};
		var last = result is not null
			? $"{result.At.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture)} {state}: {result.Message}"
			: damaged ? "not readable" : "no run yet";
		var redactions = result?.Redactions ?? [];
		var zone = TimeZoneInfo.Local;
		var lastSuccess = settings.BackupGitLastSuccess;
		var nextRun = repo is null ? null : GitMirrorSchedule.Next(TimeProvider.System.GetUtcNow(), settings.BackupGitTime, settings.BackupGitLastDone, zone);
		var lastSuccessText = lastSuccess is { } success ? FormatLocal(success, zone) : null;
		var nextRunText = nextRun is null ? null : nextRun.Due ? $"due now (scheduled {FormatLocal(nextRun.At, zone)})" : FormatLocal(nextRun.At, zone);
		var suggestion = repo is null ? "gh repo create agent-logbook-backup --private" : null;

		var lines = new List<string>
		{
			$"Git mirror: {UserSettings.Format(repo is not null)}",
			$"Repository: {repo ?? "not set"}",
			$"Time: {time}{(settings.IsDefaultBackupGitTime ? " (default)" : string.Empty)}",
			$"Last run: {last}",
			$"Last success: {lastSuccessText ?? "none yet"}",
			$"Next run: {nextRunText ?? "none, the mirror is off"}",
		};
		lines.AddRange(redactions.Select(finding => $"Redacted {finding.Count} x {finding.DetectorName} in {finding.FileName}"));
		if (suggestion is not null)
		{
			lines.Insert(1, "The mirror is off because no repository is set.");
			lines.Add($"Create a private repository yourself, for example: {suggestion}");
			lines.Add("Then run: alog backup git set --repo <url>");
		}

		if (hint && repo is not null)
		{
			lines.Add("To test the setup, run: alog backup git --now");
		}

		PrintInline(invocation, new BackupGitStatusView(command, repo is not null, repo, time, last, lastSuccessText, nextRunText, redactions, suggestion), string.Join('\n', lines));
	}
}

internal sealed class BackupGitRunCommand : BackupGitCommand
{
	public override CommandSpec Spec => BackupGitSpecs.Run;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		if (!invocation.Parse.GetValue<bool>("--now"))
		{
			throw new CommandInputException("Give --now to run the mirror. Usage: alog backup git --now");
		}

		var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var settings = new UserSettings(folder);
		var repo = settings.BackupGitRepo ?? throw new CommandInputException("No repository is set. Run: alog backup git set --repo <url>");
		var cloneFolder = Path.Combine(folder.Path, CloneFolderName);
		var local = await LocalRouteAsync(invocation, folder, cancellationToken);
		RecordedGitMirrorRun run;
		// The progress line goes to standard error and is gone before the result or the error is printed.
		using (var progress = Rendering.CliProgress.Start(invocation, "Starting the Git mirror"))
		{
			Action<string> report = progress.Report;
			if (local is null)
			{
				// A saved remote login has no local tenants: the run mirrors the tenant of the command, as before. This path needs a project.
				using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
				var tenantId = (await store.InitializeWorkspaceAsync(cancellationToken)).TenantId;
				var single = new GitMirrorRequest(repo, cloneFolder, tenantId, store.ExportMigrationBundleAsync, async token => await store.ExportTenantContentAsync(token)) { Progress = report };
				run = await GitMirrorRecorder.RunAsync(new GitMirror(new ProcessRunner()), single, settings, TimeProvider.System, cancellationToken);
			}
			else
			{
				// A local route mirrors every registered tenant. It needs no project and no tenant database: the login comes from the host, and each tenant is read on its own.
				progress.Report("Reading the login of the host");
				var login = await LoginOfHostAsync(local, cancellationToken);
				var all = new GitMirrorRequest(repo, cloneFolder, [.. LocalTenantRegistry.Read(folder, LocalTenantRegistry.DefaultTenantName).Tenants.Select(tenant => TenantOf(invocation, local, tenant.Name, login))]) { Progress = report };
				run = await GitMirrorRecorder.RunAsync(new GitMirror(new ProcessRunner()), all, settings, TimeProvider.System, cancellationToken);
			}
		}

		var result = run.Result;

		if (run.RecordError is not null)
		{
			invocation.Runtime.Stderr.WriteLine(run.RecordError);
		}

		if (!result.Succeeded)
		{
			return CliStore.Fail(invocation, "backup git", result.Message);
		}

		var lines = new List<string> { result.Message };
		lines.AddRange(result.Redactions.Select(finding => $"Redacted {finding.Count} x {finding.DetectorName} in {finding.FileName}"));
		PrintInline(invocation, new BackupGitRunView("backup-git", result.Outcome.ToString(), true, result.Message, result.Attempts, result.Redactions, run.RecordError), string.Join('\n', lines));
		return 0;
	}

	/// <summary>The route of the process when it is a local one (the Local API host), or <see langword="null"/> for a saved remote login.</summary>
	private static async Task<BackendRoute?> LocalRouteAsync(CliInvocation invocation, ShipyardLogbookFolder folder, CancellationToken cancellationToken)
	{
		var environment = invocation.Runtime.GetEnvironmentVariable;
		var route = await BackendRouter.ResolveAsync(environment, folder, savedLogins: SavedLoginRouting.Default(folder, environment), cancellationToken: cancellationToken);
		return route.Source == BackendRouteSource.SavedLogin ? null : route;
	}

	/// <summary>The login (tenant ID) that the host acts as, from its discovery answer. It is the same rule as the scheduler uses (the identity of the host), and it needs no project and no tenant database.</summary>
	private static async Task<string> LoginOfHostAsync(BackendRoute route, CancellationToken cancellationToken)
	{
		try
		{
			using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
			using var response = await client.GetAsync(new Uri(route.BaseUrl, "/.well-known/agent-logbook"), cancellationToken);
			response.EnsureSuccessStatusCode();
			using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
			if (document.RootElement.TryGetProperty("auth", out var auth) && auth.TryGetProperty("tenant", out var tenant) && tenant.GetString() is { Length: > 0 } login)
			{
				return login;
			}
		}
		catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
		{
			throw new LocalApiUnavailableException($"The login of the Local API host at {route.BaseUrl} could not be read.", exception);
		}

		throw new LocalApiUnavailableException($"The Local API host at {route.BaseUrl} did not name its login.");
	}

	/// <summary>
	/// One registered tenant. Every tenant has its own database but the same login, so the folder is <see cref="TenantMirror.FolderFor"/>. Each read opens its own
	/// store for the tenant (no project is needed: the whole tenant is read), so a tenant that is down fails only its own part of the run.
	/// </summary>
	private static MirrorTenant TenantOf(CliInvocation invocation, BackendRoute route, string name, string identityTenantId)
	{
		var runtime = invocation.Runtime;
		var identity = runtime.ProjectIdentity ?? ProjectIdentityResolver.TryResolve(runtime.WorkingDirectory, runtime.GetEnvironmentVariable)?.Identity;
		HttpStore Open() => new(new HttpStoreOptions { BaseUrl = route.BaseUrl, BearerToken = route.BearerToken, ProjectIdentity = identity, WorkspaceRoot = runtime.WorkingDirectory, Tenant = name });
		return new MirrorTenant(
			name,
			TenantMirror.FolderFor(identityTenantId, name),
			async token =>
			{
				using var store = Open();
				return await store.ExportMigrationBundleAsync(token);
			},
			async token =>
			{
				using var store = Open();
				return await store.ExportTenantContentAsync(token);
			});
	}
}

internal sealed class BackupGitSetCommand : BackupGitCommand
{
	public override CommandSpec Spec => BackupGitSpecs.Set;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var repo = Option(invocation, "--repo")?.Trim();
		var time = Option(invocation, "--time");
		if (repo is null && time is null)
		{
			throw new CommandInputException("Give --repo <url> or --time <HH:mm>. Usage: alog backup git set [--repo <url>] [--time <HH:mm>]");
		}

		var settings = Open(invocation);
		settings.SetBackupGit(repo, time);
		PrintStatus(invocation, "backup-git-set", settings, hint: true);
		return Task.FromResult(0);
	}
}

internal sealed class BackupGitStatusCommand : BackupGitCommand
{
	public override CommandSpec Spec => BackupGitSpecs.Status;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		PrintStatus(invocation, "backup-git-status", Open(invocation));
		return Task.FromResult(0);
	}
}
