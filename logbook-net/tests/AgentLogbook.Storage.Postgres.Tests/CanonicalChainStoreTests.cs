using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Synchronize;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Canonical-chain export and import and history diagnostics on real PostgreSQL with the runtime role. Two tenants stand for two hosts.
/// </summary>
public class CanonicalChainStoreTests
{
	private const string Source = "chain-source";
	private const string Target = "chain-target";
	private const string Actor = "alice";

	private static async Task<NpgsqlDataSource> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static Task<EntityRecord> EditAsync(NpgsqlDataSource runtime, string tenant, EntityRecord head, string title, string body) =>
		EntityStore.UpdateAsync(runtime, tenant, null, Actor, new UpdateEntityRequest
		{
			EntityId = head.Id,
			Title = title,
			Body = body,
			ExpectedRevision = head.Revision,
			ExpectedContentHash = head.ContentHash,
		});

	private static async Task<(EntitySummary Initiative, EntitySummary Issue, EntityRecord Edited)> FillSourceAsync(NpgsqlDataSource runtime)
	{
		var initiative = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });
		var issue = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "First", Body = "First body", ParentId = initiative.Id });
		var second = await EditAsync(runtime, Source, (await EntityStore.GetDetailsAsync(runtime, Source, null, issue.Id)).Entity, "Second", "Second body");
		var third = await EditAsync(runtime, Source, second, "Third", "Third body");
		await EntityStore.CreateIssueCommentAsync(runtime, Source, null, Actor, new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A comment", ReferencedIssueIds = [issue.Id] });
		var plan = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "plan", Title = "Plan", ParentId = initiative.Id });
		await EntityStore.CreatePlanEntryAsync(runtime, Source, null, Actor, new CreatePlanEntryRequest { PlanId = plan.Id, Role = "decision", Body = "Decide.", ReferencedEntityIds = [issue.Id] });
		var context = await EntityStore.UpsertContextAsync(runtime, Source, null, Actor, new UpsertContextRequest(null, "Language", "Terms.", null, null, null));
		var term = await EntityStore.DefineContextTermAsync(runtime, Source, null, Actor, new DefineContextTermRequest(null, "Order", "Initial.", ["Sale"], null, null, null));
		await EntityStore.DefineContextTermAsync(
			runtime, Source, null, Actor, new DefineContextTermRequest(null, "Order", "Current.", ["Sale"], null, term.Term.Revision, term.Term.ContentHash));
		await EntityStore.UpdateStatusAsync(
			runtime, Source, null, Actor, issue.Id, "done",
			System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("""{"state":"unknown","capturedAt":"2026-09-23T13:00:00.000Z","diagnostics":[{"code":"workspace-observation-failed","message":"No repository is available."}]}"""));
		return (initiative, issue, third);
	}

	[Test]
	public async Task A_bundle_moves_every_chain_to_an_empty_tenant_and_a_second_import_changes_nothing()
	{
		await using var runtime = await StartAsync();
		var (_, issue, _) = await FillSourceAsync(runtime);
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);

		var imported = await CanonicalChainStore.ImportAsync(runtime, Target, bundle);

		await Assert.That(imported.EntitiesCreated).Contains(issue.Id);
		await Assert.That(imported.ContextsCreated).Contains("default");
		await Assert.That(imported.ContextTermsCreated).Contains("default:Order");
		await Assert.That(imported.IssueCommentsCreated.Count).IsEqualTo(1);
		await Assert.That(imported.PlanEntriesCreated.Count).IsEqualTo(1);
		await Assert.That(imported.CompletionObservationsCreated.Count).IsEqualTo(1);
		await Assert.That(imported.UsersCreated.Count).IsGreaterThanOrEqualTo(1);
		var first = await EntityStore.MaterializeAsync(runtime, Target, null, new MaterializeEntityRevisionRequest(issue.Id, 1));
		await Assert.That(first.Title).IsEqualTo("First");
		await Assert.That(first.Body).IsEqualTo("First body");
		await Assert.That(first.HeadRevision).IsEqualTo(4);
		var term = await EntityStore.MaterializeContextTermRevisionAsync(runtime, Target, null, new MaterializeContextTermRevisionRequest(null, "Order", 1));
		await Assert.That(term.Definition).IsEqualTo("Initial.");
		var details = await EntityStore.GetDetailsAsync(runtime, Target, null, issue.Id);
		await Assert.That(details.CompletionObservations.Count).IsEqualTo(1);
		await Assert.That(details.Comments!.Comments.Count).IsEqualTo(1);

		var again = await CanonicalChainStore.ImportAsync(runtime, Target, bundle);

		await Assert.That(again.EntitiesCreated).IsEmpty();
		await Assert.That(again.EntitiesAdvanced).IsEmpty();
		await Assert.That(again.CompletionObservationsCreated).IsEmpty();
		await Assert.That(again.UsersCreated).IsEmpty();
		await Assert.That(again.UsersUpdated).IsEmpty();
		var exported = await CanonicalChainStore.ExportAsync(runtime, Target);
		await Assert.That(exported.Entities.Single(chain => chain.Head.Id == issue.Id).Deltas.Count).IsEqualTo(
			bundle.Entities.Single(chain => chain.Head.Id == issue.Id).Deltas.Count);
	}

	[Test]
	public async Task An_entity_without_a_parent_keeps_the_project_that_the_bundle_names()
	{
		await using var runtime = await StartAsync();
		var project = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "project", Title = "Own project" });
		await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "epic", Title = "Epic", ParentId = project.Id });
		var initiative = await EntityStore.CreateAsync(runtime, Source, project.Id, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });
		var focus = await EntityStore.CreateAsync(runtime, Source, project.Id, Actor, new CreateEntityRequest { Kind = "issue", Title = "Focus", ParentId = initiative.Id });
		var handoff = await EntityStore.CreateAsync(runtime, Source, project.Id, Actor, new CreateEntityRequest { Kind = "handoff", Title = "Resume", Links = [new EntityLinkRequest("handsOff", focus.Id)] });
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		await Assert.That(bundle.Entities.Single(chain => chain.Head.Id == handoff.Id).Head.ProjectId).IsEqualTo(project.Id);

		await CanonicalChainStore.ImportAsync(runtime, Target, bundle);

		var imported = await CanonicalChainStore.ExportAsync(runtime, Target);
		await Assert.That(imported.Entities.Single(chain => chain.Head.Id == handoff.Id).Head.ProjectId).IsEqualTo(project.Id);
	}

	[Test]
	public async Task A_longer_chain_advances_the_stored_record_and_an_older_chain_changes_nothing()
	{
		await using var runtime = await StartAsync();
		var initiative = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });
		var issue = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "First", ParentId = initiative.Id });
		var older = await CanonicalChainStore.ExportAsync(runtime, Source);
		await CanonicalChainStore.ImportAsync(runtime, Target, older);
		var head = (await EntityStore.GetDetailsAsync(runtime, Source, null, issue.Id)).Entity;
		var second = await EditAsync(runtime, Source, head, "Second", "Body 2");
		await EditAsync(runtime, Source, second, "Third", "Body 3");
		var newer = await CanonicalChainStore.ExportAsync(runtime, Source);

		var advanced = await CanonicalChainStore.ImportAsync(runtime, Target, newer);
		var noChange = await CanonicalChainStore.ImportAsync(runtime, Target, older);

		await Assert.That(advanced.EntitiesAdvanced).IsEquivalentTo([issue.Id]);
		await Assert.That(advanced.EntitiesCreated).IsEmpty();
		await Assert.That(noChange.EntitiesAdvanced).IsEmpty();
		var stored = (await EntityStore.GetDetailsAsync(runtime, Target, null, issue.Id)).Entity;
		await Assert.That(stored.Revision).IsEqualTo(3);
		await Assert.That(stored.Title).IsEqualTo("Third");
		var revision1 = await EntityStore.MaterializeAsync(runtime, Target, null, new MaterializeEntityRevisionRequest(issue.Id, 1));
		await Assert.That(revision1.Title).IsEqualTo("First");
	}

	[Test]
	public async Task A_divergent_chain_is_refused_with_the_stored_head_and_nothing_is_imported()
	{
		await using var runtime = await StartAsync();
		var shared = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "Shared" });
		await CanonicalChainStore.ImportAsync(runtime, Target, await CanonicalChainStore.ExportAsync(runtime, Source));
		var sourceHead = (await EntityStore.GetDetailsAsync(runtime, Source, null, shared.Id)).Entity;
		await EditAsync(runtime, Source, sourceHead, "Source", "");
		await EditAsync(runtime, Target, (await EntityStore.GetDetailsAsync(runtime, Target, null, shared.Id)).Entity, "Target", "");
		var extra = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "Must not import" });
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);

		var error = await Assert.ThrowsAsync<SynchronizeConflictError>(() => CanonicalChainStore.ImportAsync(runtime, Target, bundle));

		await Assert.That(error!.RecordKind).IsEqualTo("entity");
		await Assert.That(error.RecordId).IsEqualTo(shared.Id);
		await Assert.That(error.CurrentRevision).IsEqualTo(2);
		await Assert.That((await CanonicalChainStore.ExportAsync(runtime, Target)).Entities.Any(chain => chain.Head.Id == extra.Id)).IsFalse();
	}

	[Test]
	public async Task A_bundle_with_a_broken_rule_is_refused_before_anything_is_written()
	{
		await using var runtime = await StartAsync();
		var issue = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "Issue" });
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var chain = bundle.Entities.Single(candidate => candidate.Head.Id == issue.Id);
		var orphan = bundle with { Entities = [.. bundle.Entities.Where(candidate => candidate.Head.Id != issue.Id), chain with { Head = chain.Head with { ParentId = "00000000-0000-4000-8000-000000000001" } }] };
		var wrongReference = bundle with { Entities = [.. bundle.Entities.Where(candidate => candidate.Head.Id != issue.Id), chain with { Head = chain.Head with { Reference = CanonicalReference.Encode(ReferenceKind.Issue, "00000000-0000-4000-8000-000000000002") } }] };

		var missingParent = await Assert.ThrowsAsync<SynchronizeException>(() => CanonicalChainStore.ImportAsync(runtime, Target, orphan));
		var mismatch = await Assert.ThrowsAsync<SynchronizeException>(() => CanonicalChainStore.ImportAsync(runtime, Target, wrongReference));

		await Assert.That(missingParent!.Message).StartsWith("Missing canonical parent");
		await Assert.That(mismatch!.Message).Contains("does not match");
		await Assert.That((await CanonicalChainStore.ExportAsync(runtime, Target)).Entities).IsEmpty();
	}

	[Test]
	public async Task A_tampered_delta_is_refused_as_a_divergent_chain_and_the_stored_chain_stays()
	{
		await using var runtime = await StartAsync();
		var issue = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "First" });
		await CanonicalChainStore.ImportAsync(runtime, Target, await CanonicalChainStore.ExportAsync(runtime, Source));
		var head = (await EntityStore.GetDetailsAsync(runtime, Source, null, issue.Id)).Entity;
		await EditAsync(runtime, Source, head, "Second", "");
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var chain = bundle.Entities.Single(candidate => candidate.Head.Id == issue.Id);
		var tampered = chain with { Deltas = [.. chain.Deltas.Select(delta => delta.Revision == 2 ? delta with { ReversePatch = [] } : delta)] };
		var broken = bundle with { Entities = [.. bundle.Entities.Where(candidate => candidate.Head.Id != issue.Id), tampered] };

		var error = await Assert.ThrowsAsync<SynchronizeConflictError>(() => CanonicalChainStore.ImportAsync(runtime, Target, broken));

		await Assert.That(error!.RecordId).IsEqualTo(issue.Id);
		await Assert.That((await EntityStore.GetDetailsAsync(runtime, Target, null, issue.Id)).Entity.Revision).IsEqualTo(1);
	}

	[Test]
	public async Task A_bundle_without_completion_observations_imports_and_keeps_the_stored_ones()
	{
		await using var runtime = await StartAsync();
		var (_, issue, _) = await FillSourceAsync(runtime);
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		await CanonicalChainStore.ImportAsync(runtime, Target, bundle);

		var result = await CanonicalChainStore.ImportAsync(runtime, Target, bundle with { CompletionObservations = null });

		await Assert.That(result.CompletionObservationsCreated).IsEmpty();
		await Assert.That((await EntityStore.GetDetailsAsync(runtime, Target, null, issue.Id)).CompletionObservations.Count).IsEqualTo(1);
	}

	[Test]
	public async Task A_completion_observation_with_other_facts_is_a_conflict()
	{
		await using var runtime = await StartAsync();
		await FillSourceAsync(runtime);
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		await CanonicalChainStore.ImportAsync(runtime, Target, bundle);
		var changed = bundle with { CompletionObservations = [.. bundle.CompletionObservations!.Select(observation => observation with { Branch = "other" })] };

		var error = await Assert.ThrowsAsync<CompletionObservationConflictError>(() => CanonicalChainStore.ImportAsync(runtime, Target, changed));

		await Assert.That(error!.Message).StartsWith("Cannot synchronize completion observation");
	}

	[Test]
	public async Task The_export_has_deltas_without_a_hash_member_and_the_diagnostics_measure_every_chain_without_charging_ordinary_reads()
	{
		await using var runtime = await StartAsync();
		var initial = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);
		await Assert.That(initial.Entity.MaxMaterializationDepth).IsEqualTo(0);
		await Assert.That(initial.Context.Records).IsEmpty();
		var v1 = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "History" });
		var v2 = await EditAsync(runtime, Source, (await EntityStore.GetDetailsAsync(runtime, Source, null, v1.Id)).Entity, "History", "Second");
		var v3 = await EditAsync(runtime, Source, v2, "History", "Third");
		var context = await EntityStore.UpsertContextAsync(runtime, Source, null, Actor, new UpsertContextRequest(null, "Context", "One", null, null, null));
		await EntityStore.UpsertContextAsync(
			runtime, Source, null, Actor, new UpsertContextRequest(null, "Context", "Two", null, context.Context.Revision, context.Context.ContentHash));

		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var chain = bundle.Entities.Single(candidate => candidate.Head.Id == v1.Id);
		var before = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);
		await EntityStore.GetDetailsAsync(runtime, Source, null, v1.Id);
		await EntityStore.ListHistoryAsync(runtime, Source, null, v1.Id);
		await Assert.ThrowsAsync<EntityConflictError>(() => EditAsync(runtime, Source, v2, "Stale", ""));
		var afterReads = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);

		await Assert.That(chain.Deltas.Count).IsEqualTo(3);
		await Assert.That(typeof(CanonicalDelta).GetProperties().Select(property => property.Name).Where(name => name.Contains("Hash", StringComparison.OrdinalIgnoreCase))).IsEmpty();
		await Assert.That(before.Entity.Records.Single(record => record.RecordId == v1.Id).DeltaCount).IsEqualTo(3);
		await Assert.That(before.Entity.MaxChainLength).IsEqualTo(3);
		await Assert.That(before.Context.Records.Single().RecordId).IsEqualTo("default");
		await Assert.That(before.Context.Records.Single().DeltaCount).IsEqualTo(2);
		await Assert.That(before.Entity.HistoryBytes).IsEqualTo(before.Entity.Records.Sum(record => record.HistoryBytes));
		await Assert.That(before.Entity.HistoryBytes).IsGreaterThan(0);
		await Assert.That(System.Text.Json.JsonSerializer.Serialize(afterReads)).IsEqualTo(System.Text.Json.JsonSerializer.Serialize(before));

		await EntityStore.MaterializeAsync(runtime, Source, null, new MaterializeEntityRevisionRequest(v1.Id, 1));
		await EntityStore.MaterializeContextRevisionAsync(runtime, Source, null, new MaterializeContextRevisionRequest(null, 1));
		await EntityStore.RestoreAsync(runtime, Source, null, Actor, new RestoreEntityRevisionRequest(v1.Id, 1, v3.Revision, v3.ContentHash));
		var afterHistory = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);
		await Assert.That(afterHistory.Entity.MaxMaterializationDepth).IsEqualTo(2);
		await Assert.That(afterHistory.Context.MaxMaterializationDepth).IsEqualTo(1);
		await Assert.That((await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Target)).Entity.MaxMaterializationDepth).IsEqualTo(0);
	}

	[Test]
	public async Task A_tiny_edit_of_a_large_body_stays_small_in_the_history()
	{
		await using var runtime = await StartAsync();
		var large = new string('a', 50 * 1024);
		var created = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Compact", Body = large });
		await EditAsync(runtime, Source, (await EntityStore.GetDetailsAsync(runtime, Source, null, created.Id)).Entity, "Compact", large + "!");

		var diagnostics = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);

		await Assert.That(diagnostics.Entity.Records.Single(record => record.RecordId == created.Id).HistoryBytes).IsLessThan(large.Length / 100);
	}

	[Test]
	public async Task The_depth_of_a_tenant_without_stored_history_is_forgotten()
	{
		await using var runtime = await StartAsync();
		var created = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Depth" });
		var edited = await EditAsync(runtime, Source, (await EntityStore.GetDetailsAsync(runtime, Source, null, created.Id)).Entity, "Depth", "Two");
		await EditAsync(runtime, Source, edited, "Depth", "Three");
		await EntityStore.MaterializeAsync(runtime, Source, null, new MaterializeEntityRevisionRequest(created.Id, 1));
		await Assert.That((await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source)).Entity.MaxMaterializationDepth).IsEqualTo(2);

		await TenantAdmin.DeleteAsync(runtime, Source, Source);

		await Assert.That((await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source)).Entity.MaxMaterializationDepth).IsEqualTo(0);
	}

	[Test]
	public async Task A_longer_chain_without_the_delta_of_the_stored_head_is_refused()
	{
		await using var runtime = await StartAsync();
		var issue = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "First" });
		var second = await EditAsync(runtime, Source, (await EntityStore.GetDetailsAsync(runtime, Source, null, issue.Id)).Entity, "Second", "");
		await CanonicalChainStore.ImportAsync(runtime, Target, await CanonicalChainStore.ExportAsync(runtime, Source));
		await EditAsync(runtime, Source, second, "Third", "");
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var chain = bundle.Entities.Single(candidate => candidate.Head.Id == issue.Id);
		var gap = bundle with { Entities = [.. bundle.Entities.Where(candidate => candidate.Head.Id != issue.Id), chain with { Deltas = [.. chain.Deltas.Where(delta => delta.Revision != 2)] }] };

		var error = await Assert.ThrowsAsync<SynchronizeException>(() => CanonicalChainStore.ImportAsync(runtime, Target, gap));

		await Assert.That(error!.Message).StartsWith("Broken delta chain");
	}

	[Test]
	public async Task A_write_that_fails_after_the_first_write_rolls_the_whole_import_back()
	{
		await using var runtime = await StartAsync();
		var first = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "First" });
		var second = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "issue", Title = "Second" });
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var firstChain = bundle.Entities.Single(candidate => candidate.Head.Id == first.Id);
		var secondChain = bundle.Entities.Single(candidate => candidate.Head.Id == second.Id);
		// Both chains use one delta ID, so the write of the second chain meets the primary key of the first one.
		var clash = secondChain with { Deltas = [.. secondChain.Deltas.Select(delta => delta with { Id = firstChain.Deltas[0].Id })] };
		var broken = bundle with { Entities = [.. bundle.Entities.Where(candidate => candidate.Head.Id != second.Id), clash] };

		await Assert.ThrowsAsync<PostgresException>(() => CanonicalChainStore.ImportAsync(runtime, Target, broken));

		await Assert.That((await CanonicalChainStore.ExportAsync(runtime, Target)).Entities).IsEmpty();
	}

	[Test]
	public async Task A_restore_counts_the_distance_from_the_head_that_the_caller_saw()
	{
		await using var runtime = await StartAsync();
		var created = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Restore" });
		var head = (await EntityStore.GetDetailsAsync(runtime, Source, null, created.Id)).Entity;
		for (var step = 2; step <= 4; step++)
		{
			head = await EditAsync(runtime, Source, head, "Restore", $"Body {step}");
		}

		await Assert.That((await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source)).Entity.MaxMaterializationDepth).IsEqualTo(0);
		await EntityStore.RestoreAsync(runtime, Source, null, Actor, new RestoreEntityRevisionRequest(created.Id, 1, head.Revision, head.ContentHash));

		await Assert.That((await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source)).Entity.MaxMaterializationDepth).IsEqualTo(3);
	}

	[Test]
	public async Task Term_and_glossary_reads_and_restores_record_their_depth()
	{
		await using var runtime = await StartAsync();
		var context = await EntityStore.UpsertContextAsync(runtime, Source, null, Actor, new UpsertContextRequest(null, "Context", "One", null, null, null));
		var contextTwo = await EntityStore.UpsertContextAsync(
			runtime, Source, null, Actor, new UpsertContextRequest(null, "Context", "Two", null, context.Context.Revision, context.Context.ContentHash));
		var term = await EntityStore.DefineContextTermAsync(runtime, Source, null, Actor, new DefineContextTermRequest(null, "Order", "One", null, null, null, null));
		var termTwo = await EntityStore.DefineContextTermAsync(
			runtime, Source, null, Actor, new DefineContextTermRequest(null, "Order", "Two", null, null, term.Term.Revision, term.Term.ContentHash));

		await EntityStore.MaterializeContextTermRevisionAsync(runtime, Source, null, new MaterializeContextTermRevisionRequest(null, "Order", 1));
		var afterTermRead = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);
		await Assert.That(afterTermRead.ContextTerm.MaxMaterializationDepth).IsEqualTo(1);
		await Assert.That(afterTermRead.Context.MaxMaterializationDepth).IsEqualTo(0);

		await EntityStore.RestoreContextRevisionAsync(
			runtime, Source, null, Actor, new RestoreContextRevisionRequest(null, 1, null, contextTwo.Context.Revision, contextTwo.Context.ContentHash));
		await EntityStore.RestoreContextTermRevisionAsync(
			runtime, Source, null, Actor, new RestoreContextTermRevisionRequest(null, "Order", 1, null, termTwo.Term.Revision, termTwo.Term.ContentHash));

		var after = await CanonicalChainStore.GetHistoryDiagnosticsAsync(runtime, Source);
		await Assert.That(after.Context.MaxMaterializationDepth).IsEqualTo(1);
		await Assert.That(after.ContextTerm.MaxMaterializationDepth).IsEqualTo(1);
	}

	[Test]
	public async Task An_export_holds_one_delta_per_revision_with_a_reverse_patch_and_an_unchanged_import_advances_nothing()
	{
		await using var runtime = await StartAsync();
		var created = await EntityStore.CreateAsync(runtime, Source, null, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Wire", Body = "One" });
		await EditAsync(runtime, Source, (await EntityStore.GetDetailsAsync(runtime, Source, null, created.Id)).Entity, "Wire", "Two");

		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var chain = bundle.Entities.Single(candidate => candidate.Head.Id == created.Id);
		var imported = await CanonicalChainStore.ImportAsync(runtime, Source, bundle);

		await Assert.That(chain.Deltas.Select(delta => delta.Revision)).IsEquivalentTo([1, 2]);
		await Assert.That(chain.Deltas.Single(delta => delta.Revision == 2).ReversePatch.Length).IsGreaterThan(0);
		await Assert.That(imported.EntitiesCreated).IsEmpty();
		await Assert.That(imported.EntitiesAdvanced).IsEmpty();
	}

	[Test]
	public async Task A_history_that_ends_above_revision_1_is_imported_as_it_is_with_no_invented_first_step()
	{
		await using var runtime = await StartAsync();
		var (_, issue, _) = await FillSourceAsync(runtime);
		var bundle = await CanonicalChainStore.ExportAsync(runtime, Source);
		var headRevision = bundle.Entities.Single(candidate => candidate.Head.Id == issue.Id).Head.Revision;
		static IReadOnlyList<CanonicalDelta> Cut(IReadOnlyList<CanonicalDelta> deltas) => [.. deltas.Where(delta => delta.Revision > 1)];
		var cut = bundle with
		{
			Entities = [.. bundle.Entities.Select(chain => chain with { Deltas = Cut(chain.Deltas) })],
			Contexts = [.. bundle.Contexts.Select(chain => chain with { Deltas = Cut(chain.Deltas) })],
			ContextTerms = [.. bundle.ContextTerms.Select(chain => chain with { Deltas = Cut(chain.Deltas) })],
			IssueComments = [.. bundle.IssueComments.Select(chain => chain with { Deltas = Cut(chain.Deltas) })],
			PlanEntries = [.. bundle.PlanEntries.Select(chain => chain with { Deltas = Cut(chain.Deltas) })],
		};

		await CanonicalChainStore.ImportAsync(runtime, Target, cut);
		var again = await CanonicalChainStore.ExportAsync(runtime, Target);

		var chain = again.Entities.Single(candidate => candidate.Head.Id == issue.Id);
		await Assert.That(chain.Head.Revision).IsEqualTo(headRevision);
		await Assert.That(chain.Deltas.Select(delta => delta.Revision)).IsEquivalentTo(Enumerable.Range(2, headRevision - 1));
		await Assert.That(again.Entities.Sum(candidate => candidate.Deltas.Count)).IsEqualTo(cut.Entities.Sum(candidate => candidate.Deltas.Count));
	}
}
