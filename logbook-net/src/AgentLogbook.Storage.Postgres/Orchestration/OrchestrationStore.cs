using System.Globalization;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Orchestration;

/// <summary>
/// Live orchestration run and sub-run storage for one tenant and resolved project.
/// Every operation runs inside a single tenant-scoped RLS transaction.
/// </summary>
public static class OrchestrationStore
{
	private const int DefaultListLimit = 50;
	private const int MaxListLimit = 200;

	public static Task<OrchestrationRunRecord> StartRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		StartOrchestrationRunRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.StartRunAsync(actorSubject, request), cancellationToken);
	}

	public static Task<OrchestrationRunRecord> UpdateRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		UpdateOrchestrationRunRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.UpdateRunAsync(request), cancellationToken);
	}

	public static Task<OrchestrationRunRecord> FinishRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		FinishOrchestrationRunRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.FinishRunAsync(request), cancellationToken);
	}

	public static Task<OrchestrationRunRecord> StopRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		StopOrchestrationRunRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.StopRunAsync(actorSubject, request), cancellationToken);
	}

	public static Task<OrchestrationSubRunRecord> StartSubRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		StartOrchestrationSubRunRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.StartSubRunAsync(request), cancellationToken);
	}

	public static Task<OrchestrationSubRunRecord> FinishSubRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		FinishOrchestrationSubRunRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.FinishSubRunAsync(request), cancellationToken);
	}

	public static Task<OrchestrationRunRecord> GetRunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string runId,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(runId);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.GetRunAsync(runId), cancellationToken);
	}

	public static Task<IReadOnlyList<OrchestrationRunRecord>> ListRunsAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		ListOrchestrationRunsRequest request,
		TimeProvider? timeProvider = null,
		TimeSpan? staleThreshold = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, staleThreshold, session => session.ListRunsAsync(request), cancellationToken);
	}

	private static Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		TimeProvider? timeProvider,
		TimeSpan? staleThreshold,
		Func<Session, Task<T>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		var clock = timeProvider ?? TimeProvider.System;
		var threshold = staleThreshold ?? OrchestrationRules.ResolveStaleThreshold();
		return TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			async (connection, transaction) =>
			{
				var workspace = new TenantWorkspace(connection, transaction, tenantId, cancellationToken);
				var projectId = await workspace.ResolveCurrentProjectIdAsync(projectIdentity);
				return await work(new Session(connection, transaction, tenantId, projectId, clock, threshold, cancellationToken));
			},
			cancellationToken);
	}

	private sealed class EntityLookupRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string Kind { get; init; } = "";
	}

	private sealed class RunRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string InitiativeId { get; init; } = "";
		public string InitiativeReference { get; init; } = "";
		public string Status { get; init; } = "";
		public string Phase { get; init; } = "";
		public int? CurrentWave { get; init; }
		public string Summary { get; init; } = "";
		public string? StopReason { get; init; }
		public string? HostLabel { get; init; }
		public string? WorkspaceLabel { get; init; }
		public string StartedBy { get; init; } = "";
		public string StartedAt { get; init; } = "";
		public string LastActivityAt { get; init; } = "";
		public string? EndedAt { get; init; }
		public string? EndedBy { get; init; }
		public string? StoppedBy { get; init; }

		public OrchestrationRunRecord ToWire(DateTimeOffset now, TimeSpan threshold, IReadOnlyList<OrchestrationSubRunRecord> subRuns) => new(
			Id,
			Reference,
			InitiativeId,
			InitiativeReference,
			Status,
			OrchestrationRules.IsStale(Status, LastActivityAt, now, threshold),
			Phase,
			CurrentWave,
			Summary,
			StopReason,
			HostLabel,
			WorkspaceLabel,
			StartedBy,
			StartedAt,
			LastActivityAt,
			EndedAt,
			EndedBy,
			StoppedBy,
			subRuns);
	}

	private sealed class SubRunRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string RunId { get; init; } = "";
		public string Role { get; init; } = "";
		public string? IssueId { get; init; }
		public string? IssueReference { get; init; }
		public int? Wave { get; init; }
		public string Status { get; init; } = "";
		public string Summary { get; init; } = "";
		public string StartedAt { get; init; } = "";
		public string? EndedAt { get; init; }

		public OrchestrationSubRunRecord ToWire() => new(
			Id, Reference, RunId, Role, IssueId, IssueReference, Wave, Status, Summary, StartedAt, EndedAt);
	}

	private sealed class Session(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		string projectId,
		TimeProvider clock,
		TimeSpan staleThreshold,
		CancellationToken cancellationToken)
	{
		private const string RunColumns = """
			runs.id::text AS Id,
			runs.reference AS Reference,
			runs.initiative_id::text AS InitiativeId,
			init.reference AS InitiativeReference,
			runs.status AS Status,
			runs.phase AS Phase,
			runs.current_wave AS CurrentWave,
			runs.summary AS Summary,
			runs.stop_reason AS StopReason,
			runs.host_label AS HostLabel,
			runs.workspace_label AS WorkspaceLabel,
			runs.started_by AS StartedBy,
			runs.started_at AS StartedAt,
			runs.last_activity_at AS LastActivityAt,
			runs.ended_at AS EndedAt,
			runs.ended_by AS EndedBy,
			runs.stopped_by AS StoppedBy
			""";

		private const string SubRunColumns = """
			sub.id::text AS Id,
			sub.reference AS Reference,
			sub.run_id::text AS RunId,
			sub.role AS Role,
			sub.issue_id::text AS IssueId,
			issue.reference AS IssueReference,
			sub.wave AS Wave,
			sub.status AS Status,
			sub.summary AS Summary,
			sub.started_at AS StartedAt,
			sub.ended_at AS EndedAt
			""";

		public async Task<OrchestrationRunRecord> StartRunAsync(string actorSubject, StartOrchestrationRunRequest request)
		{
			if (string.IsNullOrWhiteSpace(request.InitiativeId))
			{
				throw new OrchestrationException("InitiativeId is required.");
			}

			var phase = string.IsNullOrWhiteSpace(request.Phase) ? "planning" : request.Phase.Trim();
			if (!OrchestrationRules.IsPhase(phase))
			{
				throw new OrchestrationException($"Invalid orchestration phase: {phase}");
			}

			if (request.CurrentWave is <= 0)
			{
				throw new OrchestrationException("CurrentWave must be a positive integer.");
			}

			var initiative = await ResolveEntityAsync(request.InitiativeId.Trim(), "initiative");
			await Execute("SELECT pg_advisory_xact_lock(hashtext(@tenantId), hashtext(@initiativeId))", new { tenantId, initiativeId = initiative.Id });

			var now = clock.GetUtcNow();
			var nowText = FormatTimestamp(now);

			var active = await FindActiveRunAsync(initiative.Id);
			if (active is not null)
			{
				var isStale = OrchestrationRules.IsStale(active.Status, active.LastActivityAt, now, staleThreshold);
				if (isStale)
				{
					await SupersedeRunAsync(active.Id, OrchestrationRules.StaleSupersessionReason, stoppedBy: null, nowText);
				}
				else if (request.Force)
				{
					await SupersedeRunAsync(active.Id, OrchestrationRules.ForcedSupersessionReason, stoppedBy: actorSubject, nowText);
				}
				else
				{
					throw new OrchestrationConflictError(
						$"An orchestration run is already active for {initiative.Reference}: {active.Reference} (started by {active.StartedBy} at {active.StartedAt}, last activity {active.LastActivityAt}).",
						active.Id,
						active.Reference,
						active.StartedBy,
						active.StartedAt,
						active.LastActivityAt);
				}
			}

			var runId = Guid.NewGuid().ToString("D");
			var reference = CanonicalReference.Encode(ReferenceKind.OrchestrationRun, runId);
			var summary = request.Summary?.Trim() ?? string.Empty;
			var hostLabel = NormalizeOptionalLabel(request.HostLabel);
			var workspaceLabel = NormalizeOptionalLabel(request.WorkspaceLabel);

			await Execute(
				"""
				INSERT INTO orchestration_runs (
					tenant_id, id, reference, project_id, initiative_id, status, phase, current_wave,
					summary, host_label, workspace_label, started_by, started_at, last_activity_at)
				VALUES (
					@tenantId, @runId::uuid, @reference, @projectId::uuid, @initiativeId::uuid, 'running', @phase, @currentWave,
					@summary, @hostLabel, @workspaceLabel, @startedBy, @nowText, @nowText)
				""",
				new
				{
					tenantId,
					runId,
					reference,
					projectId,
					initiativeId = initiative.Id,
					phase,
					currentWave = request.CurrentWave,
					summary,
					hostLabel,
					workspaceLabel,
					startedBy = actorSubject,
					nowText,
				});

			return await ReadRunByIdAsync(runId, now);
		}

		public async Task<OrchestrationRunRecord> UpdateRunAsync(UpdateOrchestrationRunRequest request)
		{
			var run = await ResolveRunForUpdateAsync(request.RunId);
			RequireOpen(run);

			var phase = string.IsNullOrWhiteSpace(request.Phase) ? run.Phase : request.Phase.Trim();
			if (!OrchestrationRules.IsPhase(phase))
			{
				throw new OrchestrationException($"Invalid orchestration phase: {phase}");
			}

			if (request.CurrentWave is <= 0)
			{
				throw new OrchestrationException("CurrentWave must be a positive integer.");
			}

			var now = clock.GetUtcNow();
			var nowText = FormatTimestamp(now);
			var currentWave = request.CurrentWave ?? run.CurrentWave;
			var summary = request.Summary is null ? run.Summary : request.Summary.Trim();

			await Execute(
				"""
				UPDATE orchestration_runs
				SET phase = @phase, current_wave = @currentWave, summary = @summary, last_activity_at = @nowText
				WHERE tenant_id = @tenantId AND id = @runId::uuid
				""",
				new { tenantId, runId = run.Id, phase, currentWave, summary, nowText });

			return await ReadRunByIdAsync(run.Id, now);
		}

		public async Task<OrchestrationRunRecord> FinishRunAsync(FinishOrchestrationRunRequest request)
		{
			var run = await ResolveRunForUpdateAsync(request.RunId);
			RequireOpen(run);

			var status = request.Status?.Trim();
			if (!OrchestrationRules.IsClosedRunStatus(status))
			{
				throw new OrchestrationException($"Invalid finish status for orchestration run: {status ?? "undefined"}");
			}

			var endedBy = string.IsNullOrWhiteSpace(request.EndedBy) ? "orchestrator" : request.EndedBy.Trim();
			if (!OrchestrationRules.IsEndedBy(endedBy))
			{
				throw new OrchestrationException($"Invalid endedBy value: {endedBy}");
			}

			var now = clock.GetUtcNow();
			var nowText = FormatTimestamp(now);
			var summary = request.Summary is null ? run.Summary : request.Summary.Trim();
			var stopReason = request.StopReason is null ? run.StopReason : NormalizeOptionalLabel(request.StopReason);

			await Execute(
				"""
				UPDATE orchestration_runs
				SET status = @status, summary = @summary, stop_reason = @stopReason, last_activity_at = @nowText, ended_at = @nowText, ended_by = @endedBy
				WHERE tenant_id = @tenantId AND id = @runId::uuid
				""",
				new { tenantId, runId = run.Id, status, summary, stopReason, nowText, endedBy });

			await CancelOpenSubRunsAsync(run.Id, nowText);
			return await ReadRunByIdAsync(run.Id, now);
		}

		public async Task<OrchestrationRunRecord> StopRunAsync(string actorSubject, StopOrchestrationRunRequest request)
		{
			var run = await ResolveRunForUpdateAsync(request.RunId);
			var now = clock.GetUtcNow();
			if (!string.Equals(run.Status, "running", StringComparison.Ordinal))
			{
				if (request.Idempotent)
				{
					return await ReadRunByIdAsync(run.Id, now);
				}

				throw ClosedError(run);
			}

			var status = string.IsNullOrWhiteSpace(request.Status) ? "stopped" : request.Status.Trim();
			if (!OrchestrationRules.IsStopRunStatus(status))
			{
				throw new OrchestrationException($"Invalid stop status for orchestration run: {status}");
			}

			var endedBy = string.IsNullOrWhiteSpace(request.EndedBy) ? "user" : request.EndedBy.Trim();
			if (!OrchestrationRules.IsEndedBy(endedBy))
			{
				throw new OrchestrationException($"Invalid endedBy value: {endedBy}");
			}

			var nowText = FormatTimestamp(now);
			var stopReason = request.StopReason is null ? run.StopReason : NormalizeOptionalLabel(request.StopReason);

			await Execute(
				"""
				UPDATE orchestration_runs
				SET status = @status, stop_reason = @stopReason, ended_at = @nowText, ended_by = @endedBy, stopped_by = @stoppedBy
				WHERE tenant_id = @tenantId AND id = @runId::uuid
				""",
				new { tenantId, runId = run.Id, status, stopReason, nowText, endedBy, stoppedBy = actorSubject });

			await CancelOpenSubRunsAsync(run.Id, nowText);
			return await ReadRunByIdAsync(run.Id, now);
		}

		public async Task<OrchestrationSubRunRecord> StartSubRunAsync(StartOrchestrationSubRunRequest request)
		{
			var run = await ResolveRunForUpdateAsync(request.RunId);
			RequireOpen(run);

			var role = request.Role?.Trim();
			if (!OrchestrationRules.IsSubRunRole(role))
			{
				throw new OrchestrationException($"Invalid orchestration sub-run role: {role ?? "undefined"}");
			}

			if (request.Wave is <= 0)
			{
				throw new OrchestrationException("Wave must be a positive integer.");
			}

			EntityLookupRow? issue = null;
			if (!string.IsNullOrWhiteSpace(request.IssueId))
			{
				issue = await ResolveEntityAsync(request.IssueId.Trim(), "issue");
			}

			var now = clock.GetUtcNow();
			var nowText = FormatTimestamp(now);
			var subRunId = Guid.NewGuid().ToString("D");
			var reference = CanonicalReference.Encode(ReferenceKind.OrchestrationSubRun, subRunId);
			var summary = request.Summary?.Trim() ?? string.Empty;

			await Execute(
				"""
				INSERT INTO orchestration_sub_runs (
					tenant_id, id, reference, run_id, role, issue_id, wave, status, summary, started_at)
				VALUES (
					@tenantId, @subRunId::uuid, @reference, @runId::uuid, @role, @issueId::uuid, @wave, 'running', @summary, @nowText)
				""",
				new
				{
					tenantId,
					subRunId,
					reference,
					runId = run.Id,
					role,
					issueId = issue?.Id,
					wave = request.Wave,
					summary,
					nowText,
				});

			await TouchRunActivityAsync(run.Id, nowText);
			return (await ReadSubRunByIdAsync(subRunId)).ToWire();
		}

		public async Task<OrchestrationSubRunRecord> FinishSubRunAsync(FinishOrchestrationSubRunRequest request)
		{
			var run = await ResolveRunForUpdateAsync(request.RunId);
			RequireOpen(run);

			var status = request.Status?.Trim();
			if (!OrchestrationRules.IsClosedSubRunStatus(status))
			{
				throw new OrchestrationException($"Invalid finish status for orchestration sub-run: {status ?? "undefined"}");
			}

			var subRun = await ResolveSubRunForUpdateAsync(run.Id, request.SubRunId);
			if (!string.Equals(subRun.Status, "running", StringComparison.Ordinal))
			{
				throw new OrchestrationException($"Orchestration sub-run already closed: {subRun.Reference} ({subRun.Status}).");
			}

			var now = clock.GetUtcNow();
			var nowText = FormatTimestamp(now);
			var summary = request.Summary is null ? subRun.Summary : request.Summary.Trim();

			await Execute(
				"""
				UPDATE orchestration_sub_runs
				SET status = @status, summary = @summary, ended_at = @nowText
				WHERE tenant_id = @tenantId AND id = @subRunId::uuid
				""",
				new { tenantId, subRunId = subRun.Id, status, summary, nowText });

			await TouchRunActivityAsync(run.Id, nowText);
			return (await ReadSubRunByIdAsync(subRun.Id)).ToWire();
		}

		public async Task<OrchestrationRunRecord> GetRunAsync(string runSelector)
		{
			var run = await ResolveRunAsync(runSelector);
			var subRuns = await ReadSubRunsForRunsAsync([run.Id]);
			return run.ToWire(clock.GetUtcNow(), staleThreshold, subRuns.GetValueOrDefault(run.Id) ?? []);
		}

		public async Task<IReadOnlyList<OrchestrationRunRecord>> ListRunsAsync(ListOrchestrationRunsRequest request)
		{
			var limit = request.Limit ?? DefaultListLimit;
			if (limit is <= 0 or > MaxListLimit)
			{
				throw new OrchestrationException($"Limit must be between 1 and {MaxListLimit}.");
			}

			string? initiativeId = null;
			if (!string.IsNullOrWhiteSpace(request.InitiativeId))
			{
				initiativeId = (await ResolveEntityAsync(request.InitiativeId.Trim(), "initiative")).Id;
			}

			string[]? statuses = null;
			if (request.Statuses is { Count: > 0 })
			{
				statuses = [.. request.Statuses.Select(status => status.Trim())];
				foreach (var status in statuses)
				{
					if (!OrchestrationRules.IsRunStatus(status))
					{
						throw new OrchestrationException($"Invalid orchestration run status: {status}");
					}
				}
			}

			var runs = await Query<RunRow>(
				$"""
				SELECT {RunColumns}
				FROM orchestration_runs runs
				JOIN entities init ON init.tenant_id = runs.tenant_id AND init.id = runs.initiative_id
				WHERE runs.tenant_id = @tenantId
					AND runs.project_id = @projectId::uuid
					AND (@initiativeId::uuid IS NULL OR runs.initiative_id = @initiativeId::uuid)
					AND (@statuses::text[] IS NULL OR runs.status = ANY(@statuses::text[]))
				ORDER BY runs.started_at DESC, runs.id
				LIMIT @limit
				""",
				new { tenantId, projectId, initiativeId, statuses, limit });

			if (runs.Count == 0)
			{
				return [];
			}

			var subRunsByRun = await ReadSubRunsForRunsAsync([.. runs.Select(run => run.Id)]);
			var now = clock.GetUtcNow();
			return [.. runs.Select(run => run.ToWire(now, staleThreshold, subRunsByRun.GetValueOrDefault(run.Id) ?? []))];
		}

		private async Task<RunRow?> FindActiveRunAsync(string initiativeId)
		{
			var rows = await Query<RunRow>(
				$"""
				SELECT {RunColumns}
				FROM orchestration_runs runs
				JOIN entities init ON init.tenant_id = runs.tenant_id AND init.id = runs.initiative_id
				WHERE runs.tenant_id = @tenantId AND runs.initiative_id = @initiativeId::uuid AND runs.status = 'running'
				FOR UPDATE OF runs
				""",
				new { tenantId, initiativeId });
			return rows.Count > 0 ? rows[0] : null;
		}

		private async Task SupersedeRunAsync(string runId, string stopReason, string? stoppedBy, string nowText)
		{
			await Execute(
				"""
				UPDATE orchestration_runs
				SET status = 'stopped', stop_reason = @stopReason, ended_at = @nowText, ended_by = 'superseded', stopped_by = @stoppedBy
				WHERE tenant_id = @tenantId AND id = @runId::uuid
				""",
				new { tenantId, runId, stopReason, nowText, stoppedBy });
			await CancelOpenSubRunsAsync(runId, nowText);
		}

		private Task<int> CancelOpenSubRunsAsync(string runId, string nowText) =>
			Execute(
				"""
				UPDATE orchestration_sub_runs
				SET status = 'cancelled', ended_at = @nowText
				WHERE tenant_id = @tenantId AND run_id = @runId::uuid AND status = 'running'
				""",
				new { tenantId, runId, nowText });

		private Task<int> TouchRunActivityAsync(string runId, string nowText) =>
			Execute(
				"UPDATE orchestration_runs SET last_activity_at = @nowText WHERE tenant_id = @tenantId AND id = @runId::uuid",
				new { tenantId, runId, nowText });

		private async Task<EntityLookupRow> ResolveEntityAsync(string selector, string expectedKind)
		{
			var rows = await Query<EntityLookupRow>(
				"""
				SELECT id::text AS Id, reference AS Reference, kind AS Kind
				FROM entities
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND tombstone = false
					AND (id::text = @selector OR reference = @selector OR short_reference = @selector)
				LIMIT 1
				""",
				new { tenantId, projectId, selector });
			if (rows.Count == 0)
			{
				throw new OrchestrationException($"Entity not found: {selector}");
			}

			if (!string.Equals(rows[0].Kind, expectedKind, StringComparison.Ordinal))
			{
				throw new OrchestrationException($"Expected {expectedKind} entity, found {rows[0].Kind}: {selector}");
			}

			return rows[0];
		}

		private async Task<RunRow> ResolveRunAsync(string? selector, bool forUpdate = false)
		{
			if (string.IsNullOrWhiteSpace(selector))
			{
				throw new OrchestrationException("RunId is required.");
			}

			var trimmed = selector.Trim();
			var lockClause = forUpdate ? "\nFOR UPDATE OF runs" : string.Empty;
			var rows = await Query<RunRow>(
				$"""
				SELECT {RunColumns}
				FROM orchestration_runs runs
				JOIN entities init ON init.tenant_id = runs.tenant_id AND init.id = runs.initiative_id
				WHERE runs.tenant_id = @tenantId AND runs.project_id = @projectId::uuid
					AND (runs.id::text = @selector OR runs.reference = @selector)
				LIMIT 1{lockClause}
				""",
				new { tenantId, projectId, selector = trimmed });
			return rows.Count > 0 ? rows[0] : throw new OrchestrationException($"Orchestration run not found: {trimmed}");
		}

		private Task<RunRow> ResolveRunForUpdateAsync(string? selector) => ResolveRunAsync(selector, forUpdate: true);

		private async Task<SubRunRow> ResolveSubRunForUpdateAsync(string runId, string? selector)
		{
			if (string.IsNullOrWhiteSpace(selector))
			{
				throw new OrchestrationException("SubRunId is required.");
			}

			var trimmed = selector.Trim();
			var rows = await Query<SubRunRow>(
				$"""
				SELECT {SubRunColumns}
				FROM orchestration_sub_runs sub
				LEFT JOIN entities issue ON issue.tenant_id = sub.tenant_id AND issue.id = sub.issue_id
				WHERE sub.tenant_id = @tenantId AND sub.run_id = @runId::uuid
					AND (sub.id::text = @selector OR sub.reference = @selector)
				LIMIT 1
				FOR UPDATE OF sub
				""",
				new { tenantId, runId, selector = trimmed });
			return rows.Count > 0 ? rows[0] : throw new OrchestrationException($"Orchestration sub-run not found: {trimmed}");
		}

		private async Task<OrchestrationRunRecord> ReadRunByIdAsync(string runId, DateTimeOffset now)
		{
			var run = (await Query<RunRow>(
				$"""
				SELECT {RunColumns}
				FROM orchestration_runs runs
				JOIN entities init ON init.tenant_id = runs.tenant_id AND init.id = runs.initiative_id
				WHERE runs.tenant_id = @tenantId AND runs.id = @runId::uuid
				""",
				new { tenantId, runId })).Single();
			var subRuns = await ReadSubRunsForRunsAsync([runId]);
			return run.ToWire(now, staleThreshold, subRuns.GetValueOrDefault(runId) ?? []);
		}

		private async Task<SubRunRow> ReadSubRunByIdAsync(string subRunId) =>
			(await Query<SubRunRow>(
				$"""
				SELECT {SubRunColumns}
				FROM orchestration_sub_runs sub
				LEFT JOIN entities issue ON issue.tenant_id = sub.tenant_id AND issue.id = sub.issue_id
				WHERE sub.tenant_id = @tenantId AND sub.id = @subRunId::uuid
				""",
				new { tenantId, subRunId })).Single();

		private async Task<Dictionary<string, IReadOnlyList<OrchestrationSubRunRecord>>> ReadSubRunsForRunsAsync(string[] runIds)
		{
			var rows = await Query<SubRunRow>(
				$"""
				SELECT {SubRunColumns}
				FROM orchestration_sub_runs sub
				LEFT JOIN entities issue ON issue.tenant_id = sub.tenant_id AND issue.id = sub.issue_id
				WHERE sub.tenant_id = @tenantId AND sub.run_id = ANY(@runIds::uuid[])
				ORDER BY sub.started_at, sub.id
				""",
				new { tenantId, runIds });
			return rows
				.GroupBy(row => row.RunId, StringComparer.Ordinal)
				.ToDictionary(group => group.Key, group => (IReadOnlyList<OrchestrationSubRunRecord>)[.. group.Select(row => row.ToWire())], StringComparer.Ordinal);
		}

		private static void RequireOpen(RunRow run)
		{
			if (!string.Equals(run.Status, "running", StringComparison.Ordinal))
			{
				throw ClosedError(run);
			}
		}

		private static OrchestrationRunClosedError ClosedError(RunRow run) =>
			new($"Orchestration run already closed: {run.Reference} ({run.Status}).", run.Id, run.Reference, run.Status);

		private static string? NormalizeOptionalLabel(string? value)
		{
			var trimmed = value?.Trim();
			return string.IsNullOrEmpty(trimmed) ? null : trimmed;
		}

		private static string FormatTimestamp(DateTimeOffset value) =>
			value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

		private Task<int> Execute(string sql, object parameters) =>
			connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private async Task<IReadOnlyList<T>> Query<T>(string sql, object parameters) =>
			(await connection.QueryAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken))).AsList();
	}
}
