using System.Globalization;
using System.Text.Json;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Planning;

public sealed record RankedNode(
	Node Node,
	double Score,
	IReadOnlyList<string> MatchReasons);

internal sealed record ExecutedCandidate(
	string Source,
	GraphQueryResult Result,
	IReadOnlyList<FactEvidence> Evidence,
	string CanonicalKey,
	double EvidenceQuality,
	bool HasWarnings);

internal sealed record CandidateSelection(
	ExecutedCandidate Selected,
	double Confidence,
	IReadOnlyList<string> ConfidenceBasis,
	IReadOnlyList<string> Warnings);

public static class ResultRanker
{
	public static double ComputeEvidenceQuality(IReadOnlyList<FactEvidence> evidence, bool hasWarnings)
	{
		ArgumentNullException.ThrowIfNull(evidence);
		if (evidence.Count == 0)
		{
			return 0.0;
		}

		var quality = 0.0;
		for (var i = 0; i < evidence.Count; i++)
		{
			var item = evidence[i];
			if (string.IsNullOrEmpty(item.Span.Path) || item.Span.StartLine < 1 || string.IsNullOrEmpty(item.FileHash))
			{
				continue;
			}

			quality += item.Confidence switch
			{
				Confidence.Extracted => 1.0,
				Confidence.Inferred => 0.5,
				Confidence.Ambiguous => 0.25,
				_ => 0.0,
			};
		}

		quality /= evidence.Count;
		if (hasWarnings)
		{
			quality *= 0.8;
		}
		return quality;
	}

	public static string BuildCandidateKey(GraphQueryResult result)
	{
		ArgumentNullException.ThrowIfNull(result);

		var serializedRows = new string[result.Rows.Count];
		for (var i = 0; i < result.Rows.Count; i++)
		{
			serializedRows[i] = JsonSerializer.Serialize(result.Rows[i], PlanningJsonContext.Default.IReadOnlyListString);
		}
		Array.Sort(serializedRows, StringComparer.Ordinal);

		var nodeIds = new string[result.Facts.Nodes.Count];
		for (var i = 0; i < result.Facts.Nodes.Count; i++)
		{
			nodeIds[i] = result.Facts.Nodes[i].Id;
		}
		Array.Sort(nodeIds, StringComparer.Ordinal);

		var edges = new CandidateEdgeKey[result.Facts.Edges.Count];
		for (var i = 0; i < result.Facts.Edges.Count; i++)
		{
			var edge = result.Facts.Edges[i];
			edges[i] = new CandidateEdgeKey(edge.SourceId, edge.TargetId, edge.Relation);
		}
		Array.Sort(edges, static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.SourceId, right.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = string.CompareOrdinal(left.TargetId, right.TargetId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Relation, right.Relation);
		});

		var payload = new CandidateKeyPayload(serializedRows, nodeIds, edges);
		return JsonSerializer.Serialize(payload, PlanningJsonContext.Default.CandidateKeyPayload);
	}

	internal static CandidateSelection SelectBestCandidate(
		IReadOnlyList<ExecutedCandidate> candidates,
		IReadOnlyList<string> rejectedWarnings)
	{
		var votes = new Dictionary<string, int>(StringComparer.Ordinal);
		for (var i = 0; i < candidates.Count; i++)
		{
			if (candidates[i].Result.Rows.Count > 0)
			{
				votes[candidates[i].CanonicalKey] = votes.TryGetValue(candidates[i].CanonicalKey, out var count)
					? count + 1
					: 1;
			}
		}

		var selected = candidates[0];
		var bestScore = -1.0;
		for (var i = 0; i < candidates.Count; i++)
		{
			var candidate = candidates[i];
			if (candidate.Result.Rows.Count == 0)
			{
				continue;
			}

			var score = (0.55 * votes[candidate.CanonicalKey] / candidates.Count) + (0.45 * candidate.EvidenceQuality);
			if (score > bestScore)
			{
				selected = candidate;
				bestScore = score;
			}
		}

		var warnings = new List<string>(rejectedWarnings.Count + 2);
		for (var i = 0; i < rejectedWarnings.Count; i++)
		{
			warnings.Add(rejectedWarnings[i]);
		}
		if (selected.Result.Truncated)
		{
			warnings.Add("graph query reached a result or node limit");
		}

		if (bestScore < 0)
		{
			warnings.Add("all executable candidates returned empty results; the graph does not establish an answer");
			return new CandidateSelection(
				selected,
				0.0,
				["all executable candidates returned empty results"],
				warnings);
		}

		var agreement = votes[selected.CanonicalKey];
		var confidence = (0.4 * selected.EvidenceQuality) +
			(0.4 * agreement / candidates.Count) +
			(0.2 * agreement / 3.0);

		var basis = new List<string>(2)
		{
			string.Create(
				CultureInfo.InvariantCulture,
				$"{agreement} of {candidates.Count} executed candidates agree on the returned rows and graph"),
			string.Create(
				CultureInfo.InvariantCulture,
				$"source evidence quality is {selected.EvidenceQuality:F2}; extracted evidence has more weight than inferred or ambiguous evidence"),
		};

		if (votes.Count > 1)
		{
			warnings.Add("valid candidates disagree; the selected answer has the strongest agreement and source evidence");
		}

		return new CandidateSelection(selected, confidence, basis, warnings);
	}

	public static IReadOnlyList<RankedNode> RankNodes(
		Facts facts,
		IReadOnlySet<string> primaryQueryNodeIds,
		IReadOnlyList<string> searchTerms,
		IReadOnlyDictionary<string, double>? retrievalScores = null,
		int maxResults = 25)
	{
		ArgumentNullException.ThrowIfNull(primaryQueryNodeIds);
		ArgumentNullException.ThrowIfNull(searchTerms);

		if (facts.Nodes.Count == 0 || maxResults <= 0)
		{
			return [];
		}

		var degree = new Dictionary<string, int>(facts.Nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < facts.Edges.Count; i++)
		{
			var edge = facts.Edges[i];
			degree[edge.SourceId] = degree.TryGetValue(edge.SourceId, out var srcCount) ? srcCount + 1 : 1;
			degree[edge.TargetId] = degree.TryGetValue(edge.TargetId, out var dstCount) ? dstCount + 1 : 1;
		}

		var ranked = new List<RankedNode>(facts.Nodes.Count);
		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			var node = facts.Nodes[i];
			var score = 0.0;
			var reasons = new List<string>(5);

			if (primaryQueryNodeIds.Contains(node.Id))
			{
				score += 4.0;
				reasons.Add("query_match");
			}

			var termScore = ScoreTermMatches(node, searchTerms, out var exactTermHit, out var partialTermHit);
			score += termScore;
			if (exactTermHit)
			{
				reasons.Add("exact_name_match");
			}
			else if (partialTermHit)
			{
				reasons.Add("term_match");
			}

			if (retrievalScores is not null && retrievalScores.TryGetValue(node.Id, out var retrievalScore) && retrievalScore > 0)
			{
				score += Math.Min(3.0, retrievalScore);
				reasons.Add("retrieval_match");
			}

			var confidenceWeight = node.Evidence.Confidence switch
			{
				Confidence.Extracted => 1.0,
				Confidence.Inferred => 0.5,
				Confidence.Ambiguous => 0.25,
				_ => 0.0,
			};
			if (confidenceWeight > 0)
			{
				score += confidenceWeight;
				reasons.Add($"confidence:{node.Evidence.Confidence}");
			}

			if (degree.TryGetValue(node.Id, out var edges) && edges > 0)
			{
				score += Math.Min(1.5, edges * 0.25);
				reasons.Add("connected");
			}

			ranked.Add(new RankedNode(node, Math.Round(score, 4, MidpointRounding.AwayFromZero), reasons));
		}

		ranked.Sort(static (left, right) =>
		{
			var scoreCompare = right.Score.CompareTo(left.Score);
			return scoreCompare != 0
				? scoreCompare
				: string.CompareOrdinal(left.Node.Id, right.Node.Id);
		});

		if (ranked.Count > maxResults)
		{
			ranked.RemoveRange(maxResults, ranked.Count - maxResults);
		}

		return ranked;
	}

	private static double ScoreTermMatches(
		Node node,
		IReadOnlyList<string> searchTerms,
		out bool exactHit,
		out bool partialHit)
	{
		exactHit = false;
		partialHit = false;
		if (searchTerms.Count == 0)
		{
			return 0.0;
		}

		var score = 0.0;
		for (var i = 0; i < searchTerms.Count; i++)
		{
			var term = searchTerms[i];
			if (string.Equals(node.Label, term, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(node.QualifiedName, term, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(node.Id, term, StringComparison.OrdinalIgnoreCase))
			{
				score += 3.0;
				exactHit = true;
			}
			else if (node.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
				node.QualifiedName.Contains(term, StringComparison.OrdinalIgnoreCase))
			{
				score += 1.5;
				partialHit = true;
			}
			else if (node.Evidence.Span.Path.Contains(term, StringComparison.OrdinalIgnoreCase))
			{
				score += 0.75;
				partialHit = true;
			}
		}

		return Math.Min(6.0, score);
	}
}
