using System.Text.Json;

namespace AgentLogbook.Core.Rpc;

/// <summary>
/// Turns the <see cref="RpcErrorObject"/> of a JSON-RPC error response into an exception. The kind follows the shape of <c>data</c>,
/// in a fixed order, because several shapes share fields.
/// </summary>
public static class RpcErrorMapper
{
	private static readonly string[] EntityRevisionReasons = ["entity-not-found", "revision-out-of-range", "broken-chain"];
	private static readonly string[] ContextRevisionReasons = ["context-not-found", "term-not-found", "revision-out-of-range", "broken-chain"];

	public static RpcException Map(RpcErrorObject error)
	{
		ArgumentNullException.ThrowIfNull(error);
		var (code, message, data) = (error.Code, error.Message, error.Data);

		if (data is not { ValueKind: JsonValueKind.Object } d)
		{
			return new RpcServerException(message, code, data);
		}

		if (d.TryGetProperty("instructionFragmentError", out var fragmentFlag) && fragmentFlag.ValueKind == JsonValueKind.True && StringField(d, "reason") is { } fragmentReason)
		{
			var references = d.TryGetProperty("affectedReferences", out var list) && list.ValueKind == JsonValueKind.Array
				? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
				: [];
			return new InstructionFragmentRpcException(message, code, data, fragmentReason, references);
		}

		if (d.TryGetProperty("instructionResetAllError", out var resetAllFlag) && resetAllFlag.ValueKind == JsonValueKind.True && StringField(d, "reason") is { } resetAllReason)
		{
			return new InstructionResetAllRpcException(message, code, data, resetAllReason);
		}

		if (d.TryGetProperty("instructionWriteError", out var writeFlag) && writeFlag.ValueKind == JsonValueKind.True && StringField(d, "reason") is { } writeReason)
		{
			return new InstructionWriteRpcException(message, code, data, writeReason);
		}

		if (d.TryGetProperty("orchestrationConflict", out var conflictFlag) && conflictFlag.ValueKind == JsonValueKind.True
			&& StringField(d, "existingRunId") is { } existingRunId
			&& StringField(d, "existingRunReference") is { } existingRunReference
			&& StringField(d, "existingStartedBy") is { } existingStartedBy
			&& StringField(d, "existingStartedAt") is { } existingStartedAt
			&& StringField(d, "existingLastActivityAt") is { } existingLastActivityAt)
		{
			return new OrchestrationConflictRpcException(
				message, code, data, existingRunId, existingRunReference, existingStartedBy, existingStartedAt, existingLastActivityAt);
		}

		if (d.TryGetProperty("orchestrationRunClosed", out var closedFlag) && closedFlag.ValueKind == JsonValueKind.True
			&& StringField(d, "runId") is { } closedRunId
			&& StringField(d, "runReference") is { } closedRunReference
			&& StringField(d, "status") is { } closedStatus)
		{
			return new OrchestrationRunClosedRpcException(message, code, data, closedRunId, closedRunReference, closedStatus);
		}

		if (StringField(d, "observationId") is { } observationId)
		{
			return new CompletionObservationConflictException(message, code, data, observationId);
		}

		if (StringField(d, "recordKind") is { } recordKind && StringField(d, "recordId") is { } recordId && IsConflict(d, out var recordRevision, out var recordHash))
		{
			return new SynchronizeConflictException(message, code, data, recordKind, recordId, recordRevision, recordHash);
		}

		if (IsConflict(d, out var revision, out var hash))
		{
			if (StringField(d, "entityId") is { } entityId)
			{
				return new EntityConflictException(message, code, data, entityId, revision, hash);
			}

			if (StringField(d, "commentId") is { } commentId)
			{
				return new IssueCommentConflictException(message, code, data, commentId, revision, hash);
			}

			if (StringField(d, "entryId") is { } entryId)
			{
				return new PlanEntryConflictException(message, code, data, entryId, revision, hash);
			}
		}

		if (StringField(d, "entityId") is { } revisionEntityId && StringField(d, "reason") is { } entityReason && EntityRevisionReasons.Contains(entityReason))
		{
			return new EntityRevisionException(message, code, data, revisionEntityId, entityReason, IntField(d, "headRevision"));
		}

		if (StringField(d, "contextKey") is { } contextKey)
		{
			if (StringField(d, "reason") is { } contextReason && ContextRevisionReasons.Contains(contextReason))
			{
				return new ContextRevisionException(message, code, data, contextKey, contextReason, IntField(d, "headRevision"), StringField(d, "term"));
			}

			if (IsConflict(d, out revision, out hash))
			{
				return StringField(d, "term") is { } term
					? new ContextTermConflictException(message, code, data, contextKey, term, revision, hash)
					: new ContextConflictException(message, code, data, contextKey, revision, hash);
			}
		}

		return new RpcServerException(message, code, data);
	}

	private static bool IsConflict(JsonElement data, out int revision, out string hash)
	{
		hash = StringField(data, "currentContentHash")!;
		var current = IntField(data, "currentRevision");
		revision = current ?? 0;
		return current is not null && hash is not null;
	}

	private static string? StringField(JsonElement element, string name) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static int? IntField(JsonElement element, string name) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
			? number
			: null;
}
