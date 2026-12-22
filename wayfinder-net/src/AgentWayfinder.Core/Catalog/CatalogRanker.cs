using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Catalog;

public static class CatalogRetrievalMethod
{
	public const string Lexical = "lexical";
	public const string LexicalAndEmbeddings = "lexical_and_embeddings";
	public const string Embeddings = "embeddings";
}

public sealed record CatalogRetrieval(
	string Method,
	string EmbeddingSkipReason = "");

public sealed record CatalogRankingResult(
	IReadOnlyList<CatalogMatch> Matches,
	CatalogRetrieval Retrieval,
	IReadOnlyList<string> Warnings);

public sealed class CatalogRankingOptions
{
	public IEmbeddingProvider? EmbeddingProvider { get; init; }

	public int LexicalCandidateLimit { get; init; } = 50;

	public int ResultLimit { get; init; } = 10;
}

public static class CatalogRanker
{
	public static async ValueTask<CatalogRankingResult> RankAsync(
		ICatalogStore catalogStore,
		Snapshot snapshot,
		string text,
		CatalogRankingOptions? options = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(catalogStore);
		if (string.IsNullOrWhiteSpace(text))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "rank catalog: search text is required");
		}

		options ??= new CatalogRankingOptions();
		var candidateLimit = options.LexicalCandidateLimit > 0 ? options.LexicalCandidateLimit : 50;
		var resultLimit = options.ResultLimit > 0 ? options.ResultLimit : 10;

		var lexicalMatches = await catalogStore.SearchCatalogAsync(
			snapshot,
			new CatalogSearchRequest(text, candidateLimit),
			cancellationToken).ConfigureAwait(false);

		var matches = new List<CatalogMatch>(lexicalMatches);
		var method = CatalogRetrievalMethod.Lexical;
		var skipReason = "optional embeddings are not configured";

		if (matches.Count == 0)
		{
			if (options.EmbeddingProvider is not null)
			{
				var (vectorMatches, vectorSkipReason) = await TrySearchVectorsAsync(
					catalogStore,
					snapshot,
					text,
					candidateLimit,
					options.EmbeddingProvider,
					cancellationToken).ConfigureAwait(false);

				if (vectorMatches.Count > 0)
				{
					var trimmed = vectorMatches.Count > resultLimit
						? vectorMatches.Take(resultLimit).ToArray()
						: vectorMatches;
					return new CatalogRankingResult(
						trimmed,
						new CatalogRetrieval(CatalogRetrievalMethod.Embeddings),
						[]);
				}

				skipReason = !string.IsNullOrEmpty(vectorSkipReason)
					? vectorSkipReason
					: "no catalog embeddings match the query";
			}

			return new CatalogRankingResult(
				[],
				new CatalogRetrieval(method, skipReason),
				["no catalog units match the query"]);
		}

		if (options.EmbeddingProvider is not null)
		{
			var (rerankedMatches, reranked, rerankSkipReason) = await TryRerankWithEmbeddingsAsync(
				catalogStore,
				snapshot,
				text,
				matches,
				options.EmbeddingProvider,
				cancellationToken).ConfigureAwait(false);

			matches = rerankedMatches;
			if (reranked)
			{
				method = CatalogRetrievalMethod.LexicalAndEmbeddings;
				skipReason = string.Empty;
			}
			else
			{
				skipReason = rerankSkipReason;
			}
		}

		if (matches.Count > resultLimit)
		{
			matches.RemoveRange(resultLimit, matches.Count - resultLimit);
		}

		return new CatalogRankingResult(
			matches,
			new CatalogRetrieval(method, skipReason),
			[]);
	}

	public static bool TryComputeCosineSimilarity(
		IReadOnlyList<float> left,
		IReadOnlyList<float> right,
		out double score)
	{
		score = 0;
		if (left.Count == 0 || left.Count != right.Count)
		{
			return false;
		}

		double dotProduct = 0;
		double leftMagnitude = 0;
		double rightMagnitude = 0;
		for (var i = 0; i < left.Count; i++)
		{
			var l = left[i];
			var r = right[i];
			dotProduct += (double)l * r;
			leftMagnitude += (double)l * l;
			rightMagnitude += (double)r * r;
		}

		if (leftMagnitude <= 0 || rightMagnitude <= 0)
		{
			return false;
		}

		score = dotProduct / Math.Sqrt(leftMagnitude * rightMagnitude);
		return double.IsFinite(score);
	}

	private static async ValueTask<(IReadOnlyList<CatalogMatch> Matches, string SkipReason)> TrySearchVectorsAsync(
		ICatalogStore catalogStore,
		Snapshot snapshot,
		string text,
		int limit,
		IEmbeddingProvider provider,
		CancellationToken cancellationToken)
	{
		IReadOnlyList<IReadOnlyList<float>> vectors;
		try
		{
			vectors = await provider.EmbedAsync([text], cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return ([], "optional embedding generation is unavailable");
		}

		if (vectors.Count == 0 || vectors[0].Count == 0)
		{
			return ([], "optional embedding generation is unavailable");
		}

		try
		{
			var matches = await catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest(vectors[0], limit),
				cancellationToken).ConfigureAwait(false);
			return (matches, string.Empty);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return ([], "optional vector search is unavailable");
		}
	}

	private static async ValueTask<(List<CatalogMatch> Matches, bool Reranked, string SkipReason)> TryRerankWithEmbeddingsAsync(
		ICatalogStore catalogStore,
		Snapshot snapshot,
		string text,
		List<CatalogMatch> matches,
		IEmbeddingProvider provider,
		CancellationToken cancellationToken)
	{
		IReadOnlyList<IReadOnlyList<float>> vectors;
		try
		{
			vectors = await provider.EmbedAsync([text], cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return (matches, false, "optional embedding generation is unavailable");
		}

		if (vectors.Count == 0 || vectors[0].Count == 0)
		{
			return (matches, false, "optional embedding generation is unavailable");
		}

		var queryVector = vectors[0];
		var nodeIds = new string[matches.Count];
		for (var i = 0; i < matches.Count; i++)
		{
			nodeIds[i] = matches[i].Node.Id;
		}

		IReadOnlyList<CatalogEmbedding> embeddings;
		try
		{
			embeddings = await catalogStore.ReadCatalogEmbeddingsAsync(
				snapshot,
				new CatalogEmbeddingReadRequest(nodeIds),
				cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return (matches, false, "optional embedding retrieval is unavailable");
		}

		var scores = new Dictionary<string, double>(embeddings.Count, StringComparer.Ordinal);
		for (var i = 0; i < embeddings.Count; i++)
		{
			var embedding = embeddings[i];
			if (!TryComputeCosineSimilarity(queryVector, embedding.Vector, out var similarity))
			{
				continue;
			}
			if (!scores.TryGetValue(embedding.NodeId, out var prior) || similarity > prior)
			{
				scores[embedding.NodeId] = similarity;
			}
		}

		if (scores.Count == 0)
		{
			return (matches, false, "optional catalog embeddings are unavailable");
		}

		var indexed = new (CatalogMatch Match, int OriginalIndex, bool HasScore, double Score)[matches.Count];
		for (var i = 0; i < matches.Count; i++)
		{
			var hasScore = scores.TryGetValue(matches[i].Node.Id, out var score);
			indexed[i] = (matches[i], i, hasScore, score);
		}

		Array.Sort(indexed, static (left, right) =>
		{
			if (left.HasScore != right.HasScore)
			{
				return left.HasScore ? -1 : 1;
			}
			if (left.HasScore)
			{
				var scoreCmp = right.Score.CompareTo(left.Score);
				if (scoreCmp != 0)
				{
					return scoreCmp;
				}
			}
			return left.OriginalIndex.CompareTo(right.OriginalIndex);
		});

		var reranked = new List<CatalogMatch>(indexed.Length);
		for (var i = 0; i < indexed.Length; i++)
		{
			reranked.Add(indexed[i].Match);
		}

		return (reranked, true, string.Empty);
	}
}
