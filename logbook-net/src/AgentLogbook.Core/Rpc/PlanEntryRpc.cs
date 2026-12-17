using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the Plans and their entries.</summary>
public static class PlanEntryRpc
{
	public const string ConfirmPlanMethod = "confirmPlan";
	public const string CreateMethod = "createPlanEntry";
	public const string GetMethod = "getPlanEntry";
	public const string UpdateMethod = "updatePlanEntry";
	public const string DeleteMethod = "deletePlanEntry";
	public const string LinkMethod = "linkPlanEntryEntity";
	public const string UnlinkMethod = "unlinkPlanEntryEntity";
	public const string ListMethod = "listPlanEntries";
	public const string ListPageMethod = "listPlanEntryPage";
	public const string ListHistoryMethod = "listPlanEntryHistory";
}

/// <summary>
/// A Plan entry with its body. A deleted entry (a tombstone) has no body. <see cref="ScopeDirection"/> is null unless the role is <c>scope</c>.
/// </summary>
public sealed record PlanEntryRecord(
	string Id,
	string Reference,
	string ShortReference,
	string PlanId,
	string CreatedBy,
	string UpdatedBy,
	string Role,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Body,
	string? ScopeDirection,
	IReadOnlyList<string> ReferencedEntityIds,
	IReadOnlyList<string> SupersededEntryIds,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt)
{
	public PlanEntrySummary ToSummary() => new(
		Id, Reference, ShortReference, PlanId, CreatedBy, UpdatedBy, Role, ScopeDirection, ReferencedEntityIds, SupersededEntryIds,
		Tombstone, Revision, ContentHash, CreatedAt, UpdatedAt);
}

/// <summary>A Plan entry without its body, as <see cref="PlanEntryRpc.CreateMethod"/> reports it.</summary>
public sealed record PlanEntrySummary(
	string Id,
	string Reference,
	string ShortReference,
	string PlanId,
	string CreatedBy,
	string UpdatedBy,
	string Role,
	string? ScopeDirection,
	IReadOnlyList<string> ReferencedEntityIds,
	IReadOnlyList<string> SupersededEntryIds,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

/// <summary>One page of the entries of a Plan, oldest first. <see cref="NextBefore"/> is the cursor of the next older page, or null.</summary>
public sealed record PlanEntryPage(IReadOnlyList<PlanEntryRecord> Entries, int Total, string? NextBefore);

/// <summary>A Plan entry as it was at one revision.</summary>
public sealed record PlanEntryHistoryEntry(
	string EntryId,
	int TargetRevision,
	int HeadRevision,
	string Role,
	string Body,
	string? ScopeDirection,
	IReadOnlyList<string> ReferencedEntityIds,
	IReadOnlyList<string> SupersededEntryIds,
	bool Tombstone,
	string Author,
	string CreatedAt,
	int? RestoredFromRevision,
	string? OlderVersionsNote = null);

/// <summary>The result of <see cref="PlanEntryRpc.ConfirmPlanMethod"/>. <see cref="Confirmed"/> is false when the Plan was ready already.</summary>
public sealed record PlanConfirmationResult(EntitySummary Entity, string PreviousStatus, bool Confirmed);

public sealed record CreatePlanEntryRequest
{
	public string? PlanId { get; init; }

	public string? Role { get; init; }

	public string? Body { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ScopeDirection { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? ReferencedEntityIds { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? SupersededEntryIds { get; init; }
}

public sealed record GetPlanEntryRequest(string? EntryId);

public sealed record UpdatePlanEntryRequest(string? EntryId, string? Body, int? ExpectedRevision, string? ExpectedContentHash);

public sealed record DeletePlanEntryRequest(string? EntryId, int? ExpectedRevision, string? ExpectedContentHash);

/// <summary>The parameters of <see cref="PlanEntryRpc.LinkMethod"/> and <see cref="PlanEntryRpc.UnlinkMethod"/>.</summary>
public sealed record PlanEntryLinkRequest(string? EntryId, string? TargetId);

public sealed record ListPlanEntriesRequest(string? PlanId);

public sealed record ListPlanEntryPageRequest
{
	public string? PlanId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Before { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? All { get; init; }
}

public sealed record ListPlanEntryHistoryRequest(string? EntryId);

public sealed record ConfirmPlanRequest(string? PlanId, string? SnapshotDigest);

/// <summary>A Plan entry write used a revision or content hash that is not the current head. The error data carries the head.</summary>
public sealed class PlanEntryConflictError(string entryId, int currentRevision, string currentContentHash)
	: RpcDomainException($"Stale edit for Plan entry {entryId}: current revision is {currentRevision}.")
{
	public override object? ErrorData => new Dictionary<string, object?>
	{
		["entryId"] = entryId,
		["currentRevision"] = currentRevision,
		["currentContentHash"] = currentContentHash,
	};
}
