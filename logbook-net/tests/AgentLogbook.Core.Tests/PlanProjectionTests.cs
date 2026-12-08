using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests;

/// <summary>The expected values come from the TypeScript <c>projectProposedPlan</c> and <c>computeProposedPlanSnapshotDigest</c>.</summary>
public class PlanProjectionTests
{
	private static EntityRecord Plan(string body, string reference = "PLAN_ABC", string title = "Plan") =>
		new("1", reference, "PLAN_X", "u", "u", "plan", title, "in-progress", body, "authored", null, null, null, 1, "hash", "2026-01-01T00:00:00.000Z", "2026-01-01T00:00:00.000Z");

	private static PlanEntryRecord Entry(string id, string role, string body, string createdAt, string? scopeDirection = null, bool tombstone = false, params string[] supersedes) =>
		new(id, $"PLAN_ENTRY_{id}", $"PE_{id}", "1", "u", "u", role, tombstone ? null : body, scopeDirection, [], supersedes, tombstone, 1, "hash", createdAt, createdAt);

	[Test]
	[Arguments("## Goal\n\nShip it.\n\n## Context\n\nBecause.", "Ship it.", "Because.")]
	[Arguments("## Goal\nShip it.\nTwo lines.\n## Context\nBecause.\nAlso.\n", "Ship it.", "Because.")]
	[Arguments("## Goal   \r\nShip it.\r\n\r\n## Context\r\nBecause.", "Ship it.", "Because.")]
	[Arguments("No headings here.", "", "")]
	[Arguments("## Context\n\n## Goal\n\nLate goal.", "Late goal.", "")]
	[Arguments("## Goal\n\n\n\nGap before text.", "Gap before text.", "")]
	[Arguments("## Goal\u2028After separator.\u2028## Context\u2028Ctx", "", "")]
	[Arguments("## Goal\n\u00a0\ufeff Trim me \u3000\n", "Trim me", "")]
	public async Task The_goal_and_the_context_are_the_first_line_after_each_heading(string body, string goal, string context)
	{
		var proposed = PlanProjection.ProjectProposed(Plan(body), []);

		await Assert.That(proposed.Goal).IsEqualTo(goal);
		await Assert.That(proposed.Context).IsEqualTo(context);
	}

	[Test]
	public async Task The_digest_is_the_digest_of_the_active_entries_by_group()
	{
		var entries = new[]
		{
			Entry("a", "decision", "Use PostgreSQL.\nLine two", "2026-01-01T00:00:01.000Z"),
			Entry("b", "scope", "In", "2026-01-01T00:00:02.000Z", "included"),
			Entry("c", "scope", "Also in \u2028 sep", "2026-01-01T00:00:03.000Z", "included"),
		};

		var proposed = PlanProjection.ProjectProposed(Plan("## Goal\n\nGoal\n\n## Context\n\nCtx", title: "Plan \"quoted\" é"), entries);

		await Assert.That(proposed.SnapshotDigest).IsEqualTo("0a4ca2f7c1722a14902841ea2f3a350cd6e3ca0192d6349169dd43f18fa0784a");
		await Assert.That(proposed.Current.Select(group => group.Key)).IsEquivalentTo(["decisions", "includedScope"]);
		await Assert.That(proposed.HasActiveQuestions).IsFalse();
	}

	[Test]
	public async Task A_plan_without_entries_has_the_digest_of_an_empty_state()
	{
		var proposed = PlanProjection.ProjectProposed(Plan(string.Empty, title: "Empty"), []);

		await Assert.That(proposed.SnapshotDigest).IsEqualTo("3b39a0282ca841ddb3cf1743bcd40b09c8df89daa7e56a50ff81b8d1cec4604c");
		await Assert.That(proposed.Current).IsEmpty();
	}

	[Test]
	public async Task Superseded_entries_and_deleted_entries_are_not_current()
	{
		var entries = new[]
		{
			Entry("q", "question", "Which engine?", "2026-01-01T00:00:01.000Z"),
			Entry("d", "decision", "PostgreSQL", "2026-01-01T00:00:02.000Z", null, false, "q"),
			Entry("x", "constraint", "Gone", "2026-01-01T00:00:03.000Z", null, true),
		};

		var current = PlanProjection.ProjectCurrent(entries);
		var proposed = PlanProjection.ProjectProposed(Plan("body"), entries);

		await Assert.That(current.Single(group => group.Key == "questions").Entries).IsEmpty();
		await Assert.That(current.Single(group => group.Key == "decisions").Entries.Select(entry => entry.Id)).IsEquivalentTo(["d"]);
		await Assert.That(current.Single(group => group.Key == "constraints").Entries).IsEmpty();
		await Assert.That(proposed.HasActiveQuestions).IsFalse();
	}

	[Test]
	public async Task An_active_question_blocks_confirmation_and_the_entries_are_ordered_by_creation()
	{
		var entries = new[]
		{
			Entry("b", "question", "Second", "2026-01-01T00:00:02.000Z"),
			Entry("a", "question", "First", "2026-01-01T00:00:01.000Z"),
		};

		var proposed = PlanProjection.ProjectProposed(Plan("body"), entries);

		await Assert.That(proposed.HasActiveQuestions).IsTrue();
		await Assert.That(proposed.Current.Single().Entries.Select(entry => entry.Id)).IsEquivalentTo(["a", "b"]);
	}

	[Test]
	public async Task Referenced_entities_come_from_the_active_entries_without_duplicates()
	{
		var entries = new[]
		{
			Entry("a", "constraint", "One", "2026-01-01T00:00:01.000Z") with { ReferencedEntityIds = ["e1", "e2"] },
			Entry("b", "constraint", "Two", "2026-01-01T00:00:02.000Z") with { ReferencedEntityIds = ["e2", "e3"] },
			Entry("c", "constraint", "Deleted", "2026-01-01T00:00:03.000Z", null, true) with { ReferencedEntityIds = ["e4"] },
		};

		await Assert.That(PlanProjection.ActiveReferencedEntityIds(entries)).IsEquivalentTo(["e1", "e2", "e3"]);
	}

	[Test]
	public async Task Version_coverage_groups_observations_by_calculated_version()
	{
		static CompletionObservation Observation(string issue, string state, string? version, string capturedAt) =>
			new("o", issue, 1, null, null, null, null, capturedAt, state, version, []);

		var coverage = VersionCoverageDerivation.Derive(
		[
			Observation("i1", "calculated", "1.2.0", "2026-01-01T00:00:01.000Z"),
			Observation("i2", "calculated", "1.2.0", "2026-01-01T00:00:05.000Z"),
			Observation("i2", "calculated", "1.2.0", "2026-01-01T00:00:03.000Z"),
			Observation("i3", "unavailable", null, "2026-01-01T00:00:02.000Z"),
		]);

		await Assert.That(coverage).IsEquivalentTo(
		[
			new VersionCoverage("calculated", "1.2.0", 2, "2026-01-01T00:00:05.000Z"),
			new VersionCoverage("unavailable", null, 1, "2026-01-01T00:00:02.000Z"),
		]);
	}
}
