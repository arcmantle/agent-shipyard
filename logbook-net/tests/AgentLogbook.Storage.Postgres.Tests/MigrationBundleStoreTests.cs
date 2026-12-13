using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Synchronize;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// The migration bundle and the project restore on real PostgreSQL with the runtime role. Two tenants stand for two hosts.
/// </summary>
public class MigrationBundleStoreTests
{
	private const string Source = "bundle-source";
	private const string Target = "bundle-target";
	private const string Actor = "alice";
	private const string Project = "Portable";

	private static async Task<NpgsqlDataSource> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static async Task<(string ProjectId, string IssueId)> FillSourceAsync(NpgsqlDataSource runtime)
	{
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, Project);
		var initiative = await EntityStore.CreateAsync(runtime, Source, Project, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Initiative", Body = "One" });
		var issue = await EntityStore.CreateAsync(runtime, Source, Project, Actor, new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = initiative.Id });
		await EntityStore.UpdateAsync(
			runtime, Source, Project, Actor,
			new UpdateEntityRequest { EntityId = initiative.Id, Body = "Two", ExpectedRevision = initiative.Revision, ExpectedContentHash = initiative.ContentHash });
		await EntityStore.CreateIssueCommentAsync(runtime, Source, Project, Actor, new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A comment" });
		await EntityStore.UpsertContextAsync(runtime, Source, Project, Actor, new UpsertContextRequest(null, "Language", "Terms.", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Source, Project, Actor, new DefineContextTermRequest(null, "Order", "A request.", ["Sale"], null, null, null));
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, "Other");
		await EntityStore.CreateAsync(runtime, Source, "Other", Actor, new CreateEntityRequest { Kind = "issue", Title = "Excluded issue" });
		var projectId = (await CanonicalChainStore.ExportAsync(runtime, Source)).Entities.Single(chain => chain.Head.Id == initiative.Id).Head.ProjectId!;
		return (projectId, issue.Id);
	}

	private static async Task<long> CountAsync(NpgsqlDataSource runtime, string tenant, string table)
	{
		await using var connection = await runtime.OpenConnectionAsync();
		await using var transaction = await connection.BeginTransactionAsync();
		await connection.ExecuteAsync("SELECT set_config('app.tenant_id', @tenant, true)", new { tenant }, transaction);
		return await connection.ExecuteScalarAsync<long>($"SELECT count(*) FROM {table} WHERE tenant_id = @tenant", new { tenant }, transaction);
	}

	[Test]
	public async Task A_migration_bundle_moves_every_project_and_relation_into_an_empty_tenant_and_a_second_import_fails()
	{
		await using var runtime = await StartAsync();
		await FillSourceAsync(runtime);
		var bundle = await MigrationBundleStore.ExportAsync(runtime, Source);
		var sourceCounts = await MigrationBundleStore.CountAsync(runtime, Source);

		var counts = await MigrationBundleStore.ImportAsync(runtime, Target, bundle);
		var second = async () => await MigrationBundleStore.ImportAsync(runtime, Target, bundle);

		await Assert.That(counts).IsEqualTo(sourceCounts);
		await Assert.That(await MigrationBundleStore.CountAsync(runtime, Target)).IsEqualTo(sourceCounts);
		await Assert.That(sourceCounts.Entities).IsGreaterThanOrEqualTo(6);
		await Assert.That(bundle.Relations.Count).IsEqualTo(sourceCounts.Relations);
		var message = (await Assert.ThrowsAsync<SynchronizeException>(second))!.Message;
		await Assert.That(message).IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
		await Assert.That(await MigrationBundleStore.CountAsync(runtime, Target)).IsEqualTo(sourceCounts);
	}

	[Test]
	public async Task A_failed_import_writes_nothing()
	{
		await using var runtime = await StartAsync();
		await FillSourceAsync(runtime);
		var bundle = await MigrationBundleStore.ExportAsync(runtime, Source);
		var broken = bundle with { IssueBreakdownDrafts = [new("5f0f2a64-1c1e-4a7d-8f55-3f0a4c7a9b10", "00000000-0000-4000-8000-000000000000", "pending", "{}", "d", null, "[]", "t", "t")] };

		var failing = async () => await MigrationBundleStore.ImportAsync(runtime, Target, broken);

		await Assert.ThrowsAsync<PostgresException>(failing);
		await Assert.That(await CountAsync(runtime, Target, "entities")).IsEqualTo(0);
		await Assert.That(await CountAsync(runtime, Target, "revision_entries")).IsEqualTo(0);
	}

	[Test]
	public async Task A_bundle_with_personal_instructions_needs_an_owner()
	{
		await using var runtime = await StartAsync();
		var bundle = await MigrationBundleStore.ExportAsync(runtime, Source);
		var withInstructions = bundle with
		{
			Instructions = new MigrationInstructions([new("agent:one", "agent", "Body", 1, "hash", "1.0.0")], [], []),
		};

		var failing = async () => await MigrationBundleStore.ImportAsync(runtime, Target, withInstructions);

		var error = await Assert.ThrowsAsync<SynchronizeException>(failing);
		await Assert.That(error!.Message).IsEqualTo("Importing personal instructions requires an authenticated owner.");
	}

	private static MigrationInstructions SomeInstructions()
	{
		static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
		return new MigrationInstructions(
			[new("skill/review", "skill", "Override.\n", 2, Hash("Override.\n"), "1.0.0")],
			[new("fragment/note", 1, "Note.\n", Hash("Note.\n"), false)],
			[new("skill/review", 1, "skill", "Default.\n", Hash("Default.\n"), "1.0.0", true), new("skill/review", 2, "skill", "Override.\n", Hash("Override.\n"), "1.0.0", false)]);
	}

	[Test]
	public async Task The_personal_instructions_of_one_owner_move_with_the_bundle_and_stay_hidden_from_other_owners()
	{
		await using var runtime = await StartAsync();
		await FillSourceAsync(runtime);
		var instructions = SomeInstructions();
		var bundle = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = instructions };

		var counts = await MigrationBundleStore.ImportAsync(runtime, Target, bundle, "owner-a");

		await Assert.That(counts.InstructionOverrides).IsEqualTo(1);
		await Assert.That(counts.InstructionPersonalFragments).IsEqualTo(1);
		await Assert.That(counts.InstructionHistory).IsEqualTo(2);
		await Assert.That(await MigrationBundleStore.CountAsync(runtime, Target, "owner-a")).IsEqualTo(counts);
		await Assert.That(System.Text.Json.JsonSerializer.Serialize((await MigrationBundleStore.ExportAsync(runtime, Target, "owner-a")).Instructions)).IsEqualTo(System.Text.Json.JsonSerializer.Serialize(instructions));
		var other = await MigrationBundleStore.CountAsync(runtime, Target, "owner-b");
		await Assert.That(other.InstructionOverrides + other.InstructionPersonalFragments + other.InstructionHistory).IsEqualTo(0);
		await Assert.That((await MigrationBundleStore.ExportAsync(runtime, Target, "owner-b")).Instructions.Count).IsEqualTo(0);
		await Assert.That((await MigrationBundleStore.ExportAsync(runtime, Target)).Instructions.Count).IsEqualTo(0);
		var second = async () => await MigrationBundleStore.ImportAsync(runtime, Target, bundle, "owner-a");
		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(second))!.Message).IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
	}

	[Test]
	public async Task A_project_restore_takes_the_instructions_of_the_owner_and_verifies_their_counts()
	{
		await using var runtime = await StartAsync();
		var (projectId, _) = await FillSourceAsync(runtime);
		var instructions = SomeInstructions();
		var exported = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = instructions };
		var bundle = ProjectBundle.Select(exported, projectId, includeInstructions: true);

		var counts = await MigrationBundleStore.RestoreProjectAsync(runtime, Target, bundle, "owner-a");

		await Assert.That(counts).IsEqualTo(ProjectBundle.ExpectedCounts(bundle));
		await Assert.That(counts.InstructionHistory).IsEqualTo(2);
		await Assert.That(System.Text.Json.JsonSerializer.Serialize((await MigrationBundleStore.ExportAsync(runtime, Target, "owner-a")).Instructions)).IsEqualTo(System.Text.Json.JsonSerializer.Serialize(instructions));
		await Assert.That(ProjectBundle.Select(exported, projectId).Instructions.Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_project_restore_without_an_owner_refuses_instructions_and_writes_nothing()
	{
		await using var runtime = await StartAsync();
		var (projectId, _) = await FillSourceAsync(runtime);
		var exported = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = SomeInstructions() };
		var bundle = ProjectBundle.Select(exported, projectId, includeInstructions: true);

		var failing = async () => await MigrationBundleStore.RestoreProjectAsync(runtime, Target, bundle);

		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(failing))!.Message).IsEqualTo("Importing personal instructions requires an authenticated owner.");
		await Assert.That(await CountAsync(runtime, Target, "entities")).IsEqualTo(0);
	}

	[Test]
	public async Task A_project_restore_takes_one_project_only_and_a_second_restore_fails()
	{
		await using var runtime = await StartAsync();
		var (projectId, issueId) = await FillSourceAsync(runtime);
		var exported = await MigrationBundleStore.ExportAsync(runtime, Source);
		var bundle = ProjectBundle.Select(exported, projectId);

		var counts = await MigrationBundleStore.RestoreProjectAsync(runtime, Target, bundle);
		var again = async () => await MigrationBundleStore.RestoreProjectAsync(runtime, Target, bundle);

		await Assert.That(bundle.Chains.Entities.Any(chain => chain.Head.Title == "Excluded issue")).IsFalse();
		await Assert.That(counts).IsEqualTo(ProjectBundle.ExpectedCounts(bundle));
		var restored = await MigrationBundleStore.ExportAsync(runtime, Target);
		await Assert.That(restored.Chains.Entities.Select(chain => chain.Head.Id).Order().ToArray()).IsEquivalentTo(bundle.Chains.Entities.Select(chain => chain.Head.Id).Order().ToArray());
		await Assert.That(restored.Chains.Entities.Single(chain => chain.Head.Id == issueId).Head.ProjectId).IsEqualTo(projectId);
		var message = (await Assert.ThrowsAsync<SynchronizeException>(again))!.Message;
		await Assert.That(message).IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
	}

	[Test]
	public async Task A_project_bundle_that_breaks_a_rule_is_refused_before_anything_is_written()
	{
		await using var runtime = await StartAsync();
		var (projectId, issueId) = await FillSourceAsync(runtime);
		var exported = await MigrationBundleStore.ExportAsync(runtime, Source);
		var bundle = ProjectBundle.Select(exported, projectId);
		var issueChain = bundle.Chains.Entities.Single(chain => chain.Head.Id == issueId);
		var initiativeChain = bundle.Chains.Entities.Single(chain => chain.Head.Kind == "initiative");

		MigrationBundle WithEntity(CanonicalEntityChain replaced) =>
			bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(chain => chain.Head.Id == replaced.Head.Id ? replaced : chain)] } };

		var tamperedHash = WithEntity(issueChain with { Head = issueChain.Head with { Title = "Changed" } });
		var gap = WithEntity(initiativeChain with { Deltas = [.. initiativeChain.Deltas.Where(delta => delta.Revision != 2)] });
		var missingBaseline = WithEntity(issueChain with { Deltas = [] });
		var relation = bundle.Relations[0] with { Type = "blocks" };
		var badRelation = bundle with { Relations = [relation, .. bundle.Relations.Skip(1)] };
		var foreignSettings = bundle with { ProjectSettings = [new("00000000-0000-4000-8000-000000000001", "{}")] };
		var two = await Assert.ThrowsAsync<SynchronizeException>(async () => await MigrationBundleStore.RestoreProjectAsync(runtime, Target, exported));

		await Assert.That(Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(tamperedHash, projectId))!.Message).StartsWith("Archive content hash mismatch: ");
		await Assert.That(Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(gap, projectId))!.Message).StartsWith("Archive revision gap: ");
		await Assert.That(Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(missingBaseline, projectId))!.Message).StartsWith("Archive history is incomplete: ");
		await Assert.That(Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(badRelation, projectId))!.Message).StartsWith("Invalid or external project relation: ");
		await Assert.That(Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(foreignSettings, projectId))!.Message).IsEqualTo("Archive settings or drafts belong to another project.");
		await Assert.That(two!.Message).IsEqualTo("A project archive must contain exactly one project.");
		await Assert.That(await CountAsync(runtime, Target, "entities")).IsEqualTo(0);
	}

	[Test]
	public async Task A_project_restore_refuses_a_tenant_that_has_edited_records()
	{
		await using var runtime = await StartAsync();
		var (projectId, _) = await FillSourceAsync(runtime);
		var bundle = ProjectBundle.Select(await MigrationBundleStore.ExportAsync(runtime, Source), projectId);
		await EntityStore.UpsertContextAsync(runtime, Target, null, Actor, new UpsertContextRequest(null, "Language", "Existing.", null, null, null));

		var failing = async () => await MigrationBundleStore.RestoreProjectAsync(runtime, Target, bundle);

		var error = await Assert.ThrowsAsync<SynchronizeException>(failing);
		await Assert.That(error!.Message).IsEqualTo("The restore target already contains records. Restore only into an empty tenant.");
	}
}
