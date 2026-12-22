using System.Text;
using AgentWayfinder.Core.Benchmarking;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Indexing;

public sealed class InitialIndexPipelineTests
{
	[Test]
	public async Task InitialIndexPipeline_EnforcesBoundedChannelBackpressureAndReportsAllMetrics()
	{
		var fakeExtractor = new FakeTypeScriptExtractor();
		var registry = ExtractorRegistry.Create(fakeExtractor);
		const int sourceCount = 64;
		var sources = new DiscoveredSource[sourceCount];
		for (var i = 0; i < sourceCount; i++)
		{
			sources[i] = new DiscoveredSource($"src/file-{i:D3}.ts", "project:.");
		}

		var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var extractedCount = 0;
		var allExtracted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		var blockingSession = new BlockingFirstWriteSession(writeStarted, releaseWrite);
		var store = new SingleSessionStore(blockingSession);

		var measurements = new List<IndexMeasurement>();
		PipelineStatistics? stats = null;

		var request = new IndexRequest
		{
			Root = ".",
			Measurement = measurements.Add,
			PipelineStatistics = s => stats = s,
		};

		var pipeline = new InitialIndexPipeline(
			store,
			registry,
			new WorkspaceDiscoverer(),
			request,
			".",
			allowEmpty: false,
			workerCountOverride: 8,
			sourceStreamOverride: async (ct, emit) =>
			{
				for (var i = 0; i < sources.Length; i++)
				{
					await emit(sources[i], ct);
				}
				return sources.Length;
			},
			extractSourceOverride: (_, source, _, _) =>
			{
				var contribution = fakeExtractor.CreateEmptyContribution(source.ProjectId, source.Path);
				if (Interlocked.Increment(ref extractedCount) == sourceCount)
				{
					allExtracted.TrySetResult();
				}
				return ValueTask.FromResult(new InitialIndexPipeline.ExtractedSource(
					source.ProjectId,
					fakeExtractor.Metadata.Name,
					contribution));
			},
			workerPoolFactoryOverride: null);

		var runTask = pipeline.RunAsync(CancellationToken.None).AsTask();

		await writeStarted.Task;
		// While first write is blocked, workers fill the bounded results channel up to capacity (32)
		// and block until we release the writer. Verify queue never exceeds capacity.
		await Task.Delay(30);
		releaseWrite.TrySetResult();

		var result = await runTask;
		await allExtracted.Task;

		await Assert.That(result.Snapshot.Version).IsEqualTo(1UL);
		await Assert.That(blockingSession.WrittenCount).IsEqualTo(sourceCount);
		await Assert.That(stats).IsNotNull();
		await Assert.That(stats!.Value.ContributionQueueCapacity).IsEqualTo(InitialIndexPipeline.InitialContributionQueueCapacity);
		await Assert.That(stats.Value.ContributionQueueHighWater).IsGreaterThan(0);
		await Assert.That(stats.Value.ContributionQueueHighWater).IsLessThanOrEqualTo(InitialIndexPipeline.InitialContributionQueueCapacity);
		await Assert.That(stats.Value.ResolverPageSize).IsEqualTo(InitialIndexPipeline.ResolverProjectionPageSize);
		await Assert.That(stats.Value.ExtractionWorkers).IsEqualTo(8);

		var names = measurements.Select(static m => m.Name).ToArray();
		await Assert.That(names).IsEquivalentTo(BenchmarkLimits.PhaseMeasurementOrder.ToArray());

		var overlap = measurements.Single(static m => m.Name == IndexMeasurementNames.ExtractionWriteOverlap).Duration;
		await Assert.That(overlap).IsGreaterThan(TimeSpan.Zero);
	}

	[Test]
	public async Task InitialIndexPipeline_ReturnsDeterministicEarliestSourceError()
	{
		var fakeExtractor = new FakeTypeScriptExtractor();
		var registry = ExtractorRegistry.Create(fakeExtractor);
		DiscoveredSource[] sources =
		[
			new("src/first.ts", "project:."),
			new("src/second.ts", "project:."),
		];

		var secondFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstFinished = false;
		var session = new InMemoryContributionSession();
		var pipeline = new InitialIndexPipeline(
			new SingleSessionStore(session),
			registry,
			new WorkspaceDiscoverer(),
			new IndexRequest { Root = "." },
			".",
			allowEmpty: false,
			workerCountOverride: 2,
			sourceStreamOverride: async (ct, emit) =>
			{
				for (var i = 0; i < sources.Length; i++)
				{
					await emit(sources[i], ct);
				}
				return sources.Length;
			},
			extractSourceOverride: async (_, source, _, _) =>
			{
				if (source.Path == "src/first.ts")
				{
					await secondFinished.Task;
					firstFinished = true;
					throw new InvalidOperationException("first source failed");
				}
				secondFinished.TrySetResult();
				throw new InvalidOperationException("second source failed");
			},
			workerPoolFactoryOverride: null);

		var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
			await pipeline.RunAsync(CancellationToken.None));

		await Assert.That(error).IsNotNull();
		await Assert.That(error!.Message).IsEqualTo("first source failed");
		await Assert.That(firstFinished).IsTrue();
		await Assert.That(session.RolledBack).IsTrue();
	}

	[Test]
	public async Task InitialIndexPipeline_CallerCancellationTakesPrecedenceOverExtractionError()
	{
		var fakeExtractor = new FakeTypeScriptExtractor();
		var registry = ExtractorRegistry.Create(fakeExtractor);
		using var cts = new CancellationTokenSource();
		var session = new InMemoryContributionSession();

		var pipeline = new InitialIndexPipeline(
			new SingleSessionStore(session),
			registry,
			new WorkspaceDiscoverer(),
			new IndexRequest { Root = "." },
			".",
			allowEmpty: false,
			workerCountOverride: 2,
			sourceStreamOverride: async (ct, emit) =>
			{
				await emit(new DiscoveredSource("src/first.ts", "project:."), ct);
				await emit(new DiscoveredSource("src/second.ts", "project:."), ct);
				return 2;
			},
			extractSourceOverride: (_, source, _, _) =>
			{
				cts.Cancel();
				throw new InvalidOperationException($"failed {source.Path}");
			},
			workerPoolFactoryOverride: null);

		await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			await pipeline.RunAsync(cts.Token));

		await Assert.That(session.RolledBack).IsTrue();
	}

	[Test]
	public async Task WorkspaceIndexer_InitialAndIncrementalPublishBatchResolveDependenciesAndEmitResolverMetrics()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = """{"name":"fixture"}""",
			["src/a.ts"] = "import ./b.ts\nexport a\n",
			["src/b.ts"] = "export b\n",
			["src/c.ts"] = "export c\n",
		});

		var extractor = new FakeTypeScriptExtractor();
		var registry = ExtractorRegistry.Create(extractor);
		var store = new InMemoryGraphStore();
		var indexer = new WorkspaceIndexer(registry);

		var initialResult = await indexer.IndexAsync(
			store,
			new IndexRequest { Root = fixture.Root },
			CancellationToken.None);

		await Assert.That(initialResult.Snapshot.Version).IsEqualTo(1UL);
		await Assert.That(extractor.CreatedWorkers).IsGreaterThan(0);
		await Assert.That(extractor.DisposedWorkers).IsEqualTo(extractor.CreatedWorkers);
		await Assert.That(store.CurrentEdges.Any(e => e.Relation == "imports")).IsTrue();

		// Now update src/b.ts and verify incremental PublishBatchAsync finds affected src/a.ts,
		// resolves with override index, attaches resolved dependencies, and reports all 6 resolver metrics.
		File.WriteAllText(Path.Combine(fixture.Root, "src", "b.ts"), "export b2\n");
		var resolverMetrics = new List<IndexMeasurement>();

		var updatedSnapshot = await indexer.PublishBatchAsync(
			store,
			new IndexBatchRequest
			{
				Root = fixture.Root,
				ChangedPaths = ["src/b.ts"],
				Measurement = resolverMetrics.Add,
			},
			CancellationToken.None);

		await Assert.That(updatedSnapshot.Version).IsEqualTo(2UL);
		await Assert.That(resolverMetrics.Select(static m => m.Name).ToArray())
			.IsEquivalentTo(BenchmarkLimits.ResolverMeasurementOrder.ToArray());
		await Assert.That(store.LastReplacedOwners).IsEquivalentTo(["src/a.ts", "src/b.ts"]);
		await Assert.That(store.CurrentDependencies["src/a.ts"]).IsEquivalentTo(["src/b.ts"]);

		// Verify deletion removes target from override resolver index.
		File.Delete(Path.Combine(fixture.Root, "src", "b.ts"));
		var afterDelete = await indexer.PublishBatchAsync(
			store,
			new IndexBatchRequest
			{
				Root = fixture.Root,
				ChangedPaths = ["src/b.ts"],
			},
			CancellationToken.None);

		await Assert.That(afterDelete.Version).IsEqualTo(3UL);
		await Assert.That(store.CurrentDependencies["src/a.ts"]).IsEmpty();
	}

	[Test]
	public async Task WorkspaceIndexer_PublishBatchFallsBackToInitialIndexWhenWorkspaceMissing()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = """{"name":"fixture"}""",
			["src/only.ts"] = "export only\n",
		});

		var extractor = new FakeTypeScriptExtractor();
		var store = new InMemoryGraphStore();
		var indexer = new WorkspaceIndexer(ExtractorRegistry.Create(extractor));

		var snapshot = await indexer.PublishBatchAsync(
			store,
			new IndexBatchRequest
			{
				Root = fixture.Root,
				ChangedPaths = ["src/only.ts"],
			},
			CancellationToken.None);

		await Assert.That(snapshot.Version).IsEqualTo(1UL);
		await Assert.That(store.CurrentContributions.ContainsKey("src/only.ts")).IsTrue();
	}

	[Test]
	public async Task InitialIndexPipeline_WorkerInitializationFailureTakesPrecedenceOverExtractionFailure()
	{
		var fakeExtractor = new FakeTypeScriptExtractor();
		var registry = ExtractorRegistry.Create(fakeExtractor);
		var extractionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var initFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var factoryCalls = 0;

		var pipeline = new InitialIndexPipeline(
			new SingleSessionStore(new InMemoryContributionSession()),
			registry,
			new WorkspaceDiscoverer(),
			new IndexRequest { Root = "." },
			".",
			allowEmpty: false,
			workerCountOverride: 2,
			sourceStreamOverride: async (ct, emit) =>
			{
				await emit(new DiscoveredSource("src/first.ts", "project:."), ct);
				await emit(new DiscoveredSource("src/second.ts", "project:."), ct);
				return 2;
			},
			extractSourceOverride: async (_, _, _, _) =>
			{
				extractionStarted.TrySetResult();
				await initFailed.Task;
				throw new InvalidOperationException("source extraction failed");
			},
			workerPoolFactoryOverride: () =>
			{
				if (Interlocked.Increment(ref factoryCalls) == 1)
				{
					return new InitialIndexPipeline.ExtractionWorkerPool(registry, retainCatalogUnits: false);
				}
				extractionStarted.Task.GetAwaiter().GetResult();
				initFailed.TrySetResult();
				throw new InvalidOperationException("worker initialization failed");
			});

		var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
			await pipeline.RunAsync(CancellationToken.None));

		await Assert.That(error!.Message).IsEqualTo("worker initialization failed");
	}

	[Test]
	public async Task WorkspaceIndexer_PagesResolverProjectionsAndHandlesEmptyAndLargeFiles()
	{
		var files = new Dictionary<string, string>
		{
			["package.json"] = """{"name":"paged"}""",
			["src/file-000.ts"] = string.Empty,
			["src/file-001.ts"] = "import ./file-002.ts\n" + new string(' ', 8192) + "\nexport large\n",
		};
		for (var i = 2; i < 135; i++)
		{
			files[$"src/file-{i:D3}.ts"] = $"export f{i}\n";
		}

		using var fixture = TempWorkspace.Create(files);
		var extractor = new FakeTypeScriptExtractor();
		var store = new InMemoryGraphStore();
		var indexer = new WorkspaceIndexer(ExtractorRegistry.Create(extractor));

		var result = await indexer.IndexAsync(
			store,
			new IndexRequest { Root = fixture.Root },
			CancellationToken.None);

		await Assert.That(result.Snapshot.Version).IsEqualTo(1UL);
		await Assert.That(store.CurrentContributions.Count).IsEqualTo(135);
		await Assert.That(store.CurrentDependencies["src/file-001.ts"]).IsEquivalentTo(["src/file-002.ts"]);
		await Assert.That(extractor.ResolvePageCalls).IsGreaterThanOrEqualTo(2);
	}

	private sealed class FakeTypeScriptExtractor : IExtractor
	{
		private int _createdWorkers;
		private int _disposedWorkers;
		private int _resolvePageCalls;

		public int CreatedWorkers => Volatile.Read(ref _createdWorkers);

		public int DisposedWorkers => Volatile.Read(ref _disposedWorkers);

		public int ResolvePageCalls => Volatile.Read(ref _resolvePageCalls);

		public ExtractorMetadata Metadata { get; } = new("typescript", "v0", [".ts"]);

		public Vocabulary Vocabulary { get; } = Vocabulary.CreateLanguageVocabulary("typescript", ["typescript:function"]);

		public IExtractionWorker CreateWorker()
		{
			Interlocked.Increment(ref _createdWorkers);
			return new FakeWorker(this);
		}

		public Contribution CreateEmptyContribution(string projectId, string sourcePath)
		{
			var evidence = CreateEvidence(sourcePath);
			var projectNode = new Node(projectId, "project", projectId, projectId, evidence);
			var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", sourcePath, sourcePath, evidence);
			return Contribution.Create(
				Vocabulary,
				new ContributionInput
				{
					ProjectId = projectId,
					SourcePath = sourcePath,
					Metadata = Metadata,
					Facts = new Facts(
						[projectNode, fileNode],
						[new Edge(projectNode.Id, fileNode.Id, "contains", evidence)]),
				});
		}

		public async ValueTask<ResolutionResult> ResolvePageAsync(
			IReadOnlyList<Contribution> contributions,
			string projectId,
			IResolverIndex index,
			ResolverFileView? fileView,
			CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _resolvePageCalls);
			var nodes = new List<Node>();
			var edges = new List<Edge>();

			for (var i = 0; i < contributions.Count; i++)
			{
				var contribution = contributions[i];
				for (var r = 0; r < contribution.UnresolvedReferences.Count; r++)
				{
					var reference = contribution.UnresolvedReferences[r];
					var targetPath = ResolveRelativePath(contribution.SourcePath, reference.Target);
					var (target, found) = await index.TryGetResolverTargetAsync(
						new ResolverTargetRequest(projectId, Metadata.Name, targetPath),
						cancellationToken);
					if (!found || target is null)
					{
						continue;
					}

					var targetFile = target.Nodes.FirstOrDefault(static n => n.Kind == "file");
					if (string.IsNullOrEmpty(targetFile.Id))
					{
						continue;
					}

					nodes.Add(targetFile);
					edges.Add(new Edge(reference.SourceId, targetFile.Id, "imports", CreateEvidence(contribution.SourcePath)));
				}
			}

			return new ResolutionResult(new Facts(nodes, edges), []);
		}

		public ResolutionResult ResolveWorkspace(IReadOnlyList<Contribution> contributions, ResolverFileView? fileView = null) =>
			ResolutionResult.Empty;

		private static string ResolveRelativePath(string sourcePath, string target)
		{
			var dir = Path.GetDirectoryName(sourcePath)?.Replace('\\', '/') ?? string.Empty;
			var stripped = target.StartsWith("./", StringComparison.Ordinal) ? target[2..] : target;
			return string.IsNullOrEmpty(dir) ? stripped : $"{dir}/{stripped}";
		}

		private static FactEvidence CreateEvidence(string sourcePath) =>
			new(new Span(sourcePath, 1, 1, 1, 2), "hash", "typescript@v0", "fake", Confidence.Extracted);

		private sealed class FakeWorker : IExtractionWorker
		{
			private readonly FakeTypeScriptExtractor _owner;
			private bool _disposed;

			public FakeWorker(FakeTypeScriptExtractor owner)
			{
				_owner = owner;
			}

			public Contribution Extract(SourceInput source)
			{
				ObjectDisposedException.ThrowIf(_disposed, this);
				var text = Encoding.UTF8.GetString(source.Contents.Span);
				var evidence = CreateEvidence(source.SourcePath);
				var projectNode = new Node(source.ProjectId, "project", source.ProjectId, source.ProjectId, evidence);
				var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", source.SourcePath, source.SourcePath, evidence);
				var unresolved = new List<UnresolvedReference>();

				foreach (var line in text.Split('\n'))
				{
					var trimmed = line.Trim();
					if (trimmed.StartsWith("import ", StringComparison.Ordinal))
					{
						var target = trimmed["import ".Length..].Trim();
						unresolved.Add(new UnresolvedReference(fileNode.Id, target, ModuleReferenceKind.Import, false, []));
					}
				}

				return Contribution.Create(
					_owner.Vocabulary,
					new ContributionInput
					{
						ProjectId = source.ProjectId,
						SourcePath = source.SourcePath,
						Metadata = _owner.Metadata,
						Facts = new Facts(
							[projectNode, fileNode],
							[new Edge(projectNode.Id, fileNode.Id, "contains", evidence)]),
						UnresolvedReferences = unresolved,
					});
			}

			public void Dispose()
			{
				if (!_disposed)
				{
					_disposed = true;
					Interlocked.Increment(ref _owner._disposedWorkers);
				}
			}
		}
	}

	private sealed class SingleSessionStore(IContributionSession session) : IContributionSessionStore
	{
		public ValueTask<IContributionSession> BeginContributionSessionAsync(string workspace, CancellationToken cancellationToken) =>
			ValueTask.FromResult(session);
	}

	private class InMemoryContributionSession : IContributionSession
	{
		protected readonly Dictionary<string, Contribution> Contributions = new(StringComparer.Ordinal);
		protected readonly List<Edge> WorkspaceEdges = [];

		public int WrittenCount { get; protected set; }

		public bool RolledBack { get; private set; }

		public virtual ValueTask StageSourceAsync(string sourcePath, CancellationToken cancellationToken) =>
			ValueTask.CompletedTask;

		public virtual ValueTask WriteContributionAsync(Contribution contribution, CancellationToken cancellationToken)
		{
			Contributions[contribution.SourcePath] = contribution;
			WrittenCount++;
			return ValueTask.CompletedTask;
		}

		public ValueTask SealContributionsAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

		public ValueTask ReplaceContributionDependenciesAsync(IReadOnlyList<Contribution> contributions, CancellationToken cancellationToken)
		{
			for (var i = 0; i < contributions.Count; i++)
			{
				Contributions[contributions[i].SourcePath] = contributions[i];
			}
			return ValueTask.CompletedTask;
		}

		public ValueTask WriteWorkspaceFactsAsync(Facts facts, CancellationToken cancellationToken)
		{
			WorkspaceEdges.AddRange(facts.Edges);
			return ValueTask.CompletedTask;
		}

		public ValueTask<FactCounts> SealWorkspaceFactsAsync(CancellationToken cancellationToken) =>
			ValueTask.FromResult(new FactCounts(0, WorkspaceEdges.Count));

		public virtual ValueTask<Snapshot> CommitAsync(CommitRequest request, CancellationToken cancellationToken)
		{
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, TimeSpan.FromMilliseconds(1)));
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.StagedTransaction, TimeSpan.FromMilliseconds(1)));
			return ValueTask.FromResult(new Snapshot(".", 1, DateTimeOffset.UtcNow));
		}

		public ValueTask RollbackAsync(CancellationToken cancellationToken)
		{
			RolledBack = true;
			return ValueTask.CompletedTask;
		}

		public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
			Snapshot snapshot,
			ResolverProjectionPageRequest request,
			CancellationToken cancellationToken)
		{
			var page = Contributions.Values
				.Where(c => c.ProjectId == request.ProjectId &&
					c.Metadata.Name == request.Language &&
					string.CompareOrdinal(c.SourcePath, request.AfterSourcePath) > 0)
				.OrderBy(static c => c.SourcePath, StringComparer.Ordinal)
				.Take(request.Limit)
				.Select(static c => new ResolverProjection(
					c.ProjectId,
					c.SourcePath,
					c.Metadata,
					c.Facts.Nodes,
					c.Facts.Edges,
					c.UnresolvedReferences,
					c.SymbolReferences,
					c.ExportedSurfaces,
					c.Dependencies,
					c.Diagnostics))
				.ToArray();
			return ValueTask.FromResult<IReadOnlyList<ResolverProjection>>(page);
		}

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			Snapshot snapshot,
			ResolverTargetRequest request,
			CancellationToken cancellationToken)
		{
			if (Contributions.TryGetValue(request.SourcePath, out var c) &&
				c.ProjectId == request.ProjectId &&
				c.Metadata.Name == request.Language)
			{
				return ValueTask.FromResult<(ResolverTarget?, bool)>((new ResolverTarget(
					c.ProjectId,
					c.SourcePath,
					c.Metadata,
					c.Facts.Nodes,
					c.UnresolvedReferences,
					c.SymbolReferences,
					c.ExportedSurfaces,
					c.Diagnostics), true));
			}
			return ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));
		}

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			Snapshot snapshot,
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<ResolverTarget>>([]);

		public void Dispose()
		{
		}

		public ValueTask DisposeAsync() => ValueTask.CompletedTask;
	}

	private sealed class BlockingFirstWriteSession(
		TaskCompletionSource writeStarted,
		TaskCompletionSource releaseWrite) : InMemoryContributionSession
	{
		private bool _blocked;

		public override async ValueTask WriteContributionAsync(Contribution contribution, CancellationToken cancellationToken)
		{
			if (!_blocked)
			{
				_blocked = true;
				writeStarted.TrySetResult();
				await releaseWrite.Task.WaitAsync(cancellationToken);
			}
			await base.WriteContributionAsync(contribution, cancellationToken);
		}
	}

	private sealed class InMemoryGraphStore : IGraphStore
	{
		private ulong _version;
		private string _workspace = string.Empty;

		public Dictionary<string, Contribution> CurrentContributions { get; } = new(StringComparer.Ordinal);

		public Dictionary<string, IReadOnlyList<string>> CurrentDependencies { get; } = new(StringComparer.Ordinal);

		public List<Edge> CurrentEdges { get; } = [];

		public IReadOnlyList<string> LastReplacedOwners { get; private set; } = [];

		public StoreMemoryLimits MemoryLimits { get; } = new(1000, 1024 * 1024, 128, 1000, 1024 * 1024, 1000, 1024 * 1024);

		public bool NodeFtsEnabled => true;

		public bool SupportsVectorSearch => false;

		public ValueTask<IContributionSession> BeginContributionSessionAsync(string workspace, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IContributionSession>(new StoreBoundSession(this, workspace));

		public ValueTask<Snapshot> OpenSnapshotAsync(OpenSnapshotRequest request, CancellationToken cancellationToken)
		{
			if (_version == 0 || !string.Equals(_workspace, request.Workspace, StringComparison.Ordinal))
			{
				throw new StorageException(StorageErrorCode.WorkspaceNotFound, "workspace not found");
			}
			return ValueTask.FromResult(new Snapshot(_workspace, _version, DateTimeOffset.UtcNow));
		}

		public ValueTask<Snapshot> RollbackAsync(RollbackRequest request, CancellationToken cancellationToken) =>
			throw new NotSupportedException();

		public ValueTask<PruneResult> PruneAsync(PruneRequest request, CancellationToken cancellationToken) =>
			throw new NotSupportedException();

		public ValueTask<Snapshot> PublishAsync(PublishRequest request, CancellationToken cancellationToken)
		{
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.PublicationPreparation, TimeSpan.FromMilliseconds(1)));
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.StorageWrite, TimeSpan.FromMilliseconds(1)));

			LastReplacedOwners = request.ReplacedWorkspaceFactOwners;
			var replacedSet = new HashSet<string>(request.ReplacedWorkspaceFactOwners, StringComparer.Ordinal);
			CurrentEdges.RemoveAll(e => replacedSet.Contains(e.Evidence.Span.Path));

			for (var i = 0; i < request.Update.Contributions.Count; i++)
			{
				var c = request.Update.Contributions[i];
				if (c.Facts.Nodes.Count == 0)
				{
					CurrentContributions.Remove(c.SourcePath);
					CurrentDependencies.Remove(c.SourcePath);
				}
				else
				{
					CurrentContributions[c.SourcePath] = c;
					CurrentDependencies[c.SourcePath] = c.Dependencies.Select(static d => d.TargetPath).ToArray();
				}
			}

			CurrentEdges.AddRange(request.WorkspaceFacts.Edges);
			_workspace = request.Workspace;
			_version++;

			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, TimeSpan.FromMilliseconds(1)));
			return ValueTask.FromResult(new Snapshot(_workspace, _version, DateTimeOffset.UtcNow));
		}

		public ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(
			Snapshot snapshot,
			AffectedSourcesRequest request,
			CancellationToken cancellationToken)
		{
			var changedPaths = new HashSet<string>(
				request.Update.Contributions.Select(static c => c.SourcePath),
				StringComparer.Ordinal);
			var affected = new List<string>();
			foreach (var pair in CurrentDependencies)
			{
				if (pair.Value.Any(changedPaths.Contains))
				{
					affected.Add(pair.Key);
				}
			}
			return ValueTask.FromResult<IReadOnlyList<string>>(affected);
		}

		public ValueTask<FactCounts> GetFactCountsAsync(Snapshot snapshot, CancellationToken cancellationToken)
		{
			var nodeIds = new HashSet<string>(StringComparer.Ordinal);
			var edgeCount = CurrentEdges.Count;
			foreach (var c in CurrentContributions.Values)
			{
				foreach (var n in c.Facts.Nodes)
				{
					nodeIds.Add(n.Id);
				}
				edgeCount += c.Facts.Edges.Count;
			}
			return ValueTask.FromResult(new FactCounts(nodeIds.Count, edgeCount));
		}

		public ValueTask<IReadOnlyList<NodeMatch>> LookupNodesAsync(Snapshot snapshot, NodeLookupRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<NodeMatch>>([]);

		public ValueTask<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(Snapshot snapshot, string identifier, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<NodeMatch>>([]);

		public ValueTask<IReadOnlyList<LexicalMatch>> SearchNodesAsync(Snapshot snapshot, LexicalSearchRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<LexicalMatch>>([]);

		public ValueTask<TraversalResult> TraverseAsync(Snapshot snapshot, TraversalRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new TraversalResult(Facts.Empty, []));

		public ValueTask<Explanation> ExplainAsync(Snapshot snapshot, ExplainRequest request, CancellationToken cancellationToken) =>
			throw new NotSupportedException();

		public ValueTask ExportAsync(Snapshot snapshot, ExportRequest request, IExportSink sink, CancellationToken cancellationToken) =>
			ValueTask.CompletedTask;

		public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
			Snapshot snapshot,
			ResolverProjectionPageRequest request,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<ResolverProjection>>([]);

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			Snapshot snapshot,
			ResolverTargetRequest request,
			CancellationToken cancellationToken)
		{
			if (CurrentContributions.TryGetValue(request.SourcePath, out var c) &&
				c.ProjectId == request.ProjectId &&
				c.Metadata.Name == request.Language)
			{
				return ValueTask.FromResult<(ResolverTarget?, bool)>((new ResolverTarget(
					c.ProjectId,
					c.SourcePath,
					c.Metadata,
					c.Facts.Nodes,
					c.UnresolvedReferences,
					c.SymbolReferences,
					c.ExportedSurfaces,
					c.Diagnostics), true));
			}
			return ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));
		}

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			Snapshot snapshot,
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<ResolverTarget>>([]);

		public ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(Snapshot snapshot, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new GraphQuerySchema([], []));

		public ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(Snapshot snapshot, GraphQueryRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new GraphQueryResult([], Facts.Empty, false));

		public void Dispose()
		{
		}

		private sealed class StoreBoundSession(InMemoryGraphStore owner, string workspace) : InMemoryContributionSession
		{
			public override ValueTask<Snapshot> CommitAsync(CommitRequest request, CancellationToken cancellationToken)
			{
				owner._workspace = workspace;
				owner._version++;
				owner.CurrentContributions.Clear();
				owner.CurrentDependencies.Clear();
				owner.CurrentEdges.Clear();
				foreach (var pair in Contributions)
				{
					owner.CurrentContributions[pair.Key] = pair.Value;
					owner.CurrentDependencies[pair.Key] = pair.Value.Dependencies.Select(static d => d.TargetPath).ToArray();
				}
				owner.CurrentEdges.AddRange(WorkspaceEdges);
				request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, TimeSpan.FromMilliseconds(1)));
				request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.StagedTransaction, TimeSpan.FromMilliseconds(1)));
				return ValueTask.FromResult(new Snapshot(workspace, owner._version, DateTimeOffset.UtcNow));
			}
		}
	}

	private sealed class TempWorkspace : IDisposable
	{
		private TempWorkspace(string root)
		{
			Root = root;
		}

		public string Root { get; }

		public static TempWorkspace Create(IReadOnlyDictionary<string, string> files)
		{
			var root = Path.Combine(
				AppContext.BaseDirectory,
				".test-workspaces",
				"indexing-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(root);

			foreach (var pair in files)
			{
				var fullPath = Path.Combine(root, pair.Key.Replace('/', Path.DirectorySeparatorChar));
				var directory = Path.GetDirectoryName(fullPath);
				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}
				File.WriteAllText(fullPath, pair.Value);
			}

			return new TempWorkspace(root);
		}

		public void Dispose()
		{
			if (Directory.Exists(Root))
			{
				Directory.Delete(Root, recursive: true);
			}
		}
	}
}
