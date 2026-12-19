using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Asana;

internal sealed record AsanaBoardsOutput(
	string Command,
	string Provider,
	IReadOnlyList<AsanaBoardInfo> Boards);

internal sealed record AsanaColumnsOutput(
	string Command,
	string Provider,
	AsanaBoardInfo Board,
	IReadOnlyList<AsanaSectionInfo> Columns);

internal sealed record AsanaPushToBoardOutput(
	string Command,
	string Provider,
	string BoardGid,
	string? BoardName,
	string? ColumnGid,
	string? ColumnName,
	ExternalTrackerVerifiedTask ParentTask,
	ExternalTrackerLinkRecord Link,
	ExternalTrackerVerifiedTask Subtask,
	bool Completed,
	InitiativeProgressSummary Summary,
	string HtmlNotes,
	string ContentHash,
	string LastUpdatedAt);

internal sealed record AsanaPushToBoardPartialFailureErrorOutput(
	string Error,
	bool PartialFailure,
	string InitiativeId,
	string InitiativeReference,
	string Provider,
	string LinkId,
	string ParentTaskGid,
	string? ParentTaskUrl,
	string ParentTaskName);

/// <summary>Help metadata for the Asana board discovery and Push to board commands: asana boards, asana columns, and asana push-to-board.</summary>
internal static class AsanaBoardSpecs
{
	public static CommandSpec Boards { get; } = new(
		"asana boards",
		"List live Asana boards accessible to the configured Asana credential.",
		["alog asana boards [--workspace <workspaceGid>]"],
		Options:
		[
			new OptionSpec("--workspace <workspaceGid>", "Optional Asana workspace GID to filter boards."),
		],
		Examples:
		[
			"alog asana boards",
			"alog asana boards --workspace 1200000000000001 --json",
		],
		Output: new OutputSpec(
			Human: ["List of accessible Asana boards with names, GIDs, and workspace labels"],
			Json: ["command", "provider", "boards"]));

	public static CommandSpec Columns { get; } = new(
		"asana columns",
		"List live columns (sections) for an Asana board by URL or GID.",
		["alog asana columns <boardUrlOrGid>"],
		Positionals:
		[
			new PositionalSpec("boardUrlOrGid", "The Asana board URL or numeric board GID.", Required: true),
		],
		Examples:
		[
			"alog asana columns 1201111111111111",
			"alog asana columns https://app.asana.com/0/1201111111111111/board --json",
		],
		Output: new OutputSpec(
			Human: ["Resolved Asana board details and its live columns (sections) with names and GIDs"],
			Json: ["command", "provider", "board", "columns"]));

	public static CommandSpec PushToBoard { get; } = new(
		"asana push-to-board",
		"Create a parent Asana task in the configured board, save the External-tracker link, and push the Managed tracker subtask.",
		["alog asana push-to-board <initiativeRef> [--column <gidOrName>]"],
		Positionals:
		[
			new PositionalSpec("initiativeRef", "The ID or INIT_ reference of the unlinked initiative to push to the board.", Required: true),
		],
		Options:
		[
			new OptionSpec("--column <gidOrName>", "Optional Asana column (section) GID or name override for this push."),
		],
		Examples:
		[
			"alog asana push-to-board INIT_2F8MPQSZFZ9AJV7239J8X4P1H3",
			"alog asana push-to-board INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --column \"In Progress\"",
			"alog asana push-to-board INIT_2F8MPQSZFZ9AJV7239J8X4P1H3 --json",
		],
		Notes:
		[
			"Requires an Asana board configured in Project settings (`alog project settings asana set --board <urlOrGid>`).",
			"Rejects initiatives that already have an External-tracker link. On a subtask push failure, keeps the saved link and reports the parent task GID and URL so you can retry normal `alog asana push`.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of the created parent task, saved External-tracker link, and Managed tracker subtask"],
			Json: ["command", "provider", "boardGid", "boardName", "columnGid", "columnName", "parentTask", "link", "subtask", "completed", "summary", "htmlNotes", "contentHash", "lastUpdatedAt"]));
}

internal sealed class AsanaBoardsCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaBoardSpecs.Boards;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var workspaceGid = Option(invocation, "--workspace");

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.ListExternalTrackerBoardsAsync(
			new ListExternalTrackerBoardsRequest
			{
				Provider = AsanaTaskIdentifier.ProviderName,
				WorkspaceGid = string.IsNullOrWhiteSpace(workspaceGid) ? null : workspaceGid.Trim(),
			},
			cancellationToken);

		var output = new AsanaBoardsOutput("asana-boards", result.Provider, result.Boards);
		string text;
		if (result.Boards.Count == 0)
		{
			text = "No Asana boards found.";
		}
		else
		{
			var lines = new List<string> { $"Found {result.Boards.Count} Asana board(s):" };
			foreach (var board in result.Boards)
			{
				var workspaceLabel = !string.IsNullOrWhiteSpace(board.WorkspaceName)
					? $" [workspace: {board.WorkspaceName}]"
					: !string.IsNullOrWhiteSpace(board.WorkspaceGid)
						? $" [workspace: {board.WorkspaceGid}]"
						: string.Empty;
				lines.Add($"- {board.Name} ({board.Gid}){workspaceLabel}");
			}

			text = string.Join('\n', lines);
		}

		PrintInline(invocation, output, text);
		return 0;
	}
}

internal sealed class AsanaColumnsCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaBoardSpecs.Columns;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var board = RequirePositional(invocation, "alog asana columns <boardUrlOrGid>", 0);

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.ListExternalTrackerSectionsAsync(
			new ListExternalTrackerSectionsRequest
			{
				Provider = AsanaTaskIdentifier.ProviderName,
				Board = board.Trim(),
			},
			cancellationToken);

		var output = new AsanaColumnsOutput("asana-columns", result.Provider, result.Board, result.Sections);
		var boardLabel = string.IsNullOrWhiteSpace(result.Board.Name)
			? result.Board.Gid
			: $"{result.Board.Name} ({result.Board.Gid})";
		var lines = new List<string> { $"Asana board: {boardLabel}" };
		if (result.Sections.Count == 0)
		{
			lines.Add("No columns found.");
		}
		else
		{
			lines.Add($"Columns ({result.Sections.Count}):");
			foreach (var section in result.Sections)
			{
				lines.Add($"- {section.Name} ({section.Gid})");
			}
		}

		PrintInline(invocation, output, string.Join('\n', lines));
		return 0;
	}
}

internal sealed class AsanaPushToBoardCommand : EntityCommand
{
	public override CommandSpec Spec => AsanaBoardSpecs.PushToBoard;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiativeRef = RequirePositional(invocation, "alog asana push-to-board <initiativeRef> [--column <gidOrName>]", 0);
		var column = Option(invocation, "--column");

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		ExternalTrackerPushToBoardResult result;
		try
		{
			result = await store.PushExternalTrackerToBoardAsync(
				new PushExternalTrackerToBoardRequest
				{
					InitiativeId = initiativeRef,
					Provider = AsanaTaskIdentifier.ProviderName,
					Column = string.IsNullOrWhiteSpace(column) ? null : column.Trim(),
				},
				cancellationToken);
		}
		catch (RpcException exception) when (TryReadPartialFailure(exception, out var partialFailure))
		{
			HumanConsole.Emit(
				invocation.Runtime.Stderr,
				invocation.Json,
				() => CliJson.Serialize(partialFailure, pretty: false),
				() => $"{CliApp.CommandName} {Spec.Name}: {exception.Message}");
			return 1;
		}

		var output = new AsanaPushToBoardOutput(
			"asana-push-to-board",
			result.Provider,
			result.BoardGid,
			result.BoardName,
			result.ColumnGid,
			result.ColumnName,
			result.ParentTask,
			result.Link,
			result.Subtask,
			result.Completed,
			result.Summary,
			result.HtmlNotes,
			result.ContentHash,
			result.LastUpdatedAt);

		var boardLabel = string.IsNullOrWhiteSpace(result.BoardName)
			? result.BoardGid
			: $"{result.BoardName} ({result.BoardGid})";
		var columnLabel = !string.IsNullOrWhiteSpace(result.ColumnGid)
			? $" / column {(string.IsNullOrWhiteSpace(result.ColumnName) ? result.ColumnGid : $"{result.ColumnName} ({result.ColumnGid})")}"
			: string.Empty;

		var lines = new List<string>
		{
			$"Pushed {result.Summary.InitiativeReference} to Asana board {boardLabel}{columnLabel}.",
			$"Parent task: {result.ParentTask.Name} ({result.ParentTask.Gid})",
		};
		if (!string.IsNullOrWhiteSpace(result.ParentTask.PermalinkUrl))
		{
			lines.Add($"Parent URL: {result.ParentTask.PermalinkUrl}");
		}

		lines.Add($"Managed subtask: {result.Subtask.Gid}");
		if (!string.IsNullOrWhiteSpace(result.Subtask.PermalinkUrl))
		{
			lines.Add($"Subtask URL: {result.Subtask.PermalinkUrl}");
		}

		lines.Add($"Completed: {(result.Completed ? "true" : "false")} (initiative status: {result.Summary.InitiativeStatus})");
		lines.Add($"Last push: {result.Link.LastPushAt ?? result.LastUpdatedAt}");
		lines.Add($"Content hash: {result.ContentHash}");

		PrintInline(invocation, output, string.Join('\n', lines));
		return 0;
	}

	private static bool TryReadPartialFailure(RpcException exception, out AsanaPushToBoardPartialFailureErrorOutput output)
	{
		output = null!;
		if (exception.ErrorData is not { ValueKind: JsonValueKind.Object } data)
		{
			return false;
		}

		if (!data.TryGetProperty("partialFailure", out var flag) || flag.ValueKind != JsonValueKind.True)
		{
			return false;
		}

		var initiativeId = data.TryGetProperty("initiativeId", out var initId) ? initId.GetString() ?? string.Empty : string.Empty;
		var initiativeRef = data.TryGetProperty("initiativeReference", out var initRef) ? initRef.GetString() ?? string.Empty : string.Empty;
		var provider = data.TryGetProperty("provider", out var prov) ? prov.GetString() ?? AsanaTaskIdentifier.ProviderName : AsanaTaskIdentifier.ProviderName;
		var linkId = data.TryGetProperty("linkId", out var link) ? link.GetString() ?? string.Empty : string.Empty;
		var parentTaskGid = data.TryGetProperty("parentTaskGid", out var gid) ? gid.GetString() ?? string.Empty : string.Empty;
		var parentTaskUrl = data.TryGetProperty("parentTaskUrl", out var url) && url.ValueKind == JsonValueKind.String ? url.GetString() : null;
		var parentTaskName = data.TryGetProperty("parentTaskName", out var name) ? name.GetString() ?? string.Empty : string.Empty;

		output = new AsanaPushToBoardPartialFailureErrorOutput(
			exception.Message,
			true,
			initiativeId,
			initiativeRef,
			provider,
			linkId,
			parentTaskGid,
			parentTaskUrl,
			parentTaskName);
		return true;
	}
}
