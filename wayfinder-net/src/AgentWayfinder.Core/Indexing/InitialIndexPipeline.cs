using System.Buffers;
using System.Diagnostics;
using System.Threading.Channels;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Indexing;

public sealed class InitialIndexPipeline
{
	public const int InitialContributionQueueCapacity = 32;
	public const int ResolverProjectionPageSize = 128;

	private readonly IContributionSessionStore _store;
	private readonly IExtractorRegistry _registry;
	private readonly IWorkspaceDiscoverer _discoverer;
	private readonly IndexRequest _request;
	private readonly string _root;
	private readonly bool _allowEmpty;
	private readonly int? _workerCountOverride;
	private readonly Func<CancellationToken, Func<DiscoveredSource, CancellationToken, ValueTask>, ValueTask<int>>? _sourceStreamOverride;
	private readonly Func<string, DiscoveredSource, IExtractorRegistry, ExtractionWorkerPool, ValueTask<ExtractedSource>>? _extractSourceOverride;
	private readonly Func<ExtractionWorkerPool>? _workerPoolFactoryOverride;

	private readonly HashSet<GroupKey> _groups = [];
	private readonly List<PipelineInterval> _writeIntervals = [];

	private TimeSpan _discovery;
	private TimeSpan _pipelineWall;
	private TimeSpan _extraction;
	private TimeSpan _extractorBusy;
	private TimeSpan _writerBusy;
	private TimeSpan _producerBlocked;
	private TimeSpan _overlap;
	private TimeSpan _resolution;
	private TimeSpan _preparation;
	private TimeSpan _storageWrite;
	private TimeSpan _commit;
	private TimeSpan _stagedTransaction;
	private int _queueHighWater;
	private int _workerCount;

	public InitialIndexPipeline(
		IContributionSessionStore store,
		IExtractorRegistry registry,
		IWorkspaceDiscoverer discoverer,
		IndexRequest request,
		string root,
		bool allowEmpty = false)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(registry);
		ArgumentNullException.ThrowIfNull(discoverer);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrEmpty(root);

		_store = store;
		_registry = registry;
		_discoverer = discoverer;
		_request = request;
		_root = root;
		_allowEmpty = allowEmpty;
	}

	internal InitialIndexPipeline(
		IContributionSessionStore store,
		IExtractorRegistry registry,
		IWorkspaceDiscoverer discoverer,
		IndexRequest request,
		string root,
		bool allowEmpty,
		int? workerCountOverride,
		Func<CancellationToken, Func<DiscoveredSource, CancellationToken, ValueTask>, ValueTask<int>>? sourceStreamOverride,
		Func<string, DiscoveredSource, IExtractorRegistry, ExtractionWorkerPool, ValueTask<ExtractedSource>>? extractSourceOverride,
		Func<ExtractionWorkerPool>? workerPoolFactoryOverride)
		: this(store, registry, discoverer, request, root, allowEmpty)
	{
		_workerCountOverride = workerCountOverride;
		_sourceStreamOverride = sourceStreamOverride;
		_extractSourceOverride = extractSourceOverride;
		_workerPoolFactoryOverride = workerPoolFactoryOverride;
	}

	public async ValueTask<IndexResult> RunAsync(CancellationToken cancellationToken = default)
	{
		var pipelineStarted = Stopwatch.GetTimestamp();
		var preparationStarted = Stopwatch.GetTimestamp();
		var session = await _store.BeginContributionSessionAsync(_root, cancellationToken).ConfigureAwait(false);
		var committed = false;

		try
		{
			_preparation = Stopwatch.GetElapsedTime(preparationStarted);
			ReportProgress(_request.Progress, new IndexProgress(IndexProgressPhase.Extract));

			var (summary, writeDuration) = await ExtractAndWriteContributionsAsync(
				session,
				completed => ReportProgress(_request.Progress, new IndexProgress(IndexProgressPhase.Extract, CompletedSources: completed)),
				cancellationToken).ConfigureAwait(false);

			if (summary.TotalSources == 0 && !_allowEmpty)
			{
				throw new InvalidOperationException("index workspace: no supported source files discovered");
			}

			ReportProgress(
				_request.Progress,
				new IndexProgress(IndexProgressPhase.Extract, CompletedSources: summary.CompletedSources, TotalSources: summary.TotalSources));

			var sealStarted = Stopwatch.GetTimestamp();
			await session.SealContributionsAsync(cancellationToken).ConfigureAwait(false);
			writeDuration += Stopwatch.GetElapsedTime(sealStarted);

			var (workspaceFacts, diagnostics, dependencyWriteDuration) = await ResolveAsync(
				session,
				summary.CompletedSources,
				cancellationToken).ConfigureAwait(false);

			writeDuration += dependencyWriteDuration;
			_writerBusy = writeDuration;

			var totalCounts = new FactCounts(
				workspaceFacts.Nodes + summary.TotalNodes,
				workspaceFacts.Edges + summary.TotalEdges);

			var result = await CommitAsync(session, summary, totalCounts, diagnostics, cancellationToken).ConfigureAwait(false);
			committed = true;

			_pipelineWall = Stopwatch.GetElapsedTime(pipelineStarted);
			ReportMetrics();
			return result;
		}
		finally
		{
			if (!committed)
			{
				try
				{
					await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
				}
				catch
				{
					// Best-effort rollback on failure; preserve original exception.
				}
			}

			await session.DisposeAsync().ConfigureAwait(false);
		}
	}

	internal async ValueTask<(ExtractionSummary Summary, TimeSpan WriteDuration)> ExtractAndWriteContributionsAsync(
		IContributionSession session,
		Action<int>? progress,
		CancellationToken cancellationToken)
	{
		var started = Stopwatch.GetTimestamp();
		using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		var jobs = Channel.CreateBounded<ExtractionJob>(new BoundedChannelOptions(InitialContributionQueueCapacity)
		{
			FullMode = BoundedChannelFullMode.Wait,
			SingleWriter = true,
			SingleReader = false,
		});
		var results = Channel.CreateBounded<ExtractionResult>(new BoundedChannelOptions(InitialContributionQueueCapacity)
		{
			FullMode = BoundedChannelFullMode.Wait,
			SingleWriter = false,
			SingleReader = true,
		});

		var workerCount = Math.Max(1, _workerCountOverride ?? Environment.ProcessorCount);
		_workerCount = workerCount;

		var metricsLock = new Lock();
		var extractorBusy = TimeSpan.Zero;
		var producerBlocked = TimeSpan.Zero;
		var queueHighWater = 0;
		var producersFinishedAt = started;
		var sourceCount = 0;
		Exception? producerError = null;

		var workerTasks = new Task[workerCount];
		for (var i = 0; i < workerCount; i++)
		{
			workerTasks[i] = Task.Run(async () =>
			{
				ExtractionWorkerPool pool;
				try
				{
					pool = _workerPoolFactoryOverride is not null
						? _workerPoolFactoryOverride()
						: new ExtractionWorkerPool(_registry, _request.RetainCatalogUnits);
				}
				catch (Exception ex)
				{
					await runCts.CancelAsync().ConfigureAwait(false);
					await results.Writer.WriteAsync(
						new ExtractionResult(-1, default, ex, WorkerInitialization: true),
						CancellationToken.None).ConfigureAwait(false);
					return;
				}

				using (pool)
				{
					await foreach (var job in jobs.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
					{
						var extractionStarted = Stopwatch.GetTimestamp();
						ExtractedSource extracted = default;
						Exception? extractionException = null;
						try
						{
							extracted = _extractSourceOverride is not null
								? await _extractSourceOverride(_root, job.Source, _registry, pool).ConfigureAwait(false)
								: ExtractDiscoveredSource(_root, job.Source, _registry, pool);
						}
						catch (Exception ex)
						{
							extractionException = ex;
						}

						var extractionElapsed = Stopwatch.GetElapsedTime(extractionStarted);
						lock (metricsLock)
						{
							extractorBusy += extractionElapsed;
						}

						if (extractionException is not null)
						{
							await runCts.CancelAsync().ConfigureAwait(false);
						}

						lock (metricsLock)
						{
							var depth = Math.Min(InitialContributionQueueCapacity, results.Reader.Count + 1);
							if (depth > queueHighWater)
							{
								queueHighWater = depth;
							}
						}

						var blockedStarted = Stopwatch.GetTimestamp();
						await results.Writer.WriteAsync(
							new ExtractionResult(job.Index, extracted, extractionException, WorkerInitialization: false),
							CancellationToken.None).ConfigureAwait(false);
						var blockedElapsed = Stopwatch.GetElapsedTime(blockedStarted);
						lock (metricsLock)
						{
							producerBlocked += blockedElapsed;
						}

						if (extractionException is not null)
						{
							return;
						}
					}
				}
			}, CancellationToken.None);
		}

		var producerTask = Task.Run(async () =>
		{
			var discoveryStarted = Stopwatch.GetTimestamp();
			try
			{
				var sourceIndex = 0;
				async ValueTask EmitAsync(DiscoveredSource source, CancellationToken ct)
				{
					if (_registry.TryGetForPath(source.Path, out var extractor))
					{
						_groups.Add(new GroupKey(source.ProjectId, extractor.Metadata.Name));
					}

					var job = new ExtractionJob(sourceIndex++, source);
					await jobs.Writer.WriteAsync(job, ct).ConfigureAwait(false);
				}

				if (_sourceStreamOverride is not null)
				{
					sourceCount = await _sourceStreamOverride(runCts.Token, EmitAsync).ConfigureAwait(false);
				}
				else
				{
					var (_, count) = await _discoverer.DiscoverStreamAsync(
						_root,
						new DiscoverOptions(_request.ConfiguredRoots),
						EmitAsync,
						runCts.Token).ConfigureAwait(false);
					sourceCount = count;
				}
			}
			catch (Exception ex)
			{
				producerError = ex;
				await runCts.CancelAsync().ConfigureAwait(false);
			}
			finally
			{
				_discovery = Stopwatch.GetElapsedTime(discoveryStarted);
				jobs.Writer.TryComplete();
			}
		}, CancellationToken.None);

		var closerTask = Task.Run(async () =>
		{
			await Task.WhenAll(workerTasks).ConfigureAwait(false);
			producersFinishedAt = Stopwatch.GetTimestamp();
			results.Writer.TryComplete();
		}, CancellationToken.None);

		var completedSources = 0;
		var totalNodes = 0;
		var totalEdges = 0;
		var projectNodes = new HashSet<string>(StringComparer.Ordinal);
		var writeDuration = TimeSpan.Zero;
		Exception? workerInitializationError = null;
		ExtractionResult? extractionError = null;
		Exception? writeError = null;
		var failed = false;

		await foreach (var result in results.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
		{
			if (result.Error is not null)
			{
				if (result.WorkerInitialization)
				{
					workerInitializationError ??= result.Error;
				}
				else if (extractionError is null || result.Index < extractionError.Value.Index)
				{
					extractionError = result;
				}

				if (!failed)
				{
					failed = true;
					await runCts.CancelAsync().ConfigureAwait(false);
				}
				continue;
			}

			if (failed)
			{
				continue;
			}

			var writeStarted = Stopwatch.GetTimestamp();
			try
			{
				var contribution = result.Source.Contribution;
				await session.StageSourceAsync(contribution.SourcePath, cancellationToken).ConfigureAwait(false);
				await session.WriteContributionAsync(contribution, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				writeError = ex;
				failed = true;
				await runCts.CancelAsync().ConfigureAwait(false);
				continue;
			}

			var writeEnded = Stopwatch.GetTimestamp();
			writeDuration += Stopwatch.GetElapsedTime(writeStarted, writeEnded);
			_writeIntervals.Add(new PipelineInterval(writeStarted, writeEnded));

			completedSources++;
			var facts = result.Source.Contribution.Facts;
			for (var i = 0; i < facts.Nodes.Count; i++)
			{
				var node = facts.Nodes[i];
				if (!string.Equals(node.Kind, "project", StringComparison.Ordinal))
				{
					totalNodes++;
					continue;
				}
				if (projectNodes.Add(node.Id))
				{
					totalNodes++;
				}
			}
			totalEdges += facts.Edges.Count;
			progress?.Invoke(completedSources);
		}

		await Task.WhenAll(producerTask, closerTask).ConfigureAwait(false);

		cancellationToken.ThrowIfCancellationRequested();

		if (producerError is not null && producerError is not OperationCanceledException)
		{
			throw producerError;
		}
		if (workerInitializationError is not null)
		{
			throw workerInitializationError;
		}
		if (extractionError is not null)
		{
			throw extractionError.Value.Error!;
		}
		if (writeError is not null)
		{
			throw writeError;
		}

		_extraction = Stopwatch.GetElapsedTime(started, producersFinishedAt);
		lock (metricsLock)
		{
			_extractorBusy = extractorBusy;
			_producerBlocked = producerBlocked;
			_queueHighWater = queueHighWater;
		}

		var overlap = TimeSpan.Zero;
		for (var i = 0; i < _writeIntervals.Count; i++)
		{
			var interval = _writeIntervals[i];
			var overlapStart = Math.Max(started, interval.Started);
			var overlapEnd = Math.Min(producersFinishedAt, interval.Ended);
			if (overlapEnd > overlapStart)
			{
				overlap += Stopwatch.GetElapsedTime(overlapStart, overlapEnd);
			}
		}
		_overlap = overlap;

		return (new ExtractionSummary(completedSources, sourceCount, totalNodes, totalEdges), writeDuration);
	}

	private async ValueTask<(FactCounts Counts, List<Diagnostic> Diagnostics, TimeSpan DependencyWriteDuration)> ResolveAsync(
		IContributionSession session,
		int completedSources,
		CancellationToken cancellationToken)
	{
		ReportProgress(
			_request.Progress,
			new IndexProgress(IndexProgressPhase.Resolve, CompletedSources: completedSources, TotalSources: completedSources));

		var resolutionStarted = Stopwatch.GetTimestamp();
		var (diagnostics, dependencyWriteDuration) = await ResolveProjectionPagesAsync(session, cancellationToken).ConfigureAwait(false);
		var counts = await session.SealWorkspaceFactsAsync(cancellationToken).ConfigureAwait(false);
		_resolution = Stopwatch.GetElapsedTime(resolutionStarted);
		return (counts, diagnostics, dependencyWriteDuration);
	}

	private async ValueTask<(List<Diagnostic> Diagnostics, TimeSpan DependencyWriteDuration)> ResolveProjectionPagesAsync(
		IContributionSession session,
		CancellationToken cancellationToken)
	{
		var sortedGroups = new List<GroupKey>(_groups);
		sortedGroups.Sort(static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.ProjectId, right.ProjectId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Language, right.Language);
		});

		var snapshot = new Snapshot(_root, 0, default);
		var sessionResolverIndex = new ContributionSessionResolverIndex(session, snapshot);
		var diagnostics = new List<Diagnostic>();
		var dependencyWriteDuration = TimeSpan.Zero;

		for (var g = 0; g < sortedGroups.Count; g++)
		{
			var group = sortedGroups[g];
			if (!_registry.TryGetByLanguage(group.Language, out var extractor))
			{
				throw new InvalidOperationException($"unsupported resolver \"{group.Language}\"");
			}

			var fileView = WorkspaceIndexer.CreateResolverFileView(_root, group.ProjectId, group.Language);
			var after = string.Empty;

			while (true)
			{
				var projections = await session.GetResolverProjectionPageAsync(
					snapshot,
					new ResolverProjectionPageRequest(group.ProjectId, group.Language, after, ResolverProjectionPageSize),
					cancellationToken).ConfigureAwait(false);

				if (projections.Count == 0)
				{
					break;
				}

				after = projections[^1].SourcePath;
				var contributions = new Contribution[projections.Count];
				for (var i = 0; i < projections.Count; i++)
				{
					var projection = projections[i];
					contributions[i] = WorkspaceIndexer.CreateProjectionContribution(projection, extractor.Vocabulary);
					for (var d = 0; d < projection.Diagnostics.Count; d++)
					{
						diagnostics.Add(projection.Diagnostics[d]);
					}
				}

				var pageResolution = await extractor.ResolvePageAsync(
					contributions,
					group.ProjectId,
					sessionResolverIndex,
					fileView,
					cancellationToken).ConfigureAwait(false);

				var updated = WorkspaceIndexer.AttachResolvedDependencies(contributions, pageResolution.Facts);

				var dependenciesStarted = Stopwatch.GetTimestamp();
				await session.ReplaceContributionDependenciesAsync(updated, cancellationToken).ConfigureAwait(false);
				dependencyWriteDuration += Stopwatch.GetElapsedTime(dependenciesStarted);

				await session.WriteWorkspaceFactsAsync(new Facts([], pageResolution.Facts.Edges), cancellationToken).ConfigureAwait(false);

				for (var d = 0; d < pageResolution.Diagnostics.Count; d++)
				{
					diagnostics.Add(pageResolution.Diagnostics[d]);
				}
			}
		}

		return (diagnostics, dependencyWriteDuration);
	}

	private async ValueTask<IndexResult> CommitAsync(
		IContributionSession session,
		ExtractionSummary summary,
		FactCounts totalCounts,
		List<Diagnostic> diagnostics,
		CancellationToken cancellationToken)
	{
		ReportProgress(
			_request.Progress,
			new IndexProgress(
				IndexProgressPhase.Publish,
				CompletedSources: summary.CompletedSources,
				TotalSources: summary.CompletedSources,
				TotalNodes: totalCounts.Nodes,
				TotalEdges: totalCounts.Edges));

		var snapshot = await session.CommitAsync(
			new CommitRequest
			{
				Measurement = measurement =>
				{
					switch (measurement.Name)
					{
						case PublishMeasurementNames.Commit:
							_commit += measurement.Duration;
							break;
						case PublishMeasurementNames.StagedTransaction:
							_stagedTransaction += measurement.Duration;
							break;
					}
				},
				StorageWriteMeasurement = measurement =>
				{
					if (!measurement.NotApplicable)
					{
						_storageWrite += measurement.Duration;
					}
					_request.StorageWriteMeasurement?.Invoke(measurement);
				},
			},
			cancellationToken).ConfigureAwait(false);

		ReportProgress(
			_request.Progress,
			new IndexProgress(
				IndexProgressPhase.Publish,
				CompletedSources: summary.CompletedSources,
				TotalSources: summary.CompletedSources,
				WrittenNodes: totalCounts.Nodes,
				TotalNodes: totalCounts.Nodes,
				WrittenEdges: totalCounts.Edges,
				TotalEdges: totalCounts.Edges));

		return new IndexResult(snapshot, diagnostics);
	}

	private void ReportMetrics()
	{
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.Discovery, _discovery);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.PipelineWall, _pipelineWall);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.Extraction, _extraction);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.ExtractorBusy, _extractorBusy);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.WriterBusy, _writerBusy);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.ProducerBlocked, _producerBlocked);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.ExtractionWriteOverlap, _overlap);
		ReportMeasurement(_request.Measurement, IndexMeasurementNames.Resolution, _resolution);
		ReportMeasurement(_request.Measurement, PublishMeasurementNames.PublicationPreparation, _preparation);
		ReportMeasurement(_request.Measurement, PublishMeasurementNames.StorageWrite, _storageWrite);
		ReportMeasurement(_request.Measurement, PublishMeasurementNames.Commit, _commit);
		ReportMeasurement(_request.Measurement, PublishMeasurementNames.StagedTransaction, _stagedTransaction);

		_request.PipelineStatistics?.Invoke(new PipelineStatistics(
			ExtractionWorkers: _workerCount,
			SourceQueueCapacity: InitialContributionQueueCapacity,
			ContributionQueueHighWater: _queueHighWater,
			ContributionQueueCapacity: InitialContributionQueueCapacity,
			ResolverPageSize: ResolverProjectionPageSize));
	}

	internal static ExtractedSource ExtractDiscoveredSource(
		string root,
		DiscoveredSource source,
		IExtractorRegistry registry,
		ExtractionWorkerPool workerPool)
	{
		if (!registry.TryGetForPath(source.Path, out var extractor))
		{
			throw new InvalidOperationException($"extract source \"{source.Path}\": no registered extractor");
		}

		var fullPath = Path.Combine(root, source.Path.Replace('/', Path.DirectorySeparatorChar));
		using var stream = new FileStream(
			fullPath,
			FileMode.Open,
			FileAccess.Read,
			FileShare.Read,
			bufferSize: 4096,
			FileOptions.SequentialScan);

		var length = stream.Length;
		if (length > int.MaxValue)
		{
			throw new IOException($"read source \"{source.Path}\": file exceeds maximum supported size");
		}

		var fileLength = (int)length;
		var worker = workerPool.GetOrCreate(extractor);
		if (fileLength == 0)
		{
			var emptyContribution = worker.Extract(new SourceInput(
				source.ProjectId,
				source.Path,
				ReadOnlyMemory<byte>.Empty,
				OmitCatalogUnits: !workerPool.RetainCatalogUnits));
			return new ExtractedSource(source.ProjectId, extractor.Metadata.Name, emptyContribution);
		}

		var rented = ArrayPool<byte>.Shared.Rent(fileLength);
		try
		{
			var totalRead = 0;
			while (totalRead < fileLength)
			{
				var read = stream.Read(rented, totalRead, fileLength - totalRead);
				if (read == 0)
				{
					break;
				}
				totalRead += read;
			}

			var contribution = worker.Extract(new SourceInput(
				source.ProjectId,
				source.Path,
				rented.AsMemory(0, totalRead),
				OmitCatalogUnits: !workerPool.RetainCatalogUnits));
			return new ExtractedSource(source.ProjectId, extractor.Metadata.Name, contribution);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(rented);
		}
	}

	internal static void ReportProgress(Action<IndexProgress>? callback, IndexProgress progress) =>
		callback?.Invoke(progress);

	internal static void ReportMeasurement(Action<IndexMeasurement>? callback, string name, TimeSpan duration) =>
		callback?.Invoke(new IndexMeasurement(name, duration));

	internal readonly record struct ExtractedSource(
		string ProjectId,
		string Language,
		Contribution Contribution);

	internal readonly record struct ExtractionSummary(
		int CompletedSources,
		int TotalSources,
		int TotalNodes,
		int TotalEdges);

	internal sealed class ExtractionWorkerPool : IDisposable
	{
		private readonly IExtractorRegistry _registry;
		private readonly Dictionary<string, IExtractionWorker> _workers = new(StringComparer.Ordinal);
		private bool _disposed;

		public ExtractionWorkerPool(IExtractorRegistry registry, bool retainCatalogUnits)
		{
			_registry = registry;
			RetainCatalogUnits = retainCatalogUnits;
		}

		public bool RetainCatalogUnits { get; }

		public IExtractionWorker GetOrCreate(IExtractor extractor)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			var language = extractor.Metadata.Name;
			if (_workers.TryGetValue(language, out var worker))
			{
				return worker;
			}

			var created = extractor.CreateWorker();
			_workers[language] = created;
			return created;
		}

		public IExtractionWorker GetOrCreateForPath(string sourcePath)
		{
			if (!_registry.TryGetForPath(sourcePath, out var extractor))
			{
				throw new InvalidOperationException($"extract source \"{sourcePath}\": no registered extractor");
			}
			return GetOrCreate(extractor);
		}

		public void Dispose()
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			foreach (var worker in _workers.Values)
			{
				worker.Dispose();
			}
			_workers.Clear();
		}
	}

	private readonly record struct ExtractionJob(int Index, DiscoveredSource Source);

	private readonly record struct ExtractionResult(
		int Index,
		ExtractedSource Source,
		Exception? Error,
		bool WorkerInitialization);

	private readonly record struct PipelineInterval(long Started, long Ended);

	private readonly record struct GroupKey(string ProjectId, string Language);

	private sealed class ContributionSessionResolverIndex : IResolverIndex
	{
		private readonly IContributionSession _session;
		private readonly Snapshot _snapshot;

		public ContributionSessionResolverIndex(IContributionSession session, Snapshot snapshot)
		{
			_session = session;
			_snapshot = snapshot;
		}

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			ResolverTargetRequest request,
			CancellationToken cancellationToken) =>
			_session.TryGetResolverTargetAsync(_snapshot, request, cancellationToken);

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken) =>
			_session.GetResolverPackagePageAsync(_snapshot, request, cancellationToken);
	}
}
