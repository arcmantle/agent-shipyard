namespace AgentWayfinder.Core.Benchmarking;

public readonly record struct CorpusSpec(
	int SourceFiles,
	int FunctionsPerFile,
	int AdditionalFunctions,
	int UncalledFunctions,
	bool ExtraSideEffectImport);

public sealed record Corpus(
	int SourceFiles,
	int FunctionsPerFile,
	int FunctionCount,
	int ExpectedNodes,
	int ExpectedEdges,
	string UpdatePath,
	string QueryTerm,
	string PathSource,
	string PathTarget,
	string ExplainTerm);

public readonly record struct BenchmarkMeasurement(
	string Name,
	TimeSpan Duration,
	bool NotApplicable = false);

public sealed record BenchmarkRun(
	bool NodeFtsEnabled,
	IReadOnlyList<BenchmarkMeasurement> Measurements,
	IReadOnlyList<BenchmarkMeasurement> PhaseMeasurements,
	IReadOnlyList<BenchmarkMeasurement> ResolverMeasurements,
	IReadOnlyList<BenchmarkMeasurement> StorageWriteMeasurements,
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

public sealed record RssCalibration(
	int SourceFiles,
	string Host,
	string GoVersion,
	string Commit,
	string BinarySha256,
	IReadOnlyList<ulong> RawPeakRssBytes,
	ulong BaselineMedian,
	ulong ApprovedCeiling,
	int NoiseAllowancePct);

public sealed record ScaleShape(
	int SmallerSourceFiles,
	int LargerSourceFiles,
	ulong SmallerMedianRetainedHeap,
	ulong LargerMedianRetainedHeap,
	int CorpusGrowth,
	double MaximumRetainedHeapGrowth);
