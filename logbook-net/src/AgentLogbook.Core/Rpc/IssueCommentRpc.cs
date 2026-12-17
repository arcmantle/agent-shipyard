using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the comments of an issue. A comment is an issue-owned record, not an entity.</summary>
public static class IssueCommentRpc
{
	public const string CreateMethod = "createIssueComment";
	public const string UpdateMethod = "updateIssueComment";
	public const string DeleteMethod = "deleteIssueComment";
	public const string ListMethod = "listIssueComments";
	public const string ListHistoryMethod = "listIssueCommentHistory";

	/// <summary>The size of a page of comments.</summary>
	public const int PageSize = 50;
}

/// <summary>A comment with its body. A deleted comment (a tombstone) has no body.</summary>
public sealed record IssueCommentRecord(
	string Id,
	string Reference,
	string ShortReference,
	string IssueId,
	string CreatedBy,
	string UpdatedBy,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Body,
	IReadOnlyList<string> ReferencedIssueIds,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt)
{
	public IssueCommentSummary ToSummary() => new(
		Id, Reference, ShortReference, IssueId, CreatedBy, UpdatedBy, ReferencedIssueIds, Tombstone, Revision, ContentHash, CreatedAt, UpdatedAt);
}

/// <summary>A comment without its body, as <see cref="IssueCommentRpc.CreateMethod"/> reports it.</summary>
public sealed record IssueCommentSummary(
	string Id,
	string Reference,
	string ShortReference,
	string IssueId,
	string CreatedBy,
	string UpdatedBy,
	IReadOnlyList<string> ReferencedIssueIds,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

/// <summary>One page of the comments of an issue, oldest first. <see cref="NextBefore"/> is the cursor of the next older page, or null.</summary>
public sealed record IssueCommentPage(IReadOnlyList<IssueCommentRecord> Comments, IReadOnlyList<UserDirectoryRecord> Users, int Total, string? NextBefore);

/// <summary>A comment as it was at one revision.</summary>
public sealed record IssueCommentHistoryEntry(
	string CommentId,
	int TargetRevision,
	int HeadRevision,
	string Body,
	IReadOnlyList<string> ReferencedIssueIds,
	bool Tombstone,
	string Author,
	string CreatedAt,
	int? RestoredFromRevision,
	string? OlderVersionsNote = null);

public sealed record CreateIssueCommentRequest
{
	public string? IssueId { get; init; }

	public string? Body { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? ReferencedIssueIds { get; init; }
}

public sealed record UpdateIssueCommentRequest
{
	public string? CommentId { get; init; }

	public string? Body { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? ReferencedIssueIds { get; init; }

	public int? ExpectedRevision { get; init; }

	public string? ExpectedContentHash { get; init; }
}

public sealed record DeleteIssueCommentRequest(string? CommentId, int? ExpectedRevision, string? ExpectedContentHash);

public sealed record ListIssueCommentsRequest
{
	public string? IssueId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Before { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? All { get; init; }
}

public sealed record ListIssueCommentHistoryRequest(string? CommentId);

/// <summary>A comment write used a revision or content hash that is not the current head. The error data carries the head.</summary>
public sealed class IssueCommentConflictError(string commentId, int currentRevision, string currentContentHash)
	: RpcDomainException($"Stale edit for issue comment {commentId}: current revision is {currentRevision}.")
{
	public override object? ErrorData => new Dictionary<string, object?>
	{
		["commentId"] = commentId,
		["currentRevision"] = currentRevision,
		["currentContentHash"] = currentContentHash,
	};
}
