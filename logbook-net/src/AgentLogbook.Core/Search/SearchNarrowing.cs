namespace AgentLogbook.Core.Search;

/// <summary>
/// The part of a search that the database can decide before the host reads a record. Every record that the search can match
/// must also satisfy the narrowing, so it can remove records but never a match. <see cref="SearchRanking"/> makes the final decision.
/// </summary>
public abstract record SearchNarrowing
{
	/// <summary>A PostgreSQL <c>to_tsquery</c> text that the record must satisfy.</summary>
	public sealed record FullText(string TsQuery) : SearchNarrowing;

	/// <summary>A word that some word of the record must be close to by trigram similarity, which includes a record that holds the word.</summary>
	public sealed record Similar(string Word) : SearchNarrowing;

	/// <summary>Every operand must hold.</summary>
	public sealed record All(IReadOnlyList<SearchNarrowing> Operands) : SearchNarrowing;

	/// <summary>At least one operand must hold.</summary>
	public sealed record Any(IReadOnlyList<SearchNarrowing> Operands) : SearchNarrowing;

	/// <summary>
	/// The lowest trigram similarity of a word of the query to a word of a record that can still be a typo of it, as <see cref="SearchRanking"/> allows typos.
	/// A word of 8 or more characters allows two edits, which can change most of its trigrams, so it needs the lower value.
	/// The host decides the match on the records that pass.
	/// </summary>
	public static double SimilarityThreshold(string word) => word.Length >= 8 ? 0.1 : 0.2;

	/// <summary>The lowest <see cref="SimilarityThreshold"/> of the words that the narrowing holds.</summary>
	public static double SimilarityThreshold(SearchNarrowing narrowing) => narrowing switch
	{
		Similar similar => SimilarityThreshold(similar.Word),
		All all => all.Operands.Min(SimilarityThreshold),
		Any any => any.Operands.Min(SimilarityThreshold),
		_ => double.MaxValue,
	};

	/// <summary>The narrowing of the expression, or null when the database cannot narrow the read.</summary>
	public static SearchNarrowing? Of(SearchExpression expression)
	{
		if (SearchRanking.ToIndexedTsQuery(expression) is { } tsQuery)
		{
			return new FullText(tsQuery);
		}

		switch (expression)
		{
			case SearchTerm { Fuzzy: true } term:
				return new Similar(term.Value);
			case SearchAnd and:
				// A record must satisfy every operand, so an operand that cannot narrow only leaves the others to narrow.
				var narrowed = and.Operands.Select(Of).OfType<SearchNarrowing>().ToList();
				return narrowed.Count == 0 ? null : narrowed.Count == 1 ? narrowed[0] : new All(narrowed);
			case SearchOr or:
				var alternatives = or.Operands.Select(Of).ToList();
				return alternatives.Any(alternative => alternative is null) ? null : new Any(alternatives.OfType<SearchNarrowing>().ToList());
			default:
				return null;
		}
	}
}
