using System.Text.Json;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using AgentLogbook.Storage.Postgres.Synchronize;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// The restore of a mirror folder on real PostgreSQL: the folder that the mirror wrote (secrets redacted, hash chains built again) is read as <c>alog import</c> reads it
/// and restored into an empty tenant. The same folder is refused by a tenant that holds the live records of the project.
/// </summary>
public class MirrorRestoreStoreTests
{
	private const string Source = "mirror-source";
	private const string Target = "mirror-target";
	private const string Actor = "alice";
	private const string Secret = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";

	private static async Task<NpgsqlDataSource> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	// The store gives the revisions in its own order, so the revisions are sorted here.
	private static string Records(MigrationBundle bundle) => JsonSerializer.Serialize(new object[]
	{
		bundle.Chains.Entities.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).Select(chain => new { chain.Head, Deltas = chain.Deltas.OrderBy(delta => delta.Revision) }),
		bundle.Chains.IssueComments.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).Select(chain => new { chain.Head, Deltas = chain.Deltas.OrderBy(delta => delta.Revision) }),
		bundle.Chains.ContextTerms.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).Select(chain => new { chain.Head, Deltas = chain.Deltas.OrderBy(delta => delta.Revision) }),
		bundle.Relations.OrderBy(relation => $"{relation.FromId}|{relation.ToId}|{relation.Type}", StringComparer.Ordinal),
	}, RpcWire.JsonOptions);

	[Test]
	public async Task A_mirror_folder_restores_into_an_empty_tenant_with_placeholders_and_a_second_restore_or_a_live_tenant_refuses_it()
	{
		await using var runtime = await StartAsync();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, "Portable");
		var initiative = await EntityStore.CreateAsync(runtime, Source, "Portable", Actor, new CreateEntityRequest { Kind = "initiative", Title = "Initiative", Body = $"First token {Secret}" });
		var issue = await EntityStore.CreateAsync(runtime, Source, "Portable", Actor, new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = initiative.Id });
		// The two revisions hold different secrets of the same kind, so the redacted revisions are equal.
		var second = await EntityStore.UpdateAsync(runtime, Source, "Portable", Actor, new UpdateEntityRequest { EntityId = initiative.Id, Body = "First token ghp_zyxwvutsrqponmlkjihgfedcba9876543210", ExpectedRevision = initiative.Revision, ExpectedContentHash = initiative.ContentHash });
		await EntityStore.UpdateAsync(runtime, Source, "Portable", Actor, new UpdateEntityRequest { EntityId = initiative.Id, Body = $"Final token {Secret}", ExpectedRevision = second.Revision, ExpectedContentHash = second.ContentHash });
		await EntityStore.CreateIssueCommentAsync(runtime, Source, "Portable", Actor, new CreateIssueCommentRequest { IssueId = issue.Id, Body = $"A comment with {Secret}" });
		await EntityStore.DefineContextTermAsync(runtime, Source, "Portable", Actor, new DefineContextTermRequest(null, "Order", "A request.", ["Sale"], null, null, null));
		var live = await MigrationBundleStore.ExportAsync(runtime, Source);
		var projectId = live.Chains.Entities.Single(chain => chain.Head.Id == initiative.Id).Head.ProjectId!;
		var root = Directory.CreateTempSubdirectory("logbook-mirror-pg-").FullName;
		try
		{
			TenantMirror.Export(live, "tenant-1", root);
			var folder = Path.Combine(root, "tenant-1", "projects", projectId);
			var archive = ProjectArchive.Read(folder);
			var expected = MirrorRedaction.Redact(ProjectBundle.Select(live, projectId, includeInstructions: true)).Bundle;

			var counts = await MigrationBundleStore.RestoreProjectAsync(runtime, Target, archive.Bundle);
			var restored = await MigrationBundleStore.ExportAsync(runtime, Target);

			await Assert.That(counts).IsEqualTo(ProjectBundle.ExpectedCounts(archive.Bundle));
			await Assert.That(Records(restored)).IsEqualTo(Records(expected));
			var head = restored.Chains.Entities.Single(chain => chain.Head.Id == initiative.Id);
			await Assert.That(head.Head.Body).IsEqualTo("Final token [REDACTED:github-token]");
			// The head hash is computed here from the redacted text with the canonical hash function, not through MirrorRedaction.
			var liveHead = live.Chains.Entities.Single(chain => chain.Head.Id == initiative.Id).Head;
			await Assert.That(head.Head.ContentHash).IsEqualTo(ContentHash.ForEntity("Initiative", "Final token [REDACTED:github-token]")).And.IsNotEqualTo(liveHead.ContentHash);
			var commentHead = restored.Chains.IssueComments.Single().Head;
			await Assert.That(commentHead.ContentHash).IsEqualTo(ContentHash.ForIssueComment("A comment with [REDACTED:github-token]", commentHead.ReferencedIssueIds, false))
				.And.IsNotEqualTo(live.Chains.IssueComments.Single().Head.ContentHash);
			await Assert.That(head.Deltas.Count).IsEqualTo(3);
			await Assert.That(Records(restored)).DoesNotContain(Secret);
			await Assert.That(restored.Chains.IssueComments.Single().Head.Body).IsEqualTo("A comment with [REDACTED:github-token]");
			ProjectBundle.Validate(ProjectBundle.Select(restored, projectId), projectId);

			var again = async () => await MigrationBundleStore.RestoreProjectAsync(runtime, Target, archive.Bundle);
			var onLive = async () => await MigrationBundleStore.RestoreProjectAsync(runtime, Source, archive.Bundle);
			await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(again))!.Message).Contains("already contains records");
			await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(onLive))!.Message).Contains("already contains records");
			var untouched = await MigrationBundleStore.ExportAsync(runtime, Source);
			await Assert.That(untouched.Chains.Entities.Single(chain => chain.Head.Id == initiative.Id).Head.ContentHash).IsEqualTo(live.Chains.Entities.Single(chain => chain.Head.Id == initiative.Id).Head.ContentHash);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	private static string Content(TenantArchiveContent tenant) => JsonSerializer.Serialize(tenant, RpcWire.JsonOptions);

	// The store reads rows in its own order and with the time at the precision of the database, so lists are sorted by ID.
	private static string Sorted(TenantArchiveContent tenant) => Content(tenant with
	{
		Contexts = [.. tenant.Contexts.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).Select(chain => chain with { Deltas = [.. chain.Deltas.OrderBy(delta => delta.Revision)] })],
		ContextTerms = [.. tenant.ContextTerms.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).Select(chain => chain with { Deltas = [.. chain.Deltas.OrderBy(delta => delta.Revision)] })],
	});

	[Test]
	public async Task The_tenant_folder_of_the_mirror_restores_the_themes_scripts_images_and_shared_terms_into_an_empty_tenant_with_placeholders()
	{
		// The restore target is another database, as after a loss of the local database. The Theme Studio rows have one key for the whole database.
		await using var runtime = await StartAsync();
		await using var targetRuntime = await StartAsync();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, "Portable");
		var themes = new Arcmantle.ThemeStudio.PostgresThemeStore(runtime);
		var sourceOwner = TenantContent.ThemeOwnerId(Source, Actor);
		// A first visit of the web UI seeds the system themes and scripts with random IDs. The target is seeded too, so the restore must replace the seeded rows.
		await themes.EnsureSeededAsync(sourceOwner);
		await new Arcmantle.ThemeStudio.PostgresThemeStore(targetRuntime).EnsureSeededAsync(TenantContent.ThemeOwnerId(Target, Actor));
		var script = await themes.CreateCanvasScriptAsync(sourceOwner, new Arcmantle.ThemeStudio.CanvasScriptUpsertInput("My waves", $"A script with {Secret}.", $"export default () => {{ const key = \"{Secret}\"; }};\n"));
		var image = await themes.CreateBackgroundAsync(sourceOwner, new Arcmantle.ThemeStudio.BackgroundAssetRecord(Guid.NewGuid(), sourceOwner, $"sky-{Secret}.png", "", "image/png", 8, DateTimeOffset.UtcNow, [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80]));
		var theme = await themes.CreateThemeAsync(sourceOwner, new Arcmantle.ThemeStudio.ThemeUpsertInput($"Night {Secret}", "dark", new Dictionary<string, string> { ["--accent"] = $"#112233", ["--note"] = $"token {Secret}" }, "image", image.Id, script.Id, 0.5, 4, 0.9, 8));
		await themes.ActivateThemeAsync(sourceOwner, theme.Id);
		await EntityStore.DefineContextTermAsync(runtime, Source, null, Actor, new DefineContextTermRequest(null, "Mirror", $"A copy with {Secret}.", ["backup"], null, null, null));
		var live = await TenantContentStore.ExportAsync(runtime, Source, Actor);
		await Assert.That(live.Themes.Count).IsGreaterThan(2);
		await Assert.That(live.ContextTerms.Single().Head.Term).IsEqualTo("Mirror");
		await Assert.That(Content(live)).Contains(Secret);
		var root = Directory.CreateTempSubdirectory("logbook-mirror-pg-tenant-").FullName;
		try
		{
			// The mirror writes the redacted section, and the restore reads the folder as alog import --tenant-folder does.
			var redaction = MirrorRedaction.RedactTenant(live);
			var redacted = redaction.Tenant;
			// Only the rows that this test planted have a finding. The seeded system themes and scripts are no false positive.
			var planted = new[] { $"theme {theme.Id:D}", $"canvas script {script.Id:D}", $"background image {image.Id:D}" };
			await Assert.That(redaction.Findings.Select(finding => finding.FileName).Distinct().Where(name => !planted.Contains(name))).IsEquivalentTo(redaction.Findings.Select(finding => finding.FileName).Distinct().Where(name => name.StartsWith("CTX", StringComparison.Ordinal) || name.StartsWith("TERM", StringComparison.Ordinal)));
			foreach (var (path, bytes) in TenantArchive.Files(redacted, mirror: true))
			{
				Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, "tenant-1", path))!);
				File.WriteAllBytes(Path.Combine(root, "tenant-1", path), bytes);
			}

			var folderContent = ProjectArchive.ReadTenantFolder(Path.Combine(root, "tenant-1", "tenant"));
			var counts = await TenantContentStore.RestoreAsync(targetRuntime, Target, Actor, folderContent);
			var restored = await TenantContentStore.ExportAsync(targetRuntime, Target, Actor);

			await Assert.That(counts).IsEqualTo(TenantContentCounts.Of(folderContent));
			// jsonb keeps its own text form (order of the keys, spaces), so the two JSON columns are compared as JSON and the rest of the row as text.
			var restoredThemes = restored.Themes.OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
			var redactedThemes = redacted.Themes.OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
			await Assert.That(restoredThemes.Count).IsEqualTo(redactedThemes.Count);
			foreach (var (left, right) in restoredThemes.Zip(redactedThemes))
			{
				await Assert.That(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(left.TokensJson), System.Text.Json.Nodes.JsonNode.Parse(right.TokensJson))).IsTrue();
				await Assert.That(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(left.CanvasScriptParamsJson), System.Text.Json.Nodes.JsonNode.Parse(right.CanvasScriptParamsJson))).IsTrue();
				await Assert.That(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(left.BackgroundImageCropJson ?? "null"), System.Text.Json.Nodes.JsonNode.Parse(right.BackgroundImageCropJson ?? "null"))).IsTrue();
				await Assert.That(JsonSerializer.Serialize(left with { TokensJson = "", CanvasScriptParamsJson = "", BackgroundImageCropJson = null }, RpcWire.JsonOptions)).IsEqualTo(JsonSerializer.Serialize(right with { TokensJson = "", CanvasScriptParamsJson = "", BackgroundImageCropJson = null }, RpcWire.JsonOptions));
			}

			await Assert.That(JsonSerializer.Serialize(restored.CanvasScripts.OrderBy(item => item.Id, StringComparer.Ordinal), RpcWire.JsonOptions)).IsEqualTo(JsonSerializer.Serialize(redacted.CanvasScripts.OrderBy(item => item.Id, StringComparer.Ordinal), RpcWire.JsonOptions));
			await Assert.That(JsonSerializer.Serialize(restored.BackgroundImages, RpcWire.JsonOptions)).IsEqualTo(JsonSerializer.Serialize(redacted.BackgroundImages, RpcWire.JsonOptions));
			await Assert.That(JsonSerializer.Serialize(restored.Users, RpcWire.JsonOptions)).IsEqualTo(JsonSerializer.Serialize(redacted.Users, RpcWire.JsonOptions));
			await Assert.That(Sorted(restored with { Themes = [] })).IsEqualTo(Sorted(redacted with { Themes = [] }));
			// A seeded system script holds the alphabet as its own text, so the check is on the token prefix and on the whole token.
			await Assert.That(Sorted(restored)).DoesNotContain("ghp_").And.DoesNotContain(Secret);
			await Assert.That(restored.Themes.Single(item => item.Id == theme.Id.ToString("D")).Name).IsEqualTo("Night [REDACTED:github-token]");
			await Assert.That(restored.Themes.Single(item => item.Id == theme.Id.ToString("D")).IsActive).IsTrue();
			await Assert.That(restored.CanvasScripts.Single(item => item.Id == script.Id.ToString("D")).SourceTs).Contains("[REDACTED:github-token]");
			await Assert.That(restored.BackgroundImages.Single().Data).IsEquivalentTo(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80 });
			// The seeded system rows of the target were replaced by the archive rows: the same IDs as the source, and no duplicate slug.
			await Assert.That(restored.Themes.Select(item => item.Id).Order(StringComparer.Ordinal)).IsEquivalentTo(live.Themes.Select(item => item.Id).Order(StringComparer.Ordinal));
			// The head hash is computed here from the redacted text with the canonical hash function, not through MirrorRedaction.
			var term = restored.ContextTerms.Single().Head;
			await Assert.That(term.ContentHash).IsEqualTo(ContentHash.ForContextTerm("Mirror", "A copy with [REDACTED:github-token].", ["backup"], false)).And.IsNotEqualTo(live.ContextTerms.Single().Head.ContentHash);
			_ = TenantArchive.Files(restored); // The tenant section check validates every hash chain.

			// A tenant with tenant-level data refuses a second restore, and so does the live source. A refusal writes nothing.
			var again = async () => await TenantContentStore.RestoreAsync(targetRuntime, Target, Actor, folderContent);
			var onLive = async () => await TenantContentStore.RestoreAsync(runtime, Source, Actor, folderContent);
			var sameDatabase = async () => await TenantContentStore.RestoreAsync(runtime, "other-tenant", Actor, folderContent);
			await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(again))!.Message).Contains("already has tenant-level data");
			await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(onLive))!.Message).Contains("already has tenant-level data");
			await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(sameDatabase))!.Message).Contains("same ID as a row of another login");
			await Assert.That(Sorted(await TenantContentStore.ExportAsync(runtime, Source, Actor))).IsEqualTo(Sorted(live));
			await Assert.That(Sorted(await TenantContentStore.ExportAsync(targetRuntime, Target, Actor))).IsEqualTo(Sorted(restored));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task A_tenant_with_no_tenant_data_gives_an_empty_section_and_an_empty_section_restores_nothing()
	{
		await using var runtime = await StartAsync();

		var empty = await TenantContentStore.ExportAsync(runtime, Source, Actor);
		var counts = await TenantContentStore.RestoreAsync(runtime, Target, Actor, empty);

		await Assert.That(TenantContentCounts.Of(empty)).IsEqualTo(new TenantContentCounts(0, 0, 0, 0, 0));
		await Assert.That(counts).IsEqualTo(new TenantContentCounts(0, 0, 0, 0, 0));
	}
	private static async Task<TenantArchiveContent> ExportOfAsync(NpgsqlDataSource runtime, string tenant) => await TenantContentStore.ExportAsync(runtime, tenant, Actor);

	[Test]
	public async Task The_tenant_section_of_one_tenant_holds_no_row_of_another_tenant_in_the_same_database()
	{
		await using var runtime = await StartAsync();
		const string other = "other-tenant";
		var themes = new Arcmantle.ThemeStudio.PostgresThemeStore(runtime);
		var ownerA = TenantContent.ThemeOwnerId(Source, Actor);
		var ownerB = TenantContent.ThemeOwnerId(other, Actor);
		var script = await themes.CreateCanvasScriptAsync(ownerB, new Arcmantle.ThemeStudio.CanvasScriptUpsertInput("Only B", "B script.", "export default () => {};\n"));
		await themes.CreateBackgroundAsync(ownerB, new Arcmantle.ThemeStudio.BackgroundAssetRecord(Guid.NewGuid(), ownerB, "b.png", "", "image/png", 8, DateTimeOffset.UtcNow, [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80]));
		await themes.CreateThemeAsync(ownerB, new Arcmantle.ThemeStudio.ThemeUpsertInput("Only B theme", "dark", new Dictionary<string, string> { ["--accent"] = "#112233" }, "none", null, script.Id, 0.5, 4, 0.9, 8));
		await EntityStore.DefineContextTermAsync(runtime, other, null, Actor, new DefineContextTermRequest(null, "OnlyB", "A term of tenant B.", [], null, null, null));
		await themes.CreateCanvasScriptAsync(ownerA, new Arcmantle.ThemeStudio.CanvasScriptUpsertInput("Only A", "A script.", "export default () => {};\n"));
		await EntityStore.DefineContextTermAsync(runtime, Source, null, Actor, new DefineContextTermRequest(null, "OnlyA", "A term of tenant A.", [], null, null, null));

		var a = await ExportOfAsync(runtime, Source);
		var b = await ExportOfAsync(runtime, other);

		await Assert.That(a.CanvasScripts.Where(item => !item.IsSystem).Select(item => item.Name)).IsEquivalentTo(["Only A"]);
		await Assert.That(a.BackgroundImages.Count).IsEqualTo(0);
		await Assert.That(a.Themes.Any(item => item.Name == "Only B theme")).IsFalse();
		await Assert.That(a.ContextTerms.Select(chain => chain.Head.Term)).IsEquivalentTo(["OnlyA"]);
		await Assert.That(Content(a)).DoesNotContain("Only B").And.DoesNotContain("OnlyB");
		await Assert.That(b.CanvasScripts.Where(item => !item.IsSystem).Select(item => item.Name)).IsEquivalentTo(["Only B"]);
		await Assert.That(b.BackgroundImages.Count).IsEqualTo(1);
		await Assert.That(b.ContextTerms.Select(chain => chain.Head.Term)).IsEquivalentTo(["OnlyB"]);
		await Assert.That(Content(b)).DoesNotContain("Only A").And.DoesNotContain("OnlyA");
	}

	[Test]
	public async Task A_tenant_restore_that_fails_after_the_rows_are_written_rolls_back_every_row_and_the_dry_run_leaves_nothing()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await using var admin = database.Admin();
		// The rows of the themes are written first, and the chains last. A trigger of this test database refuses every new context, so the failure comes after the rows.
		var content = await RealContentAsync();
		await using (var connection = await admin.OpenConnectionAsync())
		{
			await using var command = new NpgsqlCommand(
				"""
				CREATE FUNCTION refuse_context() RETURNS trigger AS $fn$ BEGIN RAISE EXCEPTION 'context refused by the test'; END; $fn$ LANGUAGE plpgsql;
				CREATE TRIGGER refuse_context BEFORE INSERT ON contexts FOR EACH ROW EXECUTE FUNCTION refuse_context();
				""", connection);
			await command.ExecuteNonQueryAsync();
		}

		var before = Sorted(await ExportOfAsync(runtime, Source));

		var check = async () => await TenantContentStore.CheckAsync(runtime, Source, Actor, content);
		var restore = async () => await TenantContentStore.RestoreAsync(runtime, Source, Actor, content);
		var checkError = await CatchAsync(check);
		var restoreError = await CatchAsync(restore);

		await Assert.That(checkError).IsNotNull();
		await Assert.That(restoreError).IsNotNull();
		await Assert.That(checkError!.GetType()).IsEqualTo(restoreError!.GetType());
		await using (var connection = await runtime.OpenConnectionAsync())
		{
			var owner = TenantContent.ThemeOwnerId(Source, Actor);
			foreach (var table in new[] { "theme_studio_themes", "theme_studio_canvas_scripts", "theme_studio_backgrounds" })
			{
				await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE owner_id = $1", connection);
				command.Parameters.AddWithValue(owner);
				await Assert.That((long)(await command.ExecuteScalarAsync())!).IsEqualTo(0L);
			}
		}

		await Assert.That(Sorted(await ExportOfAsync(runtime, Source))).IsEqualTo(before);
		await Assert.That(TenantContentCounts.Of(await ExportOfAsync(runtime, Source))).IsEqualTo(new TenantContentCounts(0, 0, 0, 0, 0));

		// The trigger was the only cause: without it the same restore works, so the rollback above was not a side effect of another rule.
		await using (var connection = await admin.OpenConnectionAsync())
		{
			await using var command = new NpgsqlCommand("DROP TRIGGER refuse_context ON contexts", connection);
			await command.ExecuteNonQueryAsync();
		}

		await Assert.That(await TenantContentStore.RestoreAsync(runtime, Source, Actor, content)).IsEqualTo(TenantContentCounts.Of(content));
	}

	// Tenant-level data of a real source database: one image, one script, one theme that uses both, and a shared term with its context.
	private static async Task<TenantArchiveContent> RealContentAsync()
	{
		await using var sourceRuntime = await StartAsync();
		var themes = new Arcmantle.ThemeStudio.PostgresThemeStore(sourceRuntime);
		var owner = TenantContent.ThemeOwnerId("real-source", Actor);
		var script = await themes.CreateCanvasScriptAsync(owner, new Arcmantle.ThemeStudio.CanvasScriptUpsertInput("Waves", "A script.", "export default () => {};\n"));
		var image = await themes.CreateBackgroundAsync(owner, new Arcmantle.ThemeStudio.BackgroundAssetRecord(Guid.NewGuid(), owner, "sky.png", "", "image/png", 8, DateTimeOffset.UtcNow, [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80]));
		await themes.CreateThemeAsync(owner, new Arcmantle.ThemeStudio.ThemeUpsertInput("Night", "dark", new Dictionary<string, string> { ["--accent"] = "#112233" }, "image", image.Id, script.Id, 0.5, 4, 0.9, 8));
		await EntityStore.DefineContextTermAsync(sourceRuntime, "real-source", null, Actor, new DefineContextTermRequest(null, "Mirror", "A copy in git.", ["backup"], null, null, null));
		return await TenantContentStore.ExportAsync(sourceRuntime, "real-source", Actor);
	}

	private static async Task<Exception?> CatchAsync(Func<Task> action)
	{
		try
		{
			await action();
			return null;
		}
		catch (Exception exception)
		{
			return exception;
		}
	}

	[Test]
	public async Task The_dry_run_gives_the_counts_and_the_errors_of_the_restore_and_writes_nothing()
	{
		await using var runtime = await StartAsync();
		var content = await RealContentAsync();

		var counts = await TenantContentStore.CheckAsync(runtime, Source, Actor, content);
		await Assert.That(counts).IsEqualTo(TenantContentCounts.Of(content));
		await Assert.That(TenantContentCounts.Of(await ExportOfAsync(runtime, Source))).IsEqualTo(new TenantContentCounts(0, 0, 0, 0, 0));

		var tooBig = content with { BackgroundImages = [content.BackgroundImages[0] with { Data = new byte[(5 * 1024 * 1024) + 1] }] };
		var empty = content with { BackgroundImages = [content.BackgroundImages[0] with { Data = [] }] };
		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(async () => await TenantContentStore.CheckAsync(runtime, Source, Actor, tooBig)))!.Message).IsNotEmpty();
		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(async () => await TenantContentStore.RestoreAsync(runtime, Source, Actor, tooBig)))!.Message).IsNotEmpty();
		await Assert.That((await Assert.ThrowsAsync<SynchronizeException>(async () => await TenantContentStore.CheckAsync(runtime, Source, Actor, empty)))!.Message).IsNotEmpty();

		await TenantContentStore.RestoreAsync(runtime, Source, Actor, content with { Themes = [], CanvasScripts = [], BackgroundImages = [] });
		var refused = await Assert.ThrowsAsync<SynchronizeException>(async () => await TenantContentStore.CheckAsync(runtime, Source, Actor, content));
		await Assert.That(refused!.Message).Contains("already has tenant-level data");
	}

	[Test]
	public async Task Project_groups_round_trip_through_tenant_backup_and_partial_restore_skips_missing_project_ids()
	{
		await using var sourceRuntime = await StartAsync();
		await using var targetRuntime = await StartAsync();
		var alpha = await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(sourceRuntime, Source, "Alpha");
		var beta = await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(sourceRuntime, Source, "Beta");
		var shipyard = await ProjectGroupStore.CreateAsync(sourceRuntime, Source, new CreateProjectGroupRequest
		{
			Name = $"Shipyard {Secret}",
			Description = $"Umbrella {Secret}.",
			Color = "blue",
			Icon = "ship",
			SortOrder = 2,
		});
		var emptyGroup = await ProjectGroupStore.CreateAsync(sourceRuntime, Source, new CreateProjectGroupRequest
		{
			Name = "Standalone",
			Description = null,
			Color = "emerald",
			Icon = "anchor",
			SortOrder = 5,
		});
		await ProjectGroupStore.AssignProjectAsync(sourceRuntime, Source, shipyard.Id, alpha.Project.Id);
		await ProjectGroupStore.AssignProjectAsync(sourceRuntime, Source, shipyard.Id, beta.Project.Id);
		byte[] shipyardIconBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x2A, 0x3B];
		var shipyardWithIcon = await ProjectGroupStore.SetCustomIconAsync(sourceRuntime, Source, shipyard.Id, "image/png", shipyardIconBytes);

		var liveTenant = await TenantContentStore.ExportAsync(sourceRuntime, Source, Actor);
		var liveBundle = await MigrationBundleStore.ExportAsync(sourceRuntime, Source);
		await Assert.That(liveTenant.ProjectGroups.Count).IsEqualTo(2);
		var exportedShipyard = liveTenant.ProjectGroups.Single(group => group.Id == shipyard.Id);
		await Assert.That(exportedShipyard.ProjectIds).IsEquivalentTo([alpha.Project.Id, beta.Project.Id]);
		await Assert.That(exportedShipyard.CustomIconHash).IsEqualTo(shipyardWithIcon.CustomIconHash);
		await Assert.That(liveTenant.ProjectGroupCustomIcons.Count).IsEqualTo(1);
		await Assert.That(liveTenant.ProjectGroupCustomIcons[0].Data).IsEquivalentTo(shipyardIconBytes);

		// Redact, write <tenant-id>/tenant/, and read back via ProjectArchive.ReadTenantFolder.
		var redaction = MirrorRedaction.RedactTenant(liveTenant);
		await Assert.That(redaction.Findings.Any(finding => finding.FileName == $"project group {shipyard.Id}")).IsTrue();
		var root = Directory.CreateTempSubdirectory("logbook-mirror-pg-groups-").FullName;
		try
		{
			var archiveFiles = TenantArchive.Files(redaction.Tenant, mirror: true);
			await Assert.That(archiveFiles.Any(file => file.Path.StartsWith("tenant/projectGroupIcons/", StringComparison.Ordinal) && file.Path.EndsWith(".png", StringComparison.Ordinal))).IsTrue();
			foreach (var (path, bytes) in archiveFiles)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, "tenant-1", path))!);
				File.WriteAllBytes(Path.Combine(root, "tenant-1", path), bytes);
			}

			var folderContent = ProjectArchive.ReadTenantFolder(Path.Combine(root, "tenant-1", "tenant"));
			await Assert.That(folderContent.ProjectGroups.Count).IsEqualTo(2);
			await Assert.That(folderContent.ProjectGroupCustomIcons.Count).IsEqualTo(1);
			await Assert.That(Content(folderContent)).DoesNotContain("ghp_").And.DoesNotContain(Secret);

			// Restore ONLY Alpha into the target tenant so Beta is missing during tenant restore.
			var alphaBundle = ProjectBundle.Select(liveBundle, alpha.Project.Id);
			await MigrationBundleStore.RestoreProjectAsync(targetRuntime, Target, alphaBundle);

			// Dry run succeeds and writes nothing, even though Beta is absent from the target tenant.
			var dryRunCounts = await TenantContentStore.CheckAsync(targetRuntime, Target, Actor, folderContent);
			await Assert.That(dryRunCounts).IsEqualTo(TenantContentCounts.Of(folderContent));
			await Assert.That(await ProjectGroupStore.ListAsync(targetRuntime, Target)).IsEmpty();

			// Apply restores all project groups, links Alpha, and skips missing Beta safely.
			var applyCounts = await TenantContentStore.RestoreAsync(targetRuntime, Target, Actor, folderContent);
			await Assert.That(applyCounts).IsEqualTo(TenantContentCounts.Of(folderContent));
			await Assert.That(applyCounts.ProjectGroups).IsEqualTo(2);

			var restoredGroups = await ProjectGroupStore.ListAsync(targetRuntime, Target);
			await Assert.That(restoredGroups.Count).IsEqualTo(2);
			var restoredShipyard = restoredGroups.Single(group => group.Id == shipyard.Id);
			await Assert.That(restoredShipyard.Name).IsEqualTo("Shipyard [REDACTED:github-token]");
			await Assert.That(restoredShipyard.Description).IsEqualTo("Umbrella [REDACTED:github-token].");
			await Assert.That(restoredShipyard.Color).IsEqualTo("blue");
			await Assert.That(restoredShipyard.Icon).IsEqualTo("ship");
			await Assert.That(restoredShipyard.SortOrder).IsEqualTo(2);
			await Assert.That(restoredShipyard.CreatedAt).IsEqualTo(shipyard.CreatedAt);
			await Assert.That(restoredShipyard.UpdatedAt).IsEqualTo(shipyardWithIcon.UpdatedAt);
			await Assert.That(restoredShipyard.ProjectIds).IsEquivalentTo([alpha.Project.Id]);
			await Assert.That(restoredShipyard.CustomIconHash).IsEqualTo(shipyardWithIcon.CustomIconHash);

			var restoredIcon = await ProjectGroupStore.GetCustomIconAsync(targetRuntime, Target, shipyard.Id);
			await Assert.That(restoredIcon).IsNotNull();
			await Assert.That(restoredIcon!.ContentType).IsEqualTo("image/png");
			await Assert.That(restoredIcon.Hash).IsEqualTo(shipyardWithIcon.CustomIconHash);
			await Assert.That(restoredIcon.Bytes).IsEquivalentTo(shipyardIconBytes);

			var restoredEmpty = restoredGroups.Single(group => group.Id == emptyGroup.Id);
			await Assert.That(restoredEmpty.Name).IsEqualTo("Standalone");
			await Assert.That(restoredEmpty.Description).IsNull();
			await Assert.That(restoredEmpty.Color).IsEqualTo("emerald");
			await Assert.That(restoredEmpty.Icon).IsEqualTo("anchor");
			await Assert.That(restoredEmpty.SortOrder).IsEqualTo(5);
			await Assert.That(restoredEmpty.ProjectIds).IsEmpty();
			await Assert.That(restoredEmpty.CustomIconHash).IsNull();
			await Assert.That(await ProjectGroupStore.GetCustomIconAsync(targetRuntime, Target, emptyGroup.Id)).IsNull();

			// A tenant that already has project groups refuses a second restore and dry-run.
			var secondCheck = await Assert.ThrowsAsync<SynchronizeException>(async () => await TenantContentStore.CheckAsync(targetRuntime, Target, Actor, folderContent));
			await Assert.That(secondCheck!.Message).Contains("already has tenant-level data");
			var secondRestore = await Assert.ThrowsAsync<SynchronizeException>(async () => await TenantContentStore.RestoreAsync(targetRuntime, Target, Actor, folderContent));
			await Assert.That(secondRestore!.Message).Contains("already has tenant-level data");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Grouped_projects_keep_strict_single_project_export_relations_check_unchanged()
	{
		await using var runtime = await StartAsync();
		var alpha = await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, "Alpha");
		var beta = await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Source, "Beta");
		var group = await ProjectGroupStore.CreateAsync(runtime, Source, new CreateProjectGroupRequest { Name = "Shipyard", Color = "blue", Icon = "ship" });
		await ProjectGroupStore.AssignProjectAsync(runtime, Source, group.Id, alpha.Project.Id);
		await ProjectGroupStore.AssignProjectAsync(runtime, Source, group.Id, beta.Project.Id);

		var live = await MigrationBundleStore.ExportAsync(runtime, Source);
		// Per-project export succeeds for a grouped project because project groups are stored outside entity relations.
		var alphaBundle = ProjectBundle.Select(live, alpha.Project.Id);
		ProjectBundle.Validate(alphaBundle, alpha.Project.Id);

		// A cross-project entity relation is still refused by the strict single-project export check.
		var crossProject = live with
		{
			Relations =
			[
				.. live.Relations,
				new RelationRecord(alpha.Project.Id, beta.Project.Id, "relatesTo", Actor, "2026-12-10T01:23:19.741Z"),
			],
		};
		var refusal = Assert.Throws<SynchronizeException>(() => ProjectBundle.Select(crossProject, alpha.Project.Id));
		await Assert.That(refusal.Message).Contains("Invalid or external project relation");
	}

	[Test]
	public async Task Nested_project_groups_restore_cleanly_in_topological_order_regardless_of_input_order()
	{
		await using var sourceRuntime = await StartAsync();
		await using var targetRuntime = await StartAsync();

		var leafGroup = await ProjectGroupStore.CreateAsync(sourceRuntime, Source, new CreateProjectGroupRequest { Name = "Sandboxes" });
		await Task.Delay(5);
		var middleGroup = await ProjectGroupStore.CreateAsync(sourceRuntime, Source, new CreateProjectGroupRequest { Name = "Runtime" });
		await Task.Delay(5);
		var rootGroup = await ProjectGroupStore.CreateAsync(sourceRuntime, Source, new CreateProjectGroupRequest { Name = "Shipyard" });

		middleGroup = await ProjectGroupStore.EditAsync(sourceRuntime, Source, middleGroup.Id, new EditProjectGroupRequest { ParentGroupId = rootGroup.Id });
		leafGroup = await ProjectGroupStore.EditAsync(sourceRuntime, Source, leafGroup.Id, new EditProjectGroupRequest { ParentGroupId = middleGroup.Id });

		await Assert.That(string.CompareOrdinal(leafGroup.Id, middleGroup.Id)).IsLessThan(0);
		await Assert.That(string.CompareOrdinal(middleGroup.Id, rootGroup.Id)).IsLessThan(0);

		var exported = await TenantContentStore.ExportAsync(sourceRuntime, Source, Actor);
		// Force child-before-parent order with child UUIDs sorting before parent UUIDs to verify topological sorting before INSERT.
		var childFirst = exported with { ProjectGroups = [leafGroup, middleGroup, rootGroup] };

		var counts = await TenantContentStore.RestoreAsync(targetRuntime, Target, Actor, childFirst);
		await Assert.That(counts.ProjectGroups).IsEqualTo(3);

		var restored = await ProjectGroupStore.ListAsync(targetRuntime, Target);
		await Assert.That(restored.Single(g => g.Id == rootGroup.Id).ParentGroupId).IsNull();
		await Assert.That(restored.Single(g => g.Id == middleGroup.Id).ParentGroupId).IsEqualTo(rootGroup.Id);
		await Assert.That(restored.Single(g => g.Id == leafGroup.Id).ParentGroupId).IsEqualTo(middleGroup.Id);
	}
}

