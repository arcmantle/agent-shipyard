using System.Buffers.Binary;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Tests.Storage.Sqlite;

public sealed class SqliteStoreCapabilityTests
{
	private static readonly Vocabulary TestVocabulary = Vocabulary.CreateLanguageVocabulary(
		"typescript",
		["typescript:function"]);

	[Test]
	public async Task Open_ConfiguresWalAndRequiredPragmas()
	{
		using var scope = new TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		await Assert.That(store.QueryPragmaText("journal_mode").ToLowerInvariant()).IsEqualTo("wal");
		await Assert.That(store.QueryPragmaInt64("foreign_keys")).IsEqualTo(1L);
		await Assert.That(store.QueryPragmaInt64("cache_size")).IsEqualTo(-262_144L);
		await Assert.That(store.QueryPragmaInt64("auto_vacuum")).IsEqualTo(2L);
		await Assert.That(store.QueryPragmaInt64("synchronous")).IsEqualTo(1L);
		await Assert.That(store.NodeFtsEnabled).IsTrue();
		await Assert.That(store.MemoryLimits.ContributionBatchRows).IsEqualTo(5_000);
		await Assert.That(store.MemoryLimits.ContributionBatchBytes).IsEqualTo(4 << 20);
		await Assert.That(store.MemoryLimits.ContributionBatchSources).IsEqualTo(64);
		await Assert.That(store.MemoryLimits.WorkspaceFactBatchRows).IsEqualTo(500);
		await Assert.That(store.MemoryLimits.WorkspaceFactBatchBytes).IsEqualTo(4 << 20);
		await Assert.That(store.MemoryLimits.LexicalBatchRows).IsEqualTo(500);
		await Assert.That(store.MemoryLimits.LexicalBatchBytes).IsEqualTo(4 << 20);
	}

	[Test]
	public async Task Open_LoadsSqliteVecAndSupportsVec0KnnQueries()
	{
		using var scope = new TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		await Assert.That(store.SupportsVectorSearch).IsTrue();

		var version = store.QueryVecVersion();
		await Assert.That(version).StartsWith("v0.1.7");

		var nearestIds = store.WithWriteConnection(db =>
		{
			SqliteNative.Exec(db, "CREATE VIRTUAL TABLE test_vectors USING vec0(embedding float[4]);");

			using (var insert = SqliteNative.Prepare(db, "INSERT INTO test_vectors (rowid, embedding) VALUES (?1, ?2);"))
			{
				InsertVector(db, insert, 1, [1.0f, 0.0f, 0.0f, 0.0f]);
				InsertVector(db, insert, 2, [0.0f, 1.0f, 0.0f, 0.0f]);
				InsertVector(db, insert, 3, [0.9f, 0.1f, 0.0f, 0.0f]);
			}

			var ids = new List<long>();
			var queryBytes = SerializeFloat32([1.0f, 0.0f, 0.0f, 0.0f]);
			using (var query = SqliteNative.Prepare(
				db,
				"SELECT rowid, distance FROM test_vectors WHERE embedding MATCH ?1 AND k = 2 ORDER BY distance;"))
			{
				SqliteNative.BindBlob(db, query, 1, queryBytes);
				while (SqliteNative.StepRow(db, query))
				{
					ids.Add(SqliteNative.GetInt64(query, 0));
				}
			}
			return ids;
		});

		await Assert.That(nearestIds.Count).IsEqualTo(2);
		await Assert.That(nearestIds[0]).IsEqualTo(1L);
		await Assert.That(nearestIds[1]).IsEqualTo(3L);
	}

	[Test]
	public async Task SearchNodes_SupportsFts5EnabledAndDisableNodeFtsToggle()
	{
		using var scope = new TestDbScope();

		// Enabled FTS5
		using (var enabledStore = new SqliteContributionSessionStore(scope.DbPath))
		{
			var snapshot = await enabledStore.PublishAsync(
				new PublishRequest
				{
					Workspace = "ws",
					Update = GraphUpdate.Create([CreateContribution("src/authService.ts", "validateAccessToken")]),
				},
				CancellationToken.None);

			var matches = await enabledStore.SearchNodesAsync(
				snapshot,
				new LexicalSearchRequest { Text = "access token", Limit = 10 },
				CancellationToken.None);

			await Assert.That(matches.Count).IsGreaterThanOrEqualTo(1);
			await Assert.That(matches[0].Node.Label).IsEqualTo("validateAccessToken");
			await Assert.That(matches[0].MatchedFields).Contains("label");
		}

		// Disabled FTS5 (--fts=false)
		var disabledPath = Path.Combine(scope.Directory, "disabled-fts.db");
		using (var disabledStore = new SqliteContributionSessionStore(
			disabledPath,
			new SqliteStoreOptions { DisableNodeFts = true }))
		{
			await Assert.That(disabledStore.NodeFtsEnabled).IsFalse();

			var snapshot = await disabledStore.PublishAsync(
				new PublishRequest
				{
					Workspace = "ws",
					Update = GraphUpdate.Create([CreateContribution("src/authService.ts", "validateAccessToken")]),
				},
				CancellationToken.None);

			var matches = await disabledStore.SearchNodesAsync(
				snapshot,
				new LexicalSearchRequest { Text = "access token", Limit = 10 },
				CancellationToken.None);

			await Assert.That(matches.Count).IsEqualTo(0);
		}
	}

	[Test]
	public async Task Session_HonorsContributionAndWorkspaceFactBatchFlushLimits()
	{
		using var scope = new TestDbScope();
		var options = new SqliteStoreOptions
		{
			MemoryLimits = new StoreMemoryLimits(
				ContributionBatchRows: 50,
				ContributionBatchBytes: 1 << 20,
				ContributionBatchSources: 2,
				WorkspaceFactBatchRows: 2,
				WorkspaceFactBatchBytes: 1 << 20,
				LexicalBatchRows: 2,
				LexicalBatchBytes: 1 << 20),
		};

		using var store = new SqliteContributionSessionStore(scope.DbPath, options);
		await using var session = await store.BeginContributionSessionAsync("ws", CancellationToken.None);
		var sqliteSession = (SqliteContributionSession)session;

		var contributions = new Contribution[5];
		for (var i = 0; i < contributions.Length; i++)
		{
			contributions[i] = CreateContribution($"src/file-{i}.ts", $"fn{i}");
			await session.StageSourceAsync(contributions[i].SourcePath, CancellationToken.None);
			await session.WriteContributionAsync(contributions[i], CancellationToken.None);
		}

		// 5 sources with ContributionBatchSources = 2 triggers 2 auto-flushes (at 2 and 4), then 1 final flush at Seal.
		await Assert.That(sqliteSession.ContributionFlushCount).IsEqualTo(2);
		await session.SealContributionsAsync(CancellationToken.None);
		await Assert.That(sqliteSession.ContributionFlushCount).IsEqualTo(3);

		var evidence = CreateEvidence("src/file-0.ts");
		var edges = new Edge[5];
		for (var i = 0; i < edges.Length; i++)
		{
			edges[i] = new Edge($"fn-src-{i}", $"fn-dst-{i}", "typescript:calls", evidence);
		}
		await session.WriteWorkspaceFactsAsync(new Facts([], edges), CancellationToken.None);
		var sealedCounts = await session.SealWorkspaceFactsAsync(CancellationToken.None);

		await Assert.That(sealedCounts.Edges).IsEqualTo(5);
		await Assert.That(sqliteSession.WorkspaceFactFlushCount).IsEqualTo(3);

		_ = await session.CommitAsync(new CommitRequest(), CancellationToken.None);
		await Assert.That(sqliteSession.LexicalFlushCount).IsGreaterThanOrEqualTo(3);
	}

	[Test]
	public async Task Publish_EnforcesMaxDatabaseBytesBudgetGuard()
	{
		using var scope = new TestDbScope();
		using var store = new SqliteContributionSessionStore(
			scope.DbPath,
			new SqliteStoreOptions { MaxDatabaseBytes = 16_384 });

		var contributions = new List<Contribution>(20);
		for (var i = 0; i < 20; i++)
		{
			contributions.Add(CreateContribution($"src/large-{i}.ts", $"largeFunctionName_{i}_{new string('x', 200)}"));
		}

		var error = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.PublishAsync(
				new PublishRequest
				{
					Workspace = "ws",
					Update = GraphUpdate.Create(contributions),
				},
				CancellationToken.None));

		await Assert.That(error!.ErrorCode).IsEqualTo(StorageErrorCode.DatabaseLimitExceeded);

		var openError = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None));
		await Assert.That(openError!.ErrorCode).IsEqualTo(StorageErrorCode.WorkspaceNotFound);
	}

	[Test]
	public async Task ResolverProjectionCache_EvictsLeastRecentlyUsedEntriesAtByteBudget()
	{
		using var scope = new TestDbScope();
		var c1 = CreateContribution("src/a.ts", "alphaFunction");
		var c2 = CreateContribution("src/b.ts", "betaFunction");
		var c3 = CreateContribution("src/c.ts", "gammaFunction");

		// Measure target size so budget fits 2 targets cleanly but evicts on the 3rd.
		using var probeStore = new SqliteContributionSessionStore(scope.DbPath);
		var snapshot = await probeStore.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([c1, c2, c3]) },
			CancellationToken.None);
		var (sampleTarget, found) = await probeStore.TryGetResolverTargetAsync(
			snapshot,
			new ResolverTargetRequest("project:.", "typescript", "src/a.ts"),
			CancellationToken.None);
		await Assert.That(found).IsTrue();
		var singleTargetBytes = ResolverProjectionCache.EstimateTargetBytes(sampleTarget!);
		probeStore.Dispose();

		var maxCacheBytes = (singleTargetBytes * 2) + 64;
		using var store = new SqliteContributionSessionStore(
			scope.DbPath,
			new SqliteStoreOptions { MaxResolverProjectionCacheBytes = maxCacheBytes });

		var reqA = new ResolverTargetRequest("project:.", "typescript", "src/a.ts");
		var reqB = new ResolverTargetRequest("project:.", "typescript", "src/b.ts");
		var reqC = new ResolverTargetRequest("project:.", "typescript", "src/c.ts");

		_ = await store.TryGetResolverTargetAsync(snapshot, reqA, CancellationToken.None);
		_ = await store.TryGetResolverTargetAsync(snapshot, reqB, CancellationToken.None);
		await Assert.That(store.ProjectionCache.EntryCount).IsEqualTo(2);

		// Promote A so B becomes least recently used.
		_ = await store.TryGetResolverTargetAsync(snapshot, reqA, CancellationToken.None);

		// Insert C -> B must be evicted, A and C remain.
		_ = await store.TryGetResolverTargetAsync(snapshot, reqC, CancellationToken.None);

		await Assert.That(store.ProjectionCache.EntryCount).IsEqualTo(2);
		await Assert.That(store.ProjectionCache.CurrentBytes).IsLessThanOrEqualTo(maxCacheBytes);
		await Assert.That(store.ProjectionCache.TryGetTarget(snapshot, reqA, out _)).IsTrue();
		await Assert.That(store.ProjectionCache.TryGetTarget(snapshot, reqB, out _)).IsFalse();
		await Assert.That(store.ProjectionCache.TryGetTarget(snapshot, reqC, out _)).IsTrue();
	}

	[Test]
	public async Task Dispose_CheckpointsWalCleanly()
	{
		using var scope = new TestDbScope();
		using (var store = new SqliteContributionSessionStore(scope.DbPath))
		{
			_ = await store.PublishAsync(
				new PublishRequest
				{
					Workspace = "ws",
					Update = GraphUpdate.Create([CreateContribution("src/main.ts", "mainFn")]),
				},
				CancellationToken.None);
		}

		await Assert.That(File.Exists(scope.DbPath)).IsTrue();
		var dbSize = new FileInfo(scope.DbPath).Length;
		await Assert.That(dbSize).IsGreaterThan(0L);

		var walPath = scope.DbPath + "-wal";
		if (File.Exists(walPath))
		{
			await Assert.That(new FileInfo(walPath).Length).IsEqualTo(0L);
		}
	}

	private static void InsertVector(SQLitePCL.sqlite3 db, SQLitePCL.sqlite3_stmt stmt, long rowId, float[] vector)
	{
		SqliteNative.BindInt64(db, stmt, 1, rowId);
		SqliteNative.BindBlob(db, stmt, 2, SerializeFloat32(vector));
		SqliteNative.StepDone(db, stmt);
		SqliteNative.ResetAndClear(stmt);
	}

	private static byte[] SerializeFloat32(float[] values)
	{
		var bytes = new byte[values.Length * 4];
		for (var i = 0; i < values.Length; i++)
		{
			BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), values[i]);
		}
		return bytes;
	}

	internal static FactEvidence CreateEvidence(string path) =>
		new(new Span(path, 1, 1, 5, 1), "hash-" + path, "typescript", "tree-sitter", Confidence.Extracted);

	internal static Contribution CreateContribution(string path, string functionName)
	{
		var evidence = CreateEvidence(path);
		var projectNode = new Node("project:.", "project", "project:.", "project:.", evidence);
		var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", path, path, evidence);
		var fnSpan = new Span(path, 2, 1, 4, 1);
		var fnEvidence = evidence with { Span = fnSpan };
		var fnNode = new Node(
			NodeId.Create("typescript:function", fnSpan),
			"typescript:function",
			functionName,
			$"{path}::{functionName}",
			fnEvidence);

		return Contribution.Create(
			TestVocabulary,
			new ContributionInput
			{
				ProjectId = "project:.",
				SourcePath = path,
				Metadata = new ExtractorMetadata("typescript", "v1", [".ts"]),
				Facts = new Facts(
					[projectNode, fileNode, fnNode],
					[
						new Edge(projectNode.Id, fileNode.Id, "contains", evidence),
						new Edge(fileNode.Id, fnNode.Id, "defines", fnEvidence),
					]),
				ExportedSurfaces = [new ExportedSurface(fnNode.Id, functionName)],
			});
	}

	internal sealed class TestDbScope : IDisposable
	{
		internal TestDbScope()
		{
			Directory = Path.Combine(AppContext.BaseDirectory, "sqlite-test-runs", Guid.NewGuid().ToString("N"));
			System.IO.Directory.CreateDirectory(Directory);
			DbPath = Path.Combine(Directory, "wayfinder.db");
		}

		internal string Directory { get; }

		internal string DbPath { get; }

		public void Dispose()
		{
			try
			{
				if (System.IO.Directory.Exists(Directory))
				{
					System.IO.Directory.Delete(Directory, recursive: true);
				}
			}
			catch
			{
				// Ignore cleanup races on test teardown.
			}
		}
	}
}
