using System.Text.Json.Serialization;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>The wire contract of the canonical-chain export and import and of the history diagnostics.</summary>
public static class SynchronizeRpc
{
	public const string ExportCanonicalChainsMethod = "exportCanonicalChains";
	public const string ImportCanonicalChainsMethod = "importCanonicalChains";
	public const string GetHistoryDiagnosticsMethod = "getHistoryDiagnostics";
}

/// <summary>One reverse delta of a canonical chain. The reverse patch is a base64 string on the wire.</summary>
public sealed record CanonicalDelta(string Id, int Revision, string Author, string CreatedAt, int PatchFormat, byte[] ReversePatch, string SourceHash, string TargetHash)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? RestoredFromRevision { get; init; }
}

public sealed record CanonicalEntityHead(
	string Id,
	string Reference,
	string? ShortReference,
	string? CreatedBy,
	string? UpdatedBy,
	string Kind,
	string Title,
	string Body,
	string BodySource,
	string? Category,
	string? Priority,
	string? Type,
	string Status,
	string? ParentId,
	string? ProjectId,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

public sealed record CanonicalContextHead(
	string Id,
	string Reference,
	string? ShortReference,
	string? CreatedBy,
	string? UpdatedBy,
	string Key,
	string? ScopeEntityId,
	string Title,
	string Summary,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

public sealed record CanonicalContextTermHead(
	string Id,
	string Reference,
	string? ShortReference,
	string? CreatedBy,
	string? UpdatedBy,
	string ContextKey,
	string Term,
	string Definition,
	IReadOnlyList<string> Avoid,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

public sealed record CanonicalIssueCommentHead(
	string Id,
	string Reference,
	string? ShortReference,
	string IssueId,
	string CreatedBy,
	string UpdatedBy,
	string Body,
	IReadOnlyList<string> ReferencedIssueIds,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

public sealed record CanonicalPlanEntryHead(
	string Id,
	string Reference,
	string? ShortReference,
	string PlanId,
	string CreatedBy,
	string UpdatedBy,
	string Role,
	string Body,
	string? ScopeDirection,
	IReadOnlyList<string> ReferencedEntityIds,
	IReadOnlyList<string> SupersededEntryIds,
	bool Tombstone,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

public sealed record CanonicalEntityChain(CanonicalEntityHead Head, IReadOnlyList<CanonicalDelta> Deltas);

public sealed record CanonicalContextChain(CanonicalContextHead Head, IReadOnlyList<CanonicalDelta> Deltas);

public sealed record CanonicalContextTermChain(CanonicalContextTermHead Head, IReadOnlyList<CanonicalDelta> Deltas);

public sealed record CanonicalIssueCommentChain(CanonicalIssueCommentHead Head, IReadOnlyList<CanonicalDelta> Deltas);

public sealed record CanonicalPlanEntryChain(CanonicalPlanEntryHead Head, IReadOnlyList<CanonicalDelta> Deltas);

/// <summary>
/// Every record of a tenant with its head and reverse deltas. <see cref="CompletionObservations"/> is optional, so a bundle that was
/// exported before completion observations existed can still be imported.
/// </summary>
public sealed record CanonicalChainBundle(
	IReadOnlyList<CanonicalEntityChain> Entities,
	IReadOnlyList<CanonicalContextChain> Contexts,
	IReadOnlyList<CanonicalContextTermChain> ContextTerms,
	IReadOnlyList<CanonicalIssueCommentChain> IssueComments,
	IReadOnlyList<CanonicalPlanEntryChain> PlanEntries,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CompletionObservation>? CompletionObservations,
	IReadOnlyList<UserDirectoryRecord> Users);

/// <summary>The request of <see cref="SynchronizeRpc.ImportCanonicalChainsMethod"/>.</summary>
public sealed record ImportCanonicalChainsRequest(CanonicalChainBundle? Bundle);

/// <summary>The IDs that an import created or advanced. A context is named by its key and a term by <c>contextKey:term</c>.</summary>
public sealed record CanonicalChainImportResult(
	IReadOnlyList<string> EntitiesCreated,
	IReadOnlyList<string> EntitiesAdvanced,
	IReadOnlyList<string> ContextsCreated,
	IReadOnlyList<string> ContextsAdvanced,
	IReadOnlyList<string> ContextTermsCreated,
	IReadOnlyList<string> ContextTermsAdvanced,
	IReadOnlyList<string> IssueCommentsCreated,
	IReadOnlyList<string> IssueCommentsAdvanced,
	IReadOnlyList<string> PlanEntriesCreated,
	IReadOnlyList<string> PlanEntriesAdvanced,
	IReadOnlyList<string> CompletionObservationsCreated,
	IReadOnlyList<string> UsersCreated,
	IReadOnlyList<string> UsersUpdated);

/// <summary>The history measures of one record.</summary>
public sealed record HistoryRecordDiagnostics(string RecordId, int DeltaCount, long HistoryBytes);

/// <summary>The history measures of one record kind. <see cref="HistoryBytes"/> counts the bytes of the reverse patches only.</summary>
public sealed record HistoryKindDiagnostics(
	long HistoryBytes, int DeltaCount, int MaxChainLength, int MaxMaterializationDepth, IReadOnlyList<HistoryRecordDiagnostics> Records);

public sealed record HistoryDiagnostics(
	HistoryKindDiagnostics Entity,
	HistoryKindDiagnostics Context,
	[property: JsonPropertyName("context-term")] HistoryKindDiagnostics ContextTerm);

/// <summary>A bundle holds a record that is divergent from, or older than, the stored one. The error data carries the stored head.</summary>
public sealed class SynchronizeConflictError(string recordKind, string recordId, int currentRevision, string currentContentHash)
	: RpcDomainException($"Cannot synchronize divergent or stale {recordKind} {recordId}: current revision is {currentRevision}.")
{
	public string RecordKind { get; } = recordKind;

	public string RecordId { get; } = recordId;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;

	public override object? ErrorData => new Dictionary<string, object?>
	{
		["recordKind"] = RecordKind,
		["recordId"] = RecordId,
		["currentRevision"] = CurrentRevision,
		["currentContentHash"] = CurrentContentHash,
	};
}

/// <summary>A completion observation exists with other immutable facts.</summary>
public sealed class CompletionObservationConflictError(string observationId)
	: RpcDomainException($"Cannot synchronize completion observation {observationId}: immutable facts differ.")
{
	public override object? ErrorData => new Dictionary<string, object?> { ["observationId"] = observationId };
}

/// <summary>A bundle is not a valid canonical bundle.</summary>
public sealed class SynchronizeException(string message) : RpcDomainException(message);
