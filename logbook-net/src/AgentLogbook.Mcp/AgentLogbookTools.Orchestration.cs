using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

internal sealed partial class AgentLogbookTools
{
	public Task<CallToolResult> OrchestrationRunAsync(McpServer server, OrchestrationRunRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Orchestration run update failed.", async store => request.Action switch
		{
			"start" => await StartOrchestrationRunAsync(store, request, cancellationToken),
			"update" => await UpdateOrchestrationRunAsync(store, request, cancellationToken),
			"finish" => await FinishOrchestrationRunAsync(store, request, cancellationToken),
			"subrun_start" => await StartOrchestrationSubRunAsync(store, request, cancellationToken),
			"subrun_finish" => await FinishOrchestrationSubRunAsync(store, request, cancellationToken),
			_ => throw new ToolInputException($"Invalid orchestration_run action: {request.Action}. Expected start, update, finish, subrun_start, or subrun_finish."),
		}, cancellationToken);

	public Task<CallToolResult> OrchestrationReadAsync(McpServer server, OrchestrationReadBatchRequest request, CancellationToken cancellationToken) =>
		BatchAsync("orchestration_read", request.Requests, item => OrchestrationReadOneAsync(server, item, cancellationToken));

	private static async Task<object> StartOrchestrationRunAsync(Client.HttpStore store, OrchestrationRunRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(request.InitiativeId))
		{
			throw new ToolInputException("Invalid orchestration_run input: start requires initiativeId.");
		}

		if (request.RunId is not null || request.SubRunId is not null || request.Status is not null || request.StopReason is not null || request.EndedBy is not null || request.Role is not null || request.IssueId is not null || request.Wave is not null)
		{
			throw new ToolInputException("Invalid orchestration_run input: start accepts only initiativeId, phase, currentWave, summary, hostLabel, workspaceLabel, and force.");
		}

		ValidateOptionalPhase(request.Phase);
		ValidateOptionalPositive(request.CurrentWave, "currentWave");

		var run = await store.StartOrchestrationRunAsync(
			new StartOrchestrationRunRequest
			{
				InitiativeId = request.InitiativeId,
				Phase = request.Phase,
				CurrentWave = request.CurrentWave,
				Summary = request.Summary,
				HostLabel = request.HostLabel,
				WorkspaceLabel = request.WorkspaceLabel,
				Force = request.Force ?? false,
			},
			cancellationToken);
		return McpJson.Object(("run", run));
	}

	private static async Task<object> UpdateOrchestrationRunAsync(Client.HttpStore store, OrchestrationRunRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(request.RunId))
		{
			throw new ToolInputException("Invalid orchestration_run input: update requires runId.");
		}

		if (request.InitiativeId is not null || request.SubRunId is not null || request.Status is not null || request.StopReason is not null || request.EndedBy is not null || request.HostLabel is not null || request.WorkspaceLabel is not null || request.Force is not null || request.Role is not null || request.IssueId is not null || request.Wave is not null)
		{
			throw new ToolInputException("Invalid orchestration_run input: update accepts only runId, phase, currentWave, and summary.");
		}

		ValidateOptionalPhase(request.Phase);
		ValidateOptionalPositive(request.CurrentWave, "currentWave");

		var run = await store.UpdateOrchestrationRunAsync(
			new UpdateOrchestrationRunRequest
			{
				RunId = request.RunId,
				Phase = request.Phase,
				CurrentWave = request.CurrentWave,
				Summary = request.Summary,
			},
			cancellationToken);
		return McpJson.Object(("run", run));
	}

	private static async Task<object> FinishOrchestrationRunAsync(Client.HttpStore store, OrchestrationRunRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(request.RunId) || !OrchestrationRules.IsClosedRunStatus(request.Status))
		{
			throw new ToolInputException("Invalid orchestration_run input: finish requires runId and status (completed, blocked, stopped, or cancelled).");
		}

		if (request.InitiativeId is not null || request.SubRunId is not null || request.Phase is not null || request.CurrentWave is not null || request.HostLabel is not null || request.WorkspaceLabel is not null || request.Force is not null || request.Role is not null || request.IssueId is not null || request.Wave is not null)
		{
			throw new ToolInputException("Invalid orchestration_run input: finish accepts only runId, status, summary, stopReason, and endedBy.");
		}

		if (request.EndedBy is not null && !OrchestrationRules.IsEndedBy(request.EndedBy))
		{
			throw new ToolInputException($"Invalid orchestration_run input: endedBy must be orchestrator, stop-hook, user, or superseded, not {request.EndedBy}.");
		}

		var run = await store.FinishOrchestrationRunAsync(
			new FinishOrchestrationRunRequest
			{
				RunId = request.RunId,
				Status = request.Status,
				Summary = request.Summary,
				StopReason = request.StopReason,
				EndedBy = request.EndedBy,
			},
			cancellationToken);
		return McpJson.Object(("run", run));
	}

	private static async Task<object> StartOrchestrationSubRunAsync(Client.HttpStore store, OrchestrationRunRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(request.RunId) || !OrchestrationRules.IsSubRunRole(request.Role))
		{
			throw new ToolInputException("Invalid orchestration_run input: subrun_start requires runId and role (builder, gap-checker, or completeness-checker).");
		}

		if (request.InitiativeId is not null || request.SubRunId is not null || request.Status is not null || request.Phase is not null || request.CurrentWave is not null || request.StopReason is not null || request.EndedBy is not null || request.HostLabel is not null || request.WorkspaceLabel is not null || request.Force is not null)
		{
			throw new ToolInputException("Invalid orchestration_run input: subrun_start accepts only runId, role, issueId, wave, and summary.");
		}

		if (request.IssueId is not null && string.IsNullOrWhiteSpace(request.IssueId))
		{
			throw new ToolInputException("Invalid orchestration_run input: issueId must not be empty.");
		}

		ValidateOptionalPositive(request.Wave, "wave");

		var subRun = await store.StartOrchestrationSubRunAsync(
			new StartOrchestrationSubRunRequest
			{
				RunId = request.RunId,
				Role = request.Role,
				IssueId = request.IssueId,
				Wave = request.Wave,
				Summary = request.Summary,
			},
			cancellationToken);
		return McpJson.Object(("subRun", subRun));
	}

	private static async Task<object> FinishOrchestrationSubRunAsync(Client.HttpStore store, OrchestrationRunRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(request.RunId) || string.IsNullOrWhiteSpace(request.SubRunId) || !OrchestrationRules.IsClosedSubRunStatus(request.Status))
		{
			throw new ToolInputException("Invalid orchestration_run input: subrun_finish requires runId, subRunId, and status (completed, blocked, failed, or cancelled).");
		}

		if (request.InitiativeId is not null || request.Phase is not null || request.CurrentWave is not null || request.StopReason is not null || request.EndedBy is not null || request.HostLabel is not null || request.WorkspaceLabel is not null || request.Force is not null || request.Role is not null || request.IssueId is not null || request.Wave is not null)
		{
			throw new ToolInputException("Invalid orchestration_run input: subrun_finish accepts only runId, subRunId, status, and summary.");
		}

		var subRun = await store.FinishOrchestrationSubRunAsync(
			new FinishOrchestrationSubRunRequest
			{
				RunId = request.RunId,
				SubRunId = request.SubRunId,
				Status = request.Status,
				Summary = request.Summary,
			},
			cancellationToken);
		return McpJson.Object(("subRun", subRun));
	}

	private async Task<CallToolResult> OrchestrationReadOneAsync(McpServer server, OrchestrationReadRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Orchestration read failed.";
		try
		{
			switch (request.Action)
			{
				case "list":
				{
					if (request.RunId is not null)
					{
						throw new ToolInputException("Invalid orchestration_read input: list does not accept runId.");
					}

					if (request.InitiativeId is not null && string.IsNullOrWhiteSpace(request.InitiativeId))
					{
						throw new ToolInputException("Invalid orchestration_read input: initiativeId must not be empty.");
					}

					if (request.Statuses is { Length: > 0 } && request.Statuses.Any(status => !OrchestrationRules.IsRunStatus(status)))
					{
						throw new ToolInputException("Invalid orchestration_read input: each status must be running, blocked, completed, stopped, or cancelled.");
					}

					ValidateOptionalPositive(request.Limit, "limit");

					var scope = await ResolveScopeAsync(server, cancellationToken);
					using var lease = await OpenStoreAsync(scope, cancellationToken);
					var runs = await lease.Store.ListOrchestrationRunsAsync(
						new ListOrchestrationRunsRequest
						{
							InitiativeId = request.InitiativeId,
							Statuses = request.Statuses,
							Limit = request.Limit,
						},
						cancellationToken);
					return Result(McpJson.Object(("runs", runs)), "orchestration_read", request.InitiativeId);
				}

				case "show":
				{
					if (string.IsNullOrWhiteSpace(request.RunId))
					{
						throw new ToolInputException("Invalid orchestration_read input: show requires runId.");
					}

					if (request.InitiativeId is not null || request.Statuses is not null || request.Limit is not null)
					{
						throw new ToolInputException("Invalid orchestration_read input: show accepts only action and runId.");
					}

					var scope = await ResolveScopeAsync(server, cancellationToken);
					using var lease = await OpenStoreAsync(scope, cancellationToken);
					var run = await lease.Store.GetOrchestrationRunAsync(request.RunId, cancellationToken);
					return Result(McpJson.Object(("run", run)), "orchestration_read", run.Reference);
				}

				default:
					throw new ToolInputException($"Invalid orchestration_read action: {request.Action}. Expected list or show.");
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	private static void ValidateOptionalPhase(string? phase)
	{
		if (phase is not null && !OrchestrationRules.IsPhase(phase))
		{
			throw new ToolInputException($"Invalid orchestration_run input: phase must be planning, executing, gap-check, or completeness-check, not {phase}.");
		}
	}

	private static void ValidateOptionalPositive(int? value, string field)
	{
		if (value is <= 0)
		{
			throw new ToolInputException($"Invalid orchestration input: {field} must be a positive integer.");
		}
	}
}

/// <summary>The input of <c>orchestration_run</c>: one write action on an orchestration run or sub-run.</summary>
public sealed record OrchestrationRunRequest
{
	public required string Action { get; init; }

	public string? InitiativeId { get; init; }

	public string? RunId { get; init; }

	public string? SubRunId { get; init; }

	public string? Phase { get; init; }

	public int? CurrentWave { get; init; }

	public string? Status { get; init; }

	public string? Summary { get; init; }

	public string? StopReason { get; init; }

	public string? EndedBy { get; init; }

	public string? HostLabel { get; init; }

	public string? WorkspaceLabel { get; init; }

	public bool? Force { get; init; }

	public string? Role { get; init; }

	public string? IssueId { get; init; }

	public int? Wave { get; init; }
}

/// <summary>The input of <c>orchestration_read</c>: the orchestration reads to make in one batch.</summary>
public sealed record OrchestrationReadBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. The result has one item for each, in the same order.")]
	public required List<OrchestrationReadRequest> Requests { get; init; }
}

/// <summary>One read of <c>orchestration_read</c>: list runs for the project or an initiative, or show one run with its sub-runs.</summary>
public sealed record OrchestrationReadRequest
{
	public required string Action { get; init; }

	public string? InitiativeId { get; init; }

	public string[]? Statuses { get; init; }

	public int? Limit { get; init; }

	public string? RunId { get; init; }
}
