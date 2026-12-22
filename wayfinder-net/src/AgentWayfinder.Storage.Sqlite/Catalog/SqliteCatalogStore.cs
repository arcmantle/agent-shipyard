using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using AgentWayfinder.Storage.Sqlite.Lexical;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Catalog;

public sealed class SqliteCatalogStore : ICatalogStore
{
	private const string CatalogUnitInputSql =
		"json_array(unit.name, unit.kind, unit.owner, unit.signature, unit.comments, unit.identifier_tokens, unit.declaration_source)";

	private const string NodeColumnsSql =
		"node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence";

	private readonly SqliteContributionSessionStore _store;

	public SqliteCatalogStore(SqliteContributionSessionStore store)
	{
		ArgumentNullException.ThrowIfNull(store);
		_store = store;
	}

	public async ValueTask WriteCatalogAsync(
		Snapshot snapshot,
		CatalogWriteRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || request.Entries.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"write catalog: snapshot and catalog entries are required");
		}

		for (var i = 0; i < request.Entries.Count; i++)
		{
			var entry = request.Entries[i];
			if (entry is null ||
				string.IsNullOrEmpty(entry.NodeId) ||
				string.IsNullOrEmpty(entry.Name) ||
				string.IsNullOrEmpty(entry.DeterministicSynopsis))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"write catalog: node ID, name, and deterministic synopsis are required");
			}
		}

		await _store.WithWriteConnectionAsync(
			db =>
			{
				ExecuteInWriteTransaction(
					db,
					() =>
					{
						VerifySnapshotExists(db, snapshot);
						var versionLong = (long)snapshot.Version;

						using var readPriorStmt = SqliteNative.Prepare(
							db,
							"""
							SELECT node_id, name, input_fingerprint, deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis
							FROM catalog_entries
							WHERE workspace = ?1 AND node_id = ?2 AND version <= ?3
								AND (valid_to_version IS NULL OR valid_to_version >= ?3)
							ORDER BY version DESC
							LIMIT 1;
							""");

						using var closePriorStmt = SqliteNative.Prepare(
							db,
							"""
							UPDATE catalog_entries
							SET valid_to_version = ?1
							WHERE workspace = ?2 AND node_id = ?3 AND version < ?4
								AND (valid_to_version IS NULL OR valid_to_version >= ?4);
							""");

						using var upsertEntryStmt = SqliteNative.Prepare(
							db,
							"""
							INSERT INTO catalog_entries (
								workspace, version, valid_to_version, unit_input, node_id, name, input_fingerprint,
								deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis)
							VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11)
							ON CONFLICT (workspace, version, node_id) DO UPDATE SET
								valid_to_version = excluded.valid_to_version,
								unit_input = excluded.unit_input,
								name = excluded.name,
								input_fingerprint = excluded.input_fingerprint,
								deterministic_synopsis = excluded.deterministic_synopsis,
								copilot_synopsis = excluded.copilot_synopsis,
								ollama_synopsis = excluded.ollama_synopsis,
								claude_synopsis = excluded.claude_synopsis;
							""");

						using var deleteSearchStmt = SqliteNative.Prepare(
							db,
							"DELETE FROM catalog_search WHERE workspace = ?1 AND version = ?2 AND node_id = ?3;");

						using var insertSearchStmt = SqliteNative.Prepare(
							db,
							"""
							INSERT INTO catalog_search (
								workspace, version, node_id, name,
								deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis)
							VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8);
							""");

						for (var i = 0; i < request.Entries.Count; i++)
						{
							var entry = request.Entries[i];

							SqliteNative.BindText(db, readPriorStmt, 1, snapshot.Workspace);
							SqliteNative.BindText(db, readPriorStmt, 2, entry.NodeId);
							SqliteNative.BindInt64(db, readPriorStmt, 3, versionLong);
							var hasPrior = SqliteNative.StepRow(db, readPriorStmt);
							var priorMatches = hasPrior && EntryEquals(ReadCatalogEntry(readPriorStmt, 0), entry);
							SqliteNative.ResetAndClear(readPriorStmt);

							if (priorMatches)
							{
								continue;
							}

							var (unitInput, validTo) = ReadCatalogRecordValidity(db, snapshot, entry.NodeId);

							SqliteNative.BindInt64(db, closePriorStmt, 1, versionLong - 1);
							SqliteNative.BindText(db, closePriorStmt, 2, snapshot.Workspace);
							SqliteNative.BindText(db, closePriorStmt, 3, entry.NodeId);
							SqliteNative.BindInt64(db, closePriorStmt, 4, versionLong);
							SqliteNative.StepDone(db, closePriorStmt);
							SqliteNative.ResetAndClear(closePriorStmt);

							SqliteNative.BindText(db, upsertEntryStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, upsertEntryStmt, 2, versionLong);
							BindNullableInt64(db, upsertEntryStmt, 3, validTo);
							SqliteNative.BindText(db, upsertEntryStmt, 4, unitInput);
							SqliteNative.BindText(db, upsertEntryStmt, 5, entry.NodeId);
							SqliteNative.BindText(db, upsertEntryStmt, 6, entry.Name);
							SqliteNative.BindText(db, upsertEntryStmt, 7, entry.InputFingerprint);
							SqliteNative.BindText(db, upsertEntryStmt, 8, entry.DeterministicSynopsis);
							SqliteNative.BindText(db, upsertEntryStmt, 9, entry.CopilotSynopsis);
							SqliteNative.BindText(db, upsertEntryStmt, 10, entry.OllamaSynopsis);
							SqliteNative.BindText(db, upsertEntryStmt, 11, entry.ClaudeSynopsis);
							SqliteNative.StepDone(db, upsertEntryStmt);
							SqliteNative.ResetAndClear(upsertEntryStmt);

							SqliteNative.BindText(db, deleteSearchStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, deleteSearchStmt, 2, versionLong);
							SqliteNative.BindText(db, deleteSearchStmt, 3, entry.NodeId);
							SqliteNative.StepDone(db, deleteSearchStmt);
							SqliteNative.ResetAndClear(deleteSearchStmt);

							SqliteNative.BindText(db, insertSearchStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, insertSearchStmt, 2, versionLong);
							SqliteNative.BindText(db, insertSearchStmt, 3, entry.NodeId);
							SqliteNative.BindText(db, insertSearchStmt, 4, entry.Name);
							SqliteNative.BindText(db, insertSearchStmt, 5, entry.DeterministicSynopsis);
							SqliteNative.BindText(db, insertSearchStmt, 6, entry.CopilotSynopsis);
							SqliteNative.BindText(db, insertSearchStmt, 7, entry.OllamaSynopsis);
							SqliteNative.BindText(db, insertSearchStmt, 8, entry.ClaudeSynopsis);
							SqliteNative.StepDone(db, insertSearchStmt);
							SqliteNative.ResetAndClear(insertSearchStmt);
						}
					});
				return true;
			},
			cancellationToken).ConfigureAwait(false);
	}

	public ValueTask<IReadOnlyList<CatalogEntry>> ReadCatalogEntriesAsync(
		Snapshot snapshot,
		CatalogEntryReadRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || request.NodeIds.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read catalog entries: snapshot and node IDs are required");
		}

		for (var i = 0; i < request.NodeIds.Count; i++)
		{
			if (string.IsNullOrEmpty(request.NodeIds[i]))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"read catalog entries: node ID is required");
			}
		}

		var entries = _store.WithReadConnection(db =>
		{
			var results = new List<CatalogEntry>(request.NodeIds.Count);
			var versionLong = (long)snapshot.Version;
			var chunkSize = Math.Max(1, _store.VariableLimit - 6);

			for (var start = 0; start < request.NodeIds.Count; start += chunkSize)
			{
				var count = Math.Min(chunkSize, request.NodeIds.Count - start);
				var placeholders = new StringBuilder(count * 2);
				SqliteRowReader.AppendPlaceholders(placeholders, count);

				var sql = $"""
					SELECT node_id, name, input_fingerprint, deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis
					FROM catalog_entries AS entry
					WHERE workspace = ? AND version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
						AND node_id IN ({placeholders})
						AND NOT EXISTS (
							SELECT 1 FROM catalog_entries AS later
							WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
								AND later.version > entry.version AND later.version <= ?
								AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?)
						)
						AND EXISTS (
							SELECT 1 FROM graph_versions AS graph
							WHERE graph.workspace = entry.workspace AND graph.version = ?
						)
					ORDER BY node_id;
					""";

				using var stmt = SqliteNative.Prepare(db, sql);
				var param = 1;
				SqliteNative.BindText(db, stmt, param++, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				for (var i = 0; i < count; i++)
				{
					SqliteNative.BindText(db, stmt, param++, request.NodeIds[start + i]);
				}
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				SqliteNative.BindInt64(db, stmt, param, versionLong);

				while (SqliteNative.StepRow(db, stmt))
				{
					results.Add(ReadCatalogEntry(stmt, 0));
				}
			}

			if (request.NodeIds.Count > chunkSize && results.Count > 1)
			{
				results.Sort(static (left, right) => string.CompareOrdinal(left.NodeId, right.NodeId));
			}

			return (IReadOnlyList<CatalogEntry>)results;
		});

		return ValueTask.FromResult(entries);
	}

	public async ValueTask DeleteCatalogEntriesAsync(
		Snapshot snapshot,
		IReadOnlyList<string> nodeIds,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(nodeIds);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || nodeIds.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"delete catalog entries: snapshot and node IDs are required");
		}

		for (var i = 0; i < nodeIds.Count; i++)
		{
			if (string.IsNullOrEmpty(nodeIds[i]))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"delete catalog entries: node ID is required");
			}
		}

		await _store.WithWriteConnectionAsync(
			db =>
			{
				ExecuteInWriteTransaction(
					db,
					() =>
					{
						VerifySnapshotExists(db, snapshot);
						var versionLong = (long)snapshot.Version;

						using var closeEntryStmt = SqliteNative.Prepare(
							db,
							"""
							UPDATE catalog_entries
							SET valid_to_version = ?1
							WHERE workspace = ?2 AND node_id = ?3 AND version < ?4
								AND (valid_to_version IS NULL OR valid_to_version >= ?4);
							""");

						using var closeEmbeddingStmt = SqliteNative.Prepare(
							db,
							"""
							UPDATE catalog_embeddings
							SET valid_to_version = ?1
							WHERE workspace = ?2 AND node_id = ?3 AND version < ?4
								AND (valid_to_version IS NULL OR valid_to_version >= ?4);
							""");

						using var findEmbeddingsStmt = SqliteNative.Prepare(
							db,
							"""
							SELECT embedding_id, dimensions
							FROM catalog_embeddings
							WHERE workspace = ?1 AND version = ?2 AND node_id = ?3;
							""");

						using var deleteEmbeddingsStmt = SqliteNative.Prepare(
							db,
							"DELETE FROM catalog_embeddings WHERE workspace = ?1 AND version = ?2 AND node_id = ?3;");

						using var deleteEntryStmt = SqliteNative.Prepare(
							db,
							"DELETE FROM catalog_entries WHERE workspace = ?1 AND version = ?2 AND node_id = ?3;");

						using var deleteSearchStmt = SqliteNative.Prepare(
							db,
							"DELETE FROM catalog_search WHERE workspace = ?1 AND version = ?2 AND node_id = ?3;");

						var vectorRowsToDelete = new List<(long EmbeddingId, int Dimensions)>();

						for (var i = 0; i < nodeIds.Count; i++)
						{
							var nodeId = nodeIds[i];

							SqliteNative.BindInt64(db, closeEntryStmt, 1, versionLong - 1);
							SqliteNative.BindText(db, closeEntryStmt, 2, snapshot.Workspace);
							SqliteNative.BindText(db, closeEntryStmt, 3, nodeId);
							SqliteNative.BindInt64(db, closeEntryStmt, 4, versionLong);
							SqliteNative.StepDone(db, closeEntryStmt);
							SqliteNative.ResetAndClear(closeEntryStmt);

							SqliteNative.BindInt64(db, closeEmbeddingStmt, 1, versionLong - 1);
							SqliteNative.BindText(db, closeEmbeddingStmt, 2, snapshot.Workspace);
							SqliteNative.BindText(db, closeEmbeddingStmt, 3, nodeId);
							SqliteNative.BindInt64(db, closeEmbeddingStmt, 4, versionLong);
							SqliteNative.StepDone(db, closeEmbeddingStmt);
							SqliteNative.ResetAndClear(closeEmbeddingStmt);

							SqliteNative.BindText(db, findEmbeddingsStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, findEmbeddingsStmt, 2, versionLong);
							SqliteNative.BindText(db, findEmbeddingsStmt, 3, nodeId);
							while (SqliteNative.StepRow(db, findEmbeddingsStmt))
							{
								vectorRowsToDelete.Add((
									SqliteNative.GetInt64(findEmbeddingsStmt, 0),
									SqliteNative.GetInt(findEmbeddingsStmt, 1)));
							}
							SqliteNative.ResetAndClear(findEmbeddingsStmt);

							SqliteNative.BindText(db, deleteEmbeddingsStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, deleteEmbeddingsStmt, 2, versionLong);
							SqliteNative.BindText(db, deleteEmbeddingsStmt, 3, nodeId);
							SqliteNative.StepDone(db, deleteEmbeddingsStmt);
							SqliteNative.ResetAndClear(deleteEmbeddingsStmt);

							SqliteNative.BindText(db, deleteEntryStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, deleteEntryStmt, 2, versionLong);
							SqliteNative.BindText(db, deleteEntryStmt, 3, nodeId);
							SqliteNative.StepDone(db, deleteEntryStmt);
							SqliteNative.ResetAndClear(deleteEntryStmt);

							SqliteNative.BindText(db, deleteSearchStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, deleteSearchStmt, 2, versionLong);
							SqliteNative.BindText(db, deleteSearchStmt, 3, nodeId);
							SqliteNative.StepDone(db, deleteSearchStmt);
							SqliteNative.ResetAndClear(deleteSearchStmt);
						}

						if (_store.SupportsVectorSearch && vectorRowsToDelete.Count > 0)
						{
							SqliteContributionSessionStore.DeleteCatalogEmbeddingVectors(db, vectorRowsToDelete);
						}
					});
				return true;
			},
			cancellationToken).ConfigureAwait(false);
	}

	public async ValueTask WriteCatalogTaskAsync(
		CatalogTask task,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(task);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(task.Workspace) ||
			task.GraphVersion == 0 ||
			string.IsNullOrEmpty(task.State) ||
			task.ProcessId < 0 ||
			task.StartedAt == default ||
			task.CompletedUnits < 0 ||
			task.TotalUnits < 0 ||
			task.CompletedUnits > task.TotalUnits)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"write catalog task: workspace, graph version, state, start time, and valid progress are required");
		}

		var changedPathsJson = JsonSerializer.Serialize(
			task.ChangedPaths ?? [],
			SqliteJsonContext.Default.IReadOnlyListString);

		await _store.WithWriteConnectionAsync(
			db =>
			{
				using var stmt = SqliteNative.Prepare(
					db,
					"""
					INSERT INTO catalog_tasks (
						workspace, graph_version, state, process_id, started_at, finished_at,
						completed_units, total_units, stage, changed_paths, failure)
					VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11)
					ON CONFLICT (workspace) DO UPDATE SET
						graph_version = excluded.graph_version,
						state = excluded.state,
						process_id = excluded.process_id,
						started_at = excluded.started_at,
						finished_at = excluded.finished_at,
						completed_units = excluded.completed_units,
						total_units = excluded.total_units,
						stage = excluded.stage,
						changed_paths = excluded.changed_paths,
						failure = excluded.failure
					WHERE excluded.graph_version >= catalog_tasks.graph_version;
					""");

				SqliteNative.BindText(db, stmt, 1, task.Workspace);
				SqliteNative.BindInt64(db, stmt, 2, (long)task.GraphVersion);
				SqliteNative.BindText(db, stmt, 3, task.State);
				SqliteNative.BindInt(db, stmt, 4, task.ProcessId);
				SqliteNative.BindText(db, stmt, 5, task.StartedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
				if (task.FinishedAt.HasValue)
				{
					SqliteNative.BindText(db, stmt, 6, task.FinishedAt.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
				}
				else
				{
					SqliteNative.BindNull(db, stmt, 6);
				}
				SqliteNative.BindInt(db, stmt, 7, task.CompletedUnits);
				SqliteNative.BindInt(db, stmt, 8, task.TotalUnits);
				SqliteNative.BindText(db, stmt, 9, task.Stage ?? string.Empty);
				SqliteNative.BindText(db, stmt, 10, changedPathsJson);
				SqliteNative.BindText(db, stmt, 11, task.Failure ?? string.Empty);
				SqliteNative.StepDone(db, stmt);
				return true;
			},
			cancellationToken).ConfigureAwait(false);
	}

	public ValueTask<(CatalogTask? Task, bool Found)> ReadCatalogTaskAsync(
		string workspace,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(workspace))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read catalog task: workspace is required");
		}

		var result = _store.WithReadConnection<(CatalogTask? Task, bool Found)>(db =>
		{
			using var stmt = SqliteNative.Prepare(
				db,
				"""
				SELECT graph_version, state, process_id, started_at, finished_at,
					completed_units, total_units, stage, changed_paths, failure
				FROM catalog_tasks
				WHERE workspace = ?1;
				""");
			SqliteNative.BindText(db, stmt, 1, workspace);

			if (!SqliteNative.StepRow(db, stmt))
			{
				return (null, false);
			}

			var graphVersion = (ulong)SqliteNative.GetInt64(stmt, 0);
			var state = SqliteNative.GetText(stmt, 1);
			var processId = SqliteNative.GetInt(stmt, 2);
			var startedAtText = SqliteNative.GetText(stmt, 3);
			var finishedAtText = SqliteNative.IsNull(stmt, 4) ? string.Empty : SqliteNative.GetText(stmt, 4);
			var completedUnits = SqliteNative.GetInt(stmt, 5);
			var totalUnits = SqliteNative.GetInt(stmt, 6);
			var stage = SqliteNative.GetText(stmt, 7);
			var changedPathsJson = SqliteNative.GetText(stmt, 8);
			var failure = SqliteNative.GetText(stmt, 9);

			if (!DateTimeOffset.TryParse(startedAtText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startedAt))
			{
				throw new StorageException(StorageErrorCode.Unknown, $"read catalog task: invalid start time \"{startedAtText}\"");
			}

			DateTimeOffset? finishedAt = null;
			if (!string.IsNullOrEmpty(finishedAtText))
			{
				if (!DateTimeOffset.TryParse(finishedAtText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedFinish))
				{
					throw new StorageException(StorageErrorCode.Unknown, $"read catalog task: invalid finish time \"{finishedAtText}\"");
				}
				finishedAt = parsedFinish;
			}

			var changedPaths = ParseStringArrayJson(changedPathsJson);

			return (
				new CatalogTask
				{
					Workspace = workspace,
					GraphVersion = graphVersion,
					State = state,
					ProcessId = processId,
					StartedAt = startedAt,
					FinishedAt = finishedAt,
					CompletedUnits = completedUnits,
					TotalUnits = totalUnits,
					Stage = stage,
					ChangedPaths = changedPaths,
					Failure = failure,
				},
				true);
		});

		return ValueTask.FromResult(result);
	}

	public async ValueTask WriteCatalogEmbeddingsAsync(
		Snapshot snapshot,
		CatalogEmbeddingWriteRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || request.Embeddings.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"write catalog embeddings: snapshot and embeddings are required");
		}

		for (var i = 0; i < request.Embeddings.Count; i++)
		{
			ValidateEmbedding(request.Embeddings[i]);
		}

		await _store.WithWriteConnectionAsync(
			db =>
			{
				ExecuteInWriteTransaction(
					db,
					() =>
					{
						VerifySnapshotExists(db, snapshot);
						var versionLong = (long)snapshot.Version;
						var ensuredDimensions = new HashSet<int>();

						using var readPriorStmt = SqliteNative.Prepare(
							db,
							"""
							SELECT text, vector
							FROM catalog_embeddings
							WHERE workspace = ?1 AND node_id = ?2 AND source = ?3 AND version <= ?4
								AND (valid_to_version IS NULL OR valid_to_version >= ?4)
							ORDER BY version DESC
							LIMIT 1;
							""");

						using var readBoundaryStmt = SqliteNative.Prepare(
							db,
							"""
							SELECT MIN(boundary) - 1 FROM (
								SELECT version AS boundary
								FROM catalog_embeddings
								WHERE workspace = ?1 AND node_id = ?2 AND source = ?3 AND version > ?4
								UNION ALL
								SELECT future.version
								FROM graph_versions AS future
								WHERE future.workspace = ?1 AND future.version > ?4
									AND NOT EXISTS (
										SELECT 1 FROM contribution_nodes AS node
										WHERE node.workspace = future.workspace AND node.node_id = ?2
											AND node.valid_from_version <= future.version
											AND (node.valid_to_version IS NULL OR node.valid_to_version >= future.version)
									)
									AND NOT EXISTS (
										SELECT 1 FROM workspace_nodes AS node
										WHERE node.workspace = future.workspace AND node.node_id = ?2 AND node.version = future.version
									)
							);
							""");

						using var closePriorStmt = SqliteNative.Prepare(
							db,
							"""
							UPDATE catalog_embeddings
							SET valid_to_version = ?1
							WHERE workspace = ?2 AND node_id = ?3 AND source = ?4 AND version < ?5
								AND (valid_to_version IS NULL OR valid_to_version >= ?5);
							""");

						using var findExistingStmt = SqliteNative.Prepare(
							db,
							"""
							SELECT embedding_id, dimensions
							FROM catalog_embeddings
							WHERE workspace = ?1 AND version = ?2 AND node_id = ?3 AND source = ?4;
							""");

						using var deleteExistingStmt = SqliteNative.Prepare(
							db,
							"DELETE FROM catalog_embeddings WHERE embedding_id = ?1;");

						using var insertEmbeddingStmt = SqliteNative.Prepare(
							db,
							"""
							INSERT INTO catalog_embeddings (
								workspace, version, valid_to_version, node_id, source, text, dimensions, vector)
							VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8);
							""");

						for (var i = 0; i < request.Embeddings.Count; i++)
						{
							var embedding = request.Embeddings[i];
							var dimensions = embedding.Vector.Count;
							var serialized = SerializeVector(embedding.Vector);

							if (_store.SupportsVectorSearch && ensuredDimensions.Add(dimensions))
							{
								SqliteSchema.EnsureCatalogEmbeddingVectorTable(db, dimensions);
							}

							SqliteNative.BindText(db, readPriorStmt, 1, snapshot.Workspace);
							SqliteNative.BindText(db, readPriorStmt, 2, embedding.NodeId);
							SqliteNative.BindText(db, readPriorStmt, 3, embedding.Source);
							SqliteNative.BindInt64(db, readPriorStmt, 4, versionLong);
							var sameAsPrior = false;
							if (SqliteNative.StepRow(db, readPriorStmt))
							{
								var priorText = SqliteNative.GetText(readPriorStmt, 0);
								var priorVector = raw.sqlite3_column_blob(readPriorStmt, 1);
								sameAsPrior = string.Equals(priorText, embedding.Text, StringComparison.Ordinal) &&
									priorVector.SequenceEqual(serialized);
							}
							SqliteNative.ResetAndClear(readPriorStmt);

							if (sameAsPrior)
							{
								continue;
							}

							SqliteNative.BindText(db, readBoundaryStmt, 1, snapshot.Workspace);
							SqliteNative.BindText(db, readBoundaryStmt, 2, embedding.NodeId);
							SqliteNative.BindText(db, readBoundaryStmt, 3, embedding.Source);
							SqliteNative.BindInt64(db, readBoundaryStmt, 4, versionLong);
							long? validTo = null;
							if (SqliteNative.StepRow(db, readBoundaryStmt) && !SqliteNative.IsNull(readBoundaryStmt, 0))
							{
								validTo = SqliteNative.GetInt64(readBoundaryStmt, 0);
							}
							SqliteNative.ResetAndClear(readBoundaryStmt);

							SqliteNative.BindInt64(db, closePriorStmt, 1, versionLong - 1);
							SqliteNative.BindText(db, closePriorStmt, 2, snapshot.Workspace);
							SqliteNative.BindText(db, closePriorStmt, 3, embedding.NodeId);
							SqliteNative.BindText(db, closePriorStmt, 4, embedding.Source);
							SqliteNative.BindInt64(db, closePriorStmt, 5, versionLong);
							SqliteNative.StepDone(db, closePriorStmt);
							SqliteNative.ResetAndClear(closePriorStmt);

							SqliteNative.BindText(db, findExistingStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, findExistingStmt, 2, versionLong);
							SqliteNative.BindText(db, findExistingStmt, 3, embedding.NodeId);
							SqliteNative.BindText(db, findExistingStmt, 4, embedding.Source);
							var hasExisting = SqliteNative.StepRow(db, findExistingStmt);
							var priorId = hasExisting ? SqliteNative.GetInt64(findExistingStmt, 0) : 0L;
							var priorDimensions = hasExisting ? SqliteNative.GetInt(findExistingStmt, 1) : 0;
							SqliteNative.ResetAndClear(findExistingStmt);

							if (hasExisting)
							{
								if (_store.SupportsVectorSearch)
								{
									SqliteContributionSessionStore.DeleteCatalogEmbeddingVectors(db, [(priorId, priorDimensions)]);
								}
								SqliteNative.BindInt64(db, deleteExistingStmt, 1, priorId);
								SqliteNative.StepDone(db, deleteExistingStmt);
								SqliteNative.ResetAndClear(deleteExistingStmt);
							}

							SqliteNative.BindText(db, insertEmbeddingStmt, 1, snapshot.Workspace);
							SqliteNative.BindInt64(db, insertEmbeddingStmt, 2, versionLong);
							BindNullableInt64(db, insertEmbeddingStmt, 3, validTo);
							SqliteNative.BindText(db, insertEmbeddingStmt, 4, embedding.NodeId);
							SqliteNative.BindText(db, insertEmbeddingStmt, 5, embedding.Source);
							SqliteNative.BindText(db, insertEmbeddingStmt, 6, embedding.Text);
							SqliteNative.BindInt(db, insertEmbeddingStmt, 7, dimensions);
							SqliteNative.BindBlob(db, insertEmbeddingStmt, 8, serialized);
							SqliteNative.StepDone(db, insertEmbeddingStmt);
							SqliteNative.ResetAndClear(insertEmbeddingStmt);

							var embeddingId = raw.sqlite3_last_insert_rowid(db);

							if (_store.SupportsVectorSearch)
							{
								var vecTable = SqliteSchema.CatalogEmbeddingVectorTable(dimensions);
								using var insertVecStmt = SqliteNative.Prepare(
									db,
									$"INSERT INTO {vecTable} (rowid, embedding) VALUES (?1, ?2);");
								SqliteNative.BindInt64(db, insertVecStmt, 1, embeddingId);
								SqliteNative.BindBlob(db, insertVecStmt, 2, serialized);
								SqliteNative.StepDone(db, insertVecStmt);
							}
						}
					});
				return true;
			},
			cancellationToken).ConfigureAwait(false);
	}

	public ValueTask<IReadOnlyList<CatalogEmbedding>> ReadCatalogEmbeddingsAsync(
		Snapshot snapshot,
		CatalogEmbeddingReadRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || request.NodeIds.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read catalog embeddings: snapshot and node IDs are required");
		}

		for (var i = 0; i < request.NodeIds.Count; i++)
		{
			if (string.IsNullOrEmpty(request.NodeIds[i]))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"read catalog embeddings: node ID is required");
			}
		}

		var embeddings = _store.WithReadConnection(db =>
		{
			var results = new List<CatalogEmbedding>(request.NodeIds.Count);
			var versionLong = (long)snapshot.Version;
			var chunkSize = Math.Max(1, _store.VariableLimit - 6);

			for (var start = 0; start < request.NodeIds.Count; start += chunkSize)
			{
				var count = Math.Min(chunkSize, request.NodeIds.Count - start);
				var placeholders = new StringBuilder(count * 2);
				SqliteRowReader.AppendPlaceholders(placeholders, count);

				var sql = $"""
					SELECT node_id, source, text, vector
					FROM catalog_embeddings AS embedding
					WHERE workspace = ? AND version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
						AND node_id IN ({placeholders})
						AND NOT EXISTS (
							SELECT 1 FROM catalog_embeddings AS later
							WHERE later.workspace = embedding.workspace
								AND later.node_id = embedding.node_id
								AND later.source = embedding.source
								AND later.version > embedding.version
								AND later.version <= ?
								AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?)
						)
						AND EXISTS (
							SELECT 1 FROM graph_versions AS graph
							WHERE graph.workspace = embedding.workspace AND graph.version = ?
						)
					ORDER BY node_id, CASE source WHEN 'deterministic' THEN 0 ELSE 1 END, source;
					""";

				using var stmt = SqliteNative.Prepare(db, sql);
				var param = 1;
				SqliteNative.BindText(db, stmt, param++, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				for (var i = 0; i < count; i++)
				{
					SqliteNative.BindText(db, stmt, param++, request.NodeIds[start + i]);
				}
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				SqliteNative.BindInt64(db, stmt, param++, versionLong);
				SqliteNative.BindInt64(db, stmt, param, versionLong);

				while (SqliteNative.StepRow(db, stmt))
				{
					var nodeId = SqliteNative.GetText(stmt, 0);
					var source = SqliteNative.GetText(stmt, 1);
					var text = SqliteNative.GetText(stmt, 2);
					var vector = DeserializeVector(raw.sqlite3_column_blob(stmt, 3));
					results.Add(new CatalogEmbedding
					{
						NodeId = nodeId,
						Source = source,
						Text = text,
						Vector = vector,
					});
				}
			}

			if (request.NodeIds.Count > chunkSize && results.Count > 1)
			{
				results.Sort(static (left, right) =>
				{
					var idCmp = string.CompareOrdinal(left.NodeId, right.NodeId);
					if (idCmp != 0)
					{
						return idCmp;
					}
					var leftRank = string.Equals(left.Source, CatalogEmbeddingSource.Deterministic, StringComparison.Ordinal) ? 0 : 1;
					var rightRank = string.Equals(right.Source, CatalogEmbeddingSource.Deterministic, StringComparison.Ordinal) ? 0 : 1;
					var rankCmp = leftRank.CompareTo(rightRank);
					return rankCmp != 0 ? rankCmp : string.CompareOrdinal(left.Source, right.Source);
				});
			}

			return (IReadOnlyList<CatalogEmbedding>)results;
		});

		return ValueTask.FromResult(embeddings);
	}

	public ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogAsync(
		Snapshot snapshot,
		CatalogSearchRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"search catalog: snapshot and positive limit are required");
		}

		var expression = BuildCatalogFtsExpression(request.Text);
		if (expression.Length == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"search catalog: search text is required");
		}

		var matches = _store.WithReadConnection(db =>
		{
			var versionLong = (long)snapshot.Version;
			var sql = $"""
				WITH raw_nodes AS (
					SELECT {NodeColumnsSql}, 0 AS precedence
					FROM contribution_nodes
					WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					UNION ALL
					SELECT {NodeColumnsSql}, 1 AS precedence
					FROM workspace_nodes
					WHERE workspace = ?1 AND version = ?2
				), ranked_nodes AS (
					SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
					FROM raw_nodes
				), visible_nodes AS (
					SELECT {NodeColumnsSql}
					FROM ranked_nodes
					WHERE rn = 1
				)
				SELECT
					-bm25(catalog_search, 0, 0, 0, 8, 5, 1, 1, 1),
					entry.node_id, entry.name, entry.input_fingerprint,
					entry.deterministic_synopsis, entry.copilot_synopsis, entry.ollama_synopsis, entry.claude_synopsis,
					visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name,
					visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column,
					visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
				FROM catalog_search
				JOIN visible_nodes ON visible_nodes.node_id = catalog_search.node_id
				JOIN catalog_entries AS entry
					ON entry.workspace = catalog_search.workspace
					AND entry.version = catalog_search.version
					AND entry.node_id = catalog_search.node_id
				WHERE catalog_search.workspace = ?1
					AND entry.version <= ?2
					AND (entry.valid_to_version IS NULL OR entry.valid_to_version >= ?2)
					AND NOT EXISTS (
						SELECT 1 FROM catalog_entries AS later
						WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
							AND later.version > entry.version AND later.version <= ?2
							AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?2)
					)
					AND catalog_search MATCH ?3
				ORDER BY bm25(catalog_search, 0, 0, 0, 8, 5, 1, 1, 1), visible_nodes.qualified_name, visible_nodes.node_id
				LIMIT ?4;
				""";

			var results = new List<CatalogMatch>();
			using var stmt = SqliteNative.Prepare(db, sql);
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, 2, versionLong);
			SqliteNative.BindText(db, stmt, 3, expression);
			SqliteNative.BindInt(db, stmt, 4, request.Limit);

			while (SqliteNative.StepRow(db, stmt))
			{
				var score = SqliteNative.GetDouble(stmt, 0);
				var entry = ReadCatalogEntry(stmt, 1);
				var node = SqliteRowReader.ReadNode(stmt, 8);
				results.Add(new CatalogMatch(node, entry, score));
			}

			return (IReadOnlyList<CatalogMatch>)results;
		});

		return ValueTask.FromResult(matches);
	}

	public ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogVectorsAsync(
		Snapshot snapshot,
		CatalogVectorSearchRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) ||
			snapshot.Version == 0 ||
			request.Vector is null ||
			request.Vector.Count == 0 ||
			request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"search catalog vectors: snapshot, vector, and positive limit are required");
		}

		ValidateVectorValues(request.Vector, "search catalog vectors");
		var table = SqliteSchema.CatalogEmbeddingVectorTable(request.Vector.Count);

		var matches = _store.WithReadConnection<IReadOnlyList<CatalogMatch>>(db =>
		{
			if (!_store.SupportsVectorSearch)
			{
				return SearchCatalogVectorsFallback(db, snapshot, request);
			}

			if (!SqliteSchema.TableExists(db, table))
			{
				return [];
			}

			var versionLong = (long)snapshot.Version;
			var queryBlob = SerializeVector(request.Vector);
			var candidateLimit = request.Limit > int.MaxValue / 4 ? int.MaxValue : request.Limit * 4;

			var sql = $"""
				WITH raw_nodes AS (
					SELECT {NodeColumnsSql}, 0 AS precedence
					FROM contribution_nodes
					WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					UNION ALL
					SELECT {NodeColumnsSql}, 1 AS precedence
					FROM workspace_nodes
					WHERE workspace = ?1 AND version = ?2
				), ranked_nodes_vis AS (
					SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
					FROM raw_nodes
				), visible_nodes AS (
					SELECT {NodeColumnsSql}
					FROM ranked_nodes_vis
					WHERE rn = 1
				), visible_entries AS (
					SELECT entry.*
					FROM catalog_entries AS entry
					JOIN visible_nodes ON visible_nodes.node_id = entry.node_id
					WHERE entry.workspace = ?1
						AND entry.version <= ?2
						AND (entry.valid_to_version IS NULL OR entry.valid_to_version >= ?2)
						AND NOT EXISTS (
							SELECT 1 FROM catalog_entries AS later
							WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
								AND later.version > entry.version AND later.version <= ?2
								AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?2)
						)
				), visible_embeddings AS (
					SELECT embedding.*
					FROM catalog_embeddings AS embedding
					JOIN visible_entries AS entry ON entry.node_id = embedding.node_id
					WHERE embedding.workspace = entry.workspace
						AND embedding.dimensions = ?3
						AND embedding.version <= ?2
						AND (embedding.valid_to_version IS NULL OR embedding.valid_to_version >= ?2)
						AND NOT EXISTS (
							SELECT 1 FROM catalog_embeddings AS later
							WHERE later.workspace = embedding.workspace
								AND later.node_id = embedding.node_id
								AND later.source = embedding.source
								AND later.version > embedding.version
								AND later.version <= ?2
								AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?2)
						)
						AND embedding.text = CASE embedding.source
							WHEN 'deterministic' THEN entry.deterministic_synopsis
							WHEN 'copilot' THEN entry.copilot_synopsis
							WHEN 'ollama' THEN entry.ollama_synopsis
							WHEN 'claude' THEN entry.claude_synopsis
						END
				), vector_matches AS (
					SELECT rowid, distance
					FROM {table}
					WHERE embedding MATCH ?4
						AND rowid IN (SELECT embedding_id FROM visible_embeddings)
					ORDER BY distance
					LIMIT ?5
				), ranked_nodes AS (
					SELECT embedding.node_id, MIN(vector_matches.distance) AS distance
					FROM vector_matches
					JOIN visible_embeddings AS embedding ON embedding.embedding_id = vector_matches.rowid
					GROUP BY embedding.node_id
					ORDER BY distance, embedding.node_id
					LIMIT ?6
				)
				SELECT
					1.0 - ranked_nodes.distance,
					entry.node_id, entry.name, entry.input_fingerprint,
					entry.deterministic_synopsis, entry.copilot_synopsis, entry.ollama_synopsis, entry.claude_synopsis,
					visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name,
					visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column,
					visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
				FROM ranked_nodes
				JOIN visible_entries AS entry ON entry.node_id = ranked_nodes.node_id
				JOIN visible_nodes ON visible_nodes.node_id = entry.node_id
				ORDER BY ranked_nodes.distance, visible_nodes.qualified_name, visible_nodes.node_id;
				""";

			var results = new List<CatalogMatch>();
			using var stmt = SqliteNative.Prepare(db, sql);
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, 2, versionLong);
			SqliteNative.BindInt(db, stmt, 3, request.Vector.Count);
			SqliteNative.BindBlob(db, stmt, 4, queryBlob);
			SqliteNative.BindInt(db, stmt, 5, candidateLimit);
			SqliteNative.BindInt(db, stmt, 6, request.Limit);

			while (SqliteNative.StepRow(db, stmt))
			{
				var score = SqliteNative.GetDouble(stmt, 0);
				var entry = ReadCatalogEntry(stmt, 1);
				var node = SqliteRowReader.ReadNode(stmt, 8);
				results.Add(new CatalogMatch(node, entry, score));
			}

			return (IReadOnlyList<CatalogMatch>)results;
		});

		return ValueTask.FromResult(matches);
	}

	public ValueTask<IReadOnlyList<CatalogSourceUnit>> ReadCatalogUnitsAsync(
		Snapshot snapshot,
		IReadOnlyList<string>? sourcePaths,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read catalog units: snapshot is required");
		}

		if (sourcePaths is not null)
		{
			for (var i = 0; i < sourcePaths.Count; i++)
			{
				if (string.IsNullOrEmpty(sourcePaths[i]))
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						"read catalog units: source path cannot be empty");
				}
			}
		}

		var units = _store.WithReadConnection(db =>
		{
			VerifySnapshotExists(db, snapshot);
			if (sourcePaths is { Count: 0 })
			{
				return (IReadOnlyList<CatalogSourceUnit>)[];
			}

			var versionLong = (long)snapshot.Version;
			var results = new List<CatalogSourceUnit>();

			if (sourcePaths is null)
			{
				using var stmt = SqliteNative.Prepare(
					db,
					"""
					SELECT source_path, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source
					FROM contribution_catalog_units
					WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					ORDER BY source_path, node_id;
					""");
				SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, 2, versionLong);
				while (SqliteNative.StepRow(db, stmt))
				{
					results.Add(ReadCatalogSourceUnit(stmt));
				}
				return (IReadOnlyList<CatalogSourceUnit>)results;
			}

			var chunkSize = Math.Max(1, _store.VariableLimit - 3);
			for (var start = 0; start < sourcePaths.Count; start += chunkSize)
			{
				var count = Math.Min(chunkSize, sourcePaths.Count - start);
				var placeholders = new StringBuilder(count * 2);
				SqliteRowReader.AppendPlaceholders(placeholders, count);

				var sql = $"""
					SELECT source_path, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source
					FROM contribution_catalog_units
					WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
						AND source_path IN ({placeholders})
					ORDER BY source_path, node_id;
					""";

				using var stmt = SqliteNative.Prepare(db, sql);
				SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, 2, versionLong);
				SqliteNative.BindInt64(db, stmt, 3, versionLong);
				for (var i = 0; i < count; i++)
				{
					SqliteNative.BindText(db, stmt, 4 + i, sourcePaths[start + i]);
				}
				while (SqliteNative.StepRow(db, stmt))
				{
					results.Add(ReadCatalogSourceUnit(stmt));
				}
			}

			if (sourcePaths.Count > chunkSize && results.Count > 1)
			{
				results.Sort(static (left, right) =>
				{
					var pathCmp = string.CompareOrdinal(left.SourcePath, right.SourcePath);
					return pathCmp != 0 ? pathCmp : string.CompareOrdinal(left.Unit.NodeId, right.Unit.NodeId);
				});
			}

			return (IReadOnlyList<CatalogSourceUnit>)results;
		});

		return ValueTask.FromResult(units);
	}

	public ValueTask<bool> AreCatalogUnitsCoveredAsync(
		Snapshot snapshot,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"check catalog unit coverage: snapshot is required");
		}

		var covered = _store.WithReadConnection(db =>
		{
			VerifySnapshotExists(db, snapshot);
			using var stmt = SqliteNative.Prepare(
				db,
				"""
				SELECT NOT EXISTS (
					SELECT 1
					FROM file_contributions AS contrib
					WHERE contrib.workspace = ?1
						AND contrib.valid_from_version <= ?2
						AND (contrib.valid_to_version IS NULL OR contrib.valid_to_version >= ?2)
						AND NOT EXISTS (
							SELECT 1
							FROM contribution_catalog_unit_coverage AS coverage
							WHERE coverage.workspace = contrib.workspace
								AND coverage.source_path = contrib.source_path
								AND coverage.valid_from_version <= ?2
								AND (coverage.valid_to_version IS NULL OR coverage.valid_to_version >= ?2)
						)
				);
				""");
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
			return SqliteNative.StepRow(db, stmt) && SqliteNative.GetInt(stmt, 0) != 0;
		});

		return ValueTask.FromResult(covered);
	}

	private static List<CatalogMatch> SearchCatalogVectorsFallback(
		sqlite3 db,
		Snapshot snapshot,
		CatalogVectorSearchRequest request)
	{
		var versionLong = (long)snapshot.Version;
		var sql = $"""
			WITH raw_nodes AS (
				SELECT {NodeColumnsSql}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
				UNION ALL
				SELECT {NodeColumnsSql}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = ?1 AND version = ?2
			), ranked_nodes_vis AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			), visible_nodes AS (
				SELECT {NodeColumnsSql}
				FROM ranked_nodes_vis
				WHERE rn = 1
			), visible_entries AS (
				SELECT entry.*
				FROM catalog_entries AS entry
				JOIN visible_nodes ON visible_nodes.node_id = entry.node_id
				WHERE entry.workspace = ?1
					AND entry.version <= ?2
					AND (entry.valid_to_version IS NULL OR entry.valid_to_version >= ?2)
					AND NOT EXISTS (
						SELECT 1 FROM catalog_entries AS later
						WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
							AND later.version > entry.version AND later.version <= ?2
							AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?2)
					)
			)
			SELECT
				embedding.vector,
				entry.node_id, entry.name, entry.input_fingerprint,
				entry.deterministic_synopsis, entry.copilot_synopsis, entry.ollama_synopsis, entry.claude_synopsis,
				visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name,
				visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column,
				visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
			FROM catalog_embeddings AS embedding
			JOIN visible_entries AS entry ON entry.node_id = embedding.node_id
			JOIN visible_nodes ON visible_nodes.node_id = entry.node_id
			WHERE embedding.workspace = entry.workspace
				AND embedding.dimensions = ?3
				AND embedding.version <= ?2
				AND (embedding.valid_to_version IS NULL OR embedding.valid_to_version >= ?2)
				AND NOT EXISTS (
					SELECT 1 FROM catalog_embeddings AS later
					WHERE later.workspace = embedding.workspace
						AND later.node_id = embedding.node_id
						AND later.source = embedding.source
						AND later.version > embedding.version
						AND later.version <= ?2
						AND (later.valid_to_version IS NULL OR later.valid_to_version >= ?2)
				)
				AND embedding.text = CASE embedding.source
					WHEN 'deterministic' THEN entry.deterministic_synopsis
					WHEN 'copilot' THEN entry.copilot_synopsis
					WHEN 'ollama' THEN entry.ollama_synopsis
					WHEN 'claude' THEN entry.claude_synopsis
				END;
			""";

		var bestByNode = new Dictionary<string, CatalogMatch>(StringComparer.Ordinal);
		using var stmt = SqliteNative.Prepare(db, sql);
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, versionLong);
		SqliteNative.BindInt(db, stmt, 3, request.Vector.Count);

		while (SqliteNative.StepRow(db, stmt))
		{
			var storedVector = DeserializeVector(raw.sqlite3_column_blob(stmt, 0));
			if (!CatalogRanker.TryComputeCosineSimilarity(request.Vector, storedVector, out var score))
			{
				continue;
			}
			var entry = ReadCatalogEntry(stmt, 1);
			var node = SqliteRowReader.ReadNode(stmt, 8);
			if (!bestByNode.TryGetValue(node.Id, out var existing) || score > existing.Score)
			{
				bestByNode[node.Id] = new CatalogMatch(node, entry, score);
			}
		}

		var ordered = new List<CatalogMatch>(bestByNode.Values);
		ordered.Sort(static (left, right) =>
		{
			var scoreCmp = right.Score.CompareTo(left.Score);
			if (scoreCmp != 0)
			{
				return scoreCmp;
			}
			var qnCmp = string.CompareOrdinal(left.Node.QualifiedName, right.Node.QualifiedName);
			return qnCmp != 0 ? qnCmp : string.CompareOrdinal(left.Node.Id, right.Node.Id);
		});

		if (ordered.Count > request.Limit)
		{
			ordered.RemoveRange(request.Limit, ordered.Count - request.Limit);
		}
		return ordered;
	}

	private static (string UnitInput, long? ValidTo) ReadCatalogRecordValidity(
		sqlite3 db,
		Snapshot snapshot,
		string nodeId)
	{
		var versionLong = (long)snapshot.Version;
		var unitInput = string.Empty;

		using (var unitStmt = SqliteNative.Prepare(
			db,
			$"""
			SELECT {CatalogUnitInputSql}
			FROM contribution_catalog_units AS unit
			WHERE workspace = ?1 AND node_id = ?2
				AND valid_from_version <= ?3 AND (valid_to_version IS NULL OR valid_to_version >= ?3)
			LIMIT 1;
			"""))
		{
			SqliteNative.BindText(db, unitStmt, 1, snapshot.Workspace);
			SqliteNative.BindText(db, unitStmt, 2, nodeId);
			SqliteNative.BindInt64(db, unitStmt, 3, versionLong);
			if (SqliteNative.StepRow(db, unitStmt))
			{
				unitInput = SqliteNative.GetText(unitStmt, 0);
			}
		}

		long? validTo = null;
		using (var boundaryStmt = SqliteNative.Prepare(
			db,
			$"""
			SELECT MIN(boundary) - 1 FROM (
				SELECT future.version AS boundary
				FROM graph_versions AS future
				WHERE future.workspace = ?1 AND future.version > ?2
					AND NOT EXISTS (
						SELECT 1 FROM contribution_catalog_units AS unit
						WHERE unit.workspace = future.workspace AND unit.node_id = ?3
							AND unit.valid_from_version <= future.version
							AND (unit.valid_to_version IS NULL OR unit.valid_to_version >= future.version)
							AND (?4 = '' OR {CatalogUnitInputSql} = ?4)
					)
					AND NOT (?4 = '' AND (
						EXISTS (
							SELECT 1 FROM contribution_nodes AS node
							WHERE node.workspace = future.workspace AND node.node_id = ?3
								AND node.valid_from_version <= future.version
								AND (node.valid_to_version IS NULL OR node.valid_to_version >= future.version)
						)
						OR EXISTS (
							SELECT 1 FROM workspace_nodes AS node
							WHERE node.workspace = future.workspace AND node.node_id = ?3 AND node.version = future.version
						)
					))
				UNION ALL
				SELECT version FROM catalog_entries WHERE workspace = ?1 AND node_id = ?3 AND version > ?2
			);
			"""))
		{
			SqliteNative.BindText(db, boundaryStmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, boundaryStmt, 2, versionLong);
			SqliteNative.BindText(db, boundaryStmt, 3, nodeId);
			SqliteNative.BindText(db, boundaryStmt, 4, unitInput);
			if (SqliteNative.StepRow(db, boundaryStmt) && !SqliteNative.IsNull(boundaryStmt, 0))
			{
				validTo = SqliteNative.GetInt64(boundaryStmt, 0);
			}
		}

		return (unitInput, validTo);
	}

	private static void ExecuteInWriteTransaction(sqlite3 db, Action action)
	{
		SqliteNative.Exec(db, "BEGIN IMMEDIATE;");
		try
		{
			action();
			SqliteNative.Exec(db, "COMMIT;");
		}
		catch
		{
			try
			{
				SqliteNative.Exec(db, "ROLLBACK;");
			}
			catch
			{
				// Ignore rollback failure while surfacing the root error.
			}
			throw;
		}
	}

	private static void VerifySnapshotExists(sqlite3 db, Snapshot snapshot)
	{
		using var stmt = SqliteNative.Prepare(
			db,
			"SELECT 1 FROM graph_versions WHERE workspace = ?1 AND version = ?2;");
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
		if (!SqliteNative.StepRow(db, stmt))
		{
			throw new StorageException(
				StorageErrorCode.GraphVersionNotFound,
				$"catalog snapshot: graph version {snapshot.Version} not found for workspace \"{snapshot.Workspace}\"");
		}
	}

	private static void ValidateEmbedding(CatalogEmbedding? embedding)
	{
		if (embedding is null ||
			string.IsNullOrEmpty(embedding.NodeId) ||
			string.IsNullOrEmpty(embedding.Text) ||
			embedding.Vector is null ||
			embedding.Vector.Count == 0 ||
			!IsValidEmbeddingSource(embedding.Source))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"write catalog embeddings: node ID, source, text, and vector are required");
		}

		ValidateVectorValues(embedding.Vector, "write catalog embeddings");
		_ = SqliteSchema.CatalogEmbeddingVectorTable(embedding.Vector.Count);
	}

	private static void ValidateVectorValues(IReadOnlyList<float> vector, string operation)
	{
		for (var i = 0; i < vector.Count; i++)
		{
			if (!float.IsFinite(vector[i]))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"{operation}: vector contains non-finite value at index {i}");
			}
		}
	}

	private static bool IsValidEmbeddingSource(string source) =>
		string.Equals(source, CatalogEmbeddingSource.Deterministic, StringComparison.Ordinal) ||
		string.Equals(source, CatalogEmbeddingSource.Copilot, StringComparison.Ordinal) ||
		string.Equals(source, CatalogEmbeddingSource.Ollama, StringComparison.Ordinal) ||
		string.Equals(source, CatalogEmbeddingSource.Claude, StringComparison.Ordinal);

	private static byte[] SerializeVector(IReadOnlyList<float> vector)
	{
		var bytes = new byte[vector.Count * sizeof(float)];
		for (var i = 0; i < vector.Count; i++)
		{
			BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float), sizeof(float)), vector[i]);
		}
		return bytes;
	}

	private static float[] DeserializeVector(ReadOnlySpan<byte> serialized)
	{
		if (serialized.IsEmpty || serialized.Length % sizeof(float) != 0)
		{
			throw new StorageException(
				StorageErrorCode.Unknown,
				"read catalog embedding: invalid vector encoding");
		}

		var vector = new float[serialized.Length / sizeof(float)];
		for (var i = 0; i < vector.Length; i++)
		{
			vector[i] = BinaryPrimitives.ReadSingleLittleEndian(serialized.Slice(i * sizeof(float), sizeof(float)));
		}
		return vector;
	}

	private static string BuildCatalogFtsExpression(string text)
	{
		var terms = SqliteLexical.ExtractTerms(text);
		if (terms.Count == 0)
		{
			return string.Empty;
		}

		var builder = new StringBuilder(terms.Count * 12);
		for (var i = 0; i < terms.Count; i++)
		{
			if (i > 0)
			{
				builder.Append(" OR ");
			}
			builder.Append('"');
			builder.Append(terms[i].Replace("\"", "\"\"", StringComparison.Ordinal));
			builder.Append("\"*");
		}
		return builder.ToString();
	}

	private static CatalogEntry ReadCatalogEntry(sqlite3_stmt stmt, int offset) =>
		new()
		{
			NodeId = SqliteNative.GetText(stmt, offset),
			Name = SqliteNative.GetText(stmt, offset + 1),
			InputFingerprint = SqliteNative.GetText(stmt, offset + 2),
			DeterministicSynopsis = SqliteNative.GetText(stmt, offset + 3),
			CopilotSynopsis = SqliteNative.GetText(stmt, offset + 4),
			OllamaSynopsis = SqliteNative.GetText(stmt, offset + 5),
			ClaudeSynopsis = SqliteNative.GetText(stmt, offset + 6),
		};

	private static CatalogSourceUnit ReadCatalogSourceUnit(sqlite3_stmt stmt)
	{
		var sourcePath = SqliteNative.GetText(stmt, 0);
		var unit = new CatalogUnit(
			NodeId: SqliteNative.GetText(stmt, 1),
			Name: SqliteNative.GetText(stmt, 2),
			Kind: SqliteNative.GetText(stmt, 3),
			Owner: SqliteNative.GetText(stmt, 4),
			Signature: SqliteNative.GetText(stmt, 5),
			DeclarationSource: SqliteNative.GetText(stmt, 8),
			Comments: ParseStringArrayJson(SqliteNative.GetText(stmt, 6)),
			IdentifierTokens: ParseStringArrayJson(SqliteNative.GetText(stmt, 7)));
		return new CatalogSourceUnit(sourcePath, unit);
	}

	private static string[] ParseStringArrayJson(string json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return [];
		}
		return JsonSerializer.Deserialize(json, SqliteJsonContext.Default.StringArray) ?? [];
	}

	private static bool EntryEquals(CatalogEntry left, CatalogEntry right) =>
		string.Equals(left.NodeId, right.NodeId, StringComparison.Ordinal) &&
		string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
		string.Equals(left.InputFingerprint, right.InputFingerprint, StringComparison.Ordinal) &&
		string.Equals(left.DeterministicSynopsis, right.DeterministicSynopsis, StringComparison.Ordinal) &&
		string.Equals(left.CopilotSynopsis, right.CopilotSynopsis, StringComparison.Ordinal) &&
		string.Equals(left.OllamaSynopsis, right.OllamaSynopsis, StringComparison.Ordinal) &&
		string.Equals(left.ClaudeSynopsis, right.ClaudeSynopsis, StringComparison.Ordinal);

	private static void BindNullableInt64(sqlite3 db, sqlite3_stmt stmt, int index, long? value)
	{
		if (value.HasValue)
		{
			SqliteNative.BindInt64(db, stmt, index, value.Value);
		}
		else
		{
			SqliteNative.BindNull(db, stmt, index);
		}
	}
}
