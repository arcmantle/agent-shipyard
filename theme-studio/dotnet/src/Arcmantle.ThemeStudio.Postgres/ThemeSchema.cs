using Npgsql;

namespace Arcmantle.ThemeStudio;

/// <summary>PostgreSQL schema definition and idempotent initializer for <see cref="PostgresThemeStore"/>.</summary>
public static class ThemeSchema
{
	/// <summary>SQL DDL statements that create the Theme Studio tables and indexes if they do not already exist.</summary>
	public const string CreateSchemaSql = """
		CREATE TABLE IF NOT EXISTS theme_studio_themes (
			id uuid PRIMARY KEY,
			owner_id text NOT NULL,
			name text NOT NULL,
			slug text NOT NULL,
			base_mode text NOT NULL DEFAULT 'dark',
			is_system boolean NOT NULL DEFAULT false,
			is_active boolean NOT NULL DEFAULT false,
			tokens_json jsonb NOT NULL DEFAULT '{}'::jsonb,
			background_mode text NOT NULL DEFAULT 'none',
			background_image_id uuid,
			canvas_script_id uuid,
			canvas_script_params_json jsonb NOT NULL DEFAULT '{}'::jsonb,
			background_opacity double precision NOT NULL DEFAULT 0.85,
			background_blur_px integer NOT NULL DEFAULT 0,
			surface_opacity double precision NOT NULL DEFAULT 0.88,
			surface_blur_px integer NOT NULL DEFAULT 14,
			created_at timestamptz NOT NULL,
			updated_at timestamptz NOT NULL,
			UNIQUE (owner_id, slug)
		);
		CREATE INDEX IF NOT EXISTS ix_theme_studio_themes_owner_active
			ON theme_studio_themes (owner_id, is_active DESC, created_at ASC);

		CREATE TABLE IF NOT EXISTS theme_studio_backgrounds (
			id uuid PRIMARY KEY,
			owner_id text NOT NULL,
			file_name text NOT NULL,
			stored_file_name text NOT NULL,
			content_type text NOT NULL,
			size_bytes bigint NOT NULL CHECK (size_bytes > 0 AND size_bytes <= 5242880),
			data bytea NOT NULL CHECK (octet_length(data) > 0 AND octet_length(data) <= 5242880),
			created_at timestamptz NOT NULL
		);
		CREATE INDEX IF NOT EXISTS ix_theme_studio_backgrounds_owner_created
			ON theme_studio_backgrounds (owner_id, created_at DESC);

		CREATE TABLE IF NOT EXISTS theme_studio_canvas_scripts (
			id uuid PRIMARY KEY,
			owner_id text NOT NULL,
			name text NOT NULL,
			slug text NOT NULL,
			description text NOT NULL DEFAULT '',
			source_ts text NOT NULL,
			is_system boolean NOT NULL DEFAULT false,
			created_at timestamptz NOT NULL,
			updated_at timestamptz NOT NULL,
			UNIQUE (owner_id, slug)
		);
		CREATE INDEX IF NOT EXISTS ix_theme_studio_canvas_scripts_owner
			ON theme_studio_canvas_scripts (owner_id, is_system DESC, name ASC);
		""";

	/// <summary>
	/// Adds the background image fit and crop columns to tables created by <see cref="CreateSchemaSql"/>. Idempotent.
	/// Kept separate so that hosts with their own migration ledger can apply it as a new step.
	/// </summary>
	public const string ImageLayoutSchemaSql = """
		ALTER TABLE theme_studio_themes
			ADD COLUMN IF NOT EXISTS background_image_fit text NOT NULL DEFAULT 'cover',
			ADD COLUMN IF NOT EXISTS background_image_crop_json jsonb;
		""";

	/// <summary>Creates the Theme Studio PostgreSQL tables and indexes idempotently under an advisory transaction lock.</summary>
	public static async Task EnsureSchemaAsync(NpgsqlDataSource source, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(source);
		await using var connection = await source.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		await using (var advisoryLock = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(hashtext('theme_studio_schema'), hashtext(current_schema()))",
			connection,
			transaction))
		{
			await advisoryLock.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var command = new NpgsqlCommand(CreateSchemaSql + "\n" + ImageLayoutSchemaSql, connection, transaction))
		{
			await command.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
	}
}
