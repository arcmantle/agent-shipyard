using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Indexing;

public readonly record struct IndexMeasurement(
	string Name,
	TimeSpan Duration);

public static class IndexMeasurementNames
{
	public const string Discovery = "discovery";
	public const string PipelineWall = "pipeline_wall";
	public const string Extraction = "extraction";
	public const string ExtractorBusy = "extractor_busy";
	public const string WriterBusy = "writer_busy";
	public const string ProducerBlocked = "producer_blocked";
	public const string ExtractionWriteOverlap = "extraction_write_overlap";
	public const string Resolution = "resolution";
	public const string AffectedSourceSelection = "affected_source_selection";
	public const string ContributionRestoration = "contribution_restoration";
	public const string WorkspaceResolution = "workspace_resolution";
}

public readonly record struct PipelineStatistics(
	int ExtractionWorkers,
	int SourceQueueCapacity,
	int ContributionQueueHighWater,
	int ContributionQueueCapacity,
	int ResolverPageSize);

public enum IndexProgressPhase
{
	Extract,
	Resolve,
	Publish,
}

public readonly record struct IndexProgress(
	IndexProgressPhase Phase,
	int CompletedSources = 0,
	int TotalSources = 0,
	int WrittenNodes = 0,
	int TotalNodes = 0,
	int WrittenEdges = 0,
	int TotalEdges = 0);

public sealed class IndexRequest
{
	public required string Root { get; init; }

	public bool RetainCatalogUnits { get; init; }

	public IReadOnlyList<string> ConfiguredRoots { get; init; } = [];

	public Action<IndexProgress>? Progress { get; init; }

	public Action<IndexMeasurement>? Measurement { get; init; }

	public Action<PipelineStatistics>? PipelineStatistics { get; init; }

	public Action<PublishMeasurement>? StorageWriteMeasurement { get; init; }
}

public sealed class IndexBatchRequest
{
	public required string Root { get; init; }

	public bool RetainCatalogUnits { get; init; }

	public IReadOnlyList<string> ConfiguredRoots { get; init; } = [];

	public IReadOnlyList<string> ChangedPaths { get; init; } = [];

	public Action<IndexMeasurement>? Measurement { get; init; }
}

public sealed record IndexResult(
	Snapshot Snapshot,
	IReadOnlyList<Diagnostic> Diagnostics);
