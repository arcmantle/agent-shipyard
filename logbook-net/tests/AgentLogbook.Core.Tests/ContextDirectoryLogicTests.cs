using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests;

/// <summary>The expected values come from the TypeScript <c>mergeContextDirectory</c> and <c>filterContextDirectory</c>.</summary>
public class ContextDirectoryLogicTests
{
	private static ContextRecord Context(string key, string kind, string label, string summary = "Summary.") =>
		new("id", "ref", "sref", "u", "u", key, kind, kind == "default" ? null : key, label, $"{label} Context", summary, 1, "hash", "2026-01-01T00:00:00.000Z", "2026-01-01T00:00:00.000Z", true);

	private static ContextTermRecord Term(string term, string definition, params string[] avoid) =>
		new("id", "ref", "sref", "u", "u", term, definition, avoid, 1, "hash", "2026-01-01T00:00:00.000Z", "2026-01-01T00:00:00.000Z");

	private static ContextDetails Details(ContextRecord context, params ContextTermRecord[] terms) => new(context, terms);

	[Test]
	public async Task A_term_in_two_scopes_is_one_entry_with_both_sources_and_the_shared_source_first()
	{
		var shared = Details(Context("default:p", "project", "Project"), Term("Order", "A purchase."));
		var initiative = Details(Context("i1", "initiative", "Alpha"), Term("order", "A work item."));

		var directory = ContextDirectoryLogic.Merge(shared, [initiative]);

		var entry = directory.Terms.Single();
		await Assert.That(entry.Term).IsEqualTo("order");
		await Assert.That(entry.Sources.Select(source => source.ScopeKind).ToArray()).IsEquivalentTo(["project", "initiative"]);
		await Assert.That(entry.HasSharedSource).IsTrue();
		await Assert.That(entry.HasDuplicates).IsTrue();
		await Assert.That(entry.HasConflictingDefinitions).IsTrue();
		await Assert.That(directory.DuplicateTerms).IsEquivalentTo(["order"]);
	}

	[Test]
	public async Task Equal_definitions_in_two_scopes_do_not_conflict()
	{
		var shared = Details(Context("default:p", "project", "Project"), Term("Order", " A purchase. "));
		var initiative = Details(Context("i1", "initiative", "Alpha"), Term("Order", "a PURCHASE."));

		var entry = ContextDirectoryLogic.Merge(shared, [initiative]).Terms.Single();

		await Assert.That(entry.HasDuplicates).IsTrue();
		await Assert.That(entry.HasConflictingDefinitions).IsFalse();
	}

	[Test]
	public async Task Every_query_token_must_start_a_token_of_the_text()
	{
		var shared = Details(Context("default:p", "project", "Project"), Term("Order", "A purchase request.", "Sale"), Term("Release", "A shipped build."));
		var directory = ContextDirectoryLogic.Merge(shared, []);

		var both = ContextDirectoryLogic.Filter(directory, null, "ord pur", null);
		var inside = ContextDirectoryLogic.Filter(directory, null, "rder", null);
		var avoid = ContextDirectoryLogic.Filter(directory, null, "sal", null);

		await Assert.That(both.Terms.Select(entry => entry.Term).ToArray()).IsEquivalentTo(["Order"]);
		await Assert.That(inside.Terms).IsEmpty();
		await Assert.That(avoid.Terms.Select(entry => entry.Term).ToArray()).IsEquivalentTo(["Order"]);
	}

	[Test]
	public async Task A_view_keeps_only_the_sources_of_its_scopes_and_conflicts_only_keeps_duplicates()
	{
		var shared = Details(Context("default:p", "project", "Project"), Term("Order", "A purchase."), Term("Release", "A build."));
		var initiative = Details(Context("i1", "initiative", "Alpha"), Term("Order", "A work item."));
		var directory = ContextDirectoryLogic.Merge(shared, [initiative]);

		var global = ContextDirectoryLogic.Filter(directory, null, null, "global");
		var initiatives = ContextDirectoryLogic.Filter(directory, null, null, "initiatives");
		var conflicts = ContextDirectoryLogic.Filter(directory, true, null, null);

		await Assert.That(global.Initiatives).IsEmpty();
		await Assert.That(global.Terms.SelectMany(entry => entry.Sources).Select(source => source.ScopeKind).Distinct().ToArray()).IsEquivalentTo(["project"]);
		await Assert.That(global.DuplicateTerms).IsEmpty();
		await Assert.That(initiatives.Shared).IsNull();
		await Assert.That(initiatives.Terms.Select(entry => entry.Term).ToArray()).IsEquivalentTo(["Order"]);
		await Assert.That(conflicts.Terms.Select(entry => entry.Term).ToArray()).IsEquivalentTo(["Order"]);
		await Assert.That(conflicts.ConflictsOnly).IsTrue();
		await Assert.That(conflicts.View).IsEqualTo("all");
	}

	[Test]
	public async Task A_glossary_that_only_its_terms_match_loses_its_summary()
	{
		var shared = Details(Context("default:p", "project", "Project", "Unrelated words."), Term("Order", "A purchase."));
		var directory = ContextDirectoryLogic.Merge(shared, []);

		var result = ContextDirectoryLogic.Filter(directory, null, "  Order  ", null);

		await Assert.That(result.Query).IsEqualTo("Order");
		await Assert.That(result.Shared!.Context.Summary).IsEqualTo(string.Empty);
		await Assert.That(result.Shared.Terms.Count).IsEqualTo(1);
	}

	[Test]
	public async Task The_avoid_words_are_trimmed_without_the_term_or_repeats_and_stored_as_json()
	{
		var avoid = ContextTermRules.NormalizeAvoid(["Purchase", " order ", "purchase", "", "Buy \"now\""], "Order");

		await Assert.That(avoid).IsEquivalentTo(["Purchase", "Buy \"now\""]);
		await Assert.That(ContextTermRules.AvoidJson(avoid)).IsEqualTo("[\"Purchase\",\"Buy \\\"now\\\"\"]");
		await Assert.That(ContextTermRules.AvoidJson([])).IsEqualTo("[]");
	}
}
