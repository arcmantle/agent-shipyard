using System.Globalization;
using AgentWayfinder.Core.Storage;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

internal static class SqliteSchema
{
	internal const int CurrentSchemaVersion = 27;
	internal const int RetainedGraphVersions = 25;
	internal const int PageCacheKiB = 262_144;
	internal const int BusyTimeoutMs = 5_000;

	internal static readonly string[] ContributionTables =
	[
		"file_contributions",
		"contribution_extensions",
		"contribution_nodes",
		"contribution_edges",
		"contribution_catalog_units",
		"contribution_catalog_unit_coverage",
		"contribution_dependencies",
		"contribution_exported_surfaces",
		"contribution_diagnostics",
		"contribution_unresolved_references",
		"contribution_module_bindings",
		"contribution_symbol_references",
	];

	internal static readonly string[] ReportedSqliteWriteTables =
	[
		"file_contributions",
		"contribution_nodes",
		"contribution_edges",
		"contribution_extensions",
		"contribution_dependencies",
		"contribution_exported_surfaces",
		"contribution_diagnostics",
		"contribution_unresolved_references",
		"contribution_module_bindings",
		"contribution_symbol_references",
		"workspace_nodes",
		"workspace_edges",
	];

	private const string CreateTablesSql = """
		CREATE TABLE IF NOT EXISTS workspaces (
			workspace TEXT PRIMARY KEY,
			created_at TEXT NOT NULL
		);
		CREATE TABLE IF NOT EXISTS graph_versions (
			workspace TEXT NOT NULL,
			version INTEGER NOT NULL,
			published_at TEXT NOT NULL,
			PRIMARY KEY (workspace, version)
		);
		CREATE TABLE IF NOT EXISTS lexical_state (
			workspace TEXT PRIMARY KEY,
			indexed_version INTEGER NOT NULL
		);
		CREATE TABLE IF NOT EXISTS file_contributions (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			project_id TEXT NOT NULL,
			extractor_name TEXT NOT NULL,
			extractor_version TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version)
		);

		CREATE TABLE IF NOT EXISTS contribution_extensions (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			extension TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, extension)
		);
		CREATE TABLE IF NOT EXISTS contribution_nodes (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			node_id TEXT NOT NULL,
			kind TEXT NOT NULL,
			label TEXT NOT NULL,
			qualified_name TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, node_id)
		);

		CREATE TABLE IF NOT EXISTS contribution_edges (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			source_id TEXT NOT NULL,
			target_id TEXT NOT NULL,
			relation TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target_id, relation)
		);

		CREATE TABLE IF NOT EXISTS contribution_catalog_units (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			node_id TEXT NOT NULL,
			name TEXT NOT NULL,
			kind TEXT NOT NULL,
			owner TEXT NOT NULL,
			signature TEXT NOT NULL,
			comments TEXT NOT NULL,
			identifier_tokens TEXT NOT NULL,
			declaration_source TEXT NOT NULL DEFAULT '',
			PRIMARY KEY (workspace, source_path, valid_from_version, node_id)
		);
		CREATE INDEX IF NOT EXISTS contribution_catalog_units_node
			ON contribution_catalog_units (workspace, node_id, valid_from_version, valid_to_version);

		CREATE TABLE IF NOT EXISTS contribution_catalog_unit_coverage (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			PRIMARY KEY (workspace, source_path, valid_from_version)
		);

		CREATE TABLE IF NOT EXISTS contribution_dependencies (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			target_path TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, target_path)
		);
		CREATE INDEX IF NOT EXISTS contribution_dependencies_visible
			ON contribution_dependencies (workspace, target_path, valid_from_version, valid_to_version);

		CREATE TABLE IF NOT EXISTS contribution_exported_surfaces (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			node_id TEXT NOT NULL,
			name TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, node_id, name)
		);
		CREATE TABLE IF NOT EXISTS contribution_diagnostics (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			severity TEXT NOT NULL,
			message TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, severity, message)
		);
		CREATE TABLE IF NOT EXISTS contribution_unresolved_references (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			source_id TEXT NOT NULL,
			target TEXT NOT NULL,
			kind TEXT NOT NULL,
			ambiguous INTEGER NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target, kind)
		);
		CREATE TABLE IF NOT EXISTS contribution_module_bindings (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			source_id TEXT NOT NULL,
			target TEXT NOT NULL,
			kind TEXT NOT NULL,
			imported_name TEXT NOT NULL,
			exported_name TEXT NOT NULL,
			local_name TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target, kind, imported_name, exported_name, local_name)
		);
		CREATE TABLE IF NOT EXISTS contribution_symbol_references (
			workspace TEXT NOT NULL,
			source_path TEXT NOT NULL,
			valid_from_version INTEGER NOT NULL,
			valid_to_version INTEGER,
			source_id TEXT NOT NULL,
			target TEXT NOT NULL,
			receiver_type TEXT NOT NULL DEFAULT '',
			relation TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL,
			PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target, relation)
		);
		CREATE TABLE IF NOT EXISTS workspace_nodes (
			workspace TEXT NOT NULL,
			version INTEGER NOT NULL,
			node_id TEXT NOT NULL,
			kind TEXT NOT NULL,
			label TEXT NOT NULL,
			qualified_name TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL,
			PRIMARY KEY (workspace, version, node_id)
		);
		CREATE TABLE IF NOT EXISTS workspace_edges (
			workspace TEXT NOT NULL,
			version INTEGER NOT NULL,
			source_id TEXT NOT NULL,
			target_id TEXT NOT NULL,
			relation TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL,
			resolved_fact_owner TEXT NOT NULL,
			PRIMARY KEY (workspace, version, source_id, target_id, relation)
		);

		CREATE VIRTUAL TABLE IF NOT EXISTS node_search USING fts5(
			label,
			qualified_name,
			span_path,
			kind,
			identifier_tokens,
			content = '',
			contentless_delete = 1,
			tokenize = 'unicode61 remove_diacritics 2'
		);

		CREATE TABLE IF NOT EXISTS catalog_entries (
			workspace TEXT NOT NULL,
			version INTEGER NOT NULL,
			valid_to_version INTEGER,
			unit_input TEXT NOT NULL DEFAULT '',
			node_id TEXT NOT NULL,
			name TEXT NOT NULL,
			input_fingerprint TEXT NOT NULL,
			deterministic_synopsis TEXT NOT NULL,
			copilot_synopsis TEXT NOT NULL,
			ollama_synopsis TEXT NOT NULL,
			claude_synopsis TEXT NOT NULL,
			PRIMARY KEY (workspace, version, node_id)
		);
		CREATE INDEX IF NOT EXISTS catalog_entries_visible
			ON catalog_entries (workspace, node_id, version, valid_to_version);

		CREATE VIRTUAL TABLE IF NOT EXISTS catalog_search USING fts5(
			workspace UNINDEXED,
			version UNINDEXED,
			node_id UNINDEXED,
			name,
			deterministic_synopsis,
			copilot_synopsis,
			ollama_synopsis,
			claude_synopsis,
			tokenize = 'unicode61 remove_diacritics 2'
		);

		CREATE TABLE IF NOT EXISTS catalog_embeddings (
			embedding_id INTEGER PRIMARY KEY,
			workspace TEXT NOT NULL,
			version INTEGER NOT NULL,
			valid_to_version INTEGER,
			node_id TEXT NOT NULL,
			source TEXT NOT NULL,
			text TEXT NOT NULL,
			dimensions INTEGER NOT NULL,
			vector BLOB NOT NULL,
			UNIQUE (workspace, version, node_id, source)
		);
		CREATE INDEX IF NOT EXISTS catalog_embeddings_visible
			ON catalog_embeddings (workspace, node_id, source, version, valid_to_version);

		CREATE TABLE IF NOT EXISTS catalog_tasks (
			workspace TEXT PRIMARY KEY,
			graph_version INTEGER NOT NULL,
			state TEXT NOT NULL,
			process_id INTEGER NOT NULL DEFAULT 0,
			started_at TEXT NOT NULL,
			finished_at TEXT,
			completed_units INTEGER NOT NULL,
			total_units INTEGER NOT NULL,
			stage TEXT NOT NULL DEFAULT '',
			changed_paths TEXT NOT NULL,
			failure TEXT NOT NULL
		);

		CREATE TABLE IF NOT EXISTS copilot_planner_metrics (
			metric_id INTEGER PRIMARY KEY,
			recorded_at TEXT NOT NULL,
			day TEXT NOT NULL,
			model TEXT NOT NULL,
			max_ai_credits INTEGER NOT NULL,
			outcome TEXT NOT NULL,
			duration_ns INTEGER NOT NULL,
			prompt_bytes INTEGER NOT NULL,
			response_bytes INTEGER NOT NULL,
			output_tokens INTEGER,
			output_tokens_availability TEXT NOT NULL,
			output_tokens_estimate_method TEXT NOT NULL,
			session_total_nano_aiu INTEGER,
			session_total_nano_aiu_availability TEXT NOT NULL,
			session_total_nano_aiu_estimate_method TEXT NOT NULL,
			actual_model TEXT NOT NULL DEFAULT '',
			input_tokens INTEGER,
			cache_read_tokens INTEGER,
			cache_write_tokens INTEGER,
			reasoning_tokens INTEGER,
			premium_request_credits INTEGER,
			user_requests INTEGER,
			api_duration_ms INTEGER
		);
		CREATE INDEX IF NOT EXISTS copilot_planner_metrics_daily
			ON copilot_planner_metrics (day, model, max_ai_credits);

		CREATE TABLE IF NOT EXISTS claude_planner_metrics (
			metric_id INTEGER PRIMARY KEY,
			recorded_at TEXT NOT NULL,
			day TEXT NOT NULL,
			model TEXT NOT NULL,
			actual_model TEXT NOT NULL,
			fallback_model TEXT NOT NULL,
			max_budget_usd REAL NOT NULL,
			effort TEXT NOT NULL,
			outcome TEXT NOT NULL,
			duration_ns INTEGER NOT NULL,
			prompt_bytes INTEGER NOT NULL,
			response_bytes INTEGER NOT NULL,
			input_tokens INTEGER,
			input_tokens_availability TEXT NOT NULL,
			output_tokens INTEGER,
			output_tokens_availability TEXT NOT NULL,
			api_duration_ms INTEGER,
			api_duration_ms_availability TEXT NOT NULL,
			cost_usd REAL,
			cost_usd_availability TEXT NOT NULL
		);
		CREATE INDEX IF NOT EXISTS claude_planner_metrics_daily
			ON claude_planner_metrics (day, model, effort);

		CREATE TABLE IF NOT EXISTS spending_reservations (
			reservation_id INTEGER PRIMARY KEY,
			recorded_at TEXT NOT NULL,
			provider TEXT NOT NULL,
			unit TEXT NOT NULL,
			amount REAL NOT NULL
		);
		CREATE INDEX IF NOT EXISTS spending_reservations_usage
			ON spending_reservations (provider, unit, recorded_at);
		""";

	internal const int MaxVectorDimensions = 8_192;

	internal static string CatalogEmbeddingVectorTable(int dimensions)
	{
		if (dimensions <= 0 || dimensions > MaxVectorDimensions)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"vector dimensions must be between 1 and {MaxVectorDimensions}");
		}
		return string.Create(CultureInfo.InvariantCulture, $"catalog_embedding_vectors_{dimensions}");
	}

	internal static void EnsureCatalogEmbeddingVectorTable(sqlite3 db, int dimensions)
	{
		var table = CatalogEmbeddingVectorTable(dimensions);
		SqliteNative.Exec(
			db,
			string.Create(
				CultureInfo.InvariantCulture,
				$"CREATE VIRTUAL TABLE IF NOT EXISTS {table} USING vec0(embedding float[{dimensions}] distance_metric=cosine);"));
	}

	internal static bool TableExists(sqlite3 db, string tableName)
	{
		using var stmt = SqliteNative.Prepare(db, "SELECT 1 FROM sqlite_master WHERE name = ?1 LIMIT 1;");
		SqliteNative.BindText(db, stmt, 1, tableName);
		return SqliteNative.StepRow(db, stmt);
	}

	internal static void ApplyPragmas(sqlite3 db, bool configureAutoVacuum, int cacheSizeKiB = PageCacheKiB)
	{
		if (configureAutoVacuum)
		{
			SqliteNative.Exec(db, "PRAGMA auto_vacuum = INCREMENTAL;");
		}
		SqliteNative.Exec(db, "PRAGMA journal_mode = WAL;");
		SqliteNative.Exec(db, "PRAGMA foreign_keys = ON;");
		SqliteNative.Exec(db, "PRAGMA synchronous = NORMAL;");
		_ = raw.sqlite3_busy_timeout(db, BusyTimeoutMs);
		SqliteNative.Exec(db, string.Create(CultureInfo.InvariantCulture, $"PRAGMA cache_size = -{cacheSizeKiB};"));
	}

	internal static void Migrate(sqlite3 db, DateTimeOffset now)
	{
		SqliteNative.Exec(db, "BEGIN IMMEDIATE;");
		try
		{
			SqliteNative.Exec(db, """
				CREATE TABLE IF NOT EXISTS schema_migrations (
					version INTEGER PRIMARY KEY,
					applied_at TEXT NOT NULL
				);
				""");

			var version = (int)SqliteNative.QueryInt64(db, "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;");
			if (version == 0)
			{
				SqliteNative.Exec(db, CreateTablesSql);
				using var stmt = SqliteNative.Prepare(db, "INSERT INTO schema_migrations (version, applied_at) VALUES (?1, ?2);");
				SqliteNative.BindInt(db, stmt, 1, CurrentSchemaVersion);
				SqliteNative.BindText(db, stmt, 2, now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
				SqliteNative.StepDone(db, stmt);
			}
			else if (version != CurrentSchemaVersion)
			{
				throw new StorageException(
					StorageErrorCode.Unknown,
					$"SQLite schema mismatch: found version {version}, expected {CurrentSchemaVersion}");
			}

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

	internal static void EnsureDatabaseBudget(sqlite3 db, long maxDatabaseBytes)
	{
		var pageCount = SqliteNative.QueryInt64(db, "PRAGMA page_count;");
		var pageSize = SqliteNative.QueryInt64(db, "PRAGMA page_size;");
		if (pageSize > 0 && pageCount > maxDatabaseBytes / pageSize)
		{
			throw new StorageException(
				StorageErrorCode.DatabaseLimitExceeded,
				$"publish graph update: SQLite database exceeds {maxDatabaseBytes} byte budget ({pageCount * pageSize} bytes)");
		}
	}
}
