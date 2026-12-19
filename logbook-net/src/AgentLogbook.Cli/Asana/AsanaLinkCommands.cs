using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Asana;

internal sealed record AsanaLinkOutput(
	string Command,
	ExternalTrackerLinkRecord Link,
	ExternalTrackerVerifiedTask VerifiedTask);

internal sealed record AsanaShowOutput(
	string Command,
	bool Linked,
	ExternalTrackerLinkRecord? Link);

internal sealed record AsanaUnlinkOutput(
	string Command,
	bool Unlinked,
	string InitiativeId,
	string Provider);

internal sealed record AsanaPreviewOutput(
	string Command,
	bool DryRun,
	string Provider,
	bool Linked,
	ExternalTrackerLinkRecord? Link,
	InitiativeProgressSummary Summary,
	string HtmlNotes,
	string ContentHash,
	string LastUpdatedAt);

internal sealed record AsanaPushOutput(
	string Command,
	string Provider,
	ExternalTrackerLinkRecord Link,
	ExternalTrackerVerifiedTask Subtask,
	bool Created,
	bool Recreated,
	bool Completed,
	InitiativeProgressSummary Summary,
	string HtmlNotes,
	string ContentHash,
	string LastUpdatedAt);

/// <summary>Help metadata for the Asana link commands: asana link, asana relink, asana show, and asana unlink.</summary>
internal static class AsanaLinkSpecs
{
	public static CommandSpec Link { get; } = new(
		"asana link",
		"Link a Logbook initiative to a verified parent Asana task by URL or GID.",
		["alog asana link <initiativeRef> <taskUrlOrGid>"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the initiative to link.", Required: true),
			new PositionalSpec("taskUrlOrGid", "The Asana parent task URL or raw numeric task GID.", Required: true),
		],
		Examples:
		[
			"alog asana link INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 1209876543210987",
			"alog asana link INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 https://app.asana.com/0/123456/1209876543210987/f --json",
		],
		Notes:
		[
			"Verifies via the Asana REST API that the parent task exists and is accessible without modifying the parent task.",
			"At most one Asana link is allowed per initiative. Use `alog asana relink` or `alog asana unlink` to change an existing link.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of the created Asana link with canonical parent task GID and verified task name"],
			Json: ["command", "link", "verifiedTask"]));

	public static CommandSpec Relink { get; } = new(
		"asana relink",
		"Explicitly relink an already linked initiative to a new verified parent Asana task.",
		["alog asana relink <initiativeRef> <taskUrlOrGid>"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the initiative to relink.", Required: true),
			new PositionalSpec("taskUrlOrGid", "The new Asana parent task URL or raw numeric task GID.", Required: true),
		],
		Examples:
		[
			"alog asana relink INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 1209876543210987",
			"alog asana relink INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 https://app.asana.com/1/999/task/1209876543210987 --json",
		],
		Notes:
		[
			"Verifies the new parent task via the Asana REST API without modifying it and resets prior push metadata.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of the updated Asana link with canonical parent task GID and verified task name"],
			Json: ["command", "link", "verifiedTask"]));

	public static CommandSpec Show { get; } = new(
		"asana show",
		"Show the current Asana External-tracker link for an initiative.",
		["alog asana show <initiativeRef>"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the initiative to inspect.", Required: true),
		],
		Examples:
		[
			"alog asana show INIT_2F8MPQSZFZ9AJV7239J8X4P1H3",
			"alog asana show INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --json",
		],
		Output: new OutputSpec(
			Human: ["Current link details (parent task GID, managed subtask GID, last push timestamp) or unlinked notice"],
			Json: ["command", "linked", "link"]));

	public static CommandSpec Unlink { get; } = new(
		"asana unlink",
		"Remove the Asana External-tracker link record in Logbook without modifying Asana.",
		["alog asana unlink <initiativeRef>"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the initiative to unlink.", Required: true),
		],
		Examples:
		[
			"alog asana unlink INIT_2F8MPQSZFZ9AJV7239J8X4P1H3",
			"alog asana unlink INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --json",
		],
		Notes:
		[
			"Deletes only the External-tracker link record in Logbook. Sends zero requests to Asana and leaves any existing Asana subtask untouched.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation that the Asana link was removed or was already absent"],
			Json: ["command", "unlinked", "initiativeId", "provider"]));

	public static CommandSpec Preview { get; } = new(
		"asana preview",
		"Preview the rendered Asana Progress summary and html_notes for an initiative in dry-run mode without writing to Asana.",
		["alog asana preview <initiativeRef> [--dry-run]"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the initiative to preview.", Required: true),
		],
		Options:
		[
			new OptionSpec("--dry-run", "Explicitly request dry-run mode (preview performs zero requests to Asana)."),
		],
		Examples:
		[
			"alog asana preview INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --dry-run",
			"alog asana preview INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --dry-run --json",
		],
		Notes:
		[
			"Loads the initiative bundle and current External-tracker link from Logbook and renders the Progress summary locally.",
			"Performs zero requests to the Asana REST API and works even before linking or configuring an Asana token.",
		],
		Output: new OutputSpec(
			Human: ["Dry-run Progress summary, link state, content hash, last-updated timestamp, and rendered html_notes"],
			Json: ["command", "dryRun", "provider", "linked", "link", "summary", "htmlNotes", "contentHash", "lastUpdatedAt"]));

	public static CommandSpec Push { get; } = new(
		"asana push",
		"Push an initiative's Progress summary on demand to its Managed tracker subtask in Asana.",
		["alog asana push <initiativeRef> [--dry-run]"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the linked initiative to push.", Required: true),
		],
		Options:
		[
			new OptionSpec("--dry-run", "Preview the rendered Progress summary and html_notes without sending any requests to Asana."),
		],
		Examples:
		[
			"alog asana push INIT_2F8MPQSZFZ9AJV7239J8X4P1H3",
			"alog asana push INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --dry-run",
			"alog asana push INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --json",
		],
		Notes:
		[
			"Creates one Managed tracker subtask under the linked parent Asana task on first push and leaves the parent task description unchanged.",
			"Replaces the Managed tracker subtask's full html_notes on subsequent pushes, recreates the subtask if Asana returns 404, and syncs completed status with initiative status (done vs active).",
			"Runs only on explicit user demand; pass --dry-run to preview without writing to Asana.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of Managed tracker subtask creation, update, or 404 recreation with completion state and push metadata"],
			Json: ["command", "provider", "link", "subtask", "created", "recreated", "completed", "summary", "htmlNotes", "contentHash", "lastUpdatedAt"]));
}

internal sealed class AsanaLinkCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaLinkSpecs.Link;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "initiativeRef", 0);
		var target = RequirePositional(invocation, "taskUrlOrGid", 1);

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.LinkExternalTrackerAsync(
			new LinkExternalTrackerRequest
			{
				InitiativeId = initiativeRef,
				Provider = AsanaTaskIdentifier.ProviderName,
				Target = target,
			},
			cancellationToken);

		var output = new AsanaLinkOutput("asana-link", result.Link, result.VerifiedTask);
		var text = FormatLinkResult("Linked", result);
		PrintInline(invocation, output, text);
		return 0;
	}

	internal static string FormatLinkResult(string verb, ExternalTrackerLinkResult result)
	{
		var taskName = string.IsNullOrWhiteSpace(result.VerifiedTask.Name)
			? result.VerifiedTask.Gid
			: $"{result.VerifiedTask.Name} ({result.VerifiedTask.Gid})";
		var lines = new List<string>
		{
			$"{verb} {result.Link.InitiativeReference} to Asana task {taskName}.",
		};
		if (!string.IsNullOrWhiteSpace(result.VerifiedTask.PermalinkUrl))
		{
			lines.Add($"URL: {result.VerifiedTask.PermalinkUrl}");
		}

		return string.Join('\n', lines);
	}
}

internal sealed class AsanaRelinkCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaLinkSpecs.Relink;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "initiativeRef", 0);
		var target = RequirePositional(invocation, "taskUrlOrGid", 1);

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.RelinkExternalTrackerAsync(
			new RelinkExternalTrackerRequest
			{
				InitiativeId = initiativeRef,
				Provider = AsanaTaskIdentifier.ProviderName,
				Target = target,
			},
			cancellationToken);

		var output = new AsanaLinkOutput("asana-relink", result.Link, result.VerifiedTask);
		var text = AsanaLinkCommand.FormatLinkResult("Relinked", result);
		PrintInline(invocation, output, text);
		return 0;
	}
}

internal sealed class AsanaShowCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaLinkSpecs.Show;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "initiativeRef", 0);

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.GetExternalTrackerLinkAsync(
			new GetExternalTrackerLinkRequest
			{
				InitiativeId = initiativeRef,
				Provider = AsanaTaskIdentifier.ProviderName,
			},
			cancellationToken);

		var output = new AsanaShowOutput("asana-show", result.Linked, result.Link);
		string text;
		if (!result.Linked || result.Link is null)
		{
			text = $"Initiative {initiativeRef} is not linked to Asana.";
		}
		else
		{
			var lines = new List<string>
			{
				$"Initiative: {result.Link.InitiativeReference}",
				$"Provider: {result.Link.Provider}",
				$"Parent task GID: {result.Link.ParentExternalId}",
				$"Managed subtask GID: {result.Link.ManagedSubtaskId ?? "(not created yet)"}",
				$"Last push: {result.Link.LastPushAt ?? "(never)"}",
			};
			text = string.Join('\n', lines);
		}

		PrintInline(invocation, output, text);
		return 0;
	}
}

internal sealed class AsanaUnlinkCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaLinkSpecs.Unlink;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "initiativeRef", 0);

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.UnlinkExternalTrackerAsync(
			new UnlinkExternalTrackerRequest
			{
				InitiativeId = initiativeRef,
				Provider = AsanaTaskIdentifier.ProviderName,
			},
			cancellationToken);

		var output = new AsanaUnlinkOutput("asana-unlink", result.Unlinked, result.InitiativeId, result.Provider);
		var text = result.Unlinked
			? $"Unlinked {result.InitiativeId} from Asana in Logbook. Existing Asana tasks were not modified."
			: $"Initiative {result.InitiativeId} had no Asana link in Logbook.";
		PrintInline(invocation, output, text);
		return 0;
	}
}

internal sealed class AsanaPreviewCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaLinkSpecs.Preview;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "initiativeRef", 0);
		_ = invocation.Parse.GetValue<bool>("--dry-run");

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.PreviewExternalTrackerProgressAsync(
			new PreviewExternalTrackerProgressRequest
			{
				InitiativeId = initiativeRef,
				Provider = AsanaTaskIdentifier.ProviderName,
			},
			cancellationToken);

		var output = new AsanaPreviewOutput(
			"asana-preview",
			result.DryRun,
			result.Provider,
			result.Linked,
			result.Link,
			result.Summary,
			result.HtmlNotes,
			result.ContentHash,
			result.LastUpdatedAt);

		PrintInline(invocation, output, FormatPreviewText(result));
		return 0;
	}

	internal static string FormatPreviewText(ExternalTrackerProgressPreviewResult result)
	{
		var counts = result.Summary.Counts;
		var lines = new List<string>
		{
			$"Dry-run Asana Progress summary preview for {result.Summary.InitiativeTitle} ({result.Summary.InitiativeReference})",
			$"Status: {result.Summary.InitiativeStatus}",
			$"Progress: {counts.Done}/{counts.ActiveTotal} active issues done ({counts.Done} done, {counts.InProgressAndBlocked} in progress/blocked, {counts.Remaining} remaining)",
		};
		if (counts.Deferred > 0)
		{
			lines.Add($"Deferred: {counts.Deferred}");
		}

		lines.Add(result.Linked && result.Link is not null
			? $"Link: linked to Asana parent {result.Link.ParentExternalId} (managed subtask: {result.Link.ManagedSubtaskId ?? "not created yet"})"
			: "Link: not linked to Asana");
		lines.Add($"Content hash: {result.ContentHash}");
		lines.Add($"Last updated: {result.LastUpdatedAt}");
		lines.Add("html_notes:");
		lines.Add(result.HtmlNotes);
		return string.Join('\n', lines);
	}
}

internal sealed class AsanaPushCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaLinkSpecs.Push;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "initiativeRef", 0);
		var dryRun = invocation.Parse.GetValue<bool>("--dry-run");

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		if (dryRun)
		{
			var preview = await store.PreviewExternalTrackerProgressAsync(
				new PreviewExternalTrackerProgressRequest
				{
					InitiativeId = initiativeRef,
					Provider = AsanaTaskIdentifier.ProviderName,
				},
				cancellationToken);
			var previewOutput = new AsanaPreviewOutput(
				"asana-preview",
				preview.DryRun,
				preview.Provider,
				preview.Linked,
				preview.Link,
				preview.Summary,
				preview.HtmlNotes,
				preview.ContentHash,
				preview.LastUpdatedAt);
			PrintInline(invocation, previewOutput, AsanaPreviewCommand.FormatPreviewText(preview));
			return 0;
		}

		var result = await store.PushExternalTrackerProgressAsync(
			new PushExternalTrackerProgressRequest
			{
				InitiativeId = initiativeRef,
				Provider = AsanaTaskIdentifier.ProviderName,
			},
			cancellationToken);

		var output = new AsanaPushOutput(
			"asana-push",
			result.Provider,
			result.Link,
			result.Subtask,
			result.Created,
			result.Recreated,
			result.Completed,
			result.Summary,
			result.HtmlNotes,
			result.ContentHash,
			result.LastUpdatedAt);

		var action = result.Recreated
			? "Recreated Managed tracker subtask (previous subtask returned 404)"
			: result.Created
				? "Created Managed tracker subtask"
				: "Updated Managed tracker subtask";

		var lines = new List<string>
		{
			$"{action} {result.Subtask.Gid} for {result.Summary.InitiativeReference} under parent {result.Link.ParentExternalId}.",
			$"Completed: {(result.Completed ? "true" : "false")} (initiative status: {result.Summary.InitiativeStatus})",
			$"Last push: {result.Link.LastPushAt ?? result.LastUpdatedAt}",
			$"Content hash: {result.ContentHash}",
		};
		if (!string.IsNullOrWhiteSpace(result.Subtask.PermalinkUrl))
		{
			lines.Add($"URL: {result.Subtask.PermalinkUrl}");
		}

		PrintInline(invocation, output, string.Join('\n', lines));
		return 0;
	}
}
