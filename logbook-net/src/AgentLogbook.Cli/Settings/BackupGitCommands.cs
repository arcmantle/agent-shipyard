using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Settings;

internal sealed record BackupGitStatusView(string Command, bool Enabled, string? Repo, string Time, string LastResult, string? Suggestion);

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
			"One run makes at most one commit, and none when nothing changed. The push never forces. A network failure is tried again 3 times with growing waits. Secret-like text is redacted in the mirror.",
			"The exit code is not 0 when the run fails, for example when the push is rejected. `alog backup git status` shows the last result.",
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
		Notes: ["Give at least one option. A value that you leave out stays as it is. The values are in user-settings.json, and the Local API host reads the file on each check."],
		Output: new OutputSpec(
			Human: ["The status of the mirror after the change"],
			Json: ["command", "enabled", "repo", "time", "lastResult", "suggestion"]));

	public static CommandSpec Status { get; } = new(
		"backup git status",
		"Show the Git mirror settings and the result of the last run.",
		["alog backup git status"],
		Examples: ["alog backup git status", "alog backup git status --json"],
		Notes: ["The mirror is off until a repository is set. Without a repository, the output has a suggested `gh repo create --private` line."],
		Output: new OutputSpec(
			Human: ["Mirror on or off, repository, time, last result, and the suggested line when no repository is set"],
			Json: ["command", "enabled", "repo", "time", "lastResult", "suggestion"]));
}

internal abstract class BackupGitCommand : EntityCommand
{
	/// <summary>The folder of the persistent clone, in the logbook folder of the Shipyard data folder.</summary>
	public const string CloneFolderName = GitMirror.CloneFolderName;

	protected static UserSettings Open(CliInvocation invocation) =>
		new(ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

	protected static void PrintStatus(CliInvocation invocation, string command, UserSettings settings)
	{
		var repo = settings.BackupGitRepo is { } stored ? UserSettings.MaskRepo(stored) : null;
		var time = settings.BackupGitTime.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
		// The mirror run writes the last result (UserSettings.WriteBackupGitLastResult). Until then there is no run.
		var last = settings.BackupGitLastResult is { } result
			? $"{result.At.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture)} {(result.Succeeded ? "succeeded" : "failed")}: {result.Message}"
			: "no run yet";
		var suggestion = repo is null ? "gh repo create agent-logbook-backup --private" : null;

		var lines = new List<string>
		{
			$"Git mirror: {UserSettings.Format(repo is not null)}",
			$"Repository: {repo ?? "not set"}",
			$"Time: {time}{(settings.IsDefaultBackupGitTime ? " (default)" : string.Empty)}",
			$"Last result: {last}",
		};
		if (suggestion is not null)
		{
			lines.Insert(1, "The mirror is off because no repository is set.");
			lines.Add($"Create a private repository yourself, for example: {suggestion}");
			lines.Add("Then run: alog backup git set --repo <url>");
		}

		PrintInline(invocation, new BackupGitStatusView(command, repo is not null, repo, time, last, suggestion), string.Join('\n', lines));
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
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var tenantId = (await store.InitializeWorkspaceAsync(cancellationToken)).TenantId;
		var request = new GitMirrorRequest(repo, Path.Combine(folder.Path, CloneFolderName), tenantId, store.ExportMigrationBundleAsync);
		var run = await GitMirrorRecorder.RunAsync(new GitMirror(new ProcessRunner()), request, settings, TimeProvider.System, cancellationToken);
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
		PrintStatus(invocation, "backup-git-set", settings);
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
