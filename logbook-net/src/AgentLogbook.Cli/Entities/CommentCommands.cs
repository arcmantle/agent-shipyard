using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

/// <summary>
/// The <c>comment</c> family: add, list, edit, delete and history. The tree has one node for each subcommand and the family has one
/// help text. Each subcommand sends the RPC calls that the TypeScript command sends and prints the same text or JSON.
/// </summary>
internal sealed class CommentCommand : EntityCommand, ISubcommandCommand
{
	private const string AddUsage = "comment add <issueId> --body-file <path|-> [--reference <issueId>]";
	private const string EditUsage = "comment edit <issueId> <commentId> --body-file <path|-> [--reference <issueId>]";
	private const string DeleteUsage = "comment delete <issueId> <commentId>";

	public override CommandSpec Spec => CommentSpecs.Comment;

	public IReadOnlyDictionary<string, IReadOnlyList<string>> Subcommands { get; } = new Dictionary<string, IReadOnlyList<string>>
	{
		["add"] = ["--body-file", "--reference"],
		["edit"] = ["--body-file", "--reference"],
		["delete"] = [],
		["list"] = ["--before", "--all"],
		["history"] = [],
	};

	public IReadOnlyList<OptionSpec> HiddenOptions => CommentSpecs.Hidden;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken) =>
		invocation.Parse.CommandResult.Command.Name switch
		{
			"add" => AddAsync(invocation, cancellationToken),
			"edit" => EditAsync(invocation, cancellationToken),
			"delete" => DeleteAsync(invocation, cancellationToken),
			"list" => ListAsync(invocation, cancellationToken),
			"history" => HistoryAsync(invocation, cancellationToken),
			_ => Task.FromResult(PrintHelp(invocation)),
		};

	/// <summary>The command without a subcommand prints its help and succeeds, as the TypeScript command does. The JSON is the help payload of the whole CLI with this command in it.</summary>
	private static int PrintHelp(CliInvocation invocation)
	{
		CliOutput.Write(invocation, MetadataPayloads.Help(invocation.Catalog, CommentSpecs.Comment), MetadataRenderer.RenderHelp);
		return 0;
	}

	private static async Task<int> AddAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var referencedIssueIds = await ResolveReferencedIssueIdsAsync(store, invocation, cancellationToken);
		var issueId = RequirePositional(invocation, AddUsage);
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken)
			?? throw new CommandInputException("--body-file is required for comment add.");
		var comment = await store.CreateIssueCommentAsync(new CreateIssueCommentRequest { IssueId = issueId, Body = body, ReferencedIssueIds = referencedIssueIds }, cancellationToken);
		Print(invocation, comment, Render(comment.Reference, comment.CreatedBy, comment.UpdatedAt, null, comment.Tombstone), keepNulls: true);
		return 0;
	}

	private static async Task<int> EditAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var issueId = RequirePositional(invocation, EditUsage);
		var commentId = RequirePositional(invocation, EditUsage, 1);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var comment = await FindCommentAsync(store, issueId, commentId, cancellationToken);
		var references = invocation.Parse.GetValue<string[]>("--reference");
		var referencedIssueIds = references is null or { Length: 0 } ? null : await ResolveReferencedIssueIdsAsync(store, invocation, cancellationToken);
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken)
			?? throw new CommandInputException("--body-file is required for comment edit.");
		var updated = await store.UpdateIssueCommentAsync(
			new UpdateIssueCommentRequest { CommentId = commentId, Body = body, ReferencedIssueIds = referencedIssueIds, ExpectedRevision = comment.Revision, ExpectedContentHash = comment.ContentHash },
			cancellationToken);
		Print(invocation, updated, Render(updated), keepNulls: true);
		return 0;
	}

	private static async Task<int> DeleteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var issueId = RequirePositional(invocation, DeleteUsage);
		var commentId = RequirePositional(invocation, DeleteUsage, 1);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var comment = await FindCommentAsync(store, issueId, commentId, cancellationToken);
		var deleted = await store.DeleteIssueCommentAsync(new DeleteIssueCommentRequest(commentId, comment.Revision, comment.ContentHash), cancellationToken);
		Print(invocation, deleted, Render(deleted), keepNulls: true);
		return 0;
	}

	private static async Task<int> ListAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var issueId = RequirePositional(invocation, "comment list <issueId> [--before <cursor>] [--all]");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var page = await store.ListIssueCommentsAsync(
			new ListIssueCommentsRequest { IssueId = issueId, Before = Option(invocation, "--before"), All = invocation.Parse.GetValue<bool>("--all") },
			cancellationToken);
		Print(invocation, page, page.Comments.Count == 0 ? "No comments found." : string.Join("\n", page.Comments.Select(Render)), keepNulls: true);
		return 0;
	}

	private static async Task<int> HistoryAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var commentId = RequirePositional(invocation, "comment history <commentId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var history = await store.ListIssueCommentHistoryAsync(commentId, cancellationToken);
		Print(
			invocation,
			history,
			history.Count == 0
				? "No comment history found."
				: string.Join(
					"\n",
					history.Select(entry => $"revision {entry.TargetRevision}/{entry.HeadRevision} by {entry.Author} {entry.CreatedAt}{(entry.Tombstone ? " deleted" : string.Empty)}\n{entry.Body}")),
			keepNulls: true);
		return 0;
	}

	/// <summary>The comment of the issue that the ID or the reference names. A short reference does not match, as in the TypeScript command.</summary>
	private static async Task<IssueCommentRecord> FindCommentAsync(HttpStore store, string issueId, string commentId, CancellationToken cancellationToken)
	{
		var issue = await store.GetEntityDetailsAsync(issueId, cancellationToken);
		var page = await store.ListIssueCommentsAsync(new ListIssueCommentsRequest { IssueId = issue.Entity.Id, All = true }, cancellationToken);
		return page.Comments.FirstOrDefault(comment => comment.Id == commentId || comment.Reference == commentId)
			?? throw new CommandInputException($"Issue comment not found: {commentId}");
	}

	private static async Task<IReadOnlyList<string>> ResolveReferencedIssueIdsAsync(HttpStore store, CliInvocation invocation, CancellationToken cancellationToken)
	{
		var ids = new List<string>();
		foreach (var reference in invocation.Parse.GetValue<string[]>("--reference") ?? [])
		{
			ids.Add((await store.GetEntityDetailsAsync(reference, cancellationToken)).Entity.Id);
		}

		return ids;
	}

	private static string Render(IssueCommentRecord comment) => Render(comment.Reference, comment.CreatedBy, comment.UpdatedAt, comment.Body, comment.Tombstone);

	/// <summary>A deleted comment prints its reference and the time. A comment without a body (a created one) prints the TypeScript text for a missing value.</summary>
	private static string Render(string reference, string createdBy, string updatedAt, string? body, bool tombstone) =>
		tombstone ? $"{reference} deleted {updatedAt}" : $"{reference} by {createdBy}\n{body ?? "undefined"}";
}
