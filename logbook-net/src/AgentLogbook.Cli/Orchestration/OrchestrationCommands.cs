using System.Globalization;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Orchestration;

internal sealed record OrchestrationListOutput(string Command, IReadOnlyList<OrchestrationRunRecord> Runs);

internal sealed record OrchestrationStopOutput(string Command, OrchestrationRunRecord Run, bool TrackerOnly);

internal static class OrchestrationSpecs
{
	public static CommandSpec List { get; } = new(
		"orchestration list",
		"List active and recent orchestration runs for the current project.",
		["alog orchestration list", "alog orchestration list --initiative <initiativeRef>"],
		Options:
		[
			new OptionSpec("--initiative <initiativeRef>", "Filter runs to one initiative ID or reference."),
			new OptionSpec("--status <status>", "Filter runs by status (running, blocked, completed, stopped, cancelled). Repeat for each status."),
			new OptionSpec("--limit <count>", "Maximum number of runs to return."),
		],
		Examples:
		[
			"alog orchestration list",
			"alog orchestration list --initiative INIT_... --status running",
			"alog orchestration list --json",
		],
		Output: new OutputSpec(
			Human: ["One line per orchestration run with status, stale indicator, phase, wave, sub-run counts, actor, and summary"],
			Json: ["command", "runs"]));

	public static CommandSpec Stop { get; } = new(
		"orchestration stop",
		"Execute a tracker-only stop for a running orchestration run and close its open sub-runs.",
		["alog orchestration stop <runRef>"],
		Positionals: [new PositionalSpec("runRef", "The ID or ORUN_ reference of the orchestration run to stop.", Required: true)],
		Options:
		[
			new OptionSpec("--status <status>", "Target stop status: stopped (default) or cancelled."),
			new OptionSpec("--reason <text>", "Optional reason recorded as stopReason."),
		],
		Examples:
		[
			"alog orchestration stop ORUN_...",
			"alog orchestration stop ORUN_... --status cancelled --reason \"Manual cancel\"",
			"alog orchestration stop ORUN_... --json",
		],
		Notes:
		[
			"This is a tracker-only stop: it updates tracker state and closes open sub-runs, and does not kill any running agent process.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of the stopped orchestration run and tracker-only notice"],
			Json: ["command", "run", "trackerOnly"]));
}

internal sealed class OrchestrationListCommand : EntityCommand
{
	public override CommandSpec Spec => OrchestrationSpecs.List;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiative = Option(invocation, "--initiative");
		if (initiative is not null && string.IsNullOrWhiteSpace(initiative))
		{
			throw new CommandInputException("`--initiative` must not be empty.");
		}

		var statuses = invocation.Parse.GetValue<string[]>("--status");
		if (statuses is { Length: > 0 })
		{
			foreach (var status in statuses)
			{
				if (!OrchestrationRules.IsRunStatus(status))
				{
					throw new CommandInputException($"Invalid status '{status}'. Expected running, blocked, completed, stopped, or cancelled.");
				}
			}
		}

		int? limit = null;
		var rawLimit = Option(invocation, "--limit");
		if (rawLimit is not null)
		{
			if (!int.TryParse(rawLimit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
			{
				throw new CommandInputException("`--limit` must be a positive integer.");
			}

			limit = parsed;
		}

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var runs = await store.ListOrchestrationRunsAsync(
			new ListOrchestrationRunsRequest
			{
				InitiativeId = initiative,
				Statuses = statuses is { Length: > 0 } ? statuses : null,
				Limit = limit,
			},
			cancellationToken);

		var output = new OrchestrationListOutput("orchestration list", runs);
		var text = runs.Count == 0
			? "No orchestration runs found."
			: string.Join('\n', runs.Select(FormatRunLine));
		Print(invocation, output, text);
		return 0;
	}

	private static string FormatRunLine(OrchestrationRunRecord run)
	{
		var status = run.Stale ? $"{run.Status} (stale)" : run.Status;
		var wave = run.CurrentWave is { } w ? $" wave {w}" : string.Empty;
		var activeSubRuns = run.SubRuns.Count(sub => string.Equals(sub.Status, "running", StringComparison.Ordinal));
		var subSummary = $"{activeSubRuns} active / {run.SubRuns.Count} sub-runs";
		var detail = !string.IsNullOrWhiteSpace(run.StopReason) ? run.StopReason : run.Summary;
		var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" - {detail}";
		return $"{run.Reference} [{status}] {run.InitiativeReference} {run.Phase}{wave} ({subSummary}) by {run.StartedBy} @ {run.LastActivityAt}{suffix}";
	}
}

internal sealed class OrchestrationStopCommand : EntityCommand
{
	public override CommandSpec Spec => OrchestrationSpecs.Stop;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runRef = RequirePositional(invocation, "alog orchestration stop <runRef>");
		var status = Option(invocation, "--status") ?? "stopped";
		if (!OrchestrationRules.IsStopRunStatus(status))
		{
			throw new CommandInputException($"Invalid status '{status}'. Expected stopped or cancelled.");
		}

		var reason = Option(invocation, "--reason");

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var run = await store.StopOrchestrationRunAsync(
			new StopOrchestrationRunRequest
			{
				RunId = runRef,
				Status = status,
				StopReason = reason,
				EndedBy = "user",
				Idempotent = false,
			},
			cancellationToken);

		var output = new OrchestrationStopOutput("orchestration stop", run, TrackerOnly: true);
		var text = $"Stopped orchestration run {run.Reference} ({run.Status}, endedBy={run.EndedBy ?? "user"}).\nNote: Tracker-only stop updated tracker state and closed open sub-runs; it does not kill any running agent process.";
		PrintInline(invocation, output, text);
		return 0;
	}
}
