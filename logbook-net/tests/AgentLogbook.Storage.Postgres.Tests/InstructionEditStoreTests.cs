using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// The instruction edits on real PostgreSQL through <see cref="AgentLogbook.Storage.IInstructionStore"/>, with the runtime role:
/// revisions, history, the owner isolation of row-level security, the all-or-nothing commit, and the removal of unused development releases.
/// </summary>
public class InstructionEditStoreTests
{
	private const string Tenant = "tenant-edit";
	private const string Owner = "edit-owner";
	private const string Other = "other-owner";
	private const string Version = "2.0.0";
	private const string OldVersion = "1.0.0";
	private const string SkillText = "---\nname: demo\ndescription: Demo.\n---\n\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n";

	private static InstructionBundle Bundle(string version = Version, string outer = "Outer start.\n<!-- include:fragment/inner -->\nOuter end.\n") => new(version,
	[
		new InstructionItem("fragment/inner", InstructionKind.Fragment, "Inner text.\n"),
		new InstructionItem("fragment/outer", InstructionKind.Fragment, outer),
		new InstructionItem("skill/demo", InstructionKind.Skill, SkillText),
	]);

	private static async Task<(TestDatabase Database, NpgsqlDataSource Runtime, AgentLogbook.Storage.IInstructionStore Store)> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using (var migration = database.Migration())
		{
			await InstructionDefaultsStore.ImportAsync(migration, Bundle(), PostgresFixture.Roles.Owner);
		}

		var runtime = database.Runtime();
		return (database, runtime, new PostgresInstructionStore(runtime));
	}

	private static async Task<T> RefusedAsync<T>(Func<Task> action) where T : RpcDomainException
	{
		try
		{
			await action();
		}
		catch (T exception)
		{
			return exception;
		}

		throw new InvalidOperationException($"{typeof(T).Name} was expected.");
	}

	private static string Reason(RpcDomainException exception) => (string)((Dictionary<string, object?>)exception.ErrorData!)["reason"]!;

	private static InstructionSourceDocument CurrentSource(RpcDomainException exception) => (InstructionSourceDocument)((Dictionary<string, object?>)exception.ErrorData!)["currentSource"]!;

	private static SaveInstructionSourceRequest Save(string key, string body, long? revision, string? frontmatter = null) =>
		new() { Version = Version, Key = key, Body = body, Frontmatter = frontmatter, ExpectedRevision = revision };

	private static CreateInstructionFragmentRequest Create(string key, string body) => new() { Version = Version, Key = key, Body = body };

	[Test]
	public async Task A_save_stores_the_join_of_frontmatter_and_body_and_a_stale_revision_names_the_stored_source()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var saved = await store.SaveAsync(Tenant, Owner, Save("skill/demo", "\nMy text.\n", 1, "---\nname: demo\ndescription: Mine.\n---\n"));
		var stale = await RefusedAsync<InstructionWriteException>(() => store.SaveAsync(Tenant, Owner, Save("skill/demo", "Again.\n", 1)));
		var retrieved = await store.RetrieveAsync(Tenant, Owner, Version, "skill/demo");

		await Assert.That(saved.Frontmatter).IsEqualTo("---\nname: demo\ndescription: Mine.\n---\n");
		await Assert.That(saved.Body).IsEqualTo("\nMy text.\n");
		await Assert.That(saved.Source.Type).IsEqualTo("override");
		await Assert.That(saved.Source.Revision).IsEqualTo(2);
		await Assert.That(saved.Source.DefaultVersion).IsEqualTo(Version);
		await Assert.That(retrieved.Body).IsEqualTo("---\nname: demo\ndescription: Mine.\n---\n\nMy text.\n");
		await Assert.That(stale.Message).StartsWith("Instruction revision conflict: {\"key\":\"skill/demo\"");
		await Assert.That(Reason(stale)).IsEqualTo("revision-conflict");
		await Assert.That(CurrentSource(stale).Source.Revision).IsEqualTo(2);
	}

	[Test]
	public async Task A_save_that_breaks_the_include_rules_is_refused_and_changes_nothing()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var cycle = await RefusedAsync<InstructionWriteException>(() => store.SaveAsync(Tenant, Owner, Save("fragment/outer", "<!-- include:fragment/outer -->\n", 1)));
		var missingRevision = await RefusedAsync<InstructionWriteException>(() => store.SaveAsync(Tenant, Owner, Save("fragment/inner", "x", null)));
		var stored = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/outer");

		await Assert.That(cycle.Message).IsEqualTo("Instruction fragment cycle: fragment/outer -> fragment/outer");
		await Assert.That(Reason(cycle)).IsEqualTo("invalid-source");
		await Assert.That(CurrentSource(cycle).Source.Type).IsEqualTo("default");
		await Assert.That(missingRevision.Message).IsEqualTo("Invalid instruction save.");
		await Assert.That(stored.Source.Type).IsEqualTo("default");
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_overrides")).IsEqualTo(0L);
	}

	[Test]
	public async Task The_edits_and_fragments_of_one_owner_stay_invisible_to_another_owner_and_another_tenant()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "Mine.\n", 1));
		await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine only.\n"));

		var theirInner = await store.ReadSourceAsync(Tenant, Other, Version, "fragment/inner");
		var theirMine = await RefusedAsync<InstructionRpcException>(() => store.ReadSourceAsync(Tenant, Other, Version, "fragment/mine"));
		var otherTenant = await store.ReadSourceAsync("tenant-edit-other", Owner, Version, "fragment/inner");
		var theirSave = await store.SaveAsync(Tenant, Other, Save("fragment/inner", "Theirs.\n", 1));
		var mineInner = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/inner");

		await Assert.That(theirInner.Source.Type).IsEqualTo("default");
		await Assert.That(theirMine.Message).IsEqualTo("Instruction not found for release 2.0.0: fragment/mine");
		await Assert.That(otherTenant.Source.Type).IsEqualTo("default");
		await Assert.That(theirSave.Source.Revision).IsEqualTo(2);
		await Assert.That(mineInner.Body).IsEqualTo("Mine.\n");
		await Assert.That(await database.ScalarAsync<long>("SELECT count(DISTINCT user_id) FROM instruction_overrides")).IsEqualTo(2L);
	}

	[Test]
	public async Task A_personal_fragment_is_created_protected_while_referenced_removed_and_created_again_with_the_next_revision()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var created = await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine.\n"));
		var duplicate = await RefusedAsync<InstructionFragmentException>(() => store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Again.\n")));
		var badKey = await RefusedAsync<InstructionFragmentException>(() => store.CreateFragmentAsync(Tenant, Owner, Create("skill/mine", "x")));
		await store.SaveAsync(Tenant, Owner, Save("skill/demo", "---\nname: demo\ndescription: Demo.\n---\n\n<!-- include:fragment/mine -->\n", 1));
		var remove = new RemoveInstructionFragmentRequest { Version = Version, Key = "fragment/mine", ExpectedRevision = 1 };
		var referenced = await RefusedAsync<InstructionFragmentException>(() => store.RemoveFragmentAsync(Tenant, Owner, remove));
		var notPersonal = await RefusedAsync<InstructionFragmentException>(() => store.RemoveFragmentAsync(Tenant, Owner, remove with { Key = "fragment/inner" }));
		await store.SaveAsync(Tenant, Owner, Save("skill/demo", "---\nname: demo\ndescription: Demo.\n---\n\nNone.\n", 2));
		var removed = await store.RemoveFragmentAsync(Tenant, Owner, remove);
		var again = await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Back.\n"));

		await Assert.That(created.Source.Type).IsEqualTo("personal");
		await Assert.That(created.Source.Revision).IsEqualTo(1);
		await Assert.That(Reason(duplicate)).IsEqualTo("already-exists");
		await Assert.That(CurrentSource(duplicate).Body).IsEqualTo("Mine.\n");
		await Assert.That(Reason(badKey)).IsEqualTo("invalid-source");
		await Assert.That((IReadOnlyList<string>)((Dictionary<string, object?>)badKey.ErrorData!)["affectedReferences"]!).IsEmpty();
		await Assert.That(Reason(referenced)).IsEqualTo("referenced");
		await Assert.That(((IReadOnlyList<string>)((Dictionary<string, object?>)referenced.ErrorData!)["affectedReferences"]!)[0]).IsEqualTo("skill/demo");
		await Assert.That(Reason(notPersonal)).IsEqualTo("not-personal");
		await Assert.That(removed.Source.Revision).IsEqualTo(2);
		await Assert.That(again.Source.Revision).IsEqualTo(3);
	}

	[Test]
	public async Task A_commit_writes_every_change_or_none_and_works_on_the_rows_of_its_owner_only()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine only.\n"));
		static InstructionChangeRequest ChangeSave(string key, string body, long revision) => new() { Operation = "save", Key = key, Body = body, ExpectedRevision = revision };
		CommitInstructionChangesRequest Commit(params InstructionChangeRequest[] changes) => new() { Version = Version, Changes = changes };

		var refused = await RefusedAsync<InstructionWriteException>(() => store.CommitChangesAsync(Tenant, Owner, Commit(ChangeSave("fragment/inner", "Committed.\n", 1), ChangeSave("fragment/outer", "Stale.\n", 7))));
		var afterRefusal = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/inner");
		var committed = await store.CommitChangesAsync(Tenant, Owner, Commit(ChangeSave("fragment/inner", "Committed.\n", 1), ChangeSave("fragment/outer", "Plain outer.\n", 1)));
		var theirRemoval = await RefusedAsync<InstructionRpcException>(() => store.CommitChangesAsync(Tenant, Other, Commit(new InstructionChangeRequest { Operation = "remove", Key = "fragment/mine", ExpectedRevision = 1 })));
		var theirRemove = await RefusedAsync<InstructionRpcException>(() => store.RemoveFragmentAsync(Tenant, Other, new RemoveInstructionFragmentRequest { Version = Version, Key = "fragment/mine", ExpectedRevision = 1 }));
		var theirs = await store.CommitChangesAsync(Tenant, Other, Commit(ChangeSave("fragment/inner", "Theirs.\n", 1)));
		var mine = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/mine");
		var myInner = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/inner");

		await Assert.That(Reason(refused)).IsEqualTo("revision-conflict");
		await Assert.That(afterRefusal.Source.Type).IsEqualTo("default");
		await Assert.That(committed.Changes.Count).IsEqualTo(2);
		await Assert.That(committed.Changes[0].Operation).IsEqualTo("save");
		await Assert.That(committed.Changes[1].Source.Body).IsEqualTo("Plain outer.\n");
		await Assert.That(theirRemoval.Message).IsEqualTo("Instruction not found for release 2.0.0: fragment/mine");
		await Assert.That(theirRemove.Message).IsEqualTo("Instruction not found for release 2.0.0: fragment/mine");
		await Assert.That(theirs.Changes.Count).IsEqualTo(1);
		await Assert.That(mine.Source.Revision).IsEqualTo(1);
		await Assert.That(myInner.Body).IsEqualTo("Committed.\n");
	}

	[Test]
	public async Task A_commit_whose_later_write_fails_in_the_database_rolls_back_its_first_write()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine.\n"));
		// The first change is an override write that succeeds. The second change is a fragment write that the database refuses.
		await database.ExecuteAsync("ALTER TABLE instruction_personal_fragments ADD CONSTRAINT refuse_boom CHECK (body <> 'boom')");

		var failure = await Assert.ThrowsAsync<PostgresException>(async () => await store.CommitChangesAsync(Tenant, Owner, new CommitInstructionChangesRequest
		{
			Version = Version,
			Changes =
			[
				new InstructionChangeRequest { Operation = "save", Key = "fragment/inner", Body = "Committed.\n", ExpectedRevision = 1 },
				new InstructionChangeRequest { Operation = "save", Key = "fragment/mine", Body = "boom", ExpectedRevision = 1 },
			],
		}));
		var inner = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/inner");
		var mine = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/mine");
		var history = await store.ListHistoryAsync(Tenant, Owner, Version, "fragment/inner");

		await Assert.That(failure!.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);
		await Assert.That(inner.Source.Type).IsEqualTo("default");
		await Assert.That(inner.Source.Revision).IsEqualTo(1);
		await Assert.That(mine.Body).IsEqualTo("Mine.\n");
		await Assert.That(history.Revisions).IsEmpty();
	}

	[Test]
	public async Task Compare_and_dependency_inspection_follow_the_saved_sources()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.SaveAsync(Tenant, Owner, Save("fragment/outer", "My outer.\n", 1));

		var compared = await store.CompareAsync(Tenant, Owner, Version, "fragment/outer");
		var dependencies = await store.InspectDependenciesAsync(Tenant, Owner, Version, "skill/demo");
		var inner = await store.InspectDependenciesAsync(Tenant, Owner, Version, "fragment/inner");

		await Assert.That(compared.Different).IsTrue();
		await Assert.That(compared.CurrentSource.Body).IsEqualTo("My outer.\n");
		await Assert.That(compared.DefaultSource!.Body).IsEqualTo("Outer start.\n<!-- include:fragment/inner -->\nOuter end.\n");
		await Assert.That(compared.NewerDefaultVersions).IsEmpty();
		await Assert.That(dependencies.Dependencies.Count).IsEqualTo(1);
		await Assert.That(dependencies.Dependencies[0].Key).IsEqualTo("fragment/outer");
		await Assert.That(dependencies.ModifiedFragments[0]).IsEqualTo("fragment/outer");
		await Assert.That(inner.AffectedInstructions).IsEmpty();
	}

	[Test]
	public async Task The_history_lists_saved_revisions_newest_first_and_a_restore_saves_an_older_text_as_the_next_revision()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;
		var empty = await store.ListHistoryAsync(Tenant, Owner, Version, "fragment/inner");
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "First.\n", 1));
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "Second.\n", 2));

		var history = await store.ListHistoryAsync(Tenant, Owner, Version, "fragment/inner");
		var read = await store.ReadRevisionAsync(Tenant, Owner, Version, "fragment/inner", 2);
		var missing = await RefusedAsync<InstructionRpcException>(() => store.ReadRevisionAsync(Tenant, Owner, Version, "fragment/inner", 9));
		var stale = await RefusedAsync<InstructionWriteException>(() => store.RestoreRevisionAsync(Tenant, Owner, new RestoreInstructionRevisionRequest { Version = Version, Key = "fragment/inner", Revision = 2, ExpectedRevision = 2 }));
		var restored = await store.RestoreRevisionAsync(Tenant, Owner, new RestoreInstructionRevisionRequest { Version = Version, Key = "fragment/inner", Revision = 2, ExpectedRevision = 3 });
		var theirHistory = await store.ListHistoryAsync(Tenant, Other, Version, "fragment/inner");

		await Assert.That(empty.Revisions).IsEmpty();
		await Assert.That(history.Revisions.Count).IsEqualTo(2);
		await Assert.That(history.Revisions[0].Body).IsEqualTo("Second.\n");
		await Assert.That(history.Revisions[1].Source.Revision).IsEqualTo(2);
		await Assert.That(read.Body).IsEqualTo("First.\n");
		await Assert.That(missing.Message).IsEqualTo("Instruction revision not found: fragment/inner@9");
		await Assert.That(Reason(stale)).IsEqualTo("revision-conflict");
		await Assert.That(restored.Body).IsEqualTo("First.\n");
		await Assert.That(restored.Source.Revision).IsEqualTo(4);
		await Assert.That(theirHistory.Revisions).IsEmpty();
	}

	[Test]
	public async Task A_reset_writes_the_default_as_the_next_revision_and_never_changes_the_release()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "Mine.\n", 1));
		await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine only.\n"));
		ResetInstructionSourceRequest Reset(string key, long revision) => new() { Version = Version, Key = key, ExpectedRevision = revision };

		var inspection = await store.InspectResetAsync(Tenant, Owner, Version, "fragment/inner");
		var stale = await RefusedAsync<InstructionWriteException>(() => store.ResetSourceAsync(Tenant, Owner, Reset("fragment/inner", 1)));
		var reset = await store.ResetSourceAsync(Tenant, Owner, Reset("fragment/inner", 2));
		var history = await store.ListHistoryAsync(Tenant, Owner, Version, "fragment/inner");
		var personal = await RefusedAsync<InstructionRpcException>(() => store.ResetSourceAsync(Tenant, Owner, Reset("fragment/mine", 1)));

		await Assert.That(inspection.CurrentSource.Source.Type).IsEqualTo("override");
		await Assert.That(inspection.ProposedSource.Source.Type).IsEqualTo("default");
		await Assert.That(inspection.ProposedSource.Source.Revision).IsEqualTo(3);
		await Assert.That(inspection.AffectedInstructions[0]).IsEqualTo("skill/demo");
		await Assert.That(Reason(stale)).IsEqualTo("revision-conflict");
		await Assert.That(reset.Source.Type).IsEqualTo("default");
		await Assert.That(reset.Source.Revision).IsEqualTo(3);
		await Assert.That(reset.Body).IsEqualTo("Inner text.\n");
		await Assert.That(history.Revisions[0].Source.Type).IsEqualTo("default");
		await Assert.That(history.Revisions.Count).IsEqualTo(2);
		await Assert.That(personal.Message).IsEqualTo("Instruction default not found: fragment/mine");
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM instruction_defaults WHERE version = '{Version}' AND item_key = 'fragment/inner' AND body = 'Inner text.' || chr(10)")).IsEqualTo(1L);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_overrides")).IsEqualTo(0L);
	}

	[Test]
	public async Task Reset_All_checks_the_complete_set_resets_it_and_leaves_the_rows_of_another_owner()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "Mine.\n", 1));
		await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine only.\n"));
		await store.SaveAsync(Tenant, Other, Save("fragment/inner", "Theirs.\n", 1));
		ResetInstructionAllRequest Request(params ResetInstructionAllRevision[] revisions) => new() { Version = Version, ExpectedRevisions = revisions };
		var confirmed = Request(
			new ResetInstructionAllRevision { Key = "fragment/inner", SourceType = "override", ExpectedRevision = 2 },
			new ResetInstructionAllRevision { Key = "fragment/mine", SourceType = "personal", ExpectedRevision = 1 });

		var inspection = await store.InspectResetAllAsync(Tenant, Owner, Version);
		var conflict = await RefusedAsync<InstructionResetAllException>(() => store.ResetAllAsync(Tenant, Owner, Request(new ResetInstructionAllRevision { Key = "fragment/inner", SourceType = "override", ExpectedRevision = 1 })));
		var reset = await store.ResetAllAsync(Tenant, Owner, confirmed);
		var after = await store.InspectResetAllAsync(Tenant, Owner, Version);
		var theirs = await store.ReadSourceAsync(Tenant, Other, Version, "fragment/inner");

		await Assert.That(inspection.Owner.Type).IsEqualTo("cloud");
		await Assert.That(inspection.Owner.UserId).IsEqualTo(Owner);
		await Assert.That(inspection.ExpectedRevisions.Count).IsEqualTo(2);
		await Assert.That(inspection.Overrides[0].ProposedSource!.Source.Revision).IsEqualTo(3);
		await Assert.That(Reason(conflict)).IsEqualTo("revision-conflict");
		await Assert.That(reset.ExpectedRevisions.Count).IsEqualTo(2);
		await Assert.That(after.ExpectedRevisions).IsEmpty();
		await Assert.That(theirs.Body).IsEqualTo("Theirs.\n");
	}

	[Test]
	public async Task Reset_All_that_fails_after_its_first_write_changes_nothing()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "Mine.\n", 1));
		// An override of a key that no release has: its default cannot be read, so the write of the second override fails after the first one.
		await database.ExecuteAsync(
			"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) SELECT tenant_id, user_id, 'fragment/zzz', 'fragment', 'Gone.' || chr(10), 2, 'h', '2.0.0' FROM instruction_overrides LIMIT 1");

		var inspection = await store.InspectResetAllAsync(Tenant, Owner, Version);
		var failed = await RefusedAsync<InstructionRpcException>(() => store.ResetAllAsync(Tenant, Owner, new ResetInstructionAllRequest
		{
			Version = Version,
			ExpectedRevisions =
			[
				new ResetInstructionAllRevision { Key = "fragment/inner", SourceType = "override", ExpectedRevision = 2 },
				new ResetInstructionAllRevision { Key = "fragment/zzz", SourceType = "override", ExpectedRevision = 2 },
			],
		}));
		var inner = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/inner");

		await Assert.That(inspection.Overrides[1].ProposedSource).IsNull();
		await Assert.That(failed.Message).IsEqualTo("Instruction default not found: fragment/zzz");
		await Assert.That(inner.Source.Type).IsEqualTo("override");
		await Assert.That(inner.Source.Revision).IsEqualTo(2);
	}

	[Test]
	public async Task An_override_of_an_older_release_reports_what_the_requested_release_changed()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await using (var migration = database.Migration())
		{
			await InstructionDefaultsStore.ImportAsync(migration, Bundle(OldVersion, "Old outer.\n"), PostgresFixture.Roles.Owner);
		}

		await database.ExecuteAsync(
			$"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES ('{Tenant}', '{Owner}', 'fragment/outer', 'fragment', 'Mine outer.', 2, 'h2', '{OldVersion}')");

		var source = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/outer");
		var plain = await store.ReadSourceAsync(Tenant, Owner, Version, "skill/demo");

		await Assert.That(source.ReleaseChanges!.DefaultVersion).IsEqualTo(Version);
		await Assert.That(source.ReleaseChanges.NewerDefaultAvailable).IsTrue();
		await Assert.That(source.ReleaseChanges.DefaultChanged).IsTrue();
		await Assert.That(source.ReleaseChanges.Dependencies.Added.Single()).IsEqualTo("fragment/inner");
		await Assert.That(source.ReleaseChanges.Dependencies.Removed).IsEmpty();
		await Assert.That(plain.ReleaseChanges).IsNull();
	}

	[Test]
	public async Task An_override_whose_baseline_release_is_missing_returns_without_release_changes()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		const string MissingBaseline = "0.1.0-dev.0000000000000000000000000000000000000000000000000000000000000000";

		await database.ExecuteAsync(
			$"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES ('{Tenant}', '{Owner}', 'fragment/outer', 'fragment', 'Mine outer.', 2, 'h2', '{MissingBaseline}')");

		var catalog = await store.ListAsync(Tenant, Owner, Version);
		var source = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/outer");
		var comparison = await store.CompareAsync(Tenant, Owner, Version, "fragment/outer");

		var catalogItem = catalog.Items.Single(item => item.Key == "fragment/outer");
		await Assert.That(catalogItem.Source.Type).IsEqualTo("override");
		await Assert.That(catalogItem.Source.DefaultVersion).IsEqualTo(MissingBaseline);
		await Assert.That(catalogItem.ReleaseChanges).IsNull();
		await Assert.That(source.ReleaseChanges).IsNull();
		await Assert.That(comparison.CurrentSource.ReleaseChanges).IsNull();
		await Assert.That(comparison.Different).IsTrue();
	}

	[Test]
	public async Task A_preview_puts_the_pending_text_in_place_and_stores_nothing()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var preview = await store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [new PreviewInstructionChange { Key = "fragment/inner", Body = "Pending inner.\n" }]);
		var stored = await store.RetrieveAsync(Tenant, Owner, Version, "skill/demo");

		await Assert.That(preview.Pending).IsTrue();
		await Assert.That(preview.PendingKeys.Single()).IsEqualTo("fragment/inner");
		await Assert.That(preview.Body).Contains("Pending inner.");
		await Assert.That(stored.Body).DoesNotContain("Pending inner.");
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_overrides")).IsEqualTo(0L);
	}

	[Test]
	public async Task The_clean_up_removes_the_unused_development_releases_only_and_keeps_the_release_of_the_running_build()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		static InstructionBundle Dev(string text, string version = "0.1.0")
		{
			IReadOnlyList<InstructionItem> items = [new InstructionItem("skill/tdd", InstructionKind.Skill, $"---\nname: tdd\n---\n{text}\n")];
			return new InstructionBundle(InstructionBuilder.DevelopmentVersion(version, items), items);
		}

		var unused = Dev("unused");
		var named = Dev("named by an override");
		var running = Dev("running");
		await using (var migration = database.Migration())
		{
			foreach (var bundle in new[] { unused, named, running, new InstructionBundle("0.0.9", [new InstructionItem("skill/tdd", InstructionKind.Skill, "Plain.\n")]) })
			{
				await InstructionDefaultsStore.ImportAsync(migration, bundle, PostgresFixture.Roles.Owner);
			}
		}

		await database.ExecuteAsync(
			$"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES ('t', 'u', 'skill/tdd', 'skill', 'b', 1, 'h', '{named.Version}')");
		await using var runtime = database.Runtime();
		await using var admin = database.Admin();

		var withoutBypass = await InstructionDefaultsStore.RemoveUnusedDevelopmentReleasesAsync(runtime, running.Version);
		var versionsBefore = await database.ColumnAsync("SELECT version FROM instruction_bundles ORDER BY version");
		var removed = await InstructionDefaultsStore.RemoveUnusedDevelopmentReleasesAsync(admin, running.Version);
		var versionsAfter = await database.ColumnAsync("SELECT version FROM instruction_bundles ORDER BY version");

		await Assert.That(withoutBypass).IsEqualTo(0);
		await Assert.That(versionsBefore.Count).IsEqualTo(4);
		await Assert.That(removed).IsEqualTo(1);
		await Assert.That(versionsAfter).IsEquivalentTo(new[] { "0.0.9", named.Version, running.Version }.Order(StringComparer.Ordinal));
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM instruction_defaults WHERE version = '{unused.Version}'")).IsEqualTo(0L);
	}

	private static string Key(RpcDomainException exception) => (string)((Dictionary<string, object?>)exception.ErrorData!)["key"]!;

	[Test]
	public async Task A_revision_that_is_not_a_positive_number_is_refused_with_the_current_source_and_changes_nothing()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await store.CreateFragmentAsync(Tenant, Owner, Create("fragment/mine", "Mine.\n"));
		await store.SaveAsync(Tenant, Owner, Save("fragment/inner", "First.\n", 1));
		var overridesBefore = await database.ScalarAsync<long>("SELECT count(*) FROM instruction_overrides");
		static InstructionChangeRequest ChangeSave(string key, string body, long? revision) => new() { Operation = "save", Key = key, Body = body, ExpectedRevision = revision };
		CommitInstructionChangesRequest Commit(params InstructionChangeRequest[] changes) => new() { Version = Version, Changes = changes };

		var zero = await RefusedAsync<InstructionWriteException>(() => store.SaveAsync(Tenant, Owner, Save("fragment/outer", "x", 0)));
		var restore = await RefusedAsync<InstructionWriteException>(() => store.RestoreRevisionAsync(Tenant, Owner, new RestoreInstructionRevisionRequest { Version = Version, Key = "fragment/inner", Revision = 2, ExpectedRevision = null }));
		var removal = await RefusedAsync<InstructionFragmentException>(() => store.RemoveFragmentAsync(Tenant, Owner, new RemoveInstructionFragmentRequest { Version = Version, Key = "fragment/mine", ExpectedRevision = null }));
		var commit = await RefusedAsync<InstructionWriteException>(() => store.CommitChangesAsync(Tenant, Owner, Commit(ChangeSave("fragment/outer", "x", 0))));
		var operation = await RefusedAsync<InstructionRpcException>(() => store.CommitChangesAsync(Tenant, Owner, Commit(new InstructionChangeRequest { Operation = "rename", Key = "fragment/outer" })));
		var duplicate = await RefusedAsync<InstructionRpcException>(() => store.CommitChangesAsync(Tenant, Owner, Commit(ChangeSave("fragment/outer", "x", 1), ChangeSave("fragment/outer", "y", 1))));
		var empty = await RefusedAsync<InstructionRpcException>(() => store.CommitChangesAsync(Tenant, Owner, Commit()));
		var resetAll = await RefusedAsync<InstructionResetAllException>(() => store.ResetAllAsync(Tenant, Owner, new ResetInstructionAllRequest
		{
			Version = Version,
			ExpectedRevisions = [new ResetInstructionAllRevision { Key = "fragment/inner", SourceType = "override", ExpectedRevision = 0 }],
		}));
		var conflict = await RefusedAsync<InstructionResetAllException>(() => store.ResetAllAsync(Tenant, Owner, new ResetInstructionAllRequest
		{
			Version = Version,
			ExpectedRevisions = [new ResetInstructionAllRevision { Key = "fragment/inner", SourceType = "override", ExpectedRevision = 1 }],
		}));
		var inner = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/inner");
		var mine = await store.ReadSourceAsync(Tenant, Owner, Version, "fragment/mine");

		await Assert.That(zero.Message).IsEqualTo("Invalid instruction save.");
		await Assert.That(Reason(zero)).IsEqualTo("invalid-source");
		await Assert.That(CurrentSource(zero).Source.Revision).IsEqualTo(1);
		await Assert.That(restore.Message).IsEqualTo("Invalid instruction save.");
		await Assert.That(Reason(restore)).IsEqualTo("invalid-source");
		await Assert.That(removal.Message).IsEqualTo("Invalid fragment removal revision.");
		await Assert.That(Reason(removal)).IsEqualTo("invalid-source");
		await Assert.That(commit.Message).IsEqualTo("Invalid instruction save.");
		await Assert.That(operation.Message).IsEqualTo("Invalid instruction change or duplicate key.");
		await Assert.That(duplicate.Message).IsEqualTo("Invalid instruction change or duplicate key.");
		await Assert.That(empty.Message).IsEqualTo("Invalid instruction changes.");
		await Assert.That(resetAll.Message).IsEqualTo("Invalid Reset All revisions.");
		await Assert.That(Reason(resetAll)).IsEqualTo("invalid-source");
		await Assert.That(((InstructionResetAllInspection)((Dictionary<string, object?>)resetAll.ErrorData!)["currentInspection"]!).ExpectedRevisions.Count).IsEqualTo(2);
		await Assert.That(Reason(conflict)).IsEqualTo("revision-conflict");
		await Assert.That(((InstructionResetAllInspection)((Dictionary<string, object?>)conflict.ErrorData!)["currentInspection"]!).ExpectedRevisions.Count).IsEqualTo(2);
		await Assert.That(inner.Body).IsEqualTo("First.\n");
		await Assert.That(inner.Source.Revision).IsEqualTo(2);
		await Assert.That(mine.Source.Revision).IsEqualTo(1);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_overrides")).IsEqualTo(overridesBefore);
	}

	[Test]
	public async Task A_save_that_names_a_missing_fragment_is_refused_as_an_invalid_source()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var missing = await RefusedAsync<InstructionWriteException>(() => store.SaveAsync(Tenant, Owner, Save("skill/demo", "\n<!-- include:fragment/missing -->\n", 1, "---\nname: demo\ndescription: Demo.\n---\n")));

		await Assert.That(missing.Message).IsEqualTo("Instruction fragment not found: fragment/missing");
		await Assert.That(Reason(missing)).IsEqualTo("invalid-source");
		await Assert.That(CurrentSource(missing).Source.Type).IsEqualTo("default");
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_overrides")).IsEqualTo(0L);
	}

	[Test]
	public async Task A_retrieval_expands_the_includes_recursively_and_lists_each_fragment_once_with_its_source()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var retrieved = await store.RetrieveAsync(Tenant, Owner, Version, "skill/demo");

		await Assert.That(retrieved.Body).IsEqualTo("---\nname: demo\ndescription: Demo.\n---\n\nIntro.\nOuter start.\nInner text.\n\nOuter end.\n\nEnd.\n");
		await Assert.That(retrieved.Version).IsEqualTo(Version);
		await Assert.That(retrieved.Kind).IsEqualTo("skill");
		await Assert.That(retrieved.Source.Type).IsEqualTo("default");
		await Assert.That(retrieved.Source.Revision).IsEqualTo(1);
		await Assert.That(retrieved.Fragments.Select(fragment => fragment.Key)).IsEquivalentTo(["fragment/outer", "fragment/inner"]);
		await Assert.That(retrieved.Fragments[0].Source.Type).IsEqualTo("default");
	}

	[Test]
	public async Task The_embedded_instructions_are_imported_and_retrieved_with_their_includes_expanded()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await using (var migration = database.Migration())
		{
			await InstructionDefaultsStore.ImportAsync(migration, EmbeddedInstructions.CreateBundle("9.9.9"), PostgresFixture.Roles.Owner);
		}

		var retrieved = await store.RetrieveAsync(Tenant, Owner, "9.9.9", "skill/tdd");

		await Assert.That(retrieved.Body).DoesNotContain("<!-- include:");
		await Assert.That(retrieved.Body).Contains("Test-Driven Development");
		await Assert.That(retrieved.Fragments.Select(fragment => fragment.Key)).Contains("fragment/agent-logbook-language");
		await Assert.That(retrieved.Fragments.Select(fragment => fragment.Key)).Contains("fragment/agent-logbook-operating-contract");
	}

	[Test]
	public async Task The_catalog_and_a_retrieval_show_the_overrides_and_personal_fragments_of_the_owner_only()
	{
		var (database, runtime, store) = await StartAsync();
		await using var _ = runtime;
		await database.ExecuteAsync(
			$"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES ('{Tenant}', '{Owner}', 'fragment/inner', 'fragment', 'My inner.', 3, 'h3', '{Version}')");
		await database.ExecuteAsync(
			$"INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed) VALUES ('{Tenant}', '{Owner}', 'fragment/mine', 2, 'Mine.', 'hm', FALSE)");
		await database.ExecuteAsync(
			$"INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed) VALUES ('{Tenant}', '{Other}', 'fragment/theirs', 1, 'Theirs.', 'ht', FALSE)");

		var retrieved = await store.RetrieveAsync(Tenant, Owner, Version, "skill/demo");
		var catalog = await store.ListAsync(Tenant, Owner, Version);
		var theirCatalog = await store.ListAsync(Tenant, Other, Version);
		var theirRetrieved = await store.RetrieveAsync(Tenant, Other, Version, "skill/demo");

		var inner = retrieved.Fragments.Single(fragment => fragment.Key == "fragment/inner").Source;
		await Assert.That(retrieved.Body).Contains("My inner.");
		await Assert.That(inner.Type).IsEqualTo("override");
		await Assert.That(inner.Revision).IsEqualTo(3);
		await Assert.That(inner.DefaultVersion).IsEqualTo(Version);
		await Assert.That(catalog.Items.Select(item => item.Key)).IsEquivalentTo(["fragment/inner", "fragment/mine", "fragment/outer", "skill/demo"]);
		await Assert.That(catalog.Items.Single(item => item.Key == "fragment/mine").Source.Type).IsEqualTo("personal");
		await Assert.That(theirCatalog.Items.Select(item => item.Key)).IsEquivalentTo(["fragment/inner", "fragment/outer", "fragment/theirs", "skill/demo"]);
		await Assert.That(theirRetrieved.Body).DoesNotContain("My inner.");
	}

	[Test]
	public async Task A_read_of_an_unknown_key_or_of_a_release_without_defaults_is_refused()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;

		var unknownKey = await RefusedAsync<InstructionRpcException>(() => store.RetrieveAsync(Tenant, Owner, Version, "skill/none"));
		var noRelease = await RefusedAsync<InstructionRpcException>(() => store.RetrieveAsync(Tenant, Owner, "7.7.7", "skill/demo"));
		var noReleaseList = await RefusedAsync<InstructionRpcException>(() => store.ListAsync(Tenant, Owner, "7.7.7"));
		var noReleasePreview = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, "7.7.7", "skill/demo", []));
		var noReleaseResetAll = await RefusedAsync<InstructionRpcException>(() => store.InspectResetAllAsync(Tenant, Owner, "7.7.7"));
		var noOwner = await RefusedAsync<InstructionRpcException>(() => store.RetrieveAsync(Tenant, "", Version, "skill/demo"));

		await Assert.That(unknownKey.Message).IsEqualTo("Instruction not found for release 2.0.0: skill/none");
		await Assert.That(noRelease.Message).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(noReleaseList.Message).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(noReleasePreview.Message).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(noReleaseResetAll.Message).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(noOwner.Message).IsEqualTo("Instruction retrieval requires an authenticated owner.");
	}

	[Test]
	public async Task A_preview_checks_its_changes_and_the_include_rules_and_splits_the_frontmatter_from_the_body()
	{
		var (_, runtime, store) = await StartAsync();
		await using var _ = runtime;
		static PreviewInstructionChange Change(string key, string? body, string? frontmatter = null) => new() { Key = key, Body = body, Frontmatter = frontmatter };

		var none = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, Version, "skill/demo", []));
		var unknown = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("skill/none", "x")]));
		var duplicate = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("fragment/inner", "a"), Change("fragment/inner", "b")]));
		var withoutBody = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("fragment/inner", null)]));
		var missing = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("fragment/inner", "<!-- include:fragment/nothing -->")]));
		var cycle = await RefusedAsync<InstructionRpcException>(() => store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("fragment/inner", "<!-- include:fragment/outer -->")]));
		var whole = await store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("fragment/inner", "Pending inner.\n")]);
		var apart = await store.PreviewAsync(Tenant, Owner, Version, "skill/demo", [Change("skill/demo", "Edited <!-- include:fragment/inner -->\n", "---\nname: edited\n---\n")]);

		await Assert.That(none.Message).IsEqualTo("Instruction preview requires pending changes.");
		await Assert.That(unknown.Message).IsEqualTo("Instruction not found for release 2.0.0: skill/none");
		await Assert.That(duplicate.Message).IsEqualTo("Invalid instruction preview change or duplicate key.");
		await Assert.That(withoutBody.Message).IsEqualTo("Invalid instruction preview change or duplicate key.");
		await Assert.That(missing.Message).IsEqualTo("Instruction fragment not found: fragment/nothing");
		await Assert.That(Reason(missing)).IsEqualTo("invalid-source");
		await Assert.That(Key(missing)).IsEqualTo("skill/demo");
		await Assert.That(cycle.Message).IsEqualTo("Instruction fragment cycle: fragment/inner -> fragment/outer -> fragment/inner");
		await Assert.That(whole.Frontmatter).IsEqualTo("---\nname: demo\ndescription: Demo.\n---\n");
		await Assert.That(whole.Body).Contains("Pending inner.");
		await Assert.That(apart.Frontmatter).IsEqualTo("---\nname: edited\n---\n");
		await Assert.That(apart.Body).IsEqualTo("Edited Inner text.\n\n");
	}
}
