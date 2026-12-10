using System.Security.Cryptography;
using System.Text;
using AgentLogbook.Instructions;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Instructions;

/// <summary>
/// The instruction defaults of the releases. A release is installed once and never changes: a second install of the same version with
/// other text fails. The tables have no tenant, so one database serves every tenant with the same defaults.
/// </summary>
public static class InstructionDefaultsStore
{
	/// <summary>
	/// Installs a bundle. It does nothing when the version is installed with the same items.
	/// </summary>
	/// <param name="role">A role to switch to for the install, when the login role does not own the tables (the schema owner role of a deployment).</param>
	/// <exception cref="InstructionException">The bundle is not valid.</exception>
	/// <exception cref="InvalidOperationException">The version is installed with other items.</exception>
	public static async Task ImportAsync(NpgsqlDataSource dataSource, InstructionBundle bundle, string? role = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		var normalized = InstructionKeys.Normalize(bundle);
		var contentHash = InstructionBuilder.ItemsHash(normalized.Items);

		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		if (role is not null)
		{
			await connection.ExecuteAsync(new CommandDefinition("SELECT set_config('role', @role, true)", new { role }, transaction, cancellationToken: cancellationToken));
		}

		await connection.ExecuteAsync(new CommandDefinition("LOCK TABLE instruction_bundles IN EXCLUSIVE MODE", transaction: transaction, cancellationToken: cancellationToken));
		var existing = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
			"SELECT content_hash FROM instruction_bundles WHERE version = @version", new { version = normalized.Version }, transaction, cancellationToken: cancellationToken));
		if (existing is not null)
		{
			if (existing != contentHash)
			{
				throw new InvalidOperationException($"Instruction bundle is immutable: {normalized.Version}");
			}

			return;
		}

		await connection.ExecuteAsync(new CommandDefinition(
			"INSERT INTO instruction_bundles (version, content_hash) VALUES (@version, @contentHash)", new { version = normalized.Version, contentHash }, transaction, cancellationToken: cancellationToken));
		foreach (var item in normalized.Items)
		{
			await connection.ExecuteAsync(new CommandDefinition(
				"INSERT INTO instruction_defaults (version, item_key, kind, body, revision, content_hash) VALUES (@version, @key, @kind, @body, 1, @hash)",
				new { version = normalized.Version, key = item.Key, kind = item.Kind.ToWireName(), body = item.Body, hash = HashText(item.Body) },
				transaction, cancellationToken: cancellationToken));
		}

		await transaction.CommitAsync(cancellationToken);
	}

	/// <summary>
	/// Removes the development releases (<c>&lt;version&gt;-dev.&lt;sha256&gt;</c>) that no build uses any more. A development build adds one release for each
	/// changed instruction text, so a persistent database would keep them all. A release that an override or a history row of any owner still names as
	/// its default stays, and no other release is touched: a release row never changes and is never removed here.
	/// </summary>
	/// <param name="keepVersion">The development release of the running build. It stays.</param>
	/// <returns>The number of removed releases. It is 0 when the login cannot read the owner rows of all tenants (row-level security) or cannot delete: the clean-up then does nothing.</returns>
	public static async Task<int> RemoveUnusedDevelopmentReleasesAsync(NpgsqlDataSource dataSource, string keepVersion, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		try
		{
			await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
			await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
			// The first query on the forced-RLS owner tables then fails with "insufficient privilege" when the login cannot bypass row-level security: it could miss the overrides of another tenant.
			await connection.ExecuteAsync(new CommandDefinition("SET LOCAL row_security = off", transaction: transaction, cancellationToken: cancellationToken));
			await connection.ExecuteAsync(new CommandDefinition("LOCK TABLE instruction_bundles IN EXCLUSIVE MODE", transaction: transaction, cancellationToken: cancellationToken));
			var removed = await connection.QuerySingleAsync<int>(new CommandDefinition(
				"""
				WITH stale AS (
					SELECT version FROM instruction_bundles
					WHERE version ~ '-dev\.[0-9a-f]{64}$' AND version <> @keepVersion
						AND NOT EXISTS (SELECT 1 FROM instruction_overrides WHERE default_version = instruction_bundles.version)
						AND NOT EXISTS (SELECT 1 FROM instruction_history WHERE default_version = instruction_bundles.version)
				),
				defaults AS (DELETE FROM instruction_defaults WHERE version IN (SELECT version FROM stale)),
				bundles AS (DELETE FROM instruction_bundles WHERE version IN (SELECT version FROM stale) RETURNING version)
				SELECT count(*)::int FROM bundles
				""",
				new { keepVersion }, transaction, cancellationToken: cancellationToken));
			await transaction.CommitAsync(cancellationToken);
			return removed;
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
		{
			return 0;
		}
	}

	internal static string HashText(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
