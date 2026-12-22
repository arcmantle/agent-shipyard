using System.Diagnostics;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Benchmarking;

public sealed class BenchmarkRunRequest
{
	public required string WorkspaceRoot { get; init; }

	public required string DatabasePath { get; init; }

	public required Corpus Corpus { get; init; }

	public bool FtsEnabled { get; init; } = true;

	public bool ValidateSnapshot { get; init; } = true;

	public Action<IndexProgress>? Progress { get; init; }

	public Action<string>? PhaseStarted { get; init; }

	public Func<CancellationToken, ValueTask<long>>? MeasureStorageBytesAsync { get; init; }
}

public sealed record BenchmarkSampleResult(
	BenchmarkRun Run,
	Snapshot Snapshot);

public sealed class BenchmarkRunner
{
	private readonly Func<string, bool, IGraphStore> _storeFactory;
	private readonly WorkspaceIndexer _indexer;

	public BenchmarkRunner(
		Func<string, bool, IGraphStore> storeFactory,
		IExtractorRegistry extractorRegistry,
		IWorkspaceDiscoverer? discoverer = null)
	{
		ArgumentNullException.ThrowIfNull(storeFactory);
		ArgumentNullException.ThrowIfNull(extractorRegistry);

		_storeFactory = storeFactory;
		_indexer = new WorkspaceIndexer(extractorRegistry, discoverer);
	}

	public async ValueTask<BenchmarkSampleResult> RunSampleAsync(
		BenchmarkRunRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrEmpty(request.WorkspaceRoot);
		ArgumentException.ThrowIfNullOrEmpty(request.DatabasePath);
		ArgumentNullException.ThrowIfNull(request.Corpus);

		DeleteDatabaseFiles(request.DatabasePath);

		var measurements = new List<BenchmarkMeasurement>(5);
		var phaseMeasurements = new List<BenchmarkMeasurement>(12);
		var resolverMeasurements = new List<BenchmarkMeasurement>(6);
		var storageWriteMeasurements = new List<BenchmarkMeasurement>(12);
		PipelineStatistics pipelineStatistics = default;
		ulong initialIndexPeakRss;
		ulong initialIndexRetainedHeap;
		FactCounts counts;
		string checksum;
		StoreMemoryLimits memoryLimits;
		Snapshot snapshot;

		using (var store = _storeFactory(request.DatabasePath, request.FtsEnabled))
		{
			memoryLimits = store.MemoryLimits;

			request.PhaseStarted?.Invoke("initial_index");
			var initialStarted = Stopwatch.GetTimestamp();
			var indexResult = await _indexer.IndexAsync(
				store,
				new IndexRequest
				{
					Root = request.WorkspaceRoot,
					Progress = request.Progress,
					Measurement = m => phaseMeasurements.Add(new BenchmarkMeasurement(m.Name, m.Duration)),
					PipelineStatistics = stats => pipelineStatistics = stats,
					StorageWriteMeasurement = m => storageWriteMeasurements.Add(
						new BenchmarkMeasurement(m.Name, m.Duration, m.NotApplicable)),
				},
				cancellationToken).ConfigureAwait(false);
			measurements.Add(new BenchmarkMeasurement("initial_index", Stopwatch.GetElapsedTime(initialStarted)));
			snapshot = indexResult.Snapshot;
			initialIndexPeakRss = ProcessMemoryMetrics.GetPeakRssBytes();

			request.PhaseStarted?.Invoke("retained_heap");
			initialIndexRetainedHeap = ProcessMemoryMetrics.GetRetainedHeapBytes();

			if (request.ValidateSnapshot)
			{
				request.PhaseStarted?.Invoke("validation");
				await ValidateSnapshotAsync(store, snapshot, request.Corpus, cancellationToken).ConfigureAwait(false);
			}

			var updatedSourcePath = Path.Combine(
				request.WorkspaceRoot,
				request.Corpus.UpdatePath.Replace('/', Path.DirectorySeparatorChar));
			var existingContents = await File.ReadAllBytesAsync(updatedSourcePath, cancellationToken).ConfigureAwait(false);
			var updatedContents = new byte[existingContents.Length + 1];
			existingContents.CopyTo(updatedContents, 0);
			updatedContents[^1] = (byte)'\n';
			await File.WriteAllBytesAsync(updatedSourcePath, updatedContents, cancellationToken).ConfigureAwait(false);

			request.PhaseStarted?.Invoke("incremental_update");
			var incrementalStarted = Stopwatch.GetTimestamp();
			snapshot = await _indexer.PublishBatchAsync(
				store,
				new IndexBatchRequest
				{
					Root = request.WorkspaceRoot,
					ChangedPaths = [request.Corpus.UpdatePath],
					Measurement = m => resolverMeasurements.Add(new BenchmarkMeasurement(m.Name, m.Duration)),
				},
				cancellationToken).ConfigureAwait(false);
			measurements.Add(new BenchmarkMeasurement("incremental_update", Stopwatch.GetElapsedTime(incrementalStarted)));

			request.PhaseStarted?.Invoke("query");
			var queryStarted = Stopwatch.GetTimestamp();
			var parsedQuery = GraphQueryParser.Parse(
				$"MATCH (node {{name: \"{EscapeQueryString(request.Corpus.QueryTerm)}\"}}) RETURN node LIMIT 100");
			_ = await store.ExecuteGraphQueryAsync(
				snapshot,
				new GraphQueryRequest
				{
					Query = parsedQuery,
					Limits = new GraphQueryLimits(1, 100),
				},
				cancellationToken).ConfigureAwait(false);
			measurements.Add(new BenchmarkMeasurement("query", Stopwatch.GetElapsedTime(queryStarted)));

			request.PhaseStarted?.Invoke("path");
			var pathStarted = Stopwatch.GetTimestamp();
			_ = await GraphQueryOperations.FindPathAsync(
				store,
				snapshot,
				new PathRequest
				{
					Source = request.Corpus.PathSource,
					Target = request.Corpus.PathTarget,
					MaxDepth = 1,
					MaxNodes = 10,
				},
				cancellationToken).ConfigureAwait(false);
			measurements.Add(new BenchmarkMeasurement("path", Stopwatch.GetElapsedTime(pathStarted)));

			request.PhaseStarted?.Invoke("inspect");
			var inspectStarted = Stopwatch.GetTimestamp();
			_ = await GraphQueryOperations.ExplainTermAsync(
				store,
				snapshot,
				request.Corpus.ExplainTerm,
				cancellationToken).ConfigureAwait(false);
			measurements.Add(new BenchmarkMeasurement("inspect", Stopwatch.GetElapsedTime(inspectStarted)));

			request.PhaseStarted?.Invoke("checksum");
			checksum = await GraphChecksum.ComputeAsync(store, snapshot, cancellationToken).ConfigureAwait(false);

			request.PhaseStarted?.Invoke("resources");
			counts = await store.GetFactCountsAsync(snapshot, cancellationToken).ConfigureAwait(false);
		}

		var orderedStorageWrites = BenchmarkLimits.OrderStorageWriteMeasurements(storageWriteMeasurements);
		var databaseBytes = request.MeasureStorageBytesAsync is not null
			? await request.MeasureStorageBytesAsync(cancellationToken).ConfigureAwait(false)
			: File.Exists(request.DatabasePath)
				? new FileInfo(request.DatabasePath).Length
				: 0L;

		var run = new BenchmarkRun(
			NodeFtsEnabled: request.FtsEnabled,
			Measurements: measurements,
			PhaseMeasurements: phaseMeasurements,
			ResolverMeasurements: resolverMeasurements,
			StorageWriteMeasurements: orderedStorageWrites,
			SourceFiles: request.Corpus.SourceFiles,
			NodeCount: counts.Nodes,
			EdgeCount: counts.Edges,
			ExtractionWorkers: pipelineStatistics.ExtractionWorkers,
			SourceQueueCapacity: pipelineStatistics.SourceQueueCapacity,
			ContributionQueueHighWater: pipelineStatistics.ContributionQueueHighWater,
			ContributionQueueCapacity: pipelineStatistics.ContributionQueueCapacity,
			ContributionBatchRows: memoryLimits.ContributionBatchRows,
			ContributionBatchBytes: memoryLimits.ContributionBatchBytes,
			ContributionBatchSources: memoryLimits.ContributionBatchSources,
			ResolverPageSize: pipelineStatistics.ResolverPageSize,
			WorkspaceFactBatchRows: memoryLimits.WorkspaceFactBatchRows,
			WorkspaceFactBatchBytes: memoryLimits.WorkspaceFactBatchBytes,
			PeakRssBytes: initialIndexPeakRss,
			RetainedHeapBytes: initialIndexRetainedHeap,
			DatabaseBytes: databaseBytes,
			OutputChecksum: checksum);

		return new BenchmarkSampleResult(run, snapshot);
	}

	private static async ValueTask ValidateSnapshotAsync(
		IGraphStore store,
		Snapshot snapshot,
		Corpus corpus,
		CancellationToken cancellationToken)
	{
		var counts = await store.GetFactCountsAsync(snapshot, cancellationToken).ConfigureAwait(false);
		if ((corpus.ExpectedNodes > 0 && counts.Nodes != corpus.ExpectedNodes) ||
			(corpus.ExpectedEdges > 0 && counts.Edges != corpus.ExpectedEdges))
		{
			throw new InvalidOperationException(
				$"validate benchmark corpus: graph contains {counts.Nodes} nodes and {counts.Edges} edges, want {corpus.ExpectedNodes} nodes and {corpus.ExpectedEdges} edges");
		}

		var checkedTerms = new HashSet<string>(4, StringComparer.Ordinal);
		(string Term, bool Exact)[] lookups =
		[
			(corpus.PathSource, true),
			(corpus.PathTarget, true),
			(corpus.QueryTerm, false),
			(corpus.ExplainTerm, false),
		];

		for (var i = 0; i < lookups.Length; i++)
		{
			var (term, exact) = lookups[i];
			if (!checkedTerms.Add(term))
			{
				continue;
			}

			var matches = exact
				? await store.LookupExactNodesAsync(snapshot, term, cancellationToken).ConfigureAwait(false)
				: await store.LookupNodesAsync(
					snapshot,
					new NodeLookupRequest { Text = term, Limit = 1 },
					cancellationToken).ConfigureAwait(false);

			if (matches.Count == 0)
			{
				throw new InvalidOperationException(
					$"validate benchmark corpus: expected graph node \"{term}\" is unavailable");
			}
		}
	}

	private static string EscapeQueryString(string value) =>
		value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

	private static void DeleteDatabaseFiles(string databasePath)
	{
		DeleteIfExists(databasePath);
		DeleteIfExists(databasePath + "-wal");
		DeleteIfExists(databasePath + "-shm");
	}

	private static void DeleteIfExists(string path)
	{
		if (File.Exists(path))
		{
			File.Delete(path);
		}
	}
}
