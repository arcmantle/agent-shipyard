using System.Text.Json.Nodes;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Tests.Synchronize;

/// <summary>The merge of two canonical bundles. A history step is only a reverse patch: the merge compares the revision, the head and the head hash, and checks no delta hash.</summary>
public class CanonicalChainMergeTests
{
	private const string User = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0006";
	private const string Stamp = "2026-12-10T01:23:19.741Z";
	private static readonly DerivedIdentity Identity = StableIdentity.DeriveContext("shared");
	private static readonly IReadOnlyList<ReversePatchField> Registry = ReversePatchRegistry.For(RevisionPatchRecordKind.Context);

	private static CanonicalContextHead Head(string title, int revision)
	{
		var head = new CanonicalContextHead(Identity.StableId, Identity.Reference, null, User, User, "shared", null, title, "Summary.", revision, "", Stamp, Stamp);
		return head with { ContentHash = ProjectBundle.HeadHash(head) };
	}

	/// <summary>A context with the titles "T1" to "T{revision}" and one reverse patch for each revision. <paramref name="lastTitle"/> replaces the title of the head.</summary>
	private static CanonicalContextChain Chain(int revision, string? lastTitle = null)
	{
		var states = Enumerable.Range(1, revision).Select(r => ProjectBundle.ContextState(Head(r == revision && lastTitle is not null ? lastTitle : $"T{r}", r))).ToList();
		var deltas = Enumerable.Range(1, revision).Select(r =>
		{
			var patch = ReverseFieldPatch.Create(states[r - 1], states[Math.Max(r - 2, 0)], Registry);
			return new CanonicalDelta($"5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d{r:D4}", r, User, Stamp, patch.PatchFormat, patch.ReversePatch);
		}).ToList();
		return new CanonicalContextChain(Head(lastTitle ?? $"T{revision}", revision), deltas);
	}

	private static CanonicalChainBundle Bundle(CanonicalContextChain chain) =>
		new([], [chain], [], [], [], null, [new UserDirectoryRecord(User, "subject", "A user", Stamp)]);

	[Test]
	public async Task The_same_revision_with_the_same_head_merges_to_one_record()
	{
		var merged = CanonicalChainMerge.Merge(Bundle(Chain(3)), Bundle(Chain(3)));

		await Assert.That(merged.Contexts.Single().Head.Revision).IsEqualTo(3);
	}

	[Test]
	public async Task A_side_that_is_ahead_wins_whichever_side_it_is()
	{
		var ahead = Bundle(Chain(3));
		var behind = Bundle(Chain(2));

		await Assert.That(CanonicalChainMerge.Merge(ahead, behind).Contexts.Single().Head.Revision).IsEqualTo(3);
		await Assert.That(CanonicalChainMerge.Merge(behind, ahead).Contexts.Single().Head.Revision).IsEqualTo(3);
	}

	[Test]
	public async Task The_same_revision_with_another_head_is_a_conflict_with_the_stored_head_hash()
	{
		var left = Bundle(Chain(2));
		var right = Bundle(Chain(2, lastTitle: "Other"));

		var conflict = Assert.Throws<SynchronizeConflictError>(() => CanonicalChainMerge.Merge(left, right));

		await Assert.That(conflict.CurrentRevision).IsEqualTo(2);
		await Assert.That(conflict.CurrentContentHash).IsEqualTo(left.Contexts.Single().Head.ContentHash);
	}

	[Test]
	public async Task A_side_that_is_ahead_but_does_not_extend_the_other_is_a_conflict()
	{
		var ahead = Bundle(Chain(3));
		var diverged = Bundle(Chain(2, lastTitle: "Other"));

		await Assert.That(() => CanonicalChainMerge.Merge(ahead, diverged)).Throws<SynchronizeConflictError>();
	}

	[Test]
	public async Task A_patch_that_cannot_be_applied_in_the_extension_is_a_synchronize_error()
	{
		var chain = Chain(3);
		var broken = chain with { Deltas = [.. chain.Deltas.Select(delta => delta.Revision == 3 ? delta with { ReversePatch = [1, 1, 100] } : delta)] };

		var failure = Assert.Throws<SynchronizeException>(() => CanonicalChainMerge.Merge(Bundle(broken), Bundle(Chain(2))));

		await Assert.That(failure.Message).IsEqualTo("Malformed reverse field patch: payload is out of range.");
	}

	[Test]
	public async Task A_side_with_a_history_that_ends_above_revision_1_still_extends_the_other_side()
	{
		var chain = Chain(4);
		var cut = chain with { Deltas = [.. chain.Deltas.Where(delta => delta.Revision >= 3)] };

		var merged = CanonicalChainMerge.Merge(Bundle(cut), Bundle(Chain(2)));

		await Assert.That(merged.Contexts.Single().Head.Revision).IsEqualTo(4);
		await Assert.That(merged.Contexts.Single().Deltas.Select(delta => delta.Revision)).IsEquivalentTo([4, 3]);
	}

	[Test]
	public async Task A_gap_between_the_head_and_the_oldest_step_is_still_a_synchronize_error()
	{
		var chain = Chain(4);
		var gap = chain with { Deltas = [.. chain.Deltas.Where(delta => delta.Revision is 4 or 2)] };

		var failure = Assert.Throws<SynchronizeException>(() => CanonicalChainMerge.Merge(Bundle(gap), Bundle(Chain(3))));

		await Assert.That(failure.Message).StartsWith("Broken delta chain");
	}

	// ---- the extension paths of the other record kinds ----

	private static readonly DerivedIdentity IssueIdentity = StableIdentity.DeriveEntity(ReferenceKind.Issue, "merge-issue");
	private static readonly DerivedIdentity CommentIdentity = As(ReferenceKind.IssueComment, "merge-comment");
	private static readonly DerivedIdentity PlanIdentity = StableIdentity.DeriveEntity(ReferenceKind.Plan, "merge-plan");
	private static readonly DerivedIdentity EntryIdentity = As(ReferenceKind.PlanEntry, "merge-entry");

	// Only entity kinds can be derived from an alias: a comment and a plan entry take the stable ID of an issue and the reference of their own kind.
	private static DerivedIdentity As(ReferenceKind kind, string alias)
	{
		var id = StableIdentity.DeriveEntity(ReferenceKind.Issue, alias).StableId;
		return new DerivedIdentity(id, CanonicalReference.Encode(kind, id));
	}

	private static List<CanonicalDelta> DeltasOf(List<JsonObject> states, RevisionPatchRecordKind kind) =>
		[.. Enumerable.Range(1, states.Count).Select(r =>
		{
			var patch = ReverseFieldPatch.Create(states[r - 1], states[Math.Max(r - 2, 0)], ReversePatchRegistry.For(kind));
			return new CanonicalDelta($"5a1f0f55-3b0e-4a39-9d1a-7d2c1c1e{r:D4}", r, User, Stamp, patch.PatchFormat, patch.ReversePatch);
		})];

	private static CanonicalEntityHead IssueHead(string title, int revision)
	{
		var head = new CanonicalEntityHead(IssueIdentity.StableId, IssueIdentity.Reference, null, User, User, "issue", title, "Body.", "authored", null, null, null, "todo", null, null, false, revision, "", Stamp, Stamp);
		return head with { ContentHash = ProjectBundle.HeadHash(head) };
	}

	private static CanonicalEntityChain IssueChain(int revision, string? lastTitle = null)
	{
		var states = Enumerable.Range(1, revision).Select(r => ProjectBundle.EntityState(IssueHead(r == revision && lastTitle is not null ? lastTitle : $"T{r}", r))).ToList();
		return new CanonicalEntityChain(IssueHead(lastTitle ?? $"T{revision}", revision), DeltasOf(states, RevisionPatchRecordKind.Entity));
	}

	private static CanonicalIssueCommentChain CommentChain(int revision, string? lastBody = null)
	{
		CanonicalIssueCommentHead HeadOf(string body, int r)
		{
			var head = new CanonicalIssueCommentHead(CommentIdentity.StableId, CommentIdentity.Reference, null, IssueIdentity.StableId, User, User, body, [], false, r, "", Stamp, Stamp);
			return head with { ContentHash = ProjectBundle.HeadHash(head) };
		}

		var states = Enumerable.Range(1, revision).Select(r => ProjectBundle.CommentState(HeadOf(r == revision && lastBody is not null ? lastBody : $"B{r}", r))).ToList();
		return new CanonicalIssueCommentChain(HeadOf(lastBody ?? $"B{revision}", revision), DeltasOf(states, RevisionPatchRecordKind.IssueComment));
	}

	private static CanonicalPlanEntryChain EntryChain(int revision, string? lastBody = null)
	{
		CanonicalPlanEntryHead HeadOf(string body, int r)
		{
			var head = new CanonicalPlanEntryHead(EntryIdentity.StableId, EntryIdentity.Reference, null, PlanIdentity.StableId, User, User, "decision", body, null, [], [], false, r, "", Stamp, Stamp);
			return head with { ContentHash = ProjectBundle.HeadHash(head) };
		}

		var states = Enumerable.Range(1, revision).Select(r => ProjectBundle.PlanEntryState(HeadOf(r == revision && lastBody is not null ? lastBody : $"B{r}", r))).ToList();
		return new CanonicalPlanEntryChain(HeadOf(lastBody ?? $"B{revision}", revision), DeltasOf(states, RevisionPatchRecordKind.PlanEntry));
	}

	private static CanonicalEntityChain Plain(string id, string reference, string kind, string alias)
	{
		var head = new CanonicalEntityHead(id, reference, null, User, User, kind, alias, "", "authored", null, null, null, "todo", null, null, false, 1, "", Stamp, Stamp);
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var state = ProjectBundle.EntityState(head);
		var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		return new CanonicalEntityChain(head, [new CanonicalDelta($"5a1f0f55-3b0e-4a39-9d1a-7d2c1c1f{kind.Length:D4}", 1, User, Stamp, patch.PatchFormat, patch.ReversePatch)]);
	}

	private static CanonicalChainBundle Records(
		IReadOnlyList<CanonicalEntityChain>? entities = null, IReadOnlyList<CanonicalIssueCommentChain>? comments = null, IReadOnlyList<CanonicalPlanEntryChain>? entries = null) =>
		new(entities ?? [], [], [], comments ?? [], entries ?? [], null, [new UserDirectoryRecord(User, "subject", "A user", Stamp)]);

	[Test]
	public async Task An_entity_chain_that_is_ahead_extends_the_other_and_a_diverged_one_is_a_conflict()
	{
		var merged = CanonicalChainMerge.Merge(Records([IssueChain(3)]), Records([IssueChain(2)]));

		await Assert.That(merged.Entities.Single().Head.Revision).IsEqualTo(3);
		await Assert.That(() => CanonicalChainMerge.Merge(Records([IssueChain(3)]), Records([IssueChain(2, lastTitle: "Other")]))).Throws<SynchronizeConflictError>();
	}

	[Test]
	public async Task An_issue_comment_chain_that_is_ahead_extends_the_other_and_a_diverged_one_is_a_conflict()
	{
		var issue = IssueChain(1);
		var merged = CanonicalChainMerge.Merge(Records([issue], comments: [CommentChain(3)]), Records([issue], comments: [CommentChain(2)]));

		await Assert.That(merged.IssueComments.Single().Head.Revision).IsEqualTo(3);
		await Assert.That(() => CanonicalChainMerge.Merge(Records([issue], comments: [CommentChain(3)]), Records([issue], comments: [CommentChain(2, lastBody: "Other")]))).Throws<SynchronizeConflictError>();
	}

	[Test]
	public async Task A_plan_entry_chain_that_is_ahead_extends_the_other_and_a_diverged_one_is_a_conflict()
	{
		var plan = Plain(PlanIdentity.StableId, PlanIdentity.Reference, "plan", "Plan");
		var merged = CanonicalChainMerge.Merge(Records([plan], entries: [EntryChain(3)]), Records([plan], entries: [EntryChain(2)]));

		await Assert.That(merged.PlanEntries.Single().Head.Revision).IsEqualTo(3);
		await Assert.That(() => CanonicalChainMerge.Merge(Records([plan], entries: [EntryChain(3)]), Records([plan], entries: [EntryChain(2, lastBody: "Other")]))).Throws<SynchronizeConflictError>();
	}
}
