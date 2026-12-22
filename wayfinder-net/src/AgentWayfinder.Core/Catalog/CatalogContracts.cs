using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Catalog;

public static class CatalogTaskState
{
	public const string Queued = "queued";
	public const string Running = "running";
	public const string Interrupted = "interrupted";
	public const string Complete = "complete";
	public const string Failed = "failed";
}

public static class CatalogEmbeddingSource
{
	public const string Deterministic = "deterministic";
	public const string Copilot = "copilot";
	public const string Ollama = "ollama";
	public const string Claude = "claude";
}

public sealed record CatalogEntry
{
	public required string NodeId { get; init; }

	public required string Name { get; init; }

	public string InputFingerprint { get; init; } = string.Empty;

	public string DeterministicSynopsis { get; init; } = string.Empty;

	public string CopilotSynopsis { get; init; } = string.Empty;

	public string OllamaSynopsis { get; init; } = string.Empty;

	public string ClaudeSynopsis { get; init; } = string.Empty;
}

public sealed record CatalogWriteRequest(IReadOnlyList<CatalogEntry> Entries);

public sealed record CatalogEntryReadRequest(IReadOnlyList<string> NodeIds);

public sealed record CatalogTask
{
	public required string Workspace { get; init; }

	public ulong GraphVersion { get; init; }

	public required string State { get; init; }

	public int ProcessId { get; init; }

	public DateTimeOffset StartedAt { get; init; }

	public DateTimeOffset? FinishedAt { get; init; }

	public int CompletedUnits { get; init; }

	public int TotalUnits { get; init; }

	public string Stage { get; init; } = string.Empty;

	public IReadOnlyList<string> ChangedPaths { get; init; } = [];

	public string Failure { get; init; } = string.Empty;
}

public sealed record CatalogEmbedding
{
	public required string NodeId { get; init; }

	public required string Source { get; init; }

	public required string Text { get; init; }

	public required IReadOnlyList<float> Vector { get; init; }
}

public sealed record CatalogEmbeddingWriteRequest(IReadOnlyList<CatalogEmbedding> Embeddings);

public sealed record CatalogEmbeddingReadRequest(IReadOnlyList<string> NodeIds);

public sealed record CatalogSearchRequest(string Text, int Limit = 20);

public sealed record CatalogVectorSearchRequest(IReadOnlyList<float> Vector, int Limit = 20);

public sealed record CatalogMatch(Node Node, CatalogEntry Entry, double Score);

public sealed record CatalogSourceUnit(string SourcePath, CatalogUnit Unit);

public interface IEmbeddingProvider
{
	string Name { get; }

	ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedAsync(
		IReadOnlyList<string> texts,
		CancellationToken cancellationToken);
}

public interface ICatalogStore
{
	ValueTask WriteCatalogAsync(
		Snapshot snapshot,
		CatalogWriteRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CatalogEntry>> ReadCatalogEntriesAsync(
		Snapshot snapshot,
		CatalogEntryReadRequest request,
		CancellationToken cancellationToken);

	ValueTask DeleteCatalogEntriesAsync(
		Snapshot snapshot,
		IReadOnlyList<string> nodeIds,
		CancellationToken cancellationToken);

	ValueTask WriteCatalogTaskAsync(
		CatalogTask task,
		CancellationToken cancellationToken);

	ValueTask<(CatalogTask? Task, bool Found)> ReadCatalogTaskAsync(
		string workspace,
		CancellationToken cancellationToken);

	ValueTask WriteCatalogEmbeddingsAsync(
		Snapshot snapshot,
		CatalogEmbeddingWriteRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CatalogEmbedding>> ReadCatalogEmbeddingsAsync(
		Snapshot snapshot,
		CatalogEmbeddingReadRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogAsync(
		Snapshot snapshot,
		CatalogSearchRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogVectorsAsync(
		Snapshot snapshot,
		CatalogVectorSearchRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CatalogSourceUnit>> ReadCatalogUnitsAsync(
		Snapshot snapshot,
		IReadOnlyList<string>? sourcePaths,
		CancellationToken cancellationToken);

	ValueTask<bool> AreCatalogUnitsCoveredAsync(
		Snapshot snapshot,
		CancellationToken cancellationToken);
}
