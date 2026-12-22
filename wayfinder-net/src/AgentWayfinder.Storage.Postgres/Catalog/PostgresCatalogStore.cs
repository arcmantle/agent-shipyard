using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Graph;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Catalog;

public sealed class PostgresCatalogStore : ICatalogStore
{
	private const string CatalogUnitInputSql =
		"json_build_array(unit.name, unit.kind, unit.owner, unit.signature, unit.comments, unit.identifier_tokens, unit.declaration_source)::text";

	private const string NodeColumnsSql =
		"node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence";

	private readonly PostgresDatabase _database;

	public PostgresCatalogStore(PostgresGraphStore graphStore)
		: this(ValidateGraphStore(graphStore))
	{
	}

	internal PostgresCatalogStore(PostgresDatabase database)
	{
		ArgumentNullException.ThrowIfNull(database);
		_database = database;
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

		await _database.ExecuteInTransactionAsync(
			async (conn, tx, ct) =>
			{
				await _database.AcquireWorkspaceWriteLockAsync(conn, tx, snapshot.Workspace, ct).ConfigureAwait(false);
				await VerifySnapshotExistsAsync(conn, tx, snapshot, ct).ConfigureAwait(false);
				var versionLong = (long)snapshot.Version;

				for (var i = 0; i < request.Entries.Count; i++)
				{
					var entry = request.Entries[i];
					var inputFingerprint = entry.InputFingerprint ?? string.Empty;
					var copilotSynopsis = entry.CopilotSynopsis ?? string.Empty;
					var ollamaSynopsis = entry.OllamaSynopsis ?? string.Empty;
					var claudeSynopsis = entry.ClaudeSynopsis ?? string.Empty;

					var prior = await ReadPriorCatalogEntryAsync(
						conn,
						tx,
						snapshot.Workspace,
						entry.NodeId,
						versionLong,
						ct).ConfigureAwait(false);

					if (prior is not null && EntryEquals(prior, entry))
					{
						continue;
					}

					var (unitInput, validTo) = await ReadCatalogRecordValidityAsync(
						conn,
						tx,
						snapshot,
						entry.NodeId,
						ct).ConfigureAwait(false);

					await using (var closeCmd = PostgresDatabase.CreateCommand(
						conn,
						tx,
						"""
						UPDATE catalog_entries
						SET valid_to_version = @closeVersion
						WHERE workspace = @workspace AND node_id = @nodeId AND version < @version
							AND (valid_to_version IS NULL OR valid_to_version >= @version);
						"""))
					{
						closeCmd.Parameters.AddWithValue("closeVersion", versionLong - 1);
						closeCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
						closeCmd.Parameters.AddWithValue("nodeId", entry.NodeId);
						closeCmd.Parameters.AddWithValue("version", versionLong);
						_ = await closeCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
					}

					await using (var upsertEntryCmd = PostgresDatabase.CreateCommand(
						conn,
						tx,
						"""
						INSERT INTO catalog_entries (
							workspace, version, valid_to_version, unit_input, node_id, name, input_fingerprint,
							deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis)
						VALUES (
							@workspace, @version, @validTo, @unitInput, @nodeId, @name, @inputFingerprint,
							@deterministicSynopsis, @copilotSynopsis, @ollamaSynopsis, @claudeSynopsis)
						ON CONFLICT (workspace, version, node_id) DO UPDATE SET
							valid_to_version = EXCLUDED.valid_to_version,
							unit_input = EXCLUDED.unit_input,
							name = EXCLUDED.name,
							input_fingerprint = EXCLUDED.input_fingerprint,
							deterministic_synopsis = EXCLUDED.deterministic_synopsis,
							copilot_synopsis = EXCLUDED.copilot_synopsis,
							ollama_synopsis = EXCLUDED.ollama_synopsis,
							claude_synopsis = EXCLUDED.claude_synopsis;
						"""))
					{
						upsertEntryCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
						upsertEntryCmd.Parameters.AddWithValue("version", versionLong);
						upsertEntryCmd.Parameters.Add(CreateNullableInt64Parameter("validTo", validTo));
						upsertEntryCmd.Parameters.AddWithValue("unitInput", unitInput);
						upsertEntryCmd.Parameters.AddWithValue("nodeId", entry.NodeId);
						upsertEntryCmd.Parameters.AddWithValue("name", entry.Name);
						upsertEntryCmd.Parameters.AddWithValue("inputFingerprint", inputFingerprint);
						upsertEntryCmd.Parameters.AddWithValue("deterministicSynopsis", entry.DeterministicSynopsis);
						upsertEntryCmd.Parameters.AddWithValue("copilotSynopsis", copilotSynopsis);
						upsertEntryCmd.Parameters.AddWithValue("ollamaSynopsis", ollamaSynopsis);
						upsertEntryCmd.Parameters.AddWithValue("claudeSynopsis", claudeSynopsis);
						_ = await upsertEntryCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
					}

					var nameSearch = BuildSearchText(entry.Name);
					var deterministicSearch = BuildSearchText(entry.DeterministicSynopsis);
					var llmSearch = BuildCombinedSearchText(copilotSynopsis, ollamaSynopsis, claudeSynopsis);

					await using var upsertSearchCmd = PostgresDatabase.CreateCommand(
						conn,
						tx,
						"""
						INSERT INTO catalog_search (
							workspace, version, node_id, name,
							deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis, search_vector)
						VALUES (
							@workspace, @version, @nodeId, @name,
							@deterministicSynopsis, @copilotSynopsis, @ollamaSynopsis, @claudeSynopsis,
							setweight(to_tsvector('simple', @nameSearch), 'A') ||
							setweight(to_tsvector('simple', @deterministicSearch), 'B') ||
							setweight(to_tsvector('simple', @llmSearch), 'C'))
						ON CONFLICT (workspace, version, node_id) DO UPDATE SET
							name = EXCLUDED.name,
							deterministic_synopsis = EXCLUDED.deterministic_synopsis,
							copilot_synopsis = EXCLUDED.copilot_synopsis,
							ollama_synopsis = EXCLUDED.ollama_synopsis,
							claude_synopsis = EXCLUDED.claude_synopsis,
							search_vector = EXCLUDED.search_vector;
						""");
					upsertSearchCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
					upsertSearchCmd.Parameters.AddWithValue("version", versionLong);
					upsertSearchCmd.Parameters.AddWithValue("nodeId", entry.NodeId);
					upsertSearchCmd.Parameters.AddWithValue("name", entry.Name);
					upsertSearchCmd.Parameters.AddWithValue("deterministicSynopsis", entry.DeterministicSynopsis);
					upsertSearchCmd.Parameters.AddWithValue("copilotSynopsis", copilotSynopsis);
					upsertSearchCmd.Parameters.AddWithValue("ollamaSynopsis", ollamaSynopsis);
					upsertSearchCmd.Parameters.AddWithValue("claudeSynopsis", claudeSynopsis);
					upsertSearchCmd.Parameters.AddWithValue("nameSearch", nameSearch);
					upsertSearchCmd.Parameters.AddWithValue("deterministicSearch", deterministicSearch);
					upsertSearchCmd.Parameters.AddWithValue("llmSearch", llmSearch);
					_ = await upsertSearchCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
				}
			},
			cancellationToken).ConfigureAwait(false);
	}

	public async ValueTask<IReadOnlyList<CatalogEntry>> ReadCatalogEntriesAsync(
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

		var nodeIdArray = ToStringArray(request.NodeIds);
		var versionLong = (long)snapshot.Version;

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT node_id, name, input_fingerprint, deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis
			FROM catalog_entries AS entry
			WHERE workspace = @workspace
				AND version <= @version
				AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND node_id = ANY(@nodeIds)
				AND NOT EXISTS (
					SELECT 1 FROM catalog_entries AS later
					WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
						AND later.version > entry.version AND later.version <= @version
						AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
				)
				AND EXISTS (
					SELECT 1 FROM graph_versions AS graph
					WHERE graph.workspace = entry.workspace AND graph.version = @version
				)
			ORDER BY node_id COLLATE "C";
			""");
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", versionLong);
		cmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));

		var results = new List<CatalogEntry>(nodeIdArray.Length);
		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			results.Add(ReadCatalogEntry(reader, 0));
		}

		return results;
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

		var nodeIdArray = ToStringArray(nodeIds);

		await _database.ExecuteInTransactionAsync(
			async (conn, tx, ct) =>
			{
				await _database.AcquireWorkspaceWriteLockAsync(conn, tx, snapshot.Workspace, ct).ConfigureAwait(false);
				await VerifySnapshotExistsAsync(conn, tx, snapshot, ct).ConfigureAwait(false);
				var versionLong = (long)snapshot.Version;
				var closeVersion = versionLong - 1;

				await using (var closeEntriesCmd = PostgresDatabase.CreateCommand(
					conn,
					tx,
					"""
					UPDATE catalog_entries
					SET valid_to_version = @closeVersion
					WHERE workspace = @workspace AND node_id = ANY(@nodeIds) AND version < @version
						AND (valid_to_version IS NULL OR valid_to_version >= @version);
					"""))
				{
					closeEntriesCmd.Parameters.AddWithValue("closeVersion", closeVersion);
					closeEntriesCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
					closeEntriesCmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));
					closeEntriesCmd.Parameters.AddWithValue("version", versionLong);
					_ = await closeEntriesCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
				}

				await using (var closeEmbeddingsCmd = PostgresDatabase.CreateCommand(
					conn,
					tx,
					"""
					UPDATE catalog_embeddings
					SET valid_to_version = @closeVersion
					WHERE workspace = @workspace AND node_id = ANY(@nodeIds) AND version < @version
						AND (valid_to_version IS NULL OR valid_to_version >= @version);
					"""))
				{
					closeEmbeddingsCmd.Parameters.AddWithValue("closeVersion", closeVersion);
					closeEmbeddingsCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
					closeEmbeddingsCmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));
					closeEmbeddingsCmd.Parameters.AddWithValue("version", versionLong);
					_ = await closeEmbeddingsCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
				}

				// Deleting from catalog_embeddings cascades to catalog_embedding_vectors_{dimensions}.
				await using (var deleteEmbeddingsCmd = PostgresDatabase.CreateCommand(
					conn,
					tx,
					"""
					DELETE FROM catalog_embeddings
					WHERE workspace = @workspace AND version = @version AND node_id = ANY(@nodeIds);
					"""))
				{
					deleteEmbeddingsCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
					deleteEmbeddingsCmd.Parameters.AddWithValue("version", versionLong);
					deleteEmbeddingsCmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));
					_ = await deleteEmbeddingsCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
				}

				await using (var deleteEntriesCmd = PostgresDatabase.CreateCommand(
					conn,
					tx,
					"""
					DELETE FROM catalog_entries
					WHERE workspace = @workspace AND version = @version AND node_id = ANY(@nodeIds);
					"""))
				{
					deleteEntriesCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
					deleteEntriesCmd.Parameters.AddWithValue("version", versionLong);
					deleteEntriesCmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));
					_ = await deleteEntriesCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
				}

				await using var deleteSearchCmd = PostgresDatabase.CreateCommand(
					conn,
					tx,
					"""
					DELETE FROM catalog_search
					WHERE workspace = @workspace AND version = @version AND node_id = ANY(@nodeIds);
					""");
				deleteSearchCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
				deleteSearchCmd.Parameters.AddWithValue("version", versionLong);
				deleteSearchCmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));
				_ = await deleteSearchCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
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

		var changedPathsJson = PostgresRowReader.SerializeStringList(task.ChangedPaths);

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			INSERT INTO catalog_tasks (
				workspace, graph_version, state, process_id, started_at, finished_at,
				completed_units, total_units, stage, changed_paths, failure)
			VALUES (
				@workspace, @graphVersion, @state, @processId, @startedAt, @finishedAt,
				@completedUnits, @totalUnits, @stage, @changedPaths, @failure)
			ON CONFLICT (workspace) DO UPDATE SET
				graph_version = EXCLUDED.graph_version,
				state = EXCLUDED.state,
				process_id = EXCLUDED.process_id,
				started_at = EXCLUDED.started_at,
				finished_at = EXCLUDED.finished_at,
				completed_units = EXCLUDED.completed_units,
				total_units = EXCLUDED.total_units,
				stage = EXCLUDED.stage,
				changed_paths = EXCLUDED.changed_paths,
				failure = EXCLUDED.failure
			WHERE EXCLUDED.graph_version >= catalog_tasks.graph_version;
			""");
		cmd.Parameters.AddWithValue("workspace", task.Workspace);
		cmd.Parameters.AddWithValue("graphVersion", (long)task.GraphVersion);
		cmd.Parameters.AddWithValue("state", task.State);
		cmd.Parameters.AddWithValue("processId", task.ProcessId);
		cmd.Parameters.Add(new NpgsqlParameter("startedAt", NpgsqlDbType.TimestampTz)
		{
			Value = task.StartedAt.ToUniversalTime(),
		});
		cmd.Parameters.Add(new NpgsqlParameter("finishedAt", NpgsqlDbType.TimestampTz)
		{
			Value = task.FinishedAt.HasValue ? task.FinishedAt.Value.ToUniversalTime() : DBNull.Value,
		});
		cmd.Parameters.AddWithValue("completedUnits", task.CompletedUnits);
		cmd.Parameters.AddWithValue("totalUnits", task.TotalUnits);
		cmd.Parameters.AddWithValue("stage", task.Stage ?? string.Empty);
		cmd.Parameters.AddWithValue("changedPaths", changedPathsJson);
		cmd.Parameters.AddWithValue("failure", task.Failure ?? string.Empty);
		_ = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	public async ValueTask<(CatalogTask? Task, bool Found)> ReadCatalogTaskAsync(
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

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT graph_version, state, process_id, started_at, finished_at,
				completed_units, total_units, stage, changed_paths, failure
			FROM catalog_tasks
			WHERE workspace = @workspace;
			""");
		cmd.Parameters.AddWithValue("workspace", workspace);

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			return (null, false);
		}

		var task = new CatalogTask
		{
			Workspace = workspace,
			GraphVersion = (ulong)reader.GetInt64(0),
			State = reader.GetString(1),
			ProcessId = reader.GetInt32(2),
			StartedAt = PostgresRowReader.ReadUtcDateTimeOffset(reader, 3),
			FinishedAt = PostgresRowReader.ReadNullableUtcDateTimeOffset(reader, 4),
			CompletedUnits = reader.GetInt32(5),
			TotalUnits = reader.GetInt32(6),
			Stage = reader.GetString(7),
			ChangedPaths = PostgresRowReader.DeserializeStringList(reader.GetString(8)),
			Failure = reader.GetString(9),
		};

		return (task, true);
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

		await _database.ExecuteInTransactionAsync(
			async (conn, tx, ct) =>
			{
				await _database.AcquireWorkspaceWriteLockAsync(conn, tx, snapshot.Workspace, ct).ConfigureAwait(false);
				await VerifySnapshotExistsAsync(conn, tx, snapshot, ct).ConfigureAwait(false);
				var versionLong = (long)snapshot.Version;
				var ensuredDimensions = new HashSet<int>();

				for (var i = 0; i < request.Embeddings.Count; i++)
				{
					var embedding = request.Embeddings[i];
					var dimensions = embedding.Vector.Count;
					var serialized = PostgresRowReader.EncodeVectorBytes(embedding.Vector);

					if (_database.SupportsVectorSearch && ensuredDimensions.Add(dimensions))
					{
						await PostgresSchemaInitializer.EnsureCatalogEmbeddingVectorTableAsync(
							conn,
							tx,
							_database.Schema,
							dimensions,
							ct).ConfigureAwait(false);
					}

					var sameAsPrior = await IsSameAsPriorEmbeddingAsync(
						conn,
						tx,
						snapshot.Workspace,
						embedding.NodeId,
						embedding.Source,
						versionLong,
						embedding.Text,
						serialized,
						ct).ConfigureAwait(false);

					if (sameAsPrior)
					{
						continue;
					}

					var validTo = await ReadEmbeddingValidityBoundaryAsync(
						conn,
						tx,
						snapshot.Workspace,
						embedding.NodeId,
						embedding.Source,
						versionLong,
						ct).ConfigureAwait(false);

					await using (var closePriorCmd = PostgresDatabase.CreateCommand(
						conn,
						tx,
						"""
						UPDATE catalog_embeddings
						SET valid_to_version = @closeVersion
						WHERE workspace = @workspace AND node_id = @nodeId AND source = @source AND version < @version
							AND (valid_to_version IS NULL OR valid_to_version >= @version);
						"""))
					{
						closePriorCmd.Parameters.AddWithValue("closeVersion", versionLong - 1);
						closePriorCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
						closePriorCmd.Parameters.AddWithValue("nodeId", embedding.NodeId);
						closePriorCmd.Parameters.AddWithValue("source", embedding.Source);
						closePriorCmd.Parameters.AddWithValue("version", versionLong);
						_ = await closePriorCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
					}

					// Cascades to any existing vector row in catalog_embedding_vectors_{dimensions}.
					await using (var deleteExistingCmd = PostgresDatabase.CreateCommand(
						conn,
						tx,
						"""
						DELETE FROM catalog_embeddings
						WHERE workspace = @workspace AND version = @version AND node_id = @nodeId AND source = @source;
						"""))
					{
						deleteExistingCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
						deleteExistingCmd.Parameters.AddWithValue("version", versionLong);
						deleteExistingCmd.Parameters.AddWithValue("nodeId", embedding.NodeId);
						deleteExistingCmd.Parameters.AddWithValue("source", embedding.Source);
						_ = await deleteExistingCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
					}

					long embeddingId;
					await using (var insertCmd = PostgresDatabase.CreateCommand(
						conn,
						tx,
						"""
						INSERT INTO catalog_embeddings (
							workspace, version, valid_to_version, node_id, source, text, dimensions, vector)
						VALUES (
							@workspace, @version, @validTo, @nodeId, @source, @text, @dimensions, @vector)
						RETURNING embedding_id;
						"""))
					{
						insertCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
						insertCmd.Parameters.AddWithValue("version", versionLong);
						insertCmd.Parameters.Add(CreateNullableInt64Parameter("validTo", validTo));
						insertCmd.Parameters.AddWithValue("nodeId", embedding.NodeId);
						insertCmd.Parameters.AddWithValue("source", embedding.Source);
						insertCmd.Parameters.AddWithValue("text", embedding.Text);
						insertCmd.Parameters.AddWithValue("dimensions", dimensions);
						insertCmd.Parameters.Add(new NpgsqlParameter("vector", NpgsqlDbType.Bytea)
						{
							Value = serialized,
						});
						var scalar = await insertCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
						embeddingId = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
					}

					if (_database.SupportsVectorSearch)
					{
						var vecTable = PostgresSchema.CatalogEmbeddingVectorTable(dimensions);
						var vectorLiteral = PostgresRowReader.FormatPgVectorLiteral(embedding.Vector);
						await using var upsertVecCmd = PostgresDatabase.CreateCommand(
							conn,
							tx,
							$"""
							INSERT INTO {vecTable} (embedding_id, embedding)
							VALUES (@embeddingId, @vec::vector)
							ON CONFLICT (embedding_id) DO UPDATE SET embedding = EXCLUDED.embedding;
							""");
						upsertVecCmd.Parameters.AddWithValue("embeddingId", embeddingId);
						upsertVecCmd.Parameters.AddWithValue("vec", vectorLiteral);
						_ = await upsertVecCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
					}
				}
			},
			cancellationToken).ConfigureAwait(false);
	}

	public async ValueTask<IReadOnlyList<CatalogEmbedding>> ReadCatalogEmbeddingsAsync(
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

		var nodeIdArray = ToStringArray(request.NodeIds);
		var versionLong = (long)snapshot.Version;

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT node_id, source, text, vector
			FROM catalog_embeddings AS embedding
			WHERE workspace = @workspace
				AND version <= @version
				AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND node_id = ANY(@nodeIds)
				AND NOT EXISTS (
					SELECT 1 FROM catalog_embeddings AS later
					WHERE later.workspace = embedding.workspace
						AND later.node_id = embedding.node_id
						AND later.source = embedding.source
						AND later.version > embedding.version
						AND later.version <= @version
						AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
				)
				AND EXISTS (
					SELECT 1 FROM graph_versions AS graph
					WHERE graph.workspace = embedding.workspace AND graph.version = @version
				)
			ORDER BY node_id COLLATE "C", CASE source WHEN 'deterministic' THEN 0 ELSE 1 END, source COLLATE "C";
			""");
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", versionLong);
		cmd.Parameters.Add(CreateTextArrayParameter("nodeIds", nodeIdArray));

		var results = new List<CatalogEmbedding>(nodeIdArray.Length);
		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var nodeId = reader.GetString(0);
			var source = reader.GetString(1);
			var text = reader.GetString(2);
			var vectorBytes = reader.GetFieldValue<byte[]>(3);
			results.Add(new CatalogEmbedding
			{
				NodeId = nodeId,
				Source = source,
				Text = text,
				Vector = PostgresRowReader.DecodeVectorBytes(vectorBytes),
			});
		}

		return results;
	}

	public async ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogAsync(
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

		var tsQuery = BuildTsQuery(request.Text);
		if (tsQuery.Length == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"search catalog: search text is required");
		}

		var versionLong = (long)snapshot.Version;
		var sql = $$"""
			WITH raw_nodes AS (
				SELECT {{NodeColumnsSql}}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT {{NodeColumnsSql}}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			), visible_nodes AS (
				SELECT {{NodeColumnsSql}}
				FROM ranked_nodes
				WHERE rn = 1
			), query AS (
				SELECT to_tsquery('simple', @tsQuery) AS tsq
			)
			SELECT
				ts_rank_cd('{0.1, 0.125, 0.625, 1.0}'::float4[], catalog_search.search_vector, query.tsq)::double precision AS score,
				entry.node_id, entry.name, entry.input_fingerprint,
				entry.deterministic_synopsis, entry.copilot_synopsis, entry.ollama_synopsis, entry.claude_synopsis,
				visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name,
				visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column,
				visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
			FROM catalog_search
			CROSS JOIN query
			JOIN visible_nodes ON visible_nodes.node_id = catalog_search.node_id
			JOIN catalog_entries AS entry
				ON entry.workspace = catalog_search.workspace
				AND entry.version = catalog_search.version
				AND entry.node_id = catalog_search.node_id
			WHERE catalog_search.workspace = @workspace
				AND entry.version <= @version
				AND (entry.valid_to_version IS NULL OR entry.valid_to_version >= @version)
				AND NOT EXISTS (
					SELECT 1 FROM catalog_entries AS later
					WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
						AND later.version > entry.version AND later.version <= @version
						AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
				)
				AND catalog_search.search_vector @@ query.tsq
			ORDER BY score DESC, visible_nodes.qualified_name COLLATE "C", visible_nodes.node_id COLLATE "C"
			LIMIT @limit;
			""";

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(conn, null, sql);
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", versionLong);
		cmd.Parameters.AddWithValue("tsQuery", tsQuery);
		cmd.Parameters.AddWithValue("limit", request.Limit);

		var results = new List<CatalogMatch>();
		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var score = reader.GetDouble(0);
			var entry = ReadCatalogEntry(reader, 1);
			var node = PostgresRowReader.ReadNode(reader, 8);
			results.Add(new CatalogMatch(node, entry, score));
		}

		return results;
	}

	public async ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogVectorsAsync(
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
		var table = PostgresSchema.CatalogEmbeddingVectorTable(request.Vector.Count);

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		if (!_database.SupportsVectorSearch)
		{
			return await SearchCatalogVectorsFallbackAsync(conn, snapshot, request, cancellationToken).ConfigureAwait(false);
		}

		if (!await PostgresSchemaInitializer.TableExistsAsync(
			conn,
			null,
			_database.Schema,
			table,
			cancellationToken).ConfigureAwait(false))
		{
			return [];
		}

		var versionLong = (long)snapshot.Version;
		var queryLiteral = PostgresRowReader.FormatPgVectorLiteral(request.Vector);
		var candidateLimit = request.Limit > int.MaxValue / 4 ? int.MaxValue : request.Limit * 4;

		var sql = $"""
			WITH raw_nodes AS (
				SELECT {NodeColumnsSql}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT {NodeColumnsSql}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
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
				WHERE entry.workspace = @workspace
					AND entry.version <= @version
					AND (entry.valid_to_version IS NULL OR entry.valid_to_version >= @version)
					AND NOT EXISTS (
						SELECT 1 FROM catalog_entries AS later
						WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
							AND later.version > entry.version AND later.version <= @version
							AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
					)
			), visible_embeddings AS (
				SELECT embedding.*
				FROM catalog_embeddings AS embedding
				JOIN visible_entries AS entry ON entry.node_id = embedding.node_id
				WHERE embedding.workspace = entry.workspace
					AND embedding.dimensions = @dimensions
					AND embedding.version <= @version
					AND (embedding.valid_to_version IS NULL OR embedding.valid_to_version >= @version)
					AND NOT EXISTS (
						SELECT 1 FROM catalog_embeddings AS later
						WHERE later.workspace = embedding.workspace
							AND later.node_id = embedding.node_id
							AND later.source = embedding.source
							AND later.version > embedding.version
							AND later.version <= @version
							AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
					)
					AND embedding.text = CASE embedding.source
						WHEN 'deterministic' THEN entry.deterministic_synopsis
						WHEN 'copilot' THEN entry.copilot_synopsis
						WHEN 'ollama' THEN entry.ollama_synopsis
						WHEN 'claude' THEN entry.claude_synopsis
					END
			), vector_matches AS (
				SELECT v.embedding_id, (v.embedding <=> @queryVector::vector)::double precision AS distance
				FROM {table} AS v
				JOIN visible_embeddings AS embedding ON embedding.embedding_id = v.embedding_id
				WHERE (v.embedding <=> @queryVector::vector) <> 'NaN'::double precision
				ORDER BY distance ASC
				LIMIT @candidateLimit
			), ranked_nodes AS (
				SELECT embedding.node_id, MIN(vector_matches.distance) AS distance
				FROM vector_matches
				JOIN visible_embeddings AS embedding ON embedding.embedding_id = vector_matches.embedding_id
				GROUP BY embedding.node_id
				ORDER BY distance ASC, embedding.node_id COLLATE "C"
				LIMIT @limit
			)
			SELECT
				(1.0 - ranked_nodes.distance)::double precision,
				entry.node_id, entry.name, entry.input_fingerprint,
				entry.deterministic_synopsis, entry.copilot_synopsis, entry.ollama_synopsis, entry.claude_synopsis,
				visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name,
				visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column,
				visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
			FROM ranked_nodes
			JOIN visible_entries AS entry ON entry.node_id = ranked_nodes.node_id
			JOIN visible_nodes ON visible_nodes.node_id = entry.node_id
			ORDER BY ranked_nodes.distance ASC, visible_nodes.qualified_name COLLATE "C", visible_nodes.node_id COLLATE "C";
			""";

		await using var cmd = PostgresDatabase.CreateCommand(conn, null, sql);
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", versionLong);
		cmd.Parameters.AddWithValue("dimensions", request.Vector.Count);
		cmd.Parameters.AddWithValue("queryVector", queryLiteral);
		cmd.Parameters.AddWithValue("candidateLimit", candidateLimit);
		cmd.Parameters.AddWithValue("limit", request.Limit);

		var results = new List<CatalogMatch>();
		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var score = reader.GetDouble(0);
			var entry = ReadCatalogEntry(reader, 1);
			var node = PostgresRowReader.ReadNode(reader, 8);
			results.Add(new CatalogMatch(node, entry, score));
		}

		return results;
	}

	public async ValueTask<IReadOnlyList<CatalogSourceUnit>> ReadCatalogUnitsAsync(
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

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await VerifySnapshotExistsAsync(conn, null, snapshot, cancellationToken).ConfigureAwait(false);
		if (sourcePaths is { Count: 0 })
		{
			return [];
		}

		var versionLong = (long)snapshot.Version;
		var results = new List<CatalogSourceUnit>();

		if (sourcePaths is null)
		{
			await using var cmd = PostgresDatabase.CreateCommand(
				conn,
				null,
				"""
				SELECT source_path, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source
				FROM contribution_catalog_units
				WHERE workspace = @workspace
					AND valid_from_version <= @version
					AND (valid_to_version IS NULL OR valid_to_version >= @version)
				ORDER BY source_path COLLATE "C", node_id COLLATE "C";
				""");
			cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
			cmd.Parameters.AddWithValue("version", versionLong);

			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				results.Add(new CatalogSourceUnit(reader.GetString(0), PostgresRowReader.ReadCatalogUnit(reader, 1)));
			}

			return results;
		}

		var pathArray = ToStringArray(sourcePaths);
		await using var filteredCmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT source_path, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source
			FROM contribution_catalog_units
			WHERE workspace = @workspace
				AND valid_from_version <= @version
				AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", node_id COLLATE "C";
			""");
		filteredCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		filteredCmd.Parameters.AddWithValue("version", versionLong);
		filteredCmd.Parameters.Add(CreateTextArrayParameter("sourcePaths", pathArray));

		await using var filteredReader = await filteredCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await filteredReader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			results.Add(new CatalogSourceUnit(filteredReader.GetString(0), PostgresRowReader.ReadCatalogUnit(filteredReader, 1)));
		}

		return results;
	}

	public async ValueTask<bool> AreCatalogUnitsCoveredAsync(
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

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await VerifySnapshotExistsAsync(conn, null, snapshot, cancellationToken).ConfigureAwait(false);

		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT NOT EXISTS (
				SELECT 1
				FROM file_contributions AS contrib
				WHERE contrib.workspace = @workspace
					AND contrib.valid_from_version <= @version
					AND (contrib.valid_to_version IS NULL OR contrib.valid_to_version >= @version)
					AND NOT EXISTS (
						SELECT 1
						FROM contribution_catalog_unit_coverage AS coverage
						WHERE coverage.workspace = contrib.workspace
							AND coverage.source_path = contrib.source_path
							AND coverage.valid_from_version <= @version
							AND (coverage.valid_to_version IS NULL OR coverage.valid_to_version >= @version)
					)
			);
			""");
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", (long)snapshot.Version);

		return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
	}

	private static async Task<List<CatalogMatch>> SearchCatalogVectorsFallbackAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		CatalogVectorSearchRequest request,
		CancellationToken cancellationToken)
	{
		var versionLong = (long)snapshot.Version;
		var sql = $"""
			WITH raw_nodes AS (
				SELECT {NodeColumnsSql}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT {NodeColumnsSql}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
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
				WHERE entry.workspace = @workspace
					AND entry.version <= @version
					AND (entry.valid_to_version IS NULL OR entry.valid_to_version >= @version)
					AND NOT EXISTS (
						SELECT 1 FROM catalog_entries AS later
						WHERE later.workspace = entry.workspace AND later.node_id = entry.node_id
							AND later.version > entry.version AND later.version <= @version
							AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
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
				AND embedding.dimensions = @dimensions
				AND embedding.version <= @version
				AND (embedding.valid_to_version IS NULL OR embedding.valid_to_version >= @version)
				AND NOT EXISTS (
					SELECT 1 FROM catalog_embeddings AS later
					WHERE later.workspace = embedding.workspace
						AND later.node_id = embedding.node_id
						AND later.source = embedding.source
						AND later.version > embedding.version
						AND later.version <= @version
						AND (later.valid_to_version IS NULL OR later.valid_to_version >= @version)
				)
				AND embedding.text = CASE embedding.source
					WHEN 'deterministic' THEN entry.deterministic_synopsis
					WHEN 'copilot' THEN entry.copilot_synopsis
					WHEN 'ollama' THEN entry.ollama_synopsis
					WHEN 'claude' THEN entry.claude_synopsis
				END;
			""";

		var bestByNode = new Dictionary<string, CatalogMatch>(StringComparer.Ordinal);
		await using var cmd = PostgresDatabase.CreateCommand(conn, null, sql);
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", versionLong);
		cmd.Parameters.AddWithValue("dimensions", request.Vector.Count);

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var storedVector = PostgresRowReader.DecodeVectorBytes(reader.GetFieldValue<byte[]>(0));
			if (!CatalogRanker.TryComputeCosineSimilarity(request.Vector, storedVector, out var score))
			{
				continue;
			}

			var entry = ReadCatalogEntry(reader, 1);
			var node = PostgresRowReader.ReadNode(reader, 8);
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

	private static async Task<CatalogEntry?> ReadPriorCatalogEntryAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string workspace,
		string nodeId,
		long versionLong,
		CancellationToken ct)
	{
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			"""
			SELECT node_id, name, input_fingerprint, deterministic_synopsis, copilot_synopsis, ollama_synopsis, claude_synopsis
			FROM catalog_entries
			WHERE workspace = @workspace AND node_id = @nodeId AND version <= @version
				AND (valid_to_version IS NULL OR valid_to_version >= @version)
			ORDER BY version DESC
			LIMIT 1;
			""");
		cmd.Parameters.AddWithValue("workspace", workspace);
		cmd.Parameters.AddWithValue("nodeId", nodeId);
		cmd.Parameters.AddWithValue("version", versionLong);

		await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
		return await reader.ReadAsync(ct).ConfigureAwait(false)
			? ReadCatalogEntry(reader, 0)
			: null;
	}

	private static async Task<(string UnitInput, long? ValidTo)> ReadCatalogRecordValidityAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		Snapshot snapshot,
		string nodeId,
		CancellationToken ct)
	{
		var versionLong = (long)snapshot.Version;
		var unitInput = string.Empty;

		await using (var unitCmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			$"""
			SELECT {CatalogUnitInputSql}
			FROM contribution_catalog_units AS unit
			WHERE workspace = @workspace AND node_id = @nodeId
				AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
			LIMIT 1;
			"""))
		{
			unitCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
			unitCmd.Parameters.AddWithValue("nodeId", nodeId);
			unitCmd.Parameters.AddWithValue("version", versionLong);
			if (await unitCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is string text)
			{
				unitInput = text;
			}
		}

		long? validTo = null;
		await using (var boundaryCmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			$"""
			SELECT MIN(boundary) - 1 FROM (
				SELECT future.version AS boundary
				FROM graph_versions AS future
				WHERE future.workspace = @workspace AND future.version > @version
					AND NOT EXISTS (
						SELECT 1 FROM contribution_catalog_units AS unit
						WHERE unit.workspace = future.workspace AND unit.node_id = @nodeId
							AND unit.valid_from_version <= future.version
							AND (unit.valid_to_version IS NULL OR unit.valid_to_version >= future.version)
							AND (@unitInput = '' OR {CatalogUnitInputSql} = @unitInput)
					)
					AND NOT (@unitInput = '' AND (
						EXISTS (
							SELECT 1 FROM contribution_nodes AS node
							WHERE node.workspace = future.workspace AND node.node_id = @nodeId
								AND node.valid_from_version <= future.version
								AND (node.valid_to_version IS NULL OR node.valid_to_version >= future.version)
						)
						OR EXISTS (
							SELECT 1 FROM workspace_nodes AS node
							WHERE node.workspace = future.workspace AND node.node_id = @nodeId AND node.version = future.version
						)
					))
				UNION ALL
				SELECT version AS boundary FROM catalog_entries
				WHERE workspace = @workspace AND node_id = @nodeId AND version > @version
			) AS boundaries;
			"""))
		{
			boundaryCmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
			boundaryCmd.Parameters.AddWithValue("version", versionLong);
			boundaryCmd.Parameters.AddWithValue("nodeId", nodeId);
			boundaryCmd.Parameters.AddWithValue("unitInput", unitInput);
			var scalar = await boundaryCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
			if (scalar is not null and not DBNull)
			{
				validTo = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
			}
		}

		return (unitInput, validTo);
	}

	private static async Task<bool> IsSameAsPriorEmbeddingAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string workspace,
		string nodeId,
		string source,
		long versionLong,
		string text,
		byte[] serializedVector,
		CancellationToken ct)
	{
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			"""
			SELECT text, vector
			FROM catalog_embeddings
			WHERE workspace = @workspace AND node_id = @nodeId AND source = @source AND version <= @version
				AND (valid_to_version IS NULL OR valid_to_version >= @version)
			ORDER BY version DESC
			LIMIT 1;
			""");
		cmd.Parameters.AddWithValue("workspace", workspace);
		cmd.Parameters.AddWithValue("nodeId", nodeId);
		cmd.Parameters.AddWithValue("source", source);
		cmd.Parameters.AddWithValue("version", versionLong);

		await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
		if (!await reader.ReadAsync(ct).ConfigureAwait(false))
		{
			return false;
		}

		var priorText = reader.GetString(0);
		var priorVector = reader.GetFieldValue<byte[]>(1);
		return string.Equals(priorText, text, StringComparison.Ordinal) &&
			priorVector.AsSpan().SequenceEqual(serializedVector);
	}

	private static async Task<long?> ReadEmbeddingValidityBoundaryAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string workspace,
		string nodeId,
		string source,
		long versionLong,
		CancellationToken ct)
	{
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			"""
			SELECT MIN(boundary) - 1 FROM (
				SELECT version AS boundary
				FROM catalog_embeddings
				WHERE workspace = @workspace AND node_id = @nodeId AND source = @source AND version > @version
				UNION ALL
				SELECT future.version AS boundary
				FROM graph_versions AS future
				WHERE future.workspace = @workspace AND future.version > @version
					AND NOT EXISTS (
						SELECT 1 FROM contribution_nodes AS node
						WHERE node.workspace = future.workspace AND node.node_id = @nodeId
							AND node.valid_from_version <= future.version
							AND (node.valid_to_version IS NULL OR node.valid_to_version >= future.version)
					)
					AND NOT EXISTS (
						SELECT 1 FROM workspace_nodes AS node
						WHERE node.workspace = future.workspace AND node.node_id = @nodeId AND node.version = future.version
					)
			) AS boundaries;
			""");
		cmd.Parameters.AddWithValue("workspace", workspace);
		cmd.Parameters.AddWithValue("nodeId", nodeId);
		cmd.Parameters.AddWithValue("source", source);
		cmd.Parameters.AddWithValue("version", versionLong);

		var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
		return scalar is not null and not DBNull
			? Convert.ToInt64(scalar, CultureInfo.InvariantCulture)
			: null;
	}

	private static async Task VerifySnapshotExistsAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction? tx,
		Snapshot snapshot,
		CancellationToken ct)
	{
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			"SELECT 1 FROM graph_versions WHERE workspace = @workspace AND version = @version LIMIT 1;");
		cmd.Parameters.AddWithValue("workspace", snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", (long)snapshot.Version);
		if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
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
		_ = PostgresSchema.CatalogEmbeddingVectorTable(embedding.Vector.Count);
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

	private static string BuildTsQuery(string text)
	{
		var terms = LexicalTokenizer.ExtractTerms(text);
		if (terms.Count == 0)
		{
			return string.Empty;
		}

		var builder = new StringBuilder(terms.Count * 12);
		for (var i = 0; i < terms.Count; i++)
		{
			if (i > 0)
			{
				builder.Append(" | ");
			}
			builder.Append(terms[i]);
			builder.Append(":*");
		}
		return builder.ToString();
	}

	private static string BuildSearchText(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return string.Empty;
		}

		var tokens = LexicalTokenizer.BuildIdentifierTokens(raw);
		if (tokens.Length == 0 || string.Equals(raw, tokens, StringComparison.OrdinalIgnoreCase))
		{
			return raw;
		}

		return string.Concat(raw, " ", tokens);
	}

	private static string BuildCombinedSearchText(string first, string second, string third)
	{
		var a = BuildSearchText(first);
		var b = BuildSearchText(second);
		var c = BuildSearchText(third);

		if (a.Length == 0 && b.Length == 0 && c.Length == 0)
		{
			return string.Empty;
		}

		var builder = new StringBuilder(a.Length + b.Length + c.Length + 2);
		AppendSearchSegment(builder, a);
		AppendSearchSegment(builder, b);
		AppendSearchSegment(builder, c);
		return builder.ToString();
	}

	private static void AppendSearchSegment(StringBuilder builder, string segment)
	{
		if (segment.Length == 0)
		{
			return;
		}

		if (builder.Length > 0)
		{
			builder.Append(' ');
		}

		builder.Append(segment);
	}

	private static CatalogEntry ReadCatalogEntry(NpgsqlDataReader reader, int offset) =>
		new()
		{
			NodeId = reader.GetString(offset),
			Name = reader.GetString(offset + 1),
			InputFingerprint = reader.GetString(offset + 2),
			DeterministicSynopsis = reader.GetString(offset + 3),
			CopilotSynopsis = reader.GetString(offset + 4),
			OllamaSynopsis = reader.GetString(offset + 5),
			ClaudeSynopsis = reader.GetString(offset + 6),
		};

	private static bool EntryEquals(CatalogEntry left, CatalogEntry right) =>
		string.Equals(left.NodeId, right.NodeId, StringComparison.Ordinal) &&
		string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
		string.Equals(left.InputFingerprint, right.InputFingerprint ?? string.Empty, StringComparison.Ordinal) &&
		string.Equals(left.DeterministicSynopsis, right.DeterministicSynopsis, StringComparison.Ordinal) &&
		string.Equals(left.CopilotSynopsis, right.CopilotSynopsis ?? string.Empty, StringComparison.Ordinal) &&
		string.Equals(left.OllamaSynopsis, right.OllamaSynopsis ?? string.Empty, StringComparison.Ordinal) &&
		string.Equals(left.ClaudeSynopsis, right.ClaudeSynopsis ?? string.Empty, StringComparison.Ordinal);

	private static string[] ToStringArray(IReadOnlyList<string> values)
	{
		if (values is string[] array)
		{
			return array;
		}

		var copy = new string[values.Count];
		for (var i = 0; i < values.Count; i++)
		{
			copy[i] = values[i];
		}

		return copy;
	}

	private static NpgsqlParameter CreateTextArrayParameter(string name, string[] values) =>
		new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values };

	private static NpgsqlParameter CreateNullableInt64Parameter(string name, long? value) =>
		new(name, NpgsqlDbType.Bigint) { Value = value.HasValue ? value.Value : DBNull.Value };

	private static PostgresDatabase ValidateGraphStore(PostgresGraphStore graphStore)
	{
		ArgumentNullException.ThrowIfNull(graphStore);
		return graphStore.Database;
	}
}
