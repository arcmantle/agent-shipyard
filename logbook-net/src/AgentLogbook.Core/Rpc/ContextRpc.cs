using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the glossaries (contexts) and their terms.</summary>
public static class ContextRpc
{
	public const string ListMethod = "listContexts";
	public const string GetDetailsMethod = "getContextDetails";
	public const string GetDirectoryMethod = "getContextDirectory";
	public const string QueryDirectoryMethod = "queryContextDirectory";
	public const string UpsertMethod = "upsertContext";
	public const string DefineTermMethod = "defineContextTerm";
	public const string ForgetTermMethod = "forgetContextTerm";
	public const string MaterializeMethod = "materializeContextRevision";
	public const string MaterializeTermMethod = "materializeContextTermRevision";
	public const string RestoreMethod = "restoreContextRevision";
	public const string RestoreTermMethod = "restoreContextTermRevision";

	/// <summary>The key of the shared glossary of a tenant that has no project identity.</summary>
	public const string DefaultKey = "default";

	public const string DefaultTitle = "Shared Context";

	public const string DefaultSummary = "Shared glossary of project-specific domain terms and preferred language.";
}

/// <summary>The parameters of <see cref="ContextRpc.GetDetailsMethod"/>.</summary>
public sealed record GetContextDetailsRequest(string? ScopeRef);

/// <summary>The parameters of <see cref="ContextRpc.QueryDirectoryMethod"/>. <see cref="View"/> is <c>all</c>, <c>global</c> or <c>initiatives</c>.</summary>
public sealed record QueryContextDirectoryRequest(bool? ConflictsOnly, string? Query, string? View);

/// <summary>The parameters of <see cref="ContextRpc.UpsertMethod"/>.</summary>
public sealed record UpsertContextRequest(string? ScopeRef, string? Title, string? Summary, string? Author, int? ExpectedRevision, string? ExpectedContentHash);

/// <summary>The parameters of <see cref="ContextRpc.DefineTermMethod"/>.</summary>
public sealed record DefineContextTermRequest(
	string? ScopeRef, string? Term, string? Definition, IReadOnlyList<string>? Avoid, string? Author, int? ExpectedRevision, string? ExpectedContentHash);

/// <summary>The parameters of <see cref="ContextRpc.ForgetTermMethod"/>.</summary>
public sealed record ForgetContextTermRequest(string? ScopeRef, string? Term, string? Author, int? ExpectedRevision, string? ExpectedContentHash);

/// <summary>The parameters of <see cref="ContextRpc.MaterializeMethod"/>.</summary>
public sealed record MaterializeContextRevisionRequest(string? ScopeRef, int Revision);

/// <summary>The parameters of <see cref="ContextRpc.MaterializeTermMethod"/>.</summary>
public sealed record MaterializeContextTermRevisionRequest(string? ScopeRef, string? Term, int Revision);

/// <summary>The parameters of <see cref="ContextRpc.RestoreMethod"/>.</summary>
public sealed record RestoreContextRevisionRequest(string? ScopeRef, int Revision, string? Author, int ExpectedRevision, string? ExpectedContentHash);

/// <summary>The parameters of <see cref="ContextRpc.RestoreTermMethod"/>.</summary>
public sealed record RestoreContextTermRevisionRequest(
	string? ScopeRef, string? Term, int Revision, string? Author, int ExpectedRevision, string? ExpectedContentHash);

/// <summary>A glossary without its summary.</summary>
public sealed record ContextSummary(
	string? Id,
	string? Reference,
	string? ShortReference,
	string? CreatedBy,
	string? UpdatedBy,
	string Key,
	string ScopeKind,
	string? ScopeEntityId,
	string ScopeLabel,
	string Title,
	int Revision,
	string ContentHash,
	string? CreatedAt,
	string? UpdatedAt,
	bool Exists);

/// <summary>A glossary term without its definition.</summary>
public sealed record ContextTermSummary(
	string Id,
	string Reference,
	string ShortReference,
	string CreatedBy,
	string UpdatedBy,
	string Term,
	IReadOnlyList<string> Avoid,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

/// <summary>The result of <see cref="ContextRpc.UpsertMethod"/>.</summary>
public sealed record ContextWriteResult(ContextSummary Context);

/// <summary>The result of <see cref="ContextRpc.DefineTermMethod"/>.</summary>
public sealed record DefineContextTermAcknowledgement(ContextSummary Context, ContextTermSummary Term, bool Created);

/// <summary>The result of <see cref="ContextRpc.ForgetTermMethod"/>. The current head is set when the term exists.</summary>
public sealed record ForgetContextTermResult(ContextRecord Context, string Term, bool Removed)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? CurrentRevision { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? CurrentContentHash { get; init; }
}

/// <summary>A glossary and the number of its terms.</summary>
public sealed record ContextListItem(ContextRecord Context, int TermCount);

/// <summary>The result of <see cref="ContextRpc.ListMethod"/>.</summary>
public sealed record ContextListResult(IReadOnlyList<ContextListItem> Contexts);

/// <summary>One definition of a term in one glossary.</summary>
public sealed record ContextDirectoryTermSource(
	string ContextKey,
	string ContextTitle,
	string ScopeKind,
	string? ScopeEntityId,
	string ScopeLabel,
	string Definition,
	IReadOnlyList<string> Avoid,
	string UpdatedAt);

/// <summary>A term with every glossary that defines it.</summary>
public sealed record ContextDirectoryTerm(
	string Term,
	IReadOnlyList<ContextDirectoryTermSource> Sources,
	bool HasSharedSource,
	bool HasDuplicates,
	bool HasConflictingDefinitions);

/// <summary>The shared glossary, the glossary of each initiative, and the merged terms.</summary>
public sealed record ContextDirectory(
	ContextDetails Shared,
	IReadOnlyList<ContextDetails> Initiatives,
	IReadOnlyList<ContextDirectoryTerm> Terms,
	IReadOnlyList<string> DuplicateTerms);

/// <summary>The result of <see cref="ContextRpc.QueryDirectoryMethod"/>. A glossary that the query does not match is null.</summary>
public sealed record QueryContextDirectoryResult(
	ContextDetails? Shared,
	IReadOnlyList<ContextDetails> Initiatives,
	IReadOnlyList<ContextDirectoryTerm> Terms,
	IReadOnlyList<string> DuplicateTerms,
	string Query,
	string View,
	bool ConflictsOnly);

/// <summary>A glossary at one revision.</summary>
public sealed record MaterializedContextRevision(
	string ContextKey,
	int TargetRevision,
	int HeadRevision,
	string Title,
	string Summary,
	string Author,
	string CreatedAt,
	int? RestoredFromRevision);

/// <summary>A glossary term at one revision.</summary>
public sealed record MaterializedContextTermRevision(
	string Id,
	string ContextKey,
	string Term,
	int TargetRevision,
	int HeadRevision,
	string Definition,
	IReadOnlyList<string> Avoid,
	bool Tombstone,
	string Author,
	string CreatedAt,
	int? RestoredFromRevision);

/// <summary>A glossary write used a revision or content hash that is not the current head.</summary>
public sealed class ContextConflictError(string contextKey, int currentRevision, string currentContentHash)
	: RpcDomainException($"Stale edit for context {contextKey}: expected a matching revision/hash but current revision is {currentRevision}.")
{
	public override object? ErrorData => new Dictionary<string, object?>
	{
		["contextKey"] = contextKey,
		["currentRevision"] = currentRevision,
		["currentContentHash"] = currentContentHash,
	};
}

/// <summary>A term write used a revision or content hash that is not the current head.</summary>
public sealed class ContextTermConflictError(string contextKey, string term, int currentRevision, string currentContentHash)
	: RpcDomainException($"Stale edit for context term {term} in {contextKey}: current revision is {currentRevision}.")
{
	public override object? ErrorData => new Dictionary<string, object?>
	{
		["contextKey"] = contextKey,
		["term"] = term,
		["currentRevision"] = currentRevision,
		["currentContentHash"] = currentContentHash,
	};
}

/// <summary>A revision read of a glossary or term failed. <paramref name="reason"/> is <c>context-not-found</c>, <c>term-not-found</c>, <c>revision-out-of-range</c> or <c>broken-chain</c>.</summary>
public sealed class ContextRevisionError(string contextKey, string reason, string message, int? headRevision = null, string? term = null) : RpcDomainException(message)
{
	public override object? ErrorData
	{
		get
		{
			var data = new Dictionary<string, object?> { ["contextKey"] = contextKey, ["reason"] = reason };
			if (term is not null)
			{
				data["term"] = term;
			}

			if (headRevision is { } head)
			{
				data["headRevision"] = head;
			}

			return data;
		}
	}
}
