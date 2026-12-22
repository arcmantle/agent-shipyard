using System.Security.Cryptography;
using System.Text;
using AgentWayfinder.Core.Benchmarking;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Benchmarking;

public sealed class BenchmarkCorpusAndLimitsTests
{
	[Test]
	[Arguments(4)]
	[Arguments(10)]
	[Arguments(1000)]
	[Arguments(10000)]
	public async Task ExactScaleCorpusSpec_ProducesExactNodeAndEdgeCounts(int sourceFiles)
	{
		var spec = CorpusGenerator.ExactScaleCorpusSpec(sourceFiles);

		var functionCount = (spec.SourceFiles * spec.FunctionsPerFile) + spec.AdditionalFunctions;
		var expectedNodes = functionCount + spec.SourceFiles + 1;
		var expectedEdges = (2 * functionCount) - spec.UncalledFunctions + (3 * spec.SourceFiles) - 3 + 1;

		await Assert.That(expectedNodes).IsEqualTo(sourceFiles * 100);
		await Assert.That(expectedEdges).IsEqualTo(sourceFiles * 200);

		if (sourceFiles == 10000)
		{
			await Assert.That(spec).IsEqualTo(CorpusGenerator.DefaultCorpusSpec);
		}
	}

	[Test]
	public async Task GenerateCorpus_WritesExactGoParityFilesAndMetadata()
	{
		using var dir = TempDir.Create();
		var spec = CorpusGenerator.ExactScaleCorpusSpec(4);
		var progressCalls = 0;

		var corpus = CorpusGenerator.GenerateCorpus(dir.Root, spec, (_, _) => progressCalls++);

		await Assert.That(progressCalls).IsEqualTo(4);
		await Assert.That(corpus.SourceFiles).IsEqualTo(4);
		await Assert.That(corpus.ExpectedNodes).IsEqualTo(400);
		await Assert.That(corpus.ExpectedEdges).IsEqualTo(800);
		await Assert.That(corpus.UpdatePath).IsEqualTo("src/module-0.ts");
		await Assert.That(corpus.QueryTerm).IsEqualTo("function_0_000");
		await Assert.That(corpus.PathSource).IsEqualTo("src/module-0.ts::function_0_000");
		await Assert.That(corpus.PathTarget).IsEqualTo("src/module-1.ts::function_1_000");
		await Assert.That(corpus.ExplainTerm).IsEqualTo("function_0_000");

		var manifest = File.ReadAllText(Path.Combine(dir.Root, "package.json"));
		await Assert.That(manifest).IsEqualTo("""{"name":"agent-wayfinder-benchmark","type":"module"}""");

		var module0 = File.ReadAllText(Path.Combine(dir.Root, "src", "module-0.ts"));
		await Assert.That(module0).StartsWith(
			"import { function_1_000 } from './module-1';\n" +
			"import './module-2';\n" +
			"export function function_0_000(): number { return function_1_000(); }\n" +
			"export function function_0_001(): number { return function_0_000(); }\n");

		var module3 = File.ReadAllText(Path.Combine(dir.Root, "src", "module-3.ts"));
		await Assert.That(module3).StartsWith(
			"export function function_3_000(): number { return 0; }\n" +
			"export function function_3_001(): number { return function_3_000(); }\n");
	}

	[Test]
	public async Task GenerateRealisticCorpus_WritesMixedDeclarationsWithBoundedFanIn()
	{
		using var dir = TempDir.Create();
		var spec = CorpusGenerator.CreateRealisticCorpusSpec(12);
		var corpus = CorpusGenerator.GenerateRealisticCorpus(dir.Root, spec);

		await Assert.That(corpus.SourceFiles).IsEqualTo(12);
		await Assert.That(corpus.ExpectedNodes).IsEqualTo(0);
		await Assert.That(corpus.ExpectedEdges).IsEqualTo(0);

		var mod0 = File.ReadAllText(Path.Combine(dir.Root, "src", "module-00.ts"));
		await Assert.That(mod0).Contains("export class Cls00");
		await Assert.That(mod0).Contains("export interface Iface00");
		await Assert.That(mod0).Contains("export type Type00");
		await Assert.That(mod0).Contains("export const env00");

		var mod11 = File.ReadAllText(Path.Combine(dir.Root, "src", "module-11.ts"));
		await Assert.That(mod11).Contains("import { function_10_000 } from './module-10';");
		await Assert.That(mod11).Contains("import { function_07_000 } from './module-07';");
		await Assert.That(mod11).DoesNotContain("module-06");
	}

	[Test]
	public async Task BenchmarkLimits_ValidatesExactScaleReportAndCalibration()
	{
		var calibration = BenchmarkLimits.ExactScaleRssCalibration();
		await Assert.That(calibration.SourceFiles).IsEqualTo(10000);
		await Assert.That(calibration.RawPeakRssBytes.Count).IsEqualTo(3);
		await Assert.That(calibration.ApprovedCeiling).IsEqualTo(calibration.BaselineMedian * 105UL / 100UL);

		BenchmarkRun[] validRuns =
		[
			CreateCompleteRun(10000, TimeSpan.FromSeconds(80), calibration.RawPeakRssBytes[0]),
			CreateCompleteRun(10000, TimeSpan.FromSeconds(84), calibration.RawPeakRssBytes[1]),
			CreateCompleteRun(10000, TimeSpan.FromSeconds(94), calibration.RawPeakRssBytes[2]),
		];

		BenchmarkLimits.ValidateExactScaleReport(validRuns, 10000);

		var medians = BenchmarkLimits.Medians(validRuns);
		await Assert.That(medians[0].Name).IsEqualTo("initial_index");
		await Assert.That(medians[0].Duration).IsEqualTo(TimeSpan.FromSeconds(84));

		BenchmarkRun[] overCeiling =
		[
			validRuns[0],
			validRuns[1],
			validRuns[2] with { PeakRssBytes = calibration.ApprovedCeiling + 1 },
		];
		var rssError = Assert.Throws<InvalidOperationException>(() =>
			BenchmarkLimits.ValidateExactScaleReport(overCeiling, 10000));
		await Assert.That(rssError!.Message).Contains("peak RSS");

		BenchmarkRun[] wrongEdgeCount =
		[
			validRuns[0],
			validRuns[1] with { EdgeCount = validRuns[1].EdgeCount - 1 },
			validRuns[2],
		];
		var countError = Assert.Throws<InvalidOperationException>(() =>
			BenchmarkLimits.ValidateExactScaleReport(wrongEdgeCount, 10000));
		await Assert.That(countError!.Message).Contains("1000000 nodes");
	}

	[Test]
	public async Task BenchmarkLimits_MeasureScaleShapeValidatesSublinearHeapGrowth()
	{
		BenchmarkRun[] smaller =
		[
			CreateCompleteRun(1000, TimeSpan.FromSeconds(5), 100_000_000UL, retainedHeapBytes: 50UL << 20),
			CreateCompleteRun(1000, TimeSpan.FromSeconds(5), 100_000_000UL, retainedHeapBytes: 52UL << 20),
			CreateCompleteRun(1000, TimeSpan.FromSeconds(5), 100_000_000UL, retainedHeapBytes: 54UL << 20),
		];
		BenchmarkRun[] sublinearLarger =
		[
			CreateCompleteRun(10000, TimeSpan.FromSeconds(50), 200_000_000UL, retainedHeapBytes: 80UL << 20),
			CreateCompleteRun(10000, TimeSpan.FromSeconds(50), 200_000_000UL, retainedHeapBytes: 82UL << 20),
			CreateCompleteRun(10000, TimeSpan.FromSeconds(50), 200_000_000UL, retainedHeapBytes: 84UL << 20),
		];

		var shape = BenchmarkLimits.MeasureScaleShape(smaller, sublinearLarger);
		await Assert.That(shape.CorpusGrowth).IsEqualTo(10);
		await Assert.That(shape.MaximumRetainedHeapGrowth).IsEqualTo(5.0);
		await Assert.That(shape.SmallerMedianRetainedHeap).IsEqualTo(52UL << 20);
		await Assert.That(shape.LargerMedianRetainedHeap).IsEqualTo(82UL << 20);

		BenchmarkRun[] linearLarger =
		[
			CreateCompleteRun(10000, TimeSpan.FromSeconds(50), 200_000_000UL, retainedHeapBytes: 400UL << 20),
		];
		var error = Assert.Throws<InvalidOperationException>(() =>
			BenchmarkLimits.ValidateScaleShape(smaller, linearLarger));
		await Assert.That(error!.Message).Contains("retained heap");
	}

	[Test]
	public async Task ProcessMemoryMetrics_ReturnsPositivePeakRssAndRetainedHeap()
	{
		var peakRss = ProcessMemoryMetrics.GetPeakRssBytes();
		var retainedHeap = ProcessMemoryMetrics.GetRetainedHeapBytes();

		await Assert.That(peakRss).IsGreaterThan(0UL);
		await Assert.That(retainedHeap).IsGreaterThan(0UL);
	}

	[Test]
	public async Task GraphChecksum_MatchesGoCanonicalSha256Format()
	{
		var evidence = new FactEvidence(
			new Span("src/a.ts", 1, 1, 1, 5),
			"h",
			"typescript@v0",
			"test",
			Confidence.Extracted);
		var node = new Node("file:1", "file", "src/a.ts", "src/a.ts", evidence);
		var edge = new Edge("project:.", "file:1", "contains", evidence);

		var store = new MinimalExportStore([node], [edge]);
		var actual = await GraphChecksum.ComputeAsync(store, new Snapshot(".", 1, DateTimeOffset.UtcNow));

		var canonical = "node\0file:1\0file\0src/a.ts\nedge\0project:.\0file:1\0contains\n";
		var expected = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

		await Assert.That(actual).IsEqualTo(expected);
	}

	[Test]
	public async Task BenchmarkRunner_ExecutesCompleteSampleAndProducesValidReport()
	{
		using var dir = TempDir.Create();
		var corpus = CorpusGenerator.GenerateRealisticCorpus(dir.Root, CorpusGenerator.CreateRealisticCorpusSpec(4));
		var dbPath = Path.Combine(dir.Root, "benchmark.db");

		var extractor = new SimpleFunctionExtractor();
		var runner = new BenchmarkRunner(
			(path, ftsEnabled) => new SimpleInMemoryBenchmarkStore(path, ftsEnabled),
			ExtractorRegistry.Create(extractor),
			new WorkspaceDiscoverer());

		var phases = new List<string>();
		var sample = await runner.RunSampleAsync(new BenchmarkRunRequest
		{
			WorkspaceRoot = dir.Root,
			DatabasePath = dbPath,
			Corpus = corpus,
			FtsEnabled = true,
			ValidateSnapshot = true,
			PhaseStarted = phases.Add,
		});

		await Assert.That(sample.Snapshot.Version).IsEqualTo(2UL);
		await Assert.That(sample.Run.SourceFiles).IsEqualTo(4);
		await Assert.That(sample.Run.OutputChecksum).StartsWith("sha256:");
		await Assert.That(sample.Run.PeakRssBytes).IsGreaterThan(0UL);
		await Assert.That(sample.Run.RetainedHeapBytes).IsGreaterThan(0UL);
		await Assert.That(sample.Run.DatabaseBytes).IsGreaterThan(0L);
		await Assert.That(phases).Contains("initial_index");
		await Assert.That(phases).Contains("incremental_update");
		await Assert.That(phases).Contains("checksum");

		BenchmarkLimits.ValidateReport([sample.Run], corpus.SourceFiles);
	}

	private static BenchmarkRun CreateCompleteRun(
		int sourceFiles,
		TimeSpan initialIndexDuration,
		ulong peakRssBytes,
		ulong retainedHeapBytes = 64UL << 20)
	{
		var measurements = new BenchmarkMeasurement[]
		{
			new("initial_index", initialIndexDuration),
			new("incremental_update", TimeSpan.FromMilliseconds(100)),
			new("query", TimeSpan.FromMilliseconds(10)),
			new("path", TimeSpan.FromMilliseconds(10)),
			new("inspect", TimeSpan.FromMilliseconds(10)),
		};

		var phases = BenchmarkLimits.PhaseMeasurementOrder
			.Select(static name => new BenchmarkMeasurement(name, TimeSpan.FromMilliseconds(1)))
			.ToArray();
		var resolver = BenchmarkLimits.ResolverMeasurementOrder
			.Select(static name => new BenchmarkMeasurement(name, TimeSpan.FromMilliseconds(1)))
			.ToArray();
		var storageWrites = BenchmarkLimits.StorageWriteMeasurementOrder
			.Select(static name => new BenchmarkMeasurement(name, TimeSpan.FromMilliseconds(1)))
			.ToArray();

		return new BenchmarkRun(
			NodeFtsEnabled: true,
			Measurements: measurements,
			PhaseMeasurements: phases,
			ResolverMeasurements: resolver,
			StorageWriteMeasurements: storageWrites,
			SourceFiles: sourceFiles,
			NodeCount: sourceFiles * 100,
			EdgeCount: sourceFiles * 200,
			ExtractionWorkers: 8,
			SourceQueueCapacity: 32,
			ContributionQueueHighWater: 16,
			ContributionQueueCapacity: 32,
			ContributionBatchRows: 1000,
			ContributionBatchBytes: 1024 * 1024,
			ContributionBatchSources: 128,
			ResolverPageSize: 128,
			WorkspaceFactBatchRows: 1000,
			WorkspaceFactBatchBytes: 1024 * 1024,
			PeakRssBytes: peakRssBytes,
			RetainedHeapBytes: retainedHeapBytes,
			DatabaseBytes: 1024 * 1024,
			OutputChecksum: "sha256:0123456789abcdef");
	}

	private sealed class MinimalExportStore(IReadOnlyList<Node> nodes, IReadOnlyList<Edge> edges) : IGraphStore
	{
		public StoreMemoryLimits MemoryLimits => default;

		public bool NodeFtsEnabled => true;

		public bool SupportsVectorSearch => false;

		public ValueTask ExportAsync(Snapshot snapshot, ExportRequest request, IExportSink sink, CancellationToken cancellationToken)
		{
			for (var i = 0; i < nodes.Count; i++)
			{
				sink.WriteNode(nodes[i]);
			}
			for (var i = 0; i < edges.Count; i++)
			{
				sink.WriteEdge(edges[i]);
			}
			return ValueTask.CompletedTask;
		}

		public ValueTask<IContributionSession> BeginContributionSessionAsync(string workspace, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<Snapshot> OpenSnapshotAsync(OpenSnapshotRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<Snapshot> PublishAsync(PublishRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<Snapshot> RollbackAsync(RollbackRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<PruneResult> PruneAsync(PruneRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(Snapshot snapshot, AffectedSourcesRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<FactCounts> GetFactCountsAsync(Snapshot snapshot, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<IReadOnlyList<NodeMatch>> LookupNodesAsync(Snapshot snapshot, NodeLookupRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(Snapshot snapshot, string identifier, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<IReadOnlyList<LexicalMatch>> SearchNodesAsync(Snapshot snapshot, LexicalSearchRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<TraversalResult> TraverseAsync(Snapshot snapshot, TraversalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<Explanation> ExplainAsync(Snapshot snapshot, ExplainRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(Snapshot snapshot, ResolverProjectionPageRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(Snapshot snapshot, ResolverTargetRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(Snapshot snapshot, ResolverPackagePageRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(Snapshot snapshot, CancellationToken cancellationToken) => throw new NotSupportedException();
		public ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(Snapshot snapshot, GraphQueryRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public void Dispose()
		{
		}
	}

	private sealed class SimpleFunctionExtractor : IExtractor
	{
		public ExtractorMetadata Metadata { get; } = new("typescript", "v0", [".ts"]);

		public Vocabulary Vocabulary { get; } = Vocabulary.CreateLanguageVocabulary("typescript", ["typescript:function"]);

		public IExtractionWorker CreateWorker() => new Worker(this);

		public ValueTask<ResolutionResult> ResolvePageAsync(
			IReadOnlyList<Contribution> contributions,
			string projectId,
			IResolverIndex index,
			ResolverFileView? fileView,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult(ResolutionResult.Empty);

		public ResolutionResult ResolveWorkspace(IReadOnlyList<Contribution> contributions, ResolverFileView? fileView = null) =>
			ResolutionResult.Empty;

		private sealed class Worker(SimpleFunctionExtractor owner) : IExtractionWorker
		{
			public Contribution Extract(SourceInput source)
			{
				var text = Encoding.UTF8.GetString(source.Contents.Span);
				var evidence = new FactEvidence(
					new Span(source.SourcePath, 1, 1, 1, 10),
					"hash",
					"typescript@v0",
					"simple",
					Confidence.Extracted);

				var projectNode = new Node(source.ProjectId, "project", source.ProjectId, source.ProjectId, evidence);
				var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", source.SourcePath, source.SourcePath, evidence);
				var nodes = new List<Node> { projectNode, fileNode };
				var edges = new List<Edge> { new(projectNode.Id, fileNode.Id, "contains", evidence) };

				var lineNumber = 0;
				foreach (var line in text.Split('\n'))
				{
					lineNumber++;
					const string marker = "export function ";
					var idx = line.IndexOf(marker, StringComparison.Ordinal);
					if (idx < 0)
					{
						continue;
					}
					var nameStart = idx + marker.Length;
					var paren = line.IndexOf('(', nameStart);
					if (paren <= nameStart)
					{
						continue;
					}
					var name = line[nameStart..paren];
					var fnEvidence = evidence with { Span = new Span(source.SourcePath, lineNumber, 1, lineNumber, line.Length + 1) };
					var fnNode = new Node(
						NodeId.Create("typescript:function", fnEvidence.Span),
						"typescript:function",
						name,
						$"{source.SourcePath}::{name}",
						fnEvidence);
					nodes.Add(fnNode);
					edges.Add(new Edge(fileNode.Id, fnNode.Id, "defines", fnEvidence));
				}

				return Contribution.Create(
					owner.Vocabulary,
					new ContributionInput
					{
						ProjectId = source.ProjectId,
						SourcePath = source.SourcePath,
						Metadata = owner.Metadata,
						Facts = new Facts(nodes, edges),
					});
			}

			public void Dispose()
			{
			}
		}
	}

	private sealed class SimpleInMemoryBenchmarkStore : IGraphStore
	{
		private readonly string _databasePath;
		private readonly Dictionary<string, Contribution> _contributions = new(StringComparer.Ordinal);
		private ulong _version;
		private string _workspace = string.Empty;

		public SimpleInMemoryBenchmarkStore(string databasePath, bool ftsEnabled)
		{
			_databasePath = databasePath;
			NodeFtsEnabled = ftsEnabled;
		}

		public StoreMemoryLimits MemoryLimits { get; } = new(1000, 1024 * 1024, 128, 1000, 1024 * 1024, 1000, 1024 * 1024);

		public bool NodeFtsEnabled { get; }

		public bool SupportsVectorSearch => false;

		public ValueTask<IContributionSession> BeginContributionSessionAsync(string workspace, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IContributionSession>(new Session(this, workspace));

		public ValueTask<Snapshot> OpenSnapshotAsync(OpenSnapshotRequest request, CancellationToken cancellationToken)
		{
			if (_version == 0 || _workspace != request.Workspace)
			{
				throw new StorageException(StorageErrorCode.WorkspaceNotFound, "not found");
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
			foreach (var c in request.Update.Contributions)
			{
				_contributions[c.SourcePath] = c;
			}
			_workspace = request.Workspace;
			_version++;
			File.WriteAllText(_databasePath, $"v{_version}");
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, TimeSpan.FromMilliseconds(1)));
			return ValueTask.FromResult(new Snapshot(_workspace, _version, DateTimeOffset.UtcNow));
		}

		public ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(Snapshot snapshot, AffectedSourcesRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<string>>([]);

		public ValueTask<FactCounts> GetFactCountsAsync(Snapshot snapshot, CancellationToken cancellationToken)
		{
			var nodes = AllNodes().ToList();
			var edges = _contributions.Values.Sum(static c => c.Facts.Edges.Count);
			return ValueTask.FromResult(new FactCounts(nodes.Count, edges));
		}

		public ValueTask<IReadOnlyList<NodeMatch>> LookupNodesAsync(Snapshot snapshot, NodeLookupRequest request, CancellationToken cancellationToken)
		{
			var matches = AllNodes()
				.Where(n => n.Label.Contains(request.Text, StringComparison.Ordinal) ||
					n.QualifiedName.Contains(request.Text, StringComparison.Ordinal))
				.Take(request.Limit)
				.Select(static n => new NodeMatch(n, 1.0))
				.ToArray();
			return ValueTask.FromResult<IReadOnlyList<NodeMatch>>(matches);
		}

		public ValueTask<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(Snapshot snapshot, string identifier, CancellationToken cancellationToken)
		{
			var matches = AllNodes()
				.Where(n => n.Id == identifier || n.QualifiedName == identifier || n.Label == identifier)
				.Select(static n => new NodeMatch(n, 1.0))
				.ToArray();
			return ValueTask.FromResult<IReadOnlyList<NodeMatch>>(matches);
		}

		public ValueTask<IReadOnlyList<LexicalMatch>> SearchNodesAsync(Snapshot snapshot, LexicalSearchRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<LexicalMatch>>([]);

		public ValueTask<TraversalResult> TraverseAsync(Snapshot snapshot, TraversalRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new TraversalResult(new Facts(AllNodes().ToArray(), AllEdges().ToArray()), []));

		public ValueTask<Explanation> ExplainAsync(Snapshot snapshot, ExplainRequest request, CancellationToken cancellationToken)
		{
			var node = AllNodes().First(n => n.Id == request.NodeId);
			return ValueTask.FromResult(new Explanation(node, Facts.Empty));
		}

		public ValueTask ExportAsync(Snapshot snapshot, ExportRequest request, IExportSink sink, CancellationToken cancellationToken)
		{
			foreach (var node in AllNodes().OrderBy(static n => n.Id, StringComparer.Ordinal))
			{
				sink.WriteNode(node);
			}
			foreach (var edge in AllEdges())
			{
				sink.WriteEdge(edge);
			}
			return ValueTask.CompletedTask;
		}

		public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(Snapshot snapshot, ResolverProjectionPageRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<ResolverProjection>>([]);

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(Snapshot snapshot, ResolverTargetRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(Snapshot snapshot, ResolverPackagePageRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<ResolverTarget>>([]);

		public ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(Snapshot snapshot, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new GraphQuerySchema([], []));

		public ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(Snapshot snapshot, GraphQueryRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new GraphQueryResult([], Facts.Empty, false));

		public void Dispose()
		{
		}

		private IEnumerable<Node> AllNodes() =>
			_contributions.Values.SelectMany(static c => c.Facts.Nodes).DistinctBy(static n => n.Id);

		private IEnumerable<Edge> AllEdges() =>
			_contributions.Values.SelectMany(static c => c.Facts.Edges);

		private sealed class Session(SimpleInMemoryBenchmarkStore owner, string workspace) : IContributionSession
		{
			private readonly Dictionary<string, Contribution> _staged = new(StringComparer.Ordinal);

			public ValueTask StageSourceAsync(string sourcePath, CancellationToken cancellationToken) => ValueTask.CompletedTask;

			public ValueTask WriteContributionAsync(Contribution contribution, CancellationToken cancellationToken)
			{
				_staged[contribution.SourcePath] = contribution;
				return ValueTask.CompletedTask;
			}

			public ValueTask SealContributionsAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

			public ValueTask ReplaceContributionDependenciesAsync(IReadOnlyList<Contribution> contributions, CancellationToken cancellationToken) => ValueTask.CompletedTask;

			public ValueTask WriteWorkspaceFactsAsync(Facts facts, CancellationToken cancellationToken) => ValueTask.CompletedTask;

			public ValueTask<FactCounts> SealWorkspaceFactsAsync(CancellationToken cancellationToken) =>
				ValueTask.FromResult(new FactCounts(0, 0));

			public ValueTask<Snapshot> CommitAsync(CommitRequest request, CancellationToken cancellationToken)
			{
				owner._workspace = workspace;
				owner._version++;
				owner._contributions.Clear();
				foreach (var pair in _staged)
				{
					owner._contributions[pair.Key] = pair.Value;
				}
				File.WriteAllText(owner._databasePath, $"v{owner._version}");
				request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, TimeSpan.FromMilliseconds(1)));
				request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.StagedTransaction, TimeSpan.FromMilliseconds(1)));
				foreach (var name in BenchmarkLimits.StorageWriteMeasurementOrder)
				{
					request.StorageWriteMeasurement?.Invoke(new PublishMeasurement(name, TimeSpan.FromMilliseconds(1)));
				}
				return ValueTask.FromResult(new Snapshot(workspace, owner._version, DateTimeOffset.UtcNow));
			}

			public ValueTask RollbackAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

			public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
				Snapshot snapshot,
				ResolverProjectionPageRequest request,
				CancellationToken cancellationToken) =>
				ValueTask.FromResult<IReadOnlyList<ResolverProjection>>([]);

			public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
				Snapshot snapshot,
				ResolverTargetRequest request,
				CancellationToken cancellationToken) =>
				ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));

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
	}

	private sealed class TempDir : IDisposable
	{
		private TempDir(string root)
		{
			Root = root;
		}

		public string Root { get; }

		public static TempDir Create()
		{
			var root = Path.Combine(
				AppContext.BaseDirectory,
				".test-workspaces",
				"benchmark-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(root);
			return new TempDir(root);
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
