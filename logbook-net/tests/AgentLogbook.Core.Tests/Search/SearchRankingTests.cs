using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Search;

namespace AgentLogbook.Core.Tests.Search;

public class SearchRankingTests
{
	private static SearchExpression Parse(string query) => SearchQueryParser.Parse(query).Expression!;

	private static SearchDocument Document(string title, string body = "", string reference = "ISS_AAAAAAAAAAAAAAAAAAAAAAAAAA", string updatedAt = "2026-01-01T00:00:00.000Z", string sourceId = "00000000-0000-4000-8000-000000000001") =>
		new("entity", sourceId, reference, "ISS_AAAAAA", title, null, null, "project", "Project", "todo", updatedAt, body);

	[Test]
	[Arguments("alpha", true)]
	[Arguments("alhpa", true)]
	[Arguments("alp", false)]
	[Arguments("alp*", true)]
	[Arguments("-alpha", false)]
	[Arguments("-zzzz", true)]
	[Arguments("\"alpha beta\"", true)]
	[Arguments("\"beta alpha\"", false)]
	[Arguments("alpha NEAR/2 beta", true)]
	[Arguments("alpha NEAR gamma", false)]
	[Arguments("gamma NEAR/1 delta", false)]
	[Arguments("one NEAR/1 six", false)]
	[Arguments("one NEAR/5 six", true)]
	[Arguments("alpha AND delta", true)]
	[Arguments("alpha AND zzzz", false)]
	[Arguments("alpha OR delta", true)]
	public async Task An_expression_matches_the_words_of_the_title_and_the_body(string query, bool expected)
	{
		await Assert.That(SearchRanking.Matches("Alpha beta", "Gamma later, then delta far away from all of it. One two three four five six.", Parse(query))).IsEqualTo(expected);
	}

	[Test]
	public async Task A_typo_is_allowed_by_word_length_and_a_strict_term_has_none()
	{
		// 3 letters: none. 4 to 7 letters: one edit. 8 or more: two edits. A swap of two letters is one edit.
		await Assert.That(SearchRanking.Matches("cat", "", Parse("cta"))).IsFalse();
		await Assert.That(SearchRanking.Matches("ledger", "", Parse("ledegr"))).IsTrue();
		await Assert.That(SearchRanking.Matches("ledger", "", Parse("ledxxr"))).IsFalse();
		await Assert.That(SearchRanking.Matches("deployment", "", Parse("deployemnx"))).IsTrue();
		await Assert.That(SearchRanking.Matches("ledger", "", Parse("-ledegr"))).IsTrue();
	}

	[Test]
	public async Task The_phrase_check_reads_the_distinct_words_of_the_text_in_order_of_first_appearance()
	{
		// The search removes repeated words before it looks for the phrase, so "one two one three" has the words one, two, three.
		await Assert.That(SearchRanking.Matches("one two one three", "", Parse("\"two three\""))).IsTrue();
		await Assert.That(SearchRanking.Matches("one two one three", "", Parse("\"one one\""))).IsTrue();
	}

	[Test]
	public async Task The_rank_is_identity_then_whole_title_then_title_word_then_body()
	{
		var expression = Parse("zebra");

		await Assert.That(SearchRanking.Rank(Document("Zebra"), "zebra", expression)!.MatchRank).IsEqualTo(2);
		await Assert.That(SearchRanking.Rank(Document("The zebra crossing"), "zebra", expression)!.MatchRank).IsEqualTo(3);
		await Assert.That(SearchRanking.Rank(Document("Other", "A zebra"), "zebra", expression)!.MatchRank).IsEqualTo(4);
		await Assert.That(SearchRanking.Rank(Document("Other", "Nothing"), "zebra", expression)).IsNull();
		await Assert.That(SearchRanking.Rank(Document("Other"), "iss_aaaa", Parse("iss_aaaa"))!.MatchField).IsEqualTo("identity");
		await Assert.That(SearchRanking.Rank(Document("Other"), "00000000-0000", Parse("00000000-0000"))!.MatchRank).IsEqualTo(0);
	}

	[Test]
	public async Task Equal_ranks_are_ordered_by_compatibility_when_it_applies_then_newest_then_reference()
	{
		var older = new RankedSearchDocument(Document("A", updatedAt: "2026-01-01T00:00:00.000Z", reference: "ISS_B"), "title", 3, CodeCompatibility.Unknown);
		var newer = new RankedSearchDocument(Document("A", updatedAt: "2026-02-01T00:00:00.000Z", reference: "ISS_A"), "title", 3, CodeCompatibility.ExactVersion);
		var exact = new RankedSearchDocument(Document("A", updatedAt: "2025-01-01T00:00:00.000Z", reference: "ISS_C"), "title", 3, CodeCompatibility.ExactCommit);
		var sameTimeA = new RankedSearchDocument(Document("A", reference: "ISS_A"), "title", 3, null);
		var sameTimeB = new RankedSearchDocument(Document("A", reference: "ISS_B"), "title", 3, null);

		await Assert.That(SearchRanking.Compare(exact, newer, compareCompatibility: true)).IsLessThan(0);
		await Assert.That(SearchRanking.Compare(exact, newer, compareCompatibility: false)).IsGreaterThan(0);
		await Assert.That(SearchRanking.Compare(newer, older, compareCompatibility: true)).IsLessThan(0);
		await Assert.That(SearchRanking.Compare(sameTimeA, sameTimeB, compareCompatibility: true)).IsLessThan(0);
		await Assert.That(SearchRanking.Compare(older with { MatchRank = 2 }, exact, compareCompatibility: true)).IsLessThan(0);
	}

	[Test]
	[Arguments(null, 5, 5)]
	[Arguments(null, 50, 20)]
	[Arguments(3.0, 5, 3)]
	[Arguments(2.5, 5, 2)]
	[Arguments(0.0, 5, 0)]
	[Arguments(-1.0, 5, 4)]
	[Arguments(-9.0, 5, 0)]
	[Arguments(99.0, 50, 20)]
	public async Task The_result_count_follows_a_slice_of_at_most_twenty(double? limit, int available, int expected)
	{
		await Assert.That(SearchRanking.ResultCount(limit, available)).IsEqualTo(expected);
	}

	[Test]
	[Arguments("alpha", null)]
	[Arguments("alpha*", "alpha:*")]
	[Arguments("-alpha", null)]
	[Arguments("-alpha beta", null)]
	[Arguments("\"alpha beta\"", "alpha <-> beta")]
	[Arguments("alpha NEAR beta", null)]
	[Arguments("led* OR \"alpha beta\"", "(led:*) | (alpha <-> beta)")]
	[Arguments("led* \"alpha beta\"", "(led:*) & (alpha <-> beta)")]
	[Arguments("led* alpha", null)]
	public async Task The_full_text_query_is_built_only_when_every_operand_can_narrow_the_read(string query, string? expected)
	{
		await Assert.That(SearchRanking.ToIndexedTsQuery(Parse(query))).IsEqualTo(expected);
	}

	[Test]
	public async Task An_exact_match_ranks_above_a_match_that_needs_a_typo_correction()
	{
		var expression = Parse("interactively");
		var exactBody = SearchRanking.Rank(Document("Other", "Run it interactively."), "interactively", expression)!;
		var typoTitle = SearchRanking.Rank(Document("An interactive tool"), "interactively", expression)!;

		await Assert.That(exactBody.MatchRank).IsEqualTo(4);
		await Assert.That(typoTitle.MatchRank).IsEqualTo(3 + SearchRanking.ApproximateRankOffset);
		await Assert.That(SearchRanking.Compare(exactBody, typoTitle, compareCompatibility: false)).IsLessThan(0);
	}

	[Test]
	[Arguments("alpha", "Fuzzy:alpha")]
	[Arguments("alpha beta", "All(Fuzzy:alpha,Fuzzy:beta)")]
	[Arguments("alpha OR beta", "Any(Fuzzy:alpha,Fuzzy:beta)")]
	[Arguments("alpha led*", "All(Fuzzy:alpha,Text:led:*)")]
	[Arguments("alpha -beta", "Fuzzy:alpha")]
	[Arguments("alpha OR -beta", null)]
	[Arguments("-alpha", null)]
	[Arguments("led*", "Text:led:*")]
	public async Task The_database_narrows_a_typo_tolerant_word_by_trigram_similarity_and_never_narrows_a_negation(string query, string? expected)
	{
		static string Describe(SearchNarrowing narrowing) => narrowing switch
		{
			SearchNarrowing.FullText text => $"Text:{text.TsQuery}",
			SearchNarrowing.Similar similar => $"Fuzzy:{similar.Word}",
			SearchNarrowing.All all => $"All({string.Join(",", all.Operands.Select(Describe))})",
			SearchNarrowing.Any any => $"Any({string.Join(",", any.Operands.Select(Describe))})",
			_ => throw new InvalidOperationException(),
		};

		await Assert.That(SearchNarrowing.Of(Parse(query)) is { } narrowing ? Describe(narrowing) : null).IsEqualTo(expected);
	}

	[Test]
	public async Task A_body_result_has_a_snippet_of_160_characters_and_a_highlight_inside_it()
	{
		var early = SearchRanking.ToResult(SearchRanking.Rank(Document("Other", "The zebra runs."), "zebra", Parse("zebra"))!, Parse("zebra"));
		var late = SearchRanking.ToResult(SearchRanking.Rank(Document("Other", $"{new string('x', 170)} zebra"), "zebra", Parse("zebra"))!, Parse("zebra"));
		var title = SearchRanking.ToResult(SearchRanking.Rank(Document("Zebra"), "zebra", Parse("zebra"))!, Parse("zebra"));

		await Assert.That(early.Snippet!.Highlights.Single()).IsEqualTo(new SearchHighlight(4, 9));
		await Assert.That(late.Snippet!.Text.Length).IsEqualTo(160);
		await Assert.That(late.Snippet.Highlights).IsEmpty();
		await Assert.That(title.Snippet).IsNull();
	}

	[Test]
	[Arguments("Some **bold** and *italic* text", "Some bold and italic text")]
	[Arguments("# Heading\n\nParagraph one.\n\nParagraph two.", "Heading Paragraph one. Paragraph two.")]
	[Arguments("- one\n- two\n- three", "one two three")]
	[Arguments("1. first\n2. second", "first second")]
	[Arguments("[the docs](https://example.com/docs) here", "the docs here")]
	[Arguments("`code` & <b>html</b> \"quoted\" it's", "code & html \"quoted\" it's")]
	[Arguments("```ts\nconst a = 1 < 2;\n```", "const a = 1 < 2;")]
	[Arguments("> quoted\n> text", "quoted text")]
	[Arguments("| a | b |\n| - | - |\n| c | d |", "a b c d")]
	[Arguments("~~gone~~ kept", "gone kept")]
	[Arguments("  \n\t spaced   out \n ", "spaced out")]
	[Arguments("&#65; &#x42; &amp;", "A B &")]
	[Arguments("", "")]
	public async Task The_visible_text_of_Markdown_has_no_markup_and_one_space_between_words(string markdown, string expected)
	{
		await Assert.That(VisibleMarkdown.ToText(markdown)).IsEqualTo(expected);
	}
}
