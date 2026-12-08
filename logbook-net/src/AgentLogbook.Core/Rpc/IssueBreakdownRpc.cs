using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the issue-breakdown drafts.</summary>
public static class IssueBreakdownRpc
{
	public const string CreateMethod = "createIssueBreakdownDraft";
	public const string GetMethod = "getIssueBreakdownDraft";
	public const string GetLatestMethod = "getLatestIssueBreakdownDraft";
	public const string ApproveMethod = "approveIssueBreakdownDraft";
}

/// <summary>
/// A proposed issue graph for an initiative or a user story. <see cref="Issues"/> keeps the JSON of the input as it came, because the
/// digest covers the key order of that JSON. <see cref="Status"/> is active, approved or superseded.
/// </summary>
public sealed record IssueBreakdownDraft(
	string Id,
	string Status,
	string? ApprovedAt,
	IReadOnlyList<string> CreatedIssueReferences,
	string TargetId,
	string TargetReference,
	JsonArray Issues,
	string SnapshotDigest);

/// <summary>The result of an approval: <c>approved</c> with the references of the created issues, or <c>stale</c> with the current draft.</summary>
public sealed record IssueBreakdownApprovalResult(
	string Status,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetReference,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? CreatedIssueReferences,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IssueBreakdownDraft? Draft);

public sealed record CreateIssueBreakdownDraftRequest(string? TargetId, JsonArray? Issues);

public sealed record GetIssueBreakdownDraftRequest(string? DraftId);

public sealed record GetLatestIssueBreakdownDraftRequest(string? TargetId);

public sealed record ApproveIssueBreakdownDraftRequest(string? DraftId, string? SnapshotDigest);
