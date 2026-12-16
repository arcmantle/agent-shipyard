using System.Text.Json;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.Entities;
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
}
