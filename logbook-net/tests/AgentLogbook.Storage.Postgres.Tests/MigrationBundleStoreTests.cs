using System.Text.Json;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.ExternalTracker;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using AgentLogbook.Storage.Postgres.ProjectSettings;
using AgentLogbook.Storage.Postgres.Synchronize;
using Arcmantle.ThemeStudio;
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
	public async Task A_migration_bundle_preserves_typed_project_settings_revision_and_updated_at()
	{
		await using var runtime = await StartAsync();
		var (projectId, _) = await FillSourceAsync(runtime);
		var saved = await ProjectSettingsStore.UpsertAsync(
			runtime,
			Source,
			Project,
			new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings
					{
						WorkspaceGid = "1100001",
						WorkspaceName = "Acme",
						BoardGid = "1200001",
						BoardName = "Engineering Roadmap",
						DefaultColumnGid = "3300002",
						DefaultColumnName = "Ready",
					},
				},
			});

		var bundle = await MigrationBundleStore.ExportAsync(runtime, Source);
		await MigrationBundleStore.ImportAsync(runtime, Target, bundle);

		var migrated = await ProjectSettingsStore.GetAsync(runtime, Target, Project);
		await Assert.That(migrated.ProjectId).IsEqualTo(projectId);
		await Assert.That(migrated.Revision).IsEqualTo(saved.Revision);
		await Assert.That(migrated.UpdatedAt).IsEqualTo(saved.UpdatedAt);
		await Assert.That(migrated.Settings.ExternalTrackers?.Asana?.BoardGid).IsEqualTo("1200001");
		await Assert.That(migrated.Settings.ExternalTrackers?.Asana?.BoardName).IsEqualTo("Engineering Roadmap");
		await Assert.That(migrated.Settings.ExternalTrackers?.Asana?.DefaultColumnGid).IsEqualTo("3300002");
		await Assert.That(migrated.Settings.ExternalTrackers?.Asana?.DefaultColumnName).IsEqualTo("Ready");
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
		// A record with no history steps is valid: older versions are not available.
		ProjectBundle.Validate(missingBaseline, projectId);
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

	[Test]
	public async Task Copy_adds_one_project_into_a_tenant_with_existing_projects_and_instructions_and_copies_instructions_only_when_included()
	{
		await using var runtime = await StartAsync();
		var (projectId, issueId) = await FillSourceAsync(runtime);
		var sourceInstructions = SomeInstructions();
		var sourceExport = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = sourceInstructions };
		var sourceCountsBefore = await MigrationBundleStore.CountAsync(runtime, Source);

		// Target already has another project and pre-existing personal instructions (as created by `tenant add`).
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Target, "ExistingTargetProject");
		await EntityStore.CreateAsync(runtime, Target, "ExistingTargetProject", Actor, new CreateEntityRequest { Kind = "issue", Title = "Existing target issue" });
		var existingTargetCounts = await MigrationBundleStore.CountAsync(runtime, Target);

		// Copy without instructions.
		var projectBundle = ProjectBundle.Select(sourceExport, projectId, includeInstructions: false);
		var copiedCounts = await MigrationBundleStore.CopyAsync(runtime, Target, projectBundle, "owner-a");

		await Assert.That(copiedCounts).IsEqualTo(MigrationRecordCounts.Of(projectBundle));
		await Assert.That(copiedCounts.InstructionOverrides).IsEqualTo(0);
		await Assert.That((await MigrationBundleStore.ExportAsync(runtime, Target, "owner-a")).Instructions.Count).IsEqualTo(0);

		// Both the existing target project and the copied project are present in target.
		var targetExport = await MigrationBundleStore.ExportAsync(runtime, Target, "owner-a");
		await Assert.That(targetExport.Chains.Entities.Any(chain => chain.Head.Title == "Existing target issue")).IsTrue();
		await Assert.That(targetExport.Chains.Entities.Any(chain => chain.Head.Id == issueId)).IsTrue();
		await Assert.That(targetExport.Chains.Entities.Any(chain => chain.Head.Title == "Excluded issue")).IsFalse();
		await Assert.That((await MigrationBundleStore.CountAsync(runtime, Target)).Entities).IsEqualTo(existingTargetCounts.Entities + copiedCounts.Entities);

		// Source is unchanged.
		await Assert.That(await MigrationBundleStore.CountAsync(runtime, Source)).IsEqualTo(sourceCountsBefore);

		// Refuses when the target project already exists (by ID).
		var duplicate = async () => await MigrationBundleStore.CopyAsync(runtime, Target, projectBundle, "owner-a");
		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(duplicate))!.Message).Contains("already exists");

		// Copy a second project WITH instructions into a tenant that already has instructions.
		var otherProjectId = sourceExport.Chains.Entities.Single(chain => chain.Head.Kind == "project" && chain.Head.Title == "Other").Head.Id;
		var otherBundle = ProjectBundle.Select(sourceExport, otherProjectId, includeInstructions: true);
		var otherCopiedCounts = await MigrationBundleStore.CopyAsync(runtime, Target, otherBundle, "owner-a");
		await Assert.That(otherCopiedCounts).IsEqualTo(MigrationRecordCounts.Of(otherBundle));
		await Assert.That(otherCopiedCounts.InstructionOverrides).IsEqualTo(1);
		await Assert.That(otherCopiedCounts.InstructionPersonalFragments).IsEqualTo(1);
		await Assert.That(otherCopiedCounts.InstructionHistory).IsEqualTo(2);
	}

	[Test]
	public async Task Copy_moves_a_whole_tenant_bundle_and_refuses_when_a_project_conflicts()
	{
		await using var runtime = await StartAsync();
		await FillSourceAsync(runtime);
		// Initialize target with untouched bootstrap PROJ0/EPIC0.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.InitializeAsync(runtime, Target, null);
		var targetBefore = await MigrationBundleStore.ExportAsync(runtime, Target);
		var sourceExport = await MigrationBundleStore.ExportAsync(runtime, Source);
		var withoutInstructions = sourceExport with { Instructions = MigrationInstructions.Empty };

		var copiedCounts = await MigrationBundleStore.CopyAsync(runtime, Target, withoutInstructions, "owner-a");

		await Assert.That(copiedCounts).IsEqualTo(MigrationRecordCounts.Of(LocalTenantCopy.StripRedundantBootstrap(withoutInstructions, targetBefore)));
		var targetExport = await MigrationBundleStore.ExportAsync(runtime, Target);
		await Assert.That(targetExport.Chains.Entities.Any(chain => chain.Head.Title == "Initiative")).IsTrue();
		await Assert.That(targetExport.Chains.Entities.Any(chain => chain.Head.Title == "Excluded issue")).IsTrue();

		// Copying again fails with a conflict.
		var again = async () => await MigrationBundleStore.CopyAsync(runtime, Target, withoutInstructions, "owner-a");
		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(again))!.Message).Contains("already exists");
	}

	[Test]
	public async Task Copy_with_instructions_replaces_overlapping_keys_without_stale_revisions_and_keeps_unrelated_target_instructions()
	{
		static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

		await using var runtime = await StartAsync();
		var (projectId, _) = await FillSourceAsync(runtime);
		var sourceInstructions = SomeInstructions();
		var sourceExport = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = sourceInstructions };

		// Pre-populate Target with an unrelated item_key AND overlapping item_keys at higher revisions than Source.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Target, "ExistingTargetProject");
		var targetSeed = (await MigrationBundleStore.ExportAsync(runtime, Target)) with
		{
			Instructions = new MigrationInstructions(
				[
					new("skill/review", "skill", "Target rev 3.\n", 3, Hash("Target rev 3.\n"), "1.0.0"),
					new("skill/target-only", "skill", "Target only.\n", 1, Hash("Target only.\n"), "1.0.0"),
				],
				[
					new("fragment/note", 1, "Target note 1.\n", Hash("Target note 1.\n"), false),
					new("fragment/note", 2, "Target note 2.\n", Hash("Target note 2.\n"), false),
					new("fragment/target-only", 1, "Target frag.\n", Hash("Target frag.\n"), false),
				],
				[
					new("skill/review", 1, "skill", "Default.\n", Hash("Default.\n"), "1.0.0", true),
					new("skill/review", 2, "skill", "Target rev 2.\n", Hash("Target rev 2.\n"), "1.0.0", false),
					new("skill/review", 3, "skill", "Target rev 3.\n", Hash("Target rev 3.\n"), "1.0.0", false),
					new("skill/target-only", 1, "skill", "Target only.\n", Hash("Target only.\n"), "1.0.0", false),
				]),
		};
		await MigrationBundleStore.CopyAsync(runtime, Target, new MigrationBundle(
			new CanonicalChainBundle([], [], [], [], [], [], []), [], [], [], targetSeed.Instructions), "owner-a");

		var projectBundle = ProjectBundle.Select(sourceExport, projectId, includeInstructions: true);
		var copiedCounts = await MigrationBundleStore.CopyAsync(runtime, Target, projectBundle, "owner-a");

		await Assert.That(copiedCounts).IsEqualTo(MigrationRecordCounts.Of(projectBundle));

		var targetInstructions = (await MigrationBundleStore.ExportAsync(runtime, Target, "owner-a")).Instructions;
		await Assert.That(targetInstructions.Overrides.Single(row => row.ItemKey == "skill/review").Revision).IsEqualTo(2);
		await Assert.That(targetInstructions.History.Where(row => row.ItemKey == "skill/review").Select(row => row.Revision).ToArray()).IsEquivalentTo([1, 2]);
		await Assert.That(targetInstructions.PersonalFragments.Where(row => row.ItemKey == "fragment/note").Select(row => row.Revision).ToArray()).IsEquivalentTo([1]);
		await Assert.That(targetInstructions.Overrides.Any(row => row.ItemKey == "skill/target-only")).IsTrue();
		await Assert.That(targetInstructions.History.Any(row => row.ItemKey == "skill/target-only")).IsTrue();
		await Assert.That(targetInstructions.PersonalFragments.Any(row => row.ItemKey == "fragment/target-only")).IsTrue();
	}

	[Test]
	public async Task Copy_whole_tenant_with_untouched_source_bootstrap_into_target_with_authored_PROJ0_strips_bootstrap_and_matches_counts()
	{
		await using var runtime = await StartAsync();
		// Target has authored records under PROJ0.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.InitializeAsync(runtime, Target, null);
		await EntityStore.CreateAsync(runtime, Target, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "Target PROJ0 issue" });
		var targetBefore = await MigrationBundleStore.ExportAsync(runtime, Target);

		// Source has untouched bootstrap PROJ0/EPIC0 plus another project.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.InitializeAsync(runtime, Source, null);
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, Project);
		await EntityStore.CreateAsync(runtime, Source, Project, Actor, new CreateEntityRequest { Kind = "issue", Title = "Source Portable issue" });
		var sourceExport = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = MigrationInstructions.Empty };

		var copiedCounts = await MigrationBundleStore.CopyAsync(runtime, Target, sourceExport, "owner-a");
		var expected = MigrationRecordCounts.Of(LocalTenantCopy.StripRedundantBootstrap(sourceExport, targetBefore));

		await Assert.That(copiedCounts).IsEqualTo(expected);
		var targetAfter = await MigrationBundleStore.ExportAsync(runtime, Target);
		await Assert.That(targetAfter.Chains.Entities.Any(chain => chain.Head.Title == "Target PROJ0 issue")).IsTrue();
		await Assert.That(targetAfter.Chains.Entities.Any(chain => chain.Head.Title == "Source Portable issue")).IsTrue();
	}

	[Test]
	public async Task Copy_counts_default_context_revision_entries_when_PROJ0_is_absent_from_the_bundle()
	{
		await using var runtime = await StartAsync();
		// Target has authored records under PROJ0 whose revision entries must not pollute the copied count.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.InitializeAsync(runtime, Target, null);
		await EntityStore.CreateAsync(runtime, Target, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "Target PROJ0 issue" });

		// Source has a project and a shared "default" context + term, without PROJ0 in the bundle.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, Project);
		await EntityStore.CreateAsync(runtime, Source, Project, Actor, new CreateEntityRequest { Kind = "issue", Title = "Source issue" });
		await EntityStore.UpsertContextAsync(runtime, Source, null, Actor, new UpsertContextRequest(null, "Shared Language", "Global terms.", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Source, null, Actor, new DefineContextTermRequest(null, "Order", "A request.", [], null, null, null));
		var sourceExport = (await MigrationBundleStore.ExportAsync(runtime, Source)) with { Instructions = MigrationInstructions.Empty };

		var seededProjectId = AgentLogbook.Core.Identity.StableIdentity.DeriveEntity(AgentLogbook.Core.Identity.ReferenceKind.Project, "PROJ0").StableId;
		var seededEpicId = AgentLogbook.Core.Identity.StableIdentity.DeriveEntity(AgentLogbook.Core.Identity.ReferenceKind.Epic, "EPIC0").StableId;
		var bundleWithoutProj0 = sourceExport with
		{
			Chains = sourceExport.Chains with
			{
				Entities = [.. sourceExport.Chains.Entities.Where(chain => chain.Head.Id != seededProjectId && chain.Head.Id != seededEpicId)],
			},
			Relations = [.. sourceExport.Relations.Where(relation => !(relation.FromId == seededProjectId && relation.ToId == seededEpicId && relation.Type == "contains"))],
		};

		var copiedCounts = await MigrationBundleStore.CopyAsync(runtime, Target, bundleWithoutProj0, "owner-a");

		await Assert.That(copiedCounts.Contexts).IsEqualTo(1);
		await Assert.That(copiedCounts.ContextTerms).IsEqualTo(1);
		await Assert.That(copiedCounts).IsEqualTo(MigrationRecordCounts.Of(bundleWithoutProj0));
	}

	// The local login and the cloud login have different tenant IDs and user names, so the Theme Studio owner changes on the way.
	private const string CloudUser = "cloud-subject";
	private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01];

	private static async Task<MigrationBundle> OverTheWireAsync(NpgsqlDataSource source) =>
		MigrationBundles.AssignAuthorship(JsonSerializer.Deserialize<MigrationBundle>(
			JsonSerializer.Serialize(await MigrationBundleStore.ExportTenantMigrationAsync(source, Source, Actor), RpcWire.JsonOptions), RpcWire.JsonOptions)!);

	private static string Json<T>(T value) => JsonSerializer.Serialize(value, RpcWire.JsonOptions);

	[Test]
	public async Task A_tenant_migration_moves_nested_groups_icons_members_tracker_links_and_theme_studio_items_to_the_cloud_login()
	{
		// Two databases, as for a local host and the cloud. The Theme Studio rows have one key for a whole database.
		await using var runtime = await StartAsync();
		await using var cloud = await StartAsync();
		var (projectId, _) = await FillSourceAsync(runtime);
		var initiativeId = (await CanonicalChainStore.ExportAsync(runtime, Source)).Entities.Single(chain => chain.Head.Title == "Initiative").Head.Id;

		// The child is created first, so its row is older than the row of its parent.
		var child = await ProjectGroupStore.CreateAsync(runtime, Source, new CreateProjectGroupRequest { Name = "Child" });
		var root = await ProjectGroupStore.CreateAsync(runtime, Source, new CreateProjectGroupRequest { Name = "Root" });
		var grandchild = await ProjectGroupStore.CreateAsync(runtime, Source, new CreateProjectGroupRequest { Name = "Grandchild", ParentGroupId = child.Id });
		await ProjectGroupStore.EditAsync(runtime, Source, child.Id, new EditProjectGroupRequest { ParentGroupId = root.Id });
		await ProjectGroupStore.SetCustomIconAsync(runtime, Source, root.Id, "image/png", PngBytes);
		await ProjectGroupStore.SetCustomIconAsync(runtime, Source, grandchild.Id, "image/png", PngBytes);
		await ProjectGroupStore.AssignProjectAsync(runtime, Source, grandchild.Id, Project);
		await ProjectGroupStore.AssignProjectAsync(runtime, Source, root.Id, "Other");

		await ExternalTrackerLinkStore.CreateAsync(runtime, Source, Project, new CreateExternalTrackerLinkRequest { InitiativeId = initiativeId, Provider = "asana", ParentExternalId = "1200" });
		await ExternalTrackerLinkStore.UpdatePushMetadataAsync(runtime, Source, Project, new UpdateExternalTrackerLinkPushRequest { InitiativeId = initiativeId, Provider = "asana", ManagedSubtaskId = "1201", LastPushHash = "abc" });

		var themes = new PostgresThemeStore(runtime);
		var sourceOwner = TenantContent.ThemeOwnerId(Source, Actor);
		await themes.EnsureSeededAsync(sourceOwner);
		var script = await themes.CreateCanvasScriptAsync(sourceOwner, new CanvasScriptUpsertInput("Waves", "Mine.", "export default () => {};\n"));
		var image = await themes.CreateBackgroundAsync(sourceOwner, new BackgroundAssetRecord(Guid.NewGuid(), sourceOwner, "sky.png", "", "image/png", PngBytes.Length, DateTimeOffset.UtcNow, PngBytes));
		var theme = await themes.CreateThemeAsync(sourceOwner, new ThemeUpsertInput(
			"Night", "dark", new Dictionary<string, string> { ["--accent"] = "#112233" }, "image", image.Id, script.Id, 0.5, 4, 0.9, 8,
			BackgroundImageFit: "contain", BackgroundImageCrop: new BackgroundImageCrop(0.1, 0.2, 0.5, 0.6)));
		await themes.ActivateThemeAsync(sourceOwner, theme.Id);

		// A first visit of the cloud web UI seeds rows with other IDs for the cloud login.
		var cloudOwner = TenantContent.ThemeOwnerId(Target, CloudUser);
		await new PostgresThemeStore(cloud).EnsureSeededAsync(cloudOwner);

		var bundle = await OverTheWireAsync(runtime);
		var sourceCounts = await MigrationBundleStore.CountAsync(runtime, Source, Actor);
		var counts = await MigrationBundleStore.ImportAsync(cloud, Target, bundle, CloudUser);

		await Assert.That(MigrationRecordCounts.Differences(sourceCounts, counts)).IsEmpty();
		await Assert.That((counts.ProjectGroups, counts.ProjectGroupMembers, counts.ExternalTrackerLinks, counts.BackgroundImages)).IsEqualTo<(int?, int?, int?, int?)>((3, 2, 1, 1));
		await Assert.That(counts.Themes).IsEqualTo(bundle.TenantData!.Themes.Count);
		await Assert.That(counts.CanvasScripts).IsEqualTo(bundle.TenantData.CanvasScripts.Count);

		// The cloud login reads the same groups (parents, icons, members), links and theme rows, and no seeded row is left beside them.
		var restored = (await MigrationBundleStore.ExportTenantMigrationAsync(cloud, Target, CloudUser)).TenantData!;
		await Assert.That(Json(restored)).IsEqualTo(Json(bundle.TenantData));
		var groups = restored.ProjectGroups.ToDictionary(group => group.Name);
		await Assert.That(groups["Child"].ParentGroupId).IsEqualTo(root.Id);
		await Assert.That(groups["Grandchild"].ParentGroupId).IsEqualTo(child.Id);
		await Assert.That(groups["Grandchild"].ProjectIds).IsEquivalentTo([projectId]);
		await Assert.That(restored.ProjectGroupCustomIcons.Count).IsEqualTo(2);
		await Assert.That(restored.ExternalTrackerLinks.Single().ManagedSubtaskId).IsEqualTo("1201");
		var restoredTheme = restored.Themes.Single(item => item.Id == theme.Id.ToString("D"));
		await Assert.That((restoredTheme.IsActive, restoredTheme.BackgroundImageFit)).IsEqualTo((true, "contain"));
		await Assert.That(restoredTheme.BackgroundImageCropJson).IsNotNull();
	}

	[Test]
	public async Task The_target_check_gives_the_answer_of_the_import_and_writes_nothing()
	{
		await using var runtime = await StartAsync();
		await using var cloud = await StartAsync();
		await FillSourceAsync(runtime);
		var bundle = await OverTheWireAsync(runtime);
		var themes = new PostgresThemeStore(cloud);
		string Owner(string tenant) => TenantContent.ThemeOwnerId(tenant, CloudUser);

		// The seeded records and system theme rows of a new tenant. A client cannot tell them from the three tenants below by their counts.
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.InitializeAsync(cloud, Target, null);
		await themes.EnsureSeededAsync(Owner(Target));
		await themes.CreateThemeAsync(Owner("themed-tenant"), new ThemeUpsertInput("Night", "dark", [], "none", null, null, 0.5, 4, 0.9, 8));
		await themes.CreateCanvasScriptAsync(Owner("scripted-tenant"), new CanvasScriptUpsertInput("Waves", "Mine.", "export default () => {};\n"));
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(cloud, "project-tenant", "Restored");
		await EntityStore.UpsertContextAsync(cloud, "context-tenant", null, Actor, new UpsertContextRequest(null, "Language", "Cloud terms.", null, null, null));

		foreach (var (tenant, empty) in new[] { ("themed-tenant", false), ("scripted-tenant", false), ("project-tenant", false), ("context-tenant", false), (Target, true) })
		{
			var before = await MigrationBundleStore.CountAsync(cloud, tenant, CloudUser);

			var check = await MigrationBundleStore.CheckTargetAsync(cloud, tenant, CloudUser);

			await Assert.That(check.Empty).IsEqualTo(empty);
			await Assert.That(await MigrationBundleStore.CountAsync(cloud, tenant, CloudUser)).IsEqualTo(before);
			var import = async () => await MigrationBundleStore.ImportAsync(cloud, tenant, bundle, CloudUser);
			if (empty)
			{
				await import();
				await Assert.That((await MigrationBundleStore.CheckTargetAsync(cloud, tenant, CloudUser)).Empty).IsFalse();
			}
			else
			{
				await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(import))!.Message).IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
			}
		}
	}

	[Test]
	public async Task A_tenant_migration_keeps_the_seeded_theme_rows_when_the_source_has_none_and_refuses_a_target_with_groups_or_theme_rows()
	{
		await using var runtime = await StartAsync();
		await using var cloud = await StartAsync();
		await FillSourceAsync(runtime);
		var cloudThemes = new PostgresThemeStore(cloud);
		await cloudThemes.EnsureSeededAsync(TenantContent.ThemeOwnerId(Target, CloudUser));
		await ProjectGroupStore.CreateAsync(cloud, "busy-tenant", new CreateProjectGroupRequest { Name = "Existing" });
		var paintedOwner = TenantContent.ThemeOwnerId("painted-tenant", CloudUser);
		await cloudThemes.CreateBackgroundAsync(paintedOwner, new BackgroundAssetRecord(Guid.NewGuid(), paintedOwner, "sky.png", "", "image/png", PngBytes.Length, DateTimeOffset.UtcNow, PngBytes));
		var bundle = await OverTheWireAsync(runtime);

		var counts = await MigrationBundleStore.ImportAsync(cloud, Target, bundle, CloudUser);

		await Assert.That(MigrationRecordCounts.Differences(await MigrationBundleStore.CountAsync(runtime, Source, Actor), counts)).IsEmpty();
		await Assert.That((await cloudThemes.ListThemesAsync(TenantContent.ThemeOwnerId(Target, CloudUser))).Count).IsGreaterThan(0);
		foreach (var tenant in new[] { "busy-tenant", "painted-tenant" })
		{
			var refused = async () => await MigrationBundleStore.ImportAsync(cloud, tenant, bundle, CloudUser);
			await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(refused))!.Message).IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
			await Assert.That(await CountAsync(cloud, tenant, "entities")).IsEqualTo(0);
		}
	}
}
