using System.Data;
using Microsoft.Data.Sqlite;

namespace Arcmantle.ThemeStudio;

/// <summary>SQLite schema definition and idempotent initializer for <see cref="SqliteThemeStore"/>.</summary>
public static class SqliteThemeSchema
{
	internal const string BusyTimeoutPragmaSql = "PRAGMA busy_timeout = 5000;";

	/// <summary>SQL DDL statements that create the Theme Studio SQLite tables and indexes if they do not already exist.</summary>
	public const string CreateSchemaSql = """
		CREATE TABLE IF NOT EXISTS theme_studio_themes (
			id TEXT PRIMARY KEY,
			owner_id TEXT NOT NULL,
			name TEXT NOT NULL,
			slug TEXT NOT NULL,
			base_mode TEXT NOT NULL DEFAULT 'dark',
			is_system INTEGER NOT NULL DEFAULT 0,
			is_active INTEGER NOT NULL DEFAULT 0,
			tokens_json TEXT NOT NULL DEFAULT '{}',
			background_mode TEXT NOT NULL DEFAULT 'none',
			background_image_id TEXT,
			canvas_script_id TEXT,
			canvas_script_params_json TEXT NOT NULL DEFAULT '{}',
			background_opacity REAL NOT NULL DEFAULT 0.85,
			background_blur_px INTEGER NOT NULL DEFAULT 0,
			surface_opacity REAL NOT NULL DEFAULT 0.88,
			surface_blur_px INTEGER NOT NULL DEFAULT 14,
			created_at TEXT NOT NULL,
			updated_at TEXT NOT NULL,
			UNIQUE (owner_id, slug)
		);
		CREATE INDEX IF NOT EXISTS ix_theme_studio_themes_owner_active
			ON theme_studio_themes (owner_id, is_active DESC, created_at ASC);

		CREATE TABLE IF NOT EXISTS theme_studio_backgrounds (
			id TEXT PRIMARY KEY,
			owner_id TEXT NOT NULL,
			file_name TEXT NOT NULL,
			stored_file_name TEXT NOT NULL,
			content_type TEXT NOT NULL,
			size_bytes INTEGER NOT NULL CHECK (size_bytes > 0 AND size_bytes <= 5242880),
			data BLOB NOT NULL CHECK (length(data) > 0 AND length(data) <= 5242880),
			created_at TEXT NOT NULL
		);
		CREATE INDEX IF NOT EXISTS ix_theme_studio_backgrounds_owner_created
			ON theme_studio_backgrounds (owner_id, created_at DESC);

		CREATE TABLE IF NOT EXISTS theme_studio_canvas_scripts (
			id TEXT PRIMARY KEY,
			owner_id TEXT NOT NULL,
			name TEXT NOT NULL,
			slug TEXT NOT NULL,
			description TEXT NOT NULL DEFAULT '',
			source_ts TEXT NOT NULL,
			is_system INTEGER NOT NULL DEFAULT 0,
			created_at TEXT NOT NULL,
			updated_at TEXT NOT NULL,
			UNIQUE (owner_id, slug)
		);
		CREATE INDEX IF NOT EXISTS ix_theme_studio_canvas_scripts_owner
			ON theme_studio_canvas_scripts (owner_id, is_system DESC, name ASC);
		""";

	/// <summary>Creates the Theme Studio SQLite tables and indexes idempotently using a new connection.</summary>
	public static async Task EnsureSchemaAsync(string connectionString, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
		await using var connection = new SqliteConnection(connectionString);
		await connection.OpenAsync(cancellationToken);
		await EnsureSchemaAsync(connection, cancellationToken);
	}

	/// <summary>Creates the Theme Studio SQLite tables and indexes idempotently under an immediate transaction.</summary>
	public static async Task EnsureSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(connection);
		if (connection.State != ConnectionState.Open)
		{
			await connection.OpenAsync(cancellationToken);
		}

		await ConfigureConnectionAsync(connection, cancellationToken);

		await using var transaction = connection.BeginTransaction(deferred: false);
		await using (var command = new SqliteCommand(CreateSchemaSql, connection, transaction))
		{
			await command.ExecuteNonQueryAsync(cancellationToken);
		}

		await AddColumnIfMissingAsync(connection, transaction, "background_image_fit", "TEXT NOT NULL DEFAULT 'cover'", cancellationToken);
		await AddColumnIfMissingAsync(connection, transaction, "background_image_crop_json", "TEXT", cancellationToken);

		await transaction.CommitAsync(cancellationToken);
	}

	// SQLite has no ADD COLUMN IF NOT EXISTS.
	private static async Task AddColumnIfMissingAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		string column,
		string definition,
		CancellationToken cancellationToken)
	{
		await using (var check = new SqliteCommand(
			"SELECT 1 FROM pragma_table_info('theme_studio_themes') WHERE name = @name",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue("@name", column);
			if (await check.ExecuteScalarAsync(cancellationToken) is not null)
			{
				return;
			}
		}

		await using var alter = new SqliteCommand(
			$"ALTER TABLE theme_studio_themes ADD COLUMN {column} {definition}",
			connection,
			transaction);
		await alter.ExecuteNonQueryAsync(cancellationToken);
	}

	internal static async Task ConfigureConnectionAsync(SqliteConnection connection, CancellationToken cancellationToken)
	{
		await using var pragma = new SqliteCommand(BusyTimeoutPragmaSql, connection);
		await pragma.ExecuteNonQueryAsync(cancellationToken);
	}
}
