using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Orchestration;
using AgentLogbook.Storage.Postgres.Synchronize;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Live orchestration storage on real PostgreSQL with the runtime role: canonical references, lifecycle rules,
/// concurrency, stale supersession, tracker-only stop, closed-run rejection, RLS isolation, and export/import exclusion.
/// </summary>
public class OrchestrationStoreTests
{
	private const string TenantA = "orch-tenant-a";
	private const string TenantB = "orch-tenant-b";
	private const string Actor = "alice";
	private const string Project = "OrchestrationProject";

	private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
	{
		private DateTimeOffset current = start;

		public override DateTimeOffset GetUtcNow() => current;

		public void Advance(TimeSpan delta) => current = current.Add(delta);
	}

	private static async Task<NpgsqlDataSource> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static async Task<(EntitySummary Initiative, EntitySummary Issue)> SeedInitiativeAsync(
		NpgsqlDataSource runtime, string tenant, string project, string title = "Initiative One")
	{
		await WorkspaceInitializer.InitializeAsync(runtime, tenant, project);
		var initiative = await EntityStore.CreateAsync(runtime, tenant, project, Actor, new CreateEntityRequest { Kind = "initiative", Title = title });
		var issue = await EntityStore.CreateAsync(runtime, tenant, project, Actor, new CreateEntityRequest { Kind = "issue", Title = "Issue One", ParentId = initiative.Id });
		return (initiative, issue);
	}

	private static async Task<long> CountTableAsync(NpgsqlDataSource runtime, string tenant, string table)
	{
		await using var connection = await runtime.OpenConnectionAsync();
		await using var transaction = await connection.BeginTransactionAsync();
		await connection.ExecuteAsync("SELECT set_config('app.tenant_id', @tenant, true)", new { tenant }, transaction);
		return await connection.ExecuteScalarAsync<long>($"SELECT count(*) FROM {table} WHERE tenant_id = @tenant", new { tenant }, transaction);
	}

	[Test]
	public async Task Runs_and_sub_runs_round_trip_all_fields_with_canonical_references_and_leave_initiative_status_unchanged()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var (initiative, issue) = await SeedInitiativeAsync(runtime, TenantA, Project);
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresOrchestrationStore(runtime, clock);

		var statusBefore = (await EntityStore.GetDetailsAsync(runtime, TenantA, Project, initiative.Id)).Entity.Status;

		var started = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest
		{
			InitiativeId = initiative.Reference,
			Phase = "planning",
			CurrentWave = 1,
			Summary = "Planning wave 1",
			HostLabel = "copilot-cli",
			WorkspaceLabel = "agent-issues",
		});

		await Assert.That(started.Reference.StartsWith("ORUN_", StringComparison.Ordinal)).IsTrue();
		await Assert.That(started.InitiativeId).IsEqualTo(initiative.Id);
		await Assert.That(started.InitiativeReference).IsEqualTo(initiative.Reference);
		await Assert.That(started.Status).IsEqualTo("running");
		await Assert.That(started.Stale).IsFalse();
		await Assert.That(started.Phase).IsEqualTo("planning");
		await Assert.That(started.CurrentWave).IsEqualTo(1);
		await Assert.That(started.Summary).IsEqualTo("Planning wave 1");
		await Assert.That(started.HostLabel).IsEqualTo("copilot-cli");
		await Assert.That(started.WorkspaceLabel).IsEqualTo("agent-issues");
		await Assert.That(started.StartedBy).IsEqualTo(Actor);
		await Assert.That(started.EndedAt).IsNull();
		await Assert.That(started.EndedBy).IsNull();
		await Assert.That(started.SubRuns).IsEmpty();

		clock.Advance(TimeSpan.FromMinutes(2));
		var updated = await store.UpdateRunAsync(TenantA, Project, Actor, new UpdateOrchestrationRunRequest
		{
			RunId = started.Reference,
			Phase = "executing",
			CurrentWave = 2,
			Summary = "Executing wave 2",
		});
		await Assert.That(updated.Phase).IsEqualTo("executing");
		await Assert.That(updated.CurrentWave).IsEqualTo(2);
		await Assert.That(updated.Summary).IsEqualTo("Executing wave 2");
		await Assert.That(updated.LastActivityAt).IsNotEqualTo(started.LastActivityAt);

		var builderSub = await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest
		{
			RunId = started.Reference,
			Role = "builder",
			IssueId = issue.Reference,
			Wave = 2,
			Summary = "Implementing issue",
		});
		var gapSub = await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest
		{
			RunId = started.Id,
			Role = "gap-checker",
			IssueId = issue.Id,
			Wave = 2,
			Summary = "Checking gaps",
		});
		var completenessSub = await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest
		{
			RunId = started.Reference,
			Role = "completeness-checker",
			Summary = "Checking initiative completeness",
		});

		await Assert.That(builderSub.Reference.StartsWith("OSUB_", StringComparison.Ordinal)).IsTrue();
		await Assert.That(builderSub.IssueId).IsEqualTo(issue.Id);
		await Assert.That(builderSub.IssueReference).IsEqualTo(issue.Reference);
		await Assert.That(builderSub.Role).IsEqualTo("builder");
		await Assert.That(builderSub.Status).IsEqualTo("running");

		clock.Advance(TimeSpan.FromMinutes(3));
		var finishedBuilder = await store.FinishSubRunAsync(TenantA, Project, Actor, new FinishOrchestrationSubRunRequest
		{
			RunId = started.Reference,
			SubRunId = builderSub.Reference,
			Status = "completed",
			Summary = "Builder done",
		});
		await Assert.That(finishedBuilder.Status).IsEqualTo("completed");
		await Assert.That(finishedBuilder.EndedAt).IsNotNull();

		await store.FinishSubRunAsync(TenantA, Project, Actor, new FinishOrchestrationSubRunRequest
		{
			RunId = started.Reference,
			SubRunId = gapSub.Reference,
			Status = "failed",
			Summary = "Gap found",
		});
		await store.FinishSubRunAsync(TenantA, Project, Actor, new FinishOrchestrationSubRunRequest
		{
			RunId = started.Reference,
			SubRunId = completenessSub.Reference,
			Status = "completed",
			Summary = "All complete",
		});

		var statusDuring = (await EntityStore.GetDetailsAsync(runtime, TenantA, Project, initiative.Id)).Entity.Status;

		var finished = await store.FinishRunAsync(TenantA, Project, Actor, new FinishOrchestrationRunRequest
		{
			RunId = started.Reference,
			Status = "completed",
			Summary = "Initiative complete",
			EndedBy = "orchestrator",
		});

		var fetched = await store.GetRunAsync(TenantA, Project, started.Reference);
		var statusAfter = (await EntityStore.GetDetailsAsync(runtime, TenantA, Project, initiative.Id)).Entity.Status;

		await Assert.That(finished.Status).IsEqualTo("completed");
		await Assert.That(finished.EndedBy).IsEqualTo("orchestrator");
		await Assert.That(finished.EndedAt).IsNotNull();
		await Assert.That(fetched.SubRuns.Count).IsEqualTo(3);
		await Assert.That(statusDuring).IsEqualTo(statusBefore);
		await Assert.That(statusAfter).IsEqualTo(statusBefore);
	}

	[Test]
	public async Task Multiple_initiatives_run_concurrently_while_a_fresh_active_run_conflicts_unless_forced()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var (initA, issueA) = await SeedInitiativeAsync(runtime, TenantA, Project, "Initiative A");
		var (initB, _) = await SeedInitiativeAsync(runtime, TenantA, Project, "Initiative B");
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresOrchestrationStore(runtime, clock);

		var runA1 = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initA.Id });
		var runB1 = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initB.Id });
		await Assert.That(runA1.Status).IsEqualTo("running");
		await Assert.That(runB1.Status).IsEqualTo("running");

		var openSub = await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest
		{
			RunId = runA1.Id,
			Role = "builder",
			IssueId = issueA.Id,
		});

		var conflict = await Assert.ThrowsAsync<OrchestrationConflictError>(async () =>
			await store.StartRunAsync(TenantA, Project, "bob", new StartOrchestrationRunRequest { InitiativeId = initA.Id }));
		await Assert.That(conflict!.ExistingRunId).IsEqualTo(runA1.Id);
		await Assert.That(conflict.ExistingRunReference).IsEqualTo(runA1.Reference);
		await Assert.That(conflict.ExistingStartedBy).IsEqualTo(Actor);
		await Assert.That(conflict.ExistingStartedAt).IsEqualTo(runA1.StartedAt);

		clock.Advance(TimeSpan.FromMinutes(1));
		var runA2 = await store.StartRunAsync(TenantA, Project, "bob", new StartOrchestrationRunRequest
		{
			InitiativeId = initA.Id,
			Force = true,
		});

		var oldRun = await store.GetRunAsync(TenantA, Project, runA1.Id);
		await Assert.That(runA2.Id).IsNotEqualTo(runA1.Id);
		await Assert.That(runA2.Status).IsEqualTo("running");
		await Assert.That(oldRun.Status).IsEqualTo("stopped");
		await Assert.That(oldRun.EndedBy).IsEqualTo("superseded");
		await Assert.That(oldRun.StoppedBy).IsEqualTo("bob");
		await Assert.That(oldRun.SubRuns.Single(sub => sub.Id == openSub.Id).Status).IsEqualTo("cancelled");
		await Assert.That(oldRun.SubRuns.Single(sub => sub.Id == openSub.Id).EndedAt).IsNotNull();
	}

	[Test]
	public async Task Stale_running_run_exposes_derived_stale_flag_and_is_automatically_superseded_on_start()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var (initiative, issue) = await SeedInitiativeAsync(runtime, TenantA, Project);
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresOrchestrationStore(runtime, clock, TimeSpan.FromMinutes(45));

		var run1 = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initiative.Id });
		var sub1 = await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest
		{
			RunId = run1.Id,
			Role = "builder",
			IssueId = issue.Id,
		});

		clock.Advance(TimeSpan.FromMinutes(44));
		await Assert.That((await store.GetRunAsync(TenantA, Project, run1.Id)).Stale).IsFalse();

		clock.Advance(TimeSpan.FromMinutes(2));
		var staleRead = await store.GetRunAsync(TenantA, Project, run1.Id);
		await Assert.That(staleRead.Stale).IsTrue();

		var run2 = await store.StartRunAsync(TenantA, Project, "bob", new StartOrchestrationRunRequest { InitiativeId = initiative.Id });
		var superseded = await store.GetRunAsync(TenantA, Project, run1.Id);

		await Assert.That(run2.Id).IsNotEqualTo(run1.Id);
		await Assert.That(run2.Status).IsEqualTo("running");
		await Assert.That(run2.Stale).IsFalse();
		await Assert.That(superseded.Status).IsEqualTo("stopped");
		await Assert.That(superseded.Stale).IsFalse();
		await Assert.That(superseded.EndedBy).IsEqualTo("superseded");
		await Assert.That(superseded.StopReason).IsEqualTo(OrchestrationRules.StaleSupersessionReason);
		await Assert.That(superseded.SubRuns.Single(sub => sub.Id == sub1.Id).Status).IsEqualTo("cancelled");
	}

	[Test]
	public async Task Starting_after_blocked_creates_a_new_run_and_keeps_the_blocked_run_in_history()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var (initiative, _) = await SeedInitiativeAsync(runtime, TenantA, Project);
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresOrchestrationStore(runtime, clock);

		var run1 = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initiative.Id });
		await store.FinishRunAsync(TenantA, Project, Actor, new FinishOrchestrationRunRequest
		{
			RunId = run1.Id,
			Status = "blocked",
			Summary = "Waiting on design decision",
		});

		clock.Advance(TimeSpan.FromMinutes(5));
		var run2 = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initiative.Id });

		var history = await store.ListRunsAsync(TenantA, Project, new ListOrchestrationRunsRequest { InitiativeId = initiative.Id });
		await Assert.That(history.Count).IsEqualTo(2);
		await Assert.That(history[0].Id).IsEqualTo(run2.Id);
		await Assert.That(history[0].Status).IsEqualTo("running");
		await Assert.That(history[1].Id).IsEqualTo(run1.Id);
		await Assert.That(history[1].Status).IsEqualTo("blocked");
	}

	[Test]
	public async Task Tracker_only_stop_closes_open_sub_runs_records_stopper_and_rejects_late_updates()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var (initiative, issue) = await SeedInitiativeAsync(runtime, TenantA, Project);
		var store = new PostgresOrchestrationStore(runtime);

		var run = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initiative.Id });
		var sub = await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest
		{
			RunId = run.Id,
			Role = "builder",
			IssueId = issue.Id,
		});

		var stopped = await store.StopRunAsync(TenantA, Project, "bob", new StopOrchestrationRunRequest
		{
			RunId = run.Reference,
			Status = "stopped",
			StopReason = "Stopped from site",
			EndedBy = "user",
		});

		await Assert.That(stopped.Status).IsEqualTo("stopped");
		await Assert.That(stopped.EndedBy).IsEqualTo("user");
		await Assert.That(stopped.StoppedBy).IsEqualTo("bob");
		await Assert.That(stopped.StopReason).IsEqualTo("Stopped from site");
		await Assert.That(stopped.SubRuns.Single(item => item.Id == sub.Id).Status).IsEqualTo("cancelled");

		var updateError = await Assert.ThrowsAsync<OrchestrationRunClosedError>(async () =>
			await store.UpdateRunAsync(TenantA, Project, Actor, new UpdateOrchestrationRunRequest { RunId = run.Id, Summary = "Late update" }));
		await Assert.That(updateError!.Message).Contains("already closed");

		await Assert.ThrowsAsync<OrchestrationRunClosedError>(async () =>
			await store.FinishRunAsync(TenantA, Project, Actor, new FinishOrchestrationRunRequest { RunId = run.Id, Status = "completed" }));
		await Assert.ThrowsAsync<OrchestrationRunClosedError>(async () =>
			await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest { RunId = run.Id, Role = "gap-checker" }));
		await Assert.ThrowsAsync<OrchestrationRunClosedError>(async () =>
			await store.FinishSubRunAsync(TenantA, Project, Actor, new FinishOrchestrationSubRunRequest { RunId = run.Id, SubRunId = sub.Id, Status = "completed" }));

		// Idempotent stop-hook call must not overwrite a completed or blocked run.
		var run2 = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initiative.Id });
		await store.FinishRunAsync(TenantA, Project, Actor, new FinishOrchestrationRunRequest { RunId = run2.Id, Status = "completed" });
		var hookResult = await store.StopRunAsync(TenantA, Project, Actor, new StopOrchestrationRunRequest
		{
			RunId = run2.Id,
			Status = "stopped",
			EndedBy = "stop-hook",
			Idempotent = true,
		});
		await Assert.That(hookResult.Status).IsEqualTo("completed");
		await Assert.That(hookResult.EndedBy).IsEqualTo("orchestrator");
	}

	[Test]
	public async Task Forced_RLS_isolates_orchestration_runs_and_sub_runs_between_tenants()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantB, Project);
		var (initA, issueA) = await SeedInitiativeAsync(runtime, TenantA, Project, "Tenant A Init");
		var (initB, issueB) = await SeedInitiativeAsync(runtime, TenantB, Project, "Tenant B Init");
		var store = new PostgresOrchestrationStore(runtime);

		var runA = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initA.Id });
		await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest { RunId = runA.Id, Role = "builder", IssueId = issueA.Id });

		var runB = await store.StartRunAsync(TenantB, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initB.Id });
		await store.StartSubRunAsync(TenantB, Project, Actor, new StartOrchestrationSubRunRequest { RunId = runB.Id, Role = "builder", IssueId = issueB.Id });

		var listA = await store.ListRunsAsync(TenantA, Project, new ListOrchestrationRunsRequest());
		var listB = await store.ListRunsAsync(TenantB, Project, new ListOrchestrationRunsRequest());

		await Assert.That(listA.Select(run => run.Id)).IsEquivalentTo([runA.Id]);
		await Assert.That(listB.Select(run => run.Id)).IsEquivalentTo([runB.Id]);
		await Assert.ThrowsAsync<OrchestrationException>(async () => await store.GetRunAsync(TenantA, Project, runB.Reference));
	}

	[Test]
	public async Task Orchestration_tables_are_excluded_from_portable_export_and_import()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var (initiative, issue) = await SeedInitiativeAsync(runtime, TenantA, Project);
		var store = new PostgresOrchestrationStore(runtime);

		var run = await store.StartRunAsync(TenantA, Project, Actor, new StartOrchestrationRunRequest { InitiativeId = initiative.Id });
		await store.StartSubRunAsync(TenantA, Project, Actor, new StartOrchestrationSubRunRequest { RunId = run.Id, Role = "builder", IssueId = issue.Id });

		var bundle = await MigrationBundleStore.ExportAsync(runtime, TenantA);
		await MigrationBundleStore.ImportAsync(runtime, TenantB, bundle);

		await Assert.That(await CountTableAsync(runtime, TenantA, "orchestration_runs")).IsEqualTo(1L);
		await Assert.That(await CountTableAsync(runtime, TenantA, "orchestration_sub_runs")).IsEqualTo(1L);
		await Assert.That(await CountTableAsync(runtime, TenantB, "orchestration_runs")).IsEqualTo(0L);
		await Assert.That(await CountTableAsync(runtime, TenantB, "orchestration_sub_runs")).IsEqualTo(0L);
		await Assert.That((await EntityStore.GetDetailsAsync(runtime, TenantB, Project, initiative.Id)).Entity.Id).IsEqualTo(initiative.Id);
	}
}
