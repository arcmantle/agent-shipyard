using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of live orchestration runs and sub-runs.</summary>
public static class OrchestrationRpc
{
	public const string StartRunMethod = "startOrchestrationRun";
	public const string UpdateRunMethod = "updateOrchestrationRun";
	public const string FinishRunMethod = "finishOrchestrationRun";
	public const string StopRunMethod = "stopOrchestrationRun";
	public const string StartSubRunMethod = "startOrchestrationSubRun";
	public const string FinishSubRunMethod = "finishOrchestrationSubRun";
	public const string GetRunMethod = "getOrchestrationRun";
	public const string ListRunsMethod = "listOrchestrationRuns";
}

/// <summary>One child subagent execution inside an orchestration run.</summary>
public sealed record OrchestrationSubRunRecord(
	string Id,
	string Reference,
	string RunId,
	string Role,
	string? IssueId,
	string? IssueReference,
	int? Wave,
	string Status,
	string Summary,
	string StartedAt,
	string? EndedAt);

/// <summary>One tracked execution of the <c>orchestrate</c> skill for one initiative.</summary>
public sealed record OrchestrationRunRecord(
	string Id,
	string Reference,
	string InitiativeId,
	string InitiativeReference,
	string Status,
	bool Stale,
	string Phase,
	int? CurrentWave,
	string Summary,
	string? StopReason,
	string? HostLabel,
	string? WorkspaceLabel,
	string StartedBy,
	string StartedAt,
	string LastActivityAt,
	string? EndedAt,
	string? EndedBy,
	string? StoppedBy,
	IReadOnlyList<OrchestrationSubRunRecord> SubRuns);

public sealed record StartOrchestrationRunRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Phase { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? CurrentWave { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Summary { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? HostLabel { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? WorkspaceLabel { get; init; }

	public bool Force { get; init; }
}

public sealed record UpdateOrchestrationRunRequest
{
	public string? RunId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Phase { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? CurrentWave { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Summary { get; init; }
}

public sealed record FinishOrchestrationRunRequest
{
	public string? RunId { get; init; }

	public string? Status { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Summary { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? StopReason { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? EndedBy { get; init; }
}

public sealed record StopOrchestrationRunRequest
{
	public string? RunId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Status { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? StopReason { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? EndedBy { get; init; }

	public bool Idempotent { get; init; }
}

public sealed record StartOrchestrationSubRunRequest
{
	public string? RunId { get; init; }

	public string? Role { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? IssueId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Wave { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Summary { get; init; }
}

public sealed record FinishOrchestrationSubRunRequest
{
	public string? RunId { get; init; }

	public string? SubRunId { get; init; }

	public string? Status { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Summary { get; init; }
}

public sealed record ListOrchestrationRunsRequest
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? Statuses { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Limit { get; init; }
}

public sealed record OrchestrationRunIdRequest(string? RunId);

/// <summary>An orchestration request that the rules or data do not allow. The message is safe to show to the caller.</summary>
public sealed class OrchestrationException(string message) : RpcDomainException(message);

/// <summary>The typed error data of an <see cref="OrchestrationConflictError"/>.</summary>
public sealed record OrchestrationConflictErrorData(
	bool OrchestrationConflict,
	string ExistingRunId,
	string ExistingRunReference,
	string ExistingStartedBy,
	string ExistingStartedAt,
	string ExistingLastActivityAt);

/// <summary>Starting an orchestration run failed because a fresh running run already exists for the initiative.</summary>
public sealed class OrchestrationConflictError(
	string message,
	string existingRunId,
	string existingRunReference,
	string existingStartedBy,
	string existingStartedAt,
	string existingLastActivityAt) : RpcDomainException(message)
{
	public string ExistingRunId { get; } = existingRunId;

	public string ExistingRunReference { get; } = existingRunReference;

	public string ExistingStartedBy { get; } = existingStartedBy;

	public string ExistingStartedAt { get; } = existingStartedAt;

	public string ExistingLastActivityAt { get; } = existingLastActivityAt;

	public override object ErrorData => new OrchestrationConflictErrorData(
		true, ExistingRunId, ExistingRunReference, ExistingStartedBy, ExistingStartedAt, ExistingLastActivityAt);
}

/// <summary>The typed error data of an <see cref="OrchestrationRunClosedError"/>.</summary>
public sealed record OrchestrationRunClosedErrorData(
	bool OrchestrationRunClosed,
	string RunId,
	string RunReference,
	string Status);

/// <summary>An update or sub-run operation targeted an orchestration run that is already closed.</summary>
public sealed class OrchestrationRunClosedError(
	string message,
	string runId,
	string runReference,
	string status) : RpcDomainException(message)
{
	public string RunId { get; } = runId;

	public string RunReference { get; } = runReference;

	public string Status { get; } = status;

	public override object ErrorData => new OrchestrationRunClosedErrorData(true, RunId, RunReference, Status);
}
