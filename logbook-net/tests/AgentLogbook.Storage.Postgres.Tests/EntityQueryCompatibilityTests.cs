using System.Text.Json;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>The code compatibility of completed issues in an entity query, as the TypeScript storage driver orders them.</summary>
public class EntityQueryCompatibilityTests
{
	private const string Tenant = "tenant-query-compatibility";
	private static readonly string Repository = new('a', 64);
	private static readonly string ExactCommit = new('b', 40);

	private static async Task<NpgsqlDataSource> NewRuntimeAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static JsonElement Observation(string commit, string? version) => JsonSerializer.SerializeToElement(new
	{
		state = "available",
		repositoryIdentity = Repository,
		commitSha = commit,
		branch = "main",
		dirty = false,
		capturedAt = "2026-09-23T13:00:00.000Z",
		calculatedVersion = version is null
			? (object)new { state = "unknown", diagnostics = new[] { new { code = "prospector-calculation-failed", message = "Version is unavailable." } } }
			: new { state = "available", version, branch = "main", currentCommit = commit, isTrunkBranch = true, commitsSinceTag = 0, commitBumps = new { major = 0, minor = 0, patch = 0 } },
		fingerprint = new { repositoryIdentity = Repository, commitSha = commit, branch = "main", refsHash = new string('d', 64) },
	});

	private static JsonElement Context(string? diagnostic = null) => JsonSerializer.SerializeToElement(new
	{
		repositoryIdentity = Repository,
		commitSha = ExactCommit,
		calculatedVersion = diagnostic is null ? "1.2.3" : null,
		diagnostics = diagnostic is null ? Array.Empty<object>() : [new { code = diagnostic, message = "Version is unavailable." }],
	});

	private static async Task<EntitySummary> IssueAsync(NpgsqlDataSource runtime, string title) =>
		await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = title });

	private static Task<StatusUpdateResult> DoneAsync(NpgsqlDataSource runtime, EntitySummary issue, string commit, string? version) =>
		EntityStore.UpdateStatusAsync(runtime, Tenant, null, "alice", issue.Id, "done", Observation(commit, version));

	[Test]
	public async Task Completed_issues_take_the_places_of_completed_issues_in_the_order_of_their_compatibility_and_open_issues_keep_theirs()
	{
		await using var runtime = await NewRuntimeAsync();
		var differentMajor = await IssueAsync(runtime, "Different major");
		var open = await IssueAsync(runtime, "Open issue");
		var sameMajor = await IssueAsync(runtime, "Same major");
		var sameMinor = await IssueAsync(runtime, "Same minor");
		var exactVersion = await IssueAsync(runtime, "Exact version");
		var exactCommit = await IssueAsync(runtime, "Exact commit");
		var unknown = await IssueAsync(runtime, "Unknown version");
		await DoneAsync(runtime, differentMajor, new string('c', 40), "2.0.0");
		await DoneAsync(runtime, sameMajor, new string('d', 40), "1.3.0");
		await DoneAsync(runtime, sameMinor, new string('e', 40), "1.2.0");
		await DoneAsync(runtime, exactVersion, new string('f', 40), "1.2.3");
		await DoneAsync(runtime, exactCommit, ExactCommit, "1.2.3");
		await DoneAsync(runtime, unknown, new string('g', 40), null);

		var normal = await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "issue" });
		var ranked = await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "issue", RetrievalContext = Context() });

		var openIndex = normal.Entities.ToList().FindIndex(entity => entity.Id == open.Id);
		await Assert.That(ranked.Entities[openIndex].Id).IsEqualTo(open.Id);
		await Assert.That(ranked.Entities[openIndex].CodeCompatibility).IsNull();
		var completed = ranked.Entities.Where(entity => entity.Id != open.Id).ToList();
		await Assert.That(string.Join(",", completed.Select(entity => entity.Id))).IsEqualTo(string.Join(",", new[] { exactCommit.Id, exactVersion.Id, sameMinor.Id, sameMajor.Id, differentMajor.Id, unknown.Id }));
		await Assert.That(string.Join(",", completed.Select(entity => entity.CodeCompatibility))).IsEqualTo("exact-commit,exact-version,same-minor-version,same-major-version,different-major-version,unknown");
		await Assert.That(ranked.Total).IsEqualTo(7);
		await Assert.That(ranked.RetrievalDiagnostics!.Count).IsEqualTo(0);
	}

	[Test]
	public async Task The_exact_commit_ranks_before_the_limit_and_a_diagnostic_keeps_the_normal_order_with_unknown_compatibility()
	{
		await using var runtime = await NewRuntimeAsync();
		var first = await IssueAsync(runtime, "First");
		var second = await IssueAsync(runtime, "Second");
		await DoneAsync(runtime, first, new string('c', 40), "1.2.3");
		await DoneAsync(runtime, second, ExactCommit, "1.2.3");

		var normal = (await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "issue", Statuses = ["done"] })).Entities.Select(entity => entity.Id).ToArray();
		var limited = await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "issue", Statuses = ["done"], Limit = 1, RetrievalContext = Context() });
		var failed = await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "issue", Statuses = ["done"], RetrievalContext = Context("prospector-calculation-failed") });

		await Assert.That(limited.Total).IsEqualTo(2);
		await Assert.That(limited.Entities.Single().Id).IsEqualTo(second.Id);
		await Assert.That(limited.Entities.Single().CodeCompatibility).IsEqualTo("exact-commit");
		await Assert.That(string.Join(",", failed.Entities.Select(entity => entity.Id))).IsEqualTo(string.Join(",", normal));
		await Assert.That(string.Join(",", failed.Entities.Select(entity => entity.CodeCompatibility))).IsEqualTo("unknown,unknown");
		await Assert.That(failed.RetrievalDiagnostics!.Count).IsEqualTo(1);
	}

	[Test]
	public async Task A_query_without_a_retrieval_context_or_for_another_kind_reports_no_compatibility()
	{
		await using var runtime = await NewRuntimeAsync();
		var issue = await IssueAsync(runtime, "Done");
		await DoneAsync(runtime, issue, ExactCommit, "1.2.3");
		await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });

		var plain = await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "issue" });
		var initiatives = await EntityStore.QueryAsync(runtime, Tenant, null, new QueryEntitiesRequest { Kind = "initiative", RetrievalContext = Context() });

		await Assert.That(plain.Entities.Single().CodeCompatibility).IsNull();
		await Assert.That(plain.RetrievalDiagnostics).IsNull();
		await Assert.That(initiatives.Entities.Single().CodeCompatibility).IsNull();
	}
}
