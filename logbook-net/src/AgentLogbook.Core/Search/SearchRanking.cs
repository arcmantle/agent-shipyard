using System.Globalization;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Search;

/// <summary>A record that a search can find, as the database lists it. <see cref="Body"/> is the visible text of the body.</summary>
public sealed record SearchDocument(
	string SourceType,
	string SourceId,
	string Reference,
	string ShortReference,
	string Title,
	string? ParentId,
	string? ParentLabel,
	string ProjectId,
	string ProjectLabel,
	string? StatusOrRole,
	string UpdatedAt,
	string Body);

/// <summary>
/// A document that matches, with the rank of its match. Rank 0 is an identity match, 2 a whole title, 3 a word of the title, 4 a word of the body.
/// A match that needs a typo correction adds <see cref="SearchRanking.ApproximateRankOffset"/>, so every exact match ranks above every approximate match.
/// </summary>
public sealed record RankedSearchDocument(SearchDocument Document, string MatchField, int MatchRank, CodeCompatibility? CodeCompatibility);

/// <summary>
/// Matching, ordering and result building of search. The database narrows the documents with a full-text query (<see cref="ToIndexedTsQuery"/>);
/// this class then decides the match on the visible text, so a typo, a negation or a near match works the same for every record kind.
/// </summary>
public static class SearchRanking
{
	/// <summary>The rank that a match adds when it holds only by a typo correction.</summary>
	public const int ApproximateRankOffset = 10;

	/// <summary>The PostgreSQL <c>to_tsquery</c> text that every match of the expression must satisfy, or null when the expression cannot narrow the database read.</summary>
	public static string? ToIndexedTsQuery(SearchExpression expression)
	{
		switch (expression)
		{
			case SearchTerm term:
				return term.Fuzzy ? null : term.Value;
			case SearchPhrase phrase:
				return phrase.Value.Replace(" ", " <-> ", StringComparison.Ordinal);
			case SearchPrefix prefix:
				return $"{prefix.Value}:*";
			case SearchAnd and:
				return JoinOperands(and.Operands, " & ");
			case SearchOr or:
				return JoinOperands(or.Operands, " | ");
			default:
				return null;
		}
	}

	private static string? JoinOperands(IReadOnlyList<SearchExpression> operands, string separator)
	{
		var queries = operands.Select(ToIndexedTsQuery).ToList();
		return queries.All(query => query is not null) ? string.Join(separator, queries.Select(query => $"({query})")) : null;
	}

	/// <summary>The ranked form of a document, or null when it does not match. <paramref name="query"/> is the trimmed query text.</summary>
	public static RankedSearchDocument? Rank(SearchDocument document, string query, SearchExpression expression)
	{
		if (IsIdentityMatch(document, query))
		{
			return new RankedSearchDocument(document, "identity", 0, null);
		}

		if (!Matches(document.Title, document.Body, expression))
		{
			return null;
		}

		var offset = Matches(document.Title, document.Body, expression, allowTypos: false) ? 0 : ApproximateRankOffset;
		var normalizedQuery = string.Join(' ', SearchText.Terms(query));
		if (string.Join(' ', SearchText.Terms(document.Title)) == normalizedQuery)
		{
			return new RankedSearchDocument(document, "title", 2 + offset, null);
		}

		return Matches(document.Title, string.Empty, expression)
			? new RankedSearchDocument(document, "title", 3 + offset, null)
			: new RankedSearchDocument(document, "body", 4 + offset, null);
	}

	/// <summary>The order of results: match rank, then (when the workspace has no diagnostic) code compatibility, then newest first, then reference.</summary>
	public static int Compare(RankedSearchDocument left, RankedSearchDocument right, bool compareCompatibility)
	{
		var rankDifference = left.MatchRank - right.MatchRank;
		if (rankDifference != 0)
		{
			return rankDifference;
		}

		if (compareCompatibility)
		{
			var compatibilityDifference = (left.CodeCompatibility ?? CodeCompatibility.Unknown).CompareTo(right.CodeCompatibility ?? CodeCompatibility.Unknown);
			if (compatibilityDifference != 0)
			{
				return compatibilityDifference;
			}
		}

		var updateDifference = CompareText(right.Document.UpdatedAt, left.Document.UpdatedAt);
		return updateDifference != 0 ? updateDifference : CompareText(left.Document.Reference, right.Document.Reference);
	}

	/// <summary>The culture-aware order of the invariant culture.</summary>
#pragma warning disable CA1309 // The order of results uses the culture rules.
	private static int CompareText(string left, string right) => string.Compare(left, right, CultureInfo.InvariantCulture, CompareOptions.None);
#pragma warning restore CA1309

	/// <summary>The number of results to keep: the smaller of the limit and <see cref="SearchRpc.MaximumResults"/>, as <c>Array.slice(0, n)</c> reads it.</summary>
	public static int ResultCount(double? limit, int available)
	{
		var count = Math.Min(limit ?? SearchRpc.MaximumResults, SearchRpc.MaximumResults);
		var end = (int)Math.Truncate(count);
		return end < 0 ? Math.Max(available + end, 0) : Math.Min(end, available);
	}

	public static SearchResult ToResult(RankedSearchDocument ranked, SearchExpression expression)
	{
		var document = ranked.Document;
		return new SearchResult(
			$"{document.SourceType}:{document.SourceId}",
			new SearchResultIdentity(document.SourceType, document.SourceId, document.Reference, document.ShortReference),
			document.Title,
			string.IsNullOrEmpty(document.ParentLabel) ? null : document.ParentLabel,
			document.ProjectId,
			document.ProjectLabel,
			string.IsNullOrEmpty(document.StatusOrRole) ? null : document.StatusOrRole,
			document.UpdatedAt,
			ToNavigationTarget(document),
			new SearchMatch(ranked.MatchField),
			ranked.CodeCompatibility is { } compatibility ? CodeCompatibilityRules.ToWire(compatibility) : null,
			ranked.MatchField == "body" ? CreateSnippet(document.Body, expression) : null);
	}

	private static bool IsIdentityMatch(SearchDocument document, string query)
	{
		var normalized = query.ToLowerInvariant();
		return new[] { document.SourceId, document.Reference, document.ShortReference }
			.Select(value => value.ToLowerInvariant())
			.Any(value => value == normalized || value.StartsWith(normalized, StringComparison.Ordinal));
	}

	/// <summary>True when the expression matches the words of the title and the body together.</summary>
	public static bool Matches(string title, string body, SearchExpression expression, bool allowTypos = true)
	{
		var titleTerms = SearchText.Terms(title);
		var bodyTerms = SearchText.Terms(body);
		var documentTerms = titleTerms.Concat(bodyTerms).Distinct(StringComparer.Ordinal).ToList();
		return Matches(titleTerms, bodyTerms, documentTerms, expression, allowTypos);
	}

	private static bool Matches(IReadOnlyList<string> titleTerms, IReadOnlyList<string> bodyTerms, IReadOnlyList<string> documentTerms, SearchExpression expression, bool allowTypos) => expression switch
	{
		SearchTerm term => documentTerms.Contains(term.Value) || (allowTypos && term.Fuzzy && documentTerms.Any(documentTerm => IsPermittedTypo(term.Value, documentTerm))),
		SearchPhrase phrase => MatchesPhrase(titleTerms, phrase.Value) || MatchesPhrase(bodyTerms, phrase.Value),
		SearchPrefix prefix => documentTerms.Any(term => term.StartsWith(prefix.Value, StringComparison.Ordinal)),
		SearchAnd and => and.Operands.All(operand => Matches(titleTerms, bodyTerms, documentTerms, operand, allowTypos)),
		SearchOr or => or.Operands.Any(operand => Matches(titleTerms, bodyTerms, documentTerms, operand, allowTypos)),
		SearchNot not => !Matches(titleTerms, bodyTerms, documentTerms, not.Operand, allowTypos),
		SearchNear near => MatchesNear(titleTerms, near) || MatchesNear(bodyTerms, near),
		_ => false,
	};

	private static bool MatchesPhrase(IReadOnlyList<string> documentTerms, string phrase)
	{
		var phraseTerms = SearchText.Terms(phrase);
		return phraseTerms.Count > 0 && Enumerable.Range(0, documentTerms.Count).Any(index => StartsAt(documentTerms, phraseTerms, index));
	}

	private static bool StartsAt(IReadOnlyList<string> documentTerms, IReadOnlyList<string> terms, int index) =>
		terms.Select((term, offset) => (term, offset)).All(pair => index + pair.offset < documentTerms.Count && documentTerms[index + pair.offset] == pair.term);

	private static bool MatchesNear(IReadOnlyList<string> documentTerms, SearchNear near)
	{
		var leftTerms = SearchText.Terms(OperandText(near.Left));
		var rightTerms = SearchText.Terms(OperandText(near.Right));
		var allowed = near.Distance + Math.Max(leftTerms.Count, rightTerms.Count);
		return Enumerable.Range(0, documentTerms.Count).Any(leftIndex => StartsAt(documentTerms, leftTerms, leftIndex)
			&& Enumerable.Range(0, documentTerms.Count).Any(rightIndex => StartsAt(documentTerms, rightTerms, rightIndex) && Math.Abs(rightIndex - leftIndex) <= allowed));
	}

	private static string OperandText(SearchExpression operand) => operand switch
	{
		SearchTerm term => term.Value,
		SearchPhrase phrase => phrase.Value,
		_ => string.Empty,
	};

	/// <summary>A document word that is one or two edits from the query word (two for a word of 8 or more characters, one for 4 or more, none for less).</summary>
	private static bool IsPermittedTypo(string queryTerm, string documentTerm)
	{
		var maximumDistance = queryTerm.Length >= 8 ? 2 : queryTerm.Length >= 4 ? 1 : 0;
		if (maximumDistance == 0)
		{
			return false;
		}

		var distance = DamerauLevenshteinDistance(queryTerm, documentTerm);
		return distance > 0 && distance <= maximumDistance;
	}

	private static int DamerauLevenshteinDistance(string source, string target)
	{
		var sourceCharacters = source.EnumerateRunes().Select(rune => rune.Value).ToArray();
		var targetCharacters = target.EnumerateRunes().Select(rune => rune.Value).ToArray();
		var maximumDistance = sourceCharacters.Length + targetCharacters.Length;
		var matrix = new int[sourceCharacters.Length + 2, targetCharacters.Length + 2];
		matrix[0, 0] = maximumDistance;
		for (var sourceIndex = 0; sourceIndex <= sourceCharacters.Length; sourceIndex++)
		{
			matrix[sourceIndex + 1, 0] = maximumDistance;
			matrix[sourceIndex + 1, 1] = sourceIndex;
		}

		for (var targetIndex = 0; targetIndex <= targetCharacters.Length; targetIndex++)
		{
			matrix[0, targetIndex + 1] = maximumDistance;
			matrix[1, targetIndex + 1] = targetIndex;
		}

		var lastSeen = new Dictionary<int, int>();
		for (var sourceIndex = 1; sourceIndex <= sourceCharacters.Length; sourceIndex++)
		{
			var lastMatchIndex = 0;
			for (var targetIndex = 1; targetIndex <= targetCharacters.Length; targetIndex++)
			{
				var matchingSourceIndex = lastSeen.GetValueOrDefault(targetCharacters[targetIndex - 1], 0);
				var matchingTargetIndex = lastMatchIndex;
				var substitutionCost = sourceCharacters[sourceIndex - 1] == targetCharacters[targetIndex - 1] ? 0 : 1;
				if (substitutionCost == 0)
				{
					lastMatchIndex = targetIndex;
				}

				matrix[sourceIndex + 1, targetIndex + 1] = Math.Min(
					Math.Min(matrix[sourceIndex, targetIndex] + substitutionCost, matrix[sourceIndex + 1, targetIndex] + 1),
					Math.Min(
						matrix[sourceIndex, targetIndex + 1] + 1,
						matrix[matchingSourceIndex, matchingTargetIndex] + (sourceIndex - matchingSourceIndex - 1) + 1 + (targetIndex - matchingTargetIndex - 1)));
			}

			lastSeen[sourceCharacters[sourceIndex - 1]] = sourceIndex;
		}

		return matrix[sourceCharacters.Length + 1, targetCharacters.Length + 1];
	}

	private static SearchSnippet CreateSnippet(string body, SearchExpression expression)
	{
		var matchText = SnippetMatchText(expression);
		var matchStart = body.ToLowerInvariant().IndexOf(matchText.ToLowerInvariant(), StringComparison.Ordinal);
		var text = body.Length > 160 ? body[..160] : body;
		return new SearchSnippet(
			text,
			matchStart == -1 || matchStart >= text.Length ? [] : [new SearchHighlight(matchStart, Math.Min(matchStart + matchText.Length, text.Length))]);
	}

	private static string SnippetMatchText(SearchExpression expression) => expression switch
	{
		SearchTerm term => term.Value,
		SearchPhrase phrase => phrase.Value,
		SearchPrefix prefix => prefix.Value,
		SearchAnd and => SnippetMatchText(and.Operands[0]),
		SearchOr or => SnippetMatchText(or.Operands[0]),
		SearchNot not => SnippetMatchText(not.Operand),
		SearchNear near => SnippetMatchText(near.Left),
		_ => string.Empty,
	};

	private static SearchNavigationTarget ToNavigationTarget(SearchDocument document) => document.SourceType switch
	{
		"entity" => new SearchNavigationTarget("entity", EntityId: document.SourceId),
		"plan-entry" when document.ParentId is not null => new SearchNavigationTarget("plan-entry", PlanId: document.ParentId, EntryId: document.SourceId),
		"issue-comment" when document.ParentId is not null => new SearchNavigationTarget("issue-comment", IssueId: document.ParentId, CommentId: document.SourceId),
		"context" => new SearchNavigationTarget("context", ScopeRef: string.IsNullOrEmpty(document.ParentId) ? null : document.ParentId),
		"context-term" => new SearchNavigationTarget("context-term", ScopeRef: string.IsNullOrEmpty(document.ParentId) ? null : document.ParentId, Term: document.Title),
		_ => throw new InvalidOperationException($"Search document has an unsupported navigation target: {document.SourceType}:{document.SourceId}"),
	};
}
