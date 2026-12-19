using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.ProjectIdentity;

internal sealed record ProjectSettingsShowOutput(
	string Command,
	string ProjectId,
	int Revision,
	string? UpdatedAt,
	ProjectSettingsDocument Settings);

internal sealed record ProjectSettingsAsanaSetOutput(
	string Command,
	string ProjectId,
	int Revision,
	string? UpdatedAt,
	ProjectSettingsDocument Settings);

internal sealed record ProjectSettingsAsanaClearOutput(
	string Command,
	string Provider,
	string ProjectId,
	int Revision,
	string? UpdatedAt,
	ProjectSettingsDocument Settings);

/// <summary>Help metadata for the project-scoped settings commands: project settings show, project settings asana set, and project settings asana clear.</summary>
internal static class ProjectSettingsSpecs
{
	public static CommandSpec Show { get; } = new(
		"project settings show",
		"Show the non-secret Project settings for the current project.",
		["alog project settings show"],
		Examples:
		[
			"alog project settings show",
			"alog project settings show --json",
		],
		Notes:
		[
			"Project settings are scoped to the current project and store non-secret defaults such as the target Asana board and default column.",
			"User-level settings remain under `alog settings`.",
		],
		Output: new OutputSpec(
			Human: ["Project settings revision, last update timestamp, and configured external tracker defaults"],
			Json: ["command", "projectId", "revision", "updatedAt", "settings"]));

	public static CommandSpec AsanaSet { get; } = new(
		"project settings asana set",
		"Set the default Asana board, optional default column, and optional auto-push behavior for the current project.",
		["alog project settings asana set --board <urlOrGid> [--column <gidOrName>] [--auto-push | --no-auto-push]"],
		Options:
		[
			new OptionSpec("--board <urlOrGid>", "The Asana board URL or numeric board GID (required)."),
			new OptionSpec("--column <gidOrName>", "Optional default Asana column (section) GID or name on the board."),
			new OptionSpec("--auto-push", "Automatically create and push Asana tasks when initiatives are created or statuses change."),
			new OptionSpec("--no-auto-push", "Disable automatic Asana push for this project."),
		],
		Examples:
		[
			"alog project settings asana set --board 1201111111111111",
			"alog project settings asana set --board https://app.asana.com/0/1201111111111111/board --column Backlog --auto-push",
			"alog project settings asana set --board 1201111111111111 --column 1202222222222222 --json",
		],
		Notes:
		[
			"Resolves the board and optional column against Asana and caches their non-secret GIDs and display names in Project settings.",
			"Omit --column to use the Asana board's default column when running Push to board.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of the saved Asana board and default column settings with revision"],
			Json: ["command", "projectId", "revision", "updatedAt", "settings"]));

	public static CommandSpec AsanaClear { get; } = new(
		"project settings asana clear",
		"Clear the saved Asana integration defaults from Project settings for the current project.",
		["alog project settings asana clear"],
		Examples:
		[
			"alog project settings asana clear",
			"alog project settings asana clear --json",
		],
		Notes:
		[
			"Removes only the Asana section from Project settings. Does not remove existing External-tracker links or your local Asana token.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation that Asana Project settings were cleared with updated revision"],
			Json: ["command", "provider", "projectId", "revision", "updatedAt", "settings"]));
}

internal sealed class ProjectSettingsShowCommand : EntityCommand
{
	public override CommandSpec Spec => ProjectSettingsSpecs.Show;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var record = await store.GetProjectSettingsAsync(cancellationToken);

		var output = new ProjectSettingsShowOutput(
			"project-settings-show",
			record.ProjectId,
			record.Revision,
			record.UpdatedAt,
			record.Settings);

		PrintInline(invocation, output, FormatProjectSettings(record));
		return 0;
	}

	internal static string FormatProjectSettings(ProjectSettingsRecord record)
	{
		var lines = new List<string>
		{
			$"Project: {record.ProjectId}",
			$"Revision: {record.Revision}",
			$"Updated: {record.UpdatedAt ?? "(never)"}",
		};

		var asana = record.Settings.ExternalTrackers.Asana;
		if (asana is null)
		{
			lines.Add("Asana: not configured");
		}
		else
		{
			if (!string.IsNullOrWhiteSpace(asana.WorkspaceGid) || !string.IsNullOrWhiteSpace(asana.WorkspaceName))
			{
				lines.Add($"Asana workspace: {FormatLabelAndGid(asana.WorkspaceName, asana.WorkspaceGid)}");
			}

			lines.Add($"Asana board: {FormatLabelAndGid(asana.BoardName, asana.BoardGid)}");
			lines.Add(!string.IsNullOrWhiteSpace(asana.DefaultColumnGid)
				? $"Asana default column: {FormatLabelAndGid(asana.DefaultColumnName, asana.DefaultColumnGid)}"
				: "Asana default column: (board default)");
			lines.Add($"Asana auto-push: {(asana.AutoPush ? "enabled" : "disabled")}");
		}

		return string.Join('\n', lines);
	}

	internal static string FormatLabelAndGid(string? name, string? gid) =>
		!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(gid)
			? $"{name} ({gid})"
			: !string.IsNullOrWhiteSpace(name)
				? name
				: gid ?? string.Empty;
}

internal sealed class ProjectSettingsAsanaSetCommand : EntityCommand
{
	public override CommandSpec Spec => ProjectSettingsSpecs.AsanaSet;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var board = Option(invocation, "--board");
		if (string.IsNullOrWhiteSpace(board))
		{
			throw new CommandInputException("Missing required option --board <urlOrGid>. Usage: alog project settings asana set --board <urlOrGid> [--column <gidOrName>]");
		}

		var column = Option(invocation, "--column");
		var enableAutoPush = invocation.Parse.GetValue<bool>("--auto-push");
		var disableAutoPush = invocation.Parse.GetValue<bool>("--no-auto-push");
		if (enableAutoPush && disableAutoPush)
		{
			throw new CommandInputException("Cannot pass both --auto-push and --no-auto-push.");
		}

		bool? autoPush = enableAutoPush ? true : disableAutoPush ? false : null;

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var record = await store.SetProjectSettingsAsanaAsync(
			new SetProjectSettingsAsanaRequest
			{
				Board = board.Trim(),
				DefaultColumn = string.IsNullOrWhiteSpace(column) ? null : column.Trim(),
				AutoPush = autoPush,
			},
			cancellationToken);

		var output = new ProjectSettingsAsanaSetOutput(
			"project-settings-asana-set",
			record.ProjectId,
			record.Revision,
			record.UpdatedAt,
			record.Settings);

		var asana = record.Settings.ExternalTrackers.Asana;
		var lines = new List<string>
		{
			$"Saved Asana Project settings for {record.ProjectId} (revision {record.Revision}).",
		};
		if (asana is not null)
		{
			if (!string.IsNullOrWhiteSpace(asana.WorkspaceGid) || !string.IsNullOrWhiteSpace(asana.WorkspaceName))
			{
				lines.Add($"Workspace: {ProjectSettingsShowCommand.FormatLabelAndGid(asana.WorkspaceName, asana.WorkspaceGid)}");
			}

			lines.Add($"Board: {ProjectSettingsShowCommand.FormatLabelAndGid(asana.BoardName, asana.BoardGid)}");
			lines.Add(!string.IsNullOrWhiteSpace(asana.DefaultColumnGid)
				? $"Default column: {ProjectSettingsShowCommand.FormatLabelAndGid(asana.DefaultColumnName, asana.DefaultColumnGid)}"
				: "Default column: (board default)");
			lines.Add($"Auto-push: {(asana.AutoPush ? "enabled" : "disabled")}");
		}

		PrintInline(invocation, output, string.Join('\n', lines));
		return 0;
	}
}

internal sealed class ProjectSettingsAsanaClearCommand : EntityCommand
{
	public override CommandSpec Spec => ProjectSettingsSpecs.AsanaClear;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var record = await store.ClearProjectSettingsProviderAsync(
			new ClearProjectSettingsProviderRequest
			{
				Provider = AsanaTaskIdentifier.ProviderName,
			},
			cancellationToken);

		var output = new ProjectSettingsAsanaClearOutput(
			"project-settings-asana-clear",
			AsanaTaskIdentifier.ProviderName,
			record.ProjectId,
			record.Revision,
			record.UpdatedAt,
			record.Settings);

		var text = $"Cleared Asana Project settings for {record.ProjectId} (revision {record.Revision}).";
		PrintInline(invocation, output, text);
		return 0;
	}
}
