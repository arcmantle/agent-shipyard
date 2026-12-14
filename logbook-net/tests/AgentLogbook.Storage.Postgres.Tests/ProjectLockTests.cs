using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Workspaces;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class ProjectLockTests
{
	private const string Tenant = "tenant-locks";
	private const string Project = "busy-project";

	[Test]
	public async Task A_read_of_a_project_does_not_wait_for_a_long_transaction_of_that_project()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, Project);
		var issue = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue" });

		// A long transaction of the project (a first call that registers the project, an import) holds the advisory lock of the project until it ends.
		await using var holder = await runtime.OpenConnectionAsync();
		await using var transaction = await holder.BeginTransactionAsync();
		await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext(@tenant), hashtext(@project))", holder, transaction))
		{
			lockCommand.Parameters.AddWithValue("tenant", Tenant);
			lockCommand.Parameters.AddWithValue("project", Project);
			await lockCommand.ExecuteNonQueryAsync();
		}

		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var details = await EntityStore.GetDetailsAsync(runtime, Tenant, Project, issue.Id, timeout.Token);

		await Assert.That(details.Entity.Id).IsEqualTo(issue.Id);
		await transaction.RollbackAsync();
	}

	[Test]
	public async Task A_write_that_waits_longer_than_the_lock_timeout_fails_with_a_clear_message()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, Project);
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Owner" });
		var plan = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "plan", Title = "Plan", ParentId = initiative.Id, Body = "## Goal\n\nShip.\n\n## Context\n\nWhy." });

		// A transaction holds the row of the Plan, as a long Plan write does.
		await using var holder = await runtime.OpenConnectionAsync();
		await using var transaction = await holder.BeginTransactionAsync();
		await using (var lockCommand = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true); SELECT 1 FROM entities WHERE id = @plan::uuid FOR UPDATE", holder, transaction))
		{
			lockCommand.Parameters.AddWithValue("tenant", Tenant);
			lockCommand.Parameters.AddWithValue("plan", plan.Id);
			await lockCommand.ExecuteNonQueryAsync();
		}

		var started = DateTime.UtcNow;
		var exception = await Assert.That(async () => await EntityStore.CreatePlanEntryAsync(
			runtime, Tenant, Project, "alice", new CreatePlanEntryRequest { PlanId = plan.Id, Role = "question", Body = "Which engine?" })).Throws<EntityException>();

		await Assert.That(exception!.Message).Contains("holds a lock").And.Contains("Try again");
		await Assert.That(DateTime.UtcNow - started).IsLessThan(TimeSpan.FromSeconds(45));
		await transaction.RollbackAsync();
	}
}
