using System.Text.Json;

namespace AgentLogbook.Core.Rpc;

/// <summary>
/// A JSON-RPC error response. The class is closed: its subclasses are all the error kinds that the wire contract identifies by the
/// shape of the error <c>data</c> (the wire has no tag for them); every other error is an <see cref="RpcServerException"/>. <see cref="ErrorData"/> is always the data of the response.
/// </summary>
public closed class RpcException : Exception
{
	public RpcException(string message, int code, JsonElement? data)
		: base(message)
	{
		Code = code;
		ErrorData = data;
	}

	public int Code { get; }

	/// <summary>The <c>data</c> of the error response. Null when the response has no <c>data</c> field.</summary>
	public JsonElement? ErrorData { get; }
}

/// <summary>An error response that has no known data shape. The message is the message of the response.</summary>
public sealed class RpcServerException(string message, int code, JsonElement? data) : RpcException(message, code, data);

/// <summary>A write used a stale revision of an entity.</summary>
public sealed class EntityConflictException(string message, int code, JsonElement? data, string entityId, int currentRevision, string currentContentHash)
	: RpcException(message, code, data)
{
	public string EntityId { get; } = entityId;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;
}

/// <summary>A write used a stale revision of an issue comment.</summary>
public sealed class IssueCommentConflictException(string message, int code, JsonElement? data, string commentId, int currentRevision, string currentContentHash)
	: RpcException(message, code, data)
{
	public string CommentId { get; } = commentId;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;
}

/// <summary>A write used a stale revision of a Plan entry.</summary>
public sealed class PlanEntryConflictException(string message, int code, JsonElement? data, string entryId, int currentRevision, string currentContentHash)
	: RpcException(message, code, data)
{
	public string EntryId { get; } = entryId;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;
}

/// <summary>A write used a stale revision of a context summary.</summary>
public sealed class ContextConflictException(string message, int code, JsonElement? data, string contextKey, int currentRevision, string currentContentHash)
	: RpcException(message, code, data)
{
	public string ContextKey { get; } = contextKey;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;
}

/// <summary>A write used a stale revision of a context term.</summary>
public sealed class ContextTermConflictException(string message, int code, JsonElement? data, string contextKey, string term, int currentRevision, string currentContentHash)
	: RpcException(message, code, data)
{
	public string ContextKey { get; } = contextKey;

	public string Term { get; } = term;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;
}

/// <summary>A read of an entity revision failed. <see cref="Reason"/> is <c>entity-not-found</c>, <c>revision-out-of-range</c>, or <c>broken-chain</c>.</summary>
public sealed class EntityRevisionException(string message, int code, JsonElement? data, string entityId, string reason, int? headRevision)
	: RpcException(message, code, data)
{
	public string EntityId { get; } = entityId;

	public string Reason { get; } = reason;

	public int? HeadRevision { get; } = headRevision;
}

/// <summary>
/// A read of a context revision failed. <see cref="Reason"/> is <c>context-not-found</c>, <c>term-not-found</c>,
/// <c>revision-out-of-range</c>, or <c>broken-chain</c>.
/// </summary>
public sealed class ContextRevisionException(string message, int code, JsonElement? data, string contextKey, string reason, int? headRevision, string? term)
	: RpcException(message, code, data)
{
	public string ContextKey { get; } = contextKey;

	public string Reason { get; } = reason;

	public int? HeadRevision { get; } = headRevision;

	public string? Term { get; } = term;
}

/// <summary>A completion observation was recorded with different content before.</summary>
public sealed class CompletionObservationConflictException(string message, int code, JsonElement? data, string observationId)
	: RpcException(message, code, data)
{
	public string ObservationId { get; } = observationId;
}

/// <summary>A canonical-chain import found a record that is divergent from, or older than, the stored one.</summary>
public sealed class SynchronizeConflictException(string message, int code, JsonElement? data, string recordKind, string recordId, int currentRevision, string currentContentHash)
	: RpcException(message, code, data)
{
	public string RecordKind { get; } = recordKind;

	public string RecordId { get; } = recordId;

	public int CurrentRevision { get; } = currentRevision;

	public string CurrentContentHash { get; } = currentContentHash;
}

/// <summary>
/// A save or a commit of instructions that the source rules refused. <see cref="Reason"/> is <c>revision-conflict</c> or <c>invalid-source</c>.
/// The <c>currentSource</c> field of <see cref="RpcException.ErrorData"/> holds the stored source.
/// </summary>
public sealed class InstructionWriteRpcException(string message, int code, JsonElement? data, string reason)
	: RpcException(message, code, data)
{
	public string Reason { get; } = reason;
}

/// <summary>
/// A fragment request that the rules refused. <see cref="Reason"/> is <c>invalid-source</c>, <c>revision-conflict</c>, <c>referenced</c>,
/// <c>already-exists</c> or <c>not-personal</c>. <see cref="AffectedReferences"/> lists the instructions that include the fragment.
/// </summary>
public sealed class InstructionFragmentRpcException(string message, int code, JsonElement? data, string reason, IReadOnlyList<string> affectedReferences)
	: RpcException(message, code, data)
{
	public string Reason { get; } = reason;

	public IReadOnlyList<string> AffectedReferences { get; } = affectedReferences;
}

/// <summary>
/// A Reset All that the rules refused. <see cref="Reason"/> is <c>revision-conflict</c> or <c>invalid-source</c>. The <c>currentInspection</c> field of
/// <see cref="RpcException.ErrorData"/> holds the complete set to confirm again (absent when the include rules of the defaults failed).
/// </summary>
public sealed class InstructionResetAllRpcException(string message, int code, JsonElement? data, string reason)
	: RpcException(message, code, data)
{
	public string Reason { get; } = reason;
}

/// <summary>Starting an orchestration run failed because a fresh running run already exists for the initiative.</summary>
public sealed class OrchestrationConflictRpcException(
	string message,
	int code,
	JsonElement? data,
	string existingRunId,
	string existingRunReference,
	string existingStartedBy,
	string existingStartedAt,
	string existingLastActivityAt)
	: RpcException(message, code, data)
{
	public string ExistingRunId { get; } = existingRunId;

	public string ExistingRunReference { get; } = existingRunReference;

	public string ExistingStartedBy { get; } = existingStartedBy;

	public string ExistingStartedAt { get; } = existingStartedAt;

	public string ExistingLastActivityAt { get; } = existingLastActivityAt;
}

/// <summary>An update or sub-run operation targeted an orchestration run that is already closed.</summary>
public sealed class OrchestrationRunClosedRpcException(
	string message,
	int code,
	JsonElement? data,
	string runId,
	string runReference,
	string status)
	: RpcException(message, code, data)
{
	public string RunId { get; } = runId;

	public string RunReference { get; } = runReference;

	public string Status { get; } = status;
}
