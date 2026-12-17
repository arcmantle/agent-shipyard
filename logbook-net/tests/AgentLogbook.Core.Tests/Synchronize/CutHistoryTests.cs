using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Synchronize;

/// <summary>
/// A history that ends above revision 1 is valid: older versions are not available. The steps must still be contiguous from the head,
/// each patch must apply, and the head hash must match.
/// </summary>
public class CutHistoryTests
{
	private const int HeadRevision = 4;

	private static MigrationBundle Fixture() => ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;

	private static string ProjectIdOf(MigrationBundle bundle) => bundle.Chains.Entities.Single(chain => chain.Head.Kind == "project").Head.Id;

	/// <summary>Steps for the revisions from the head down to <paramref name="oldestStep"/>. The states are the texts v1 to v4.</summary>
	private static List<CanonicalDelta> Steps(CanonicalDelta template, Func<int, JsonObject> stateOf, RevisionPatchRecordKind kind, int oldestStep)
	{
		var registry = ReversePatchRegistry.For(kind);
		return [.. Enumerable.Range(oldestStep, HeadRevision - oldestStep + 1).Reverse().Select(revision =>
		{
			var patch = ReverseFieldPatch.Create(stateOf(revision), stateOf(Math.Max(revision - 1, 1)), registry);
			return template with { Id = Guid.NewGuid().ToString(), Revision = revision, PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch };
		})];
	}

	/// <summary>The bundle with the chain of one record kind replaced by a chain with head revision 4 and steps only down to <paramref name="oldestStep"/>.</summary>
	private static MigrationBundle Cut(MigrationBundle bundle, string kind, int oldestStep = 2)
	{
		var chains = bundle.Chains;
		switch (kind)
		{
			case "entity":
			{
				var chain = chains.Entities.First(candidate => candidate.Head.Kind == "issue");
				CanonicalEntityHead At(int r) => Seal(chain.Head with { Body = $"v{r}", Revision = r });
				var head = At(HeadRevision);
				return bundle with { Chains = chains with { Entities = [.. chains.Entities.Select(item => item.Head.Id == head.Id ? new CanonicalEntityChain(head, Steps(item.Deltas[0], r => ProjectBundle.EntityState(At(r)), RevisionPatchRecordKind.Entity, oldestStep)) : item)] } };
			}

			case "comment":
			{
				var chain = chains.IssueComments.Single();
				CanonicalIssueCommentHead At(int r) => Seal(chain.Head with { Body = $"v{r}", Revision = r });
				var head = At(HeadRevision);
				return bundle with { Chains = chains with { IssueComments = [new CanonicalIssueCommentChain(head, Steps(chain.Deltas[0], r => ProjectBundle.CommentState(At(r)), RevisionPatchRecordKind.IssueComment, oldestStep))] } };
			}

			case "planEntry":
			{
				// The fixture has no Plan: add one under the initiative, with one entry.
				var initiative = chains.Entities.Single(candidate => candidate.Head.Kind == "initiative");
				var plan = StableIdentity.DeriveEntity(ReferenceKind.Plan, "cut-plan");
				var entryId = StableIdentity.DeriveEntity(ReferenceKind.Plan, "cut-entry").StableId;
				var planHead = initiative.Head with { Id = plan.StableId, Reference = plan.Reference, ShortReference = null, Kind = "plan", Title = "Plan", Body = "", Status = AgentLogbook.Core.Entities.EntityRules.InitialStatus("plan"), ParentId = initiative.Head.Id };
				planHead = Seal(planHead);
				var planState = ProjectBundle.EntityState(planHead);
				var planPatch = ReverseFieldPatch.Create(planState, planState, ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
				var planChain = new CanonicalEntityChain(planHead, [initiative.Deltas[0] with { Id = Guid.NewGuid().ToString(), Revision = 1, PatchFormat = planPatch.PatchFormat, ReversePatch = planPatch.ReversePatch }]);
				CanonicalPlanEntryHead At(int r) => Seal(new CanonicalPlanEntryHead(
					entryId, CanonicalReference.Encode(ReferenceKind.PlanEntry, entryId), null, plan.StableId, initiative.Head.CreatedBy!, initiative.Head.CreatedBy!, "decision", $"v{r}", null, [], [], false, r, "",
					initiative.Head.CreatedAt, initiative.Head.CreatedAt));
				var head = At(HeadRevision);
				return bundle with { Chains = chains with { Entities = [.. chains.Entities, planChain], PlanEntries = [new CanonicalPlanEntryChain(head, Steps(initiative.Deltas[0], r => ProjectBundle.PlanEntryState(At(r)), RevisionPatchRecordKind.PlanEntry, oldestStep))] } };
			}

			case "context":
			{
				var chain = chains.Contexts.Single();
				CanonicalContextHead At(int r) => Seal(chain.Head with { Summary = $"v{r}", Revision = r });
				var head = At(HeadRevision);
				return bundle with { Chains = chains with { Contexts = [new CanonicalContextChain(head, Steps(chain.Deltas[0], r => ProjectBundle.ContextState(At(r)), RevisionPatchRecordKind.Context, oldestStep))] } };
			}

			default:
			{
				var chain = chains.ContextTerms.Single();
				CanonicalContextTermHead At(int r) => Seal(chain.Head with { Definition = $"v{r}", Revision = r });
				var head = At(HeadRevision);
				return bundle with { Chains = chains with { ContextTerms = [new CanonicalContextTermChain(head, Steps(chain.Deltas[0], r => ProjectBundle.TermState(At(r)), RevisionPatchRecordKind.ContextTerm, oldestStep))] } };
			}
		}
	}

	private static CanonicalEntityHead Seal(CanonicalEntityHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalIssueCommentHead Seal(CanonicalIssueCommentHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalPlanEntryHead Seal(CanonicalPlanEntryHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalContextHead Seal(CanonicalContextHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalContextTermHead Seal(CanonicalContextTermHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static IReadOnlyList<int> StepsOf(MigrationBundle bundle, string kind) => kind switch
	{
		"entity" => [.. bundle.Chains.Entities.First(chain => chain.Head.Kind == "issue").Deltas.Select(delta => delta.Revision)],
		"comment" => [.. bundle.Chains.IssueComments.Single().Deltas.Select(delta => delta.Revision)],
		"planEntry" => [.. bundle.Chains.PlanEntries.Single().Deltas.Select(delta => delta.Revision)],
		"context" => [.. bundle.Chains.Contexts.Single().Deltas.Select(delta => delta.Revision)],
		_ => [.. bundle.Chains.ContextTerms.Single().Deltas.Select(delta => delta.Revision)],
	};

	[Test]
	[Arguments("entity")]
	[Arguments("comment")]
	[Arguments("planEntry")]
	[Arguments("context")]
	[Arguments("term")]
	public async Task A_history_that_ends_above_revision_1_is_valid_and_round_trips_as_it_is(string kind)
	{
		var bundle = Cut(Fixture(), kind);
		var projectId = ProjectIdOf(bundle);
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-cut-").FullName, "written");

		ProjectBundle.Validate(bundle, projectId);
		ProjectArchive.Write(bundle, projectId, output, Path.GetTempPath(), includeInstructions: false, force: false);
		var again = ProjectArchive.Read(output);

		await Assert.That(StepsOf(again.Bundle, kind)).IsEquivalentTo([4, 3, 2]);
		await Assert.That(JsonSerializer.Serialize(again.Bundle, RpcWire.JsonOptions)).IsEqualTo(JsonSerializer.Serialize(bundle, RpcWire.JsonOptions));
	}

	[Test]
	[Arguments("entity")]
	[Arguments("comment")]
	[Arguments("planEntry")]
	[Arguments("context")]
	[Arguments("term")]
	public async Task A_gap_inside_the_chain_is_still_refused(string kind)
	{
		var bundle = Cut(Fixture(), kind);
		var gap = Drop(bundle, kind, revision: 3);

		var failure = Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(gap, ProjectIdOf(gap)));

		await Assert.That(failure.Message).StartsWith("Archive revision gap: ");
	}

	[Test]
	public async Task A_step_above_the_head_a_bad_patch_and_a_head_hash_mismatch_are_still_refused()
	{
		var bundle = Cut(Fixture(), "entity");
		var projectId = ProjectIdOf(bundle);
		var chain = bundle.Chains.Entities.First(candidate => candidate.Head.Kind == "issue");
		var above = chain with { Deltas = [chain.Deltas[0] with { Revision = HeadRevision + 1 }, .. chain.Deltas] };
		var bad = chain with { Deltas = [.. chain.Deltas.Select(delta => delta.Revision == 3 ? delta with { ReversePatch = [1, 1, 100] } : delta)] };
		var hash = chain with { Head = chain.Head with { ContentHash = new string('0', 64) } };
		MigrationBundle With(CanonicalEntityChain replacement) => bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(item => item.Head.Id == chain.Head.Id ? replacement : item)] } };

		var aboveFailure = Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(With(above), projectId));
		var badFailure = Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(With(bad), projectId));
		var hashFailure = Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(With(hash), projectId));

		await Assert.That(aboveFailure.Message).StartsWith("Archive revision gap: ");
		await Assert.That(badFailure.Message).Contains("payload is out of range").And.Contains(chain.Head.Reference);
		await Assert.That(hashFailure.Message).StartsWith("Archive content hash mismatch: ");
	}

	[Test]
	public async Task A_step_with_a_revision_below_1_is_refused_in_the_validation_and_in_the_merge()
	{
		var bundle = Cut(Fixture(), "context", oldestStep: 1);
		var chain = bundle.Chains.Contexts.Single();
		var below = chain with { Deltas = [.. chain.Deltas, chain.Deltas[^1] with { Id = Guid.NewGuid().ToString(), Revision = 0 }] };
		var withBelow = bundle with { Chains = bundle.Chains with { Contexts = [below] } };

		var validation = Assert.Throws<SynchronizeException>(() => ProjectBundle.Validate(withBelow, ProjectIdOf(withBelow)));
		var merge = Assert.Throws<SynchronizeException>(() => CanonicalChainMerge.Merge(withBelow.Chains, Fixture().Chains));

		await Assert.That(validation.Message).IsEqualTo($"Archive revision below 1: {chain.Head.Reference}.");
		await Assert.That(merge.Message).Contains("revision below 1");
	}

	[Test]
	public async Task The_mirror_writes_a_cut_history_with_the_same_bytes_every_time_and_the_redaction_keeps_it()
	{
		var bundle = Cut(Fixture(), "entity");
		var projectId = ProjectIdOf(bundle);
		var first = Path.Combine(Directory.CreateTempSubdirectory("logbook-cut-mirror-").FullName, "written");
		var second = Path.Combine(Directory.CreateTempSubdirectory("logbook-cut-mirror-").FullName, "written");

		var redacted = MirrorRedaction.Redact(bundle);
		ProjectArchive.Write(redacted.Bundle, projectId, first, Path.GetTempPath(), includeInstructions: true, force: true, mirror: true);
		ProjectArchive.Write(MirrorRedaction.Redact(bundle).Bundle, projectId, second, Path.GetTempPath(), includeInstructions: true, force: true, mirror: true);

		await Assert.That(StepsOf(redacted.Bundle, "entity")).IsEquivalentTo([4, 3, 2]);
		foreach (var file in Directory.EnumerateFiles(first, "*", SearchOption.AllDirectories))
		{
			await Assert.That(File.ReadAllBytes(file)).IsEquivalentTo(File.ReadAllBytes(Path.Combine(second, Path.GetRelativePath(first, file))));
		}
	}

	private static MigrationBundle Drop(MigrationBundle bundle, string kind, int revision)
	{
		var chains = bundle.Chains;
		static IReadOnlyList<CanonicalDelta> Without(IReadOnlyList<CanonicalDelta> deltas, int revision) => [.. deltas.Where(delta => delta.Revision != revision)];
		return kind switch
		{
			"entity" => bundle with { Chains = chains with { Entities = [.. chains.Entities.Select(item => item.Head.Kind == "issue" ? item with { Deltas = Without(item.Deltas, revision) } : item)] } },
			"comment" => bundle with { Chains = chains with { IssueComments = [.. chains.IssueComments.Select(item => item with { Deltas = Without(item.Deltas, revision) })] } },
			"planEntry" => bundle with { Chains = chains with { PlanEntries = [.. chains.PlanEntries.Select(item => item with { Deltas = Without(item.Deltas, revision) })] } },
			"context" => bundle with { Chains = chains with { Contexts = [.. chains.Contexts.Select(item => item with { Deltas = Without(item.Deltas, revision) })] } },
			_ => bundle with { Chains = chains with { ContextTerms = [.. chains.ContextTerms.Select(item => item with { Deltas = Without(item.Deltas, revision) })] } },
		};
	}
}
