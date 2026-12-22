using System.Globalization;
using System.Text;

namespace AgentWayfinder.Core.Planning;

public sealed class DeterministicFallbackPlanner : IPlannerProvider
{
	public const string ProviderName = "deterministic";

	public static DeterministicFallbackPlanner Instance { get; } = new();

	public string Name => ProviderName;

	public ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		var maxQueries = Math.Clamp(request.MaxQueries, 1, GraphPlanningProtocol.MaxCandidates);
		var limit = Math.Clamp(request.MaxNodes, 1, 100);
		var searchTerms = GraphPlanningProtocol.ExtractSearchTerms(request.Question, request.Hints);
		var matchedKind = MatchSchemaKind(request.Question, request.Schema.NodeKinds);
		var matchedRelation = MatchSchemaRelation(request.Question, request.Schema.Relations);

		var queries = new List<string>(maxQueries);
		var seenQueries = new HashSet<string>(StringComparer.Ordinal);

		void AddQuery(string query)
		{
			if (queries.Count < maxQueries && seenQueries.Add(query))
			{
				queries.Add(query);
			}
		}

		if (searchTerms.Count > 0)
		{
			var primaryTerm = EscapeString(searchTerms[0]);
			var kindSuffix = !string.IsNullOrEmpty(matchedKind) ? ":" + matchedKind : string.Empty;

			AddQuery(string.Create(
				CultureInfo.InvariantCulture,
				$"MATCH (n{kindSuffix} {{name: \"{primaryTerm}\"}}) RETURN n LIMIT {limit}"));

			if (!string.IsNullOrEmpty(matchedRelation) && request.MaxDepth >= 1)
			{
				var hops = Math.Clamp(request.MaxDepth, 1, 2);
				var incoming = IsIncomingQuestion(request.Question);
				var edgePattern = incoming
					? string.Create(CultureInfo.InvariantCulture, $"<-[r:{matchedRelation}*1..{hops}]-")
					: string.Create(CultureInfo.InvariantCulture, $"-[r:{matchedRelation}*1..{hops}]->");

				AddQuery(string.Create(
					CultureInfo.InvariantCulture,
					$"MATCH (n{kindSuffix} {{name: \"{primaryTerm}\"}}){edgePattern}(other) RETURN n, other LIMIT {limit}"));
			}

			var lexicalQuery = EscapeString(string.Join(' ', searchTerms.Take(4)));
			AddQuery(string.Create(
				CultureInfo.InvariantCulture,
				$"SEARCH LEXICAL \"{lexicalQuery}\" AS n MATCH (n{kindSuffix}) RETURN n LIMIT {limit}"));
		}

		if (queries.Count == 0)
		{
			var kindSuffix = !string.IsNullOrEmpty(matchedKind) ? ":" + matchedKind : string.Empty;
			AddQuery(string.Create(
				CultureInfo.InvariantCulture,
				$"MATCH (n{kindSuffix}) RETURN n LIMIT {limit}"));
		}

		var result = new PlanResult
		{
			Provider = Name,
			Model = "heuristic",
			Queries = queries,
			SearchTerms = searchTerms,
			Rationale = searchTerms.Count > 0
				? $"Deterministic fallback extracted terms [{string.Join(", ", searchTerms.Take(4))}] and generated {queries.Count} bounded queries."
				: $"Deterministic fallback generated {queries.Count} bounded graph query from snapshot vocabulary.",
			UsedFallback = true,
		};

		return ValueTask.FromResult(result);
	}

	private static string MatchSchemaKind(string question, IReadOnlyList<string> nodeKinds)
	{
		for (var i = 0; i < nodeKinds.Count; i++)
		{
			var kind = nodeKinds[i];
			var shortName = ExtractShortToken(kind);
			if (shortName.Length >= 3 && question.Contains(shortName, StringComparison.OrdinalIgnoreCase))
			{
				return kind;
			}
		}
		return string.Empty;
	}

	private static string MatchSchemaRelation(string question, IReadOnlyList<string> relations)
	{
		for (var i = 0; i < relations.Count; i++)
		{
			var relation = relations[i];
			var shortName = ExtractShortToken(relation);
			if (shortName.Length >= 3 && question.Contains(shortName, StringComparison.OrdinalIgnoreCase))
			{
				return relation;
			}
		}
		if (question.Contains("call", StringComparison.OrdinalIgnoreCase))
		{
			for (var i = 0; i < relations.Count; i++)
			{
				if (relations[i].Contains("call", StringComparison.OrdinalIgnoreCase))
				{
					return relations[i];
				}
			}
		}
		if (question.Contains("import", StringComparison.OrdinalIgnoreCase) ||
			question.Contains("depend", StringComparison.OrdinalIgnoreCase))
		{
			for (var i = 0; i < relations.Count; i++)
			{
				if (relations[i].Contains("import", StringComparison.OrdinalIgnoreCase) ||
					relations[i].Contains("depend", StringComparison.OrdinalIgnoreCase))
				{
					return relations[i];
				}
			}
		}
		return string.Empty;
	}

	private static bool IsIncomingQuestion(string question) =>
		question.Contains("who calls", StringComparison.OrdinalIgnoreCase) ||
		question.Contains("callers of", StringComparison.OrdinalIgnoreCase) ||
		question.Contains("called by", StringComparison.OrdinalIgnoreCase) ||
		question.Contains("depends on", StringComparison.OrdinalIgnoreCase) ||
		question.Contains("imports ", StringComparison.OrdinalIgnoreCase);

	private static string ExtractShortToken(string value)
	{
		var colonIndex = value.LastIndexOf(':');
		return colonIndex >= 0 && colonIndex + 1 < value.Length
			? value[(colonIndex + 1)..]
			: value;
	}

	private static string EscapeString(string value)
	{
		var builder = new StringBuilder(value.Length);
		for (var i = 0; i < value.Length; i++)
		{
			var ch = value[i];
			if (ch is '\\' or '"')
			{
				builder.Append('\\');
			}
			builder.Append(ch);
		}
		return builder.ToString();
	}
}
