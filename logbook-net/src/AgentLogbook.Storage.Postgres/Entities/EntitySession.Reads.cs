using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage.Postgres.Entities;

/// <summary>The graph reads of an entity session: entities that no initiative reaches.</summary>
internal sealed partial class EntitySession
{
	/// <summary>
	/// The entities that no initiative reaches along relations. Initiatives, ADRs, projects and epics are never orphans.
	/// An unknown <paramref name="kind"/> is an error.
	/// </summary>
	public async Task<IReadOnlyList<EntityRecord>> ListOrphansAsync(string? kind)
	{
		if (kind is { Length: > 0 } && !EntityRules.IsKind(kind))
		{
			throw new EntityException($"Unknown entity kind: {kind}");
		}

		var rows = await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.tombstone = false ORDER BY entities.id",
			new { tenantId, projectId });
		var relations = await GetProjectRelationsAsync();
		var reachable = new HashSet<string>();
		foreach (var initiative in rows.Where(row => row.Kind == "initiative"))
		{
			reachable.UnionWith(CollectReachable(relations, initiative.Id));
		}

		var statuses = await GetDerivedStatusesAsync();
		return
		[
			.. rows
				.Where(row => row.Kind is not ("initiative" or "adr" or "project" or "epic")
					&& (string.IsNullOrEmpty(kind) || row.Kind == kind)
					&& !reachable.Contains(row.Id))
				.Select(row => row.ToRecord(StatusOf(statuses, row.Id, row.Status))),
		];
	}
}
