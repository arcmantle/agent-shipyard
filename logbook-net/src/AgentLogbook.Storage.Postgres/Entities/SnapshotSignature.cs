using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Entities;

/// <summary>
/// The snapshot signature spans every project of the tenant. It does not resolve a project, so a read of an unused tenant does not
/// register the default project.
/// </summary>
internal static class SnapshotSignature
{
	/// <summary>A cheap aggregate of the data of the tenant: it changes when an entity, a relation, a context or a term changes.</summary>
	public static async Task<string> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CancellationToken cancellationToken)
	{
		var row = await connection.QuerySingleAsync<SignatureRow>(new CommandDefinition(
			"""
			SELECT
				(SELECT count(*) FROM entities WHERE tenant_id = @tenantId)::text AS EntityCount,
				(SELECT max(updated_at) FROM entities WHERE tenant_id = @tenantId) AS EntityMaxUpdated,
				(SELECT count(*) FROM relations WHERE tenant_id = @tenantId)::text AS RelationCount,
				(SELECT sum(hashtext(from_id::text || to_id::text || type)::bigint) FROM relations WHERE tenant_id = @tenantId)::text AS RelationDigest,
				(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId)::text AS ContextCount,
				(SELECT max(updated_at) FROM contexts WHERE tenant_id = @tenantId) AS ContextMaxUpdated,
				(SELECT count(*) FROM context_terms WHERE tenant_id = @tenantId)::text AS TermCount,
				(SELECT max(updated_at) FROM context_terms WHERE tenant_id = @tenantId) AS TermMaxUpdated
			""",
			new { tenantId }, transaction, cancellationToken: cancellationToken));
		static string Part(string? value) => value ?? "null";
		return string.Join(
			"|",
			$"entities:{row.EntityCount}:{Part(row.EntityMaxUpdated)}",
			$"relations:{row.RelationCount}:{Part(row.RelationDigest)}",
			$"contexts:{row.ContextCount}:{Part(row.ContextMaxUpdated)}",
			$"terms:{row.TermCount}:{Part(row.TermMaxUpdated)}");
	}

	private sealed class SignatureRow
	{
		public string EntityCount { get; init; } = "";

		public string? EntityMaxUpdated { get; init; }

		public string RelationCount { get; init; } = "";

		public string? RelationDigest { get; init; }

		public string ContextCount { get; init; } = "";

		public string? ContextMaxUpdated { get; init; }

		public string TermCount { get; init; } = "";

		public string? TermMaxUpdated { get; init; }
	}
}
