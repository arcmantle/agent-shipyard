using System.Text.Json.Serialization;
using AgentWayfinder.Core.Benchmarking;
using AgentWayfinder.Core.Daemon;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Infrastructure;

public sealed record IndexCommandOutput(
	string Workspace,
	string DatabasePath,
	ulong GraphVersion,
	DateTimeOffset PublishedAt,
	int NodeCount,
	int EdgeCount,
	int DiagnosticCount,
	double DurationMs);

public sealed record QueryCommandOutput(
	string Workspace,
	ulong GraphVersion,
	bool Truncated,
	IReadOnlyList<IReadOnlyList<string>> Rows,
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges,
	GraphQueryDiagnostics? Diagnostics = null);

public sealed record AskCommandOutput(
	string Question,
	string Provider,
	string Model,
	bool UsedFallback,
	string SelectedSource,
	double Confidence,
	IReadOnlyList<string> ConfidenceBasis,
	string Rationale,
	IReadOnlyList<string> PlannedQueries,
	IReadOnlyList<string> Warnings,
	bool Truncated,
	IReadOnlyList<IReadOnlyList<string>> Rows,
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges,
	IReadOnlyList<RankedNode> RankedNodes,
	IReadOnlyList<ExecutedAskQuery> ExecutedQueries,
	GraphQueryDiagnostics? Diagnostics = null);

public sealed record ExplainCatalogEvidenceDto(
	string Generator,
	string Synopsis);

public sealed record ExplainCommandOutput(
	IReadOnlyList<Node> Candidates,
	int RemainderCount,
	Explanation? Explanation,
	IReadOnlyList<ExplainCatalogEvidenceDto> CatalogEvidence);

public sealed record PathCommandOutput(
	IReadOnlyList<Node> SourceCandidates,
	int SourceRemainderCount,
	IReadOnlyList<Node> TargetCandidates,
	int TargetRemainderCount,
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges,
	Node? ScopeBoundary,
	bool UsedUndirectedFallback,
	bool UndirectedFallbackAttempted,
	int MaxDepth,
	int MaxNodes);

public sealed record ExportCommandOutput(
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges);

public sealed record RollbackCommandOutput(
	string Workspace,
	ulong TargetVersion,
	ulong GraphVersion,
	DateTimeOffset PublishedAt);

public sealed record PruneCommandOutput(
	string Workspace,
	ulong BeforeVersion,
	int PrunedVersions);

public sealed record CatalogCommandOutput(
	string Workspace,
	int Units,
	int WrittenEntries,
	int WrittenEmbeddings,
	IReadOnlyList<string> RetrievalMethods,
	string? SynopsisUnavailableReason = null,
	string? EmbeddingUnavailableReason = null);

public sealed record CatalogStatusCommandOutput(
	string Workspace,
	string State,
	ulong GraphVersion,
	int ProcessId,
	string Stage,
	DateTimeOffset? StartedAt,
	DateTimeOffset? FinishedAt,
	double ElapsedMs,
	int CompletedUnits,
	int TotalUnits,
	IReadOnlyList<string> ChangedPaths,
	string? Failure = null);

public sealed record CatalogStopCommandOutput(
	string Workspace,
	string State,
	bool ProcessStopped);

public sealed record CopilotMetricsTotalDto(
	int Requests,
	MetricValue PremiumRequestCredits,
	DollarValue CostUsd);

public sealed record CopilotMetricsSectionDto(
	IReadOnlyList<CopilotPlannerDailyMetrics> Metrics,
	CopilotMetricsTotalDto Total);

public sealed record ClaudeMetricsTotalDto(
	int Requests,
	MetricValue InputTokens,
	MetricValue OutputTokens,
	DollarValue CostUsd);

public sealed record ClaudeMetricsSectionDto(
	IReadOnlyList<ClaudePlannerDailyMetrics> Metrics,
	ClaudeMetricsTotalDto Total);

public sealed record PlannerMetricsCommandOutput(
	string Provider,
	string? Day,
	string? Month,
	CopilotMetricsSectionDto? Copilot = null,
	ClaudeMetricsSectionDto? Claude = null);

public sealed record InstallCommandOutput(
	string Destination,
	string Scope,
	IReadOnlyList<string> Files);

public sealed record BenchmarkMeasurementDto(
	string Name,
	double DurationMs,
	bool NotApplicable = false);

public sealed record BenchmarkRunDto(
	bool NodeFtsEnabled,
	IReadOnlyList<BenchmarkMeasurementDto> Measurements,
	IReadOnlyList<BenchmarkMeasurementDto> PhaseMeasurements,
	IReadOnlyList<BenchmarkMeasurementDto> ResolverMeasurements,
	IReadOnlyList<BenchmarkMeasurementDto> StorageWriteMeasurements,
	int SourceFiles,
	int NodeCount,
	int EdgeCount,
	int ExtractionWorkers,
	int SourceQueueCapacity,
	int ContributionQueueHighWater,
	int ContributionQueueCapacity,
	int ContributionBatchRows,
	int ContributionBatchBytes,
	int ContributionBatchSources,
	int ResolverPageSize,
	int WorkspaceFactBatchRows,
	int WorkspaceFactBatchBytes,
	ulong PeakRssBytes,
	ulong RetainedHeapBytes,
	long DatabaseBytes,
	string OutputChecksum);

public sealed record BenchmarkReportOutput(
	bool ExactScale,
	bool NodeFtsEnabled,
	int SourceFiles,
	int RunCount,
	ulong GraphVersion,
	DateTimeOffset PublishedAt,
	IReadOnlyList<BenchmarkMeasurementDto> Medians,
	IReadOnlyList<BenchmarkMeasurementDto> PhaseMedians,
	IReadOnlyList<BenchmarkMeasurementDto> ResolverMedians,
	IReadOnlyList<BenchmarkMeasurementDto> StorageWriteMedians,
	ulong MedianPeakRssBytes,
	ulong MedianRetainedHeapBytes,
	long MedianDatabaseBytes,
	string OutputChecksum,
	bool ValidationPassed,
	string? ValidationError,
	IReadOnlyList<BenchmarkRunDto> Runs);

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	WriteIndented = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IndexCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<IndexCommandOutput>))]
[JsonSerializable(typeof(QueryCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<QueryCommandOutput>))]
[JsonSerializable(typeof(AskCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<AskCommandOutput>))]
[JsonSerializable(typeof(ExplainCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<ExplainCommandOutput>))]
[JsonSerializable(typeof(PathCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<PathCommandOutput>))]
[JsonSerializable(typeof(ExportCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<ExportCommandOutput>))]
[JsonSerializable(typeof(RollbackCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<RollbackCommandOutput>))]
[JsonSerializable(typeof(PruneCommandOutput))]
[JsonSerializable(typeof(CliResultEnvelope<PruneCommandOutput>))]
[JsonSerializable(typeof(CatalogCommandOutput))]
[JsonSerializable(typeof(CliSnapshotEnvelope<CatalogCommandOutput>))]
[JsonSerializable(typeof(CatalogStatusCommandOutput))]
[JsonSerializable(typeof(CliResultEnvelope<CatalogStatusCommandOutput>))]
[JsonSerializable(typeof(CatalogStopCommandOutput))]
[JsonSerializable(typeof(CliResultEnvelope<CatalogStopCommandOutput>))]
[JsonSerializable(typeof(IndexerStatus))]
[JsonSerializable(typeof(CliResultEnvelope<IndexerStatus>))]
[JsonSerializable(typeof(PlannerMetricsCommandOutput))]
[JsonSerializable(typeof(CliResultEnvelope<PlannerMetricsCommandOutput>))]
[JsonSerializable(typeof(InstallCommandOutput))]
[JsonSerializable(typeof(CliResultEnvelope<InstallCommandOutput>))]
[JsonSerializable(typeof(BenchmarkMeasurementDto))]
[JsonSerializable(typeof(BenchmarkRunDto))]
[JsonSerializable(typeof(BenchmarkReportOutput))]
[JsonSerializable(typeof(ScaleShape))]
public sealed partial class CliJsonContext : JsonSerializerContext;
