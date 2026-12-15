using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client;

/// <summary>The scope of a next-work read cannot be resolved to an initiative.</summary>
public sealed class NextWorkException(string message) : Exception(message);

/// <summary>An unfinished issue of an initiative, its open blockers, and the unfinished issues that wait for it.</summary>
public sealed record NextWorkItem(EntityRecord Issue, IReadOnlyList<string> Blockers, IReadOnlyList<string> Unblocks);

/// <summary>The unfinished issues of an initiative in order of work: the references of each wave, and the references that no wave can reach.</summary>
public sealed record NextWorkWaves(IReadOnlyList<IReadOnlyList<string>> Waves, IReadOnlyList<string> Unplaced);

/// <summary>The unfinished issues of an initiative, split into available and blocked work. The store has no method for it: the client derives it.</summary>
public sealed record NextWork(EntityRecord Initiative, IReadOnlyList<NextWorkItem> Available, IReadOnlyList<NextWorkItem> Blocked)
{
	private static readonly string[] StructuralParentTypes = ["contains", "owns", "records", "tracks", "creates", "decomposes"];

	/// <summary>Reads the work of the initiative that contains <paramref name="scopeId"/>.</summary>
	/// <exception cref="NextWorkException">No initiative contains the scope, or its structural parents form a cycle.</exception>
	public static async Task<NextWork> ReadAsync(HttpStore store, string scopeId, CancellationToken cancellationToken = default)
	{
		var initiative = await ResolveInitiativeAsync(store, scopeId, cancellationToken);
		var bundle = await store.GetInitiativeBundleAsync(initiative.Id, cancellationToken);
		var issues = await store.QueryEntitiesAsync(new QueryEntitiesRequest { Kind = "issue" }, cancellationToken);
		return Derive(bundle, issues.OpenBlockers ?? new Dictionary<string, IReadOnlyList<string>>());
	}

	/// <summary>
	/// Layers the unfinished issues into waves. Wave 1 is every available issue. Wave N holds the issues whose open blockers are all in earlier waves.
	/// An issue that waits for a blocker that is not an unfinished issue of this initiative, or that is part of a blocker cycle, is listed as unplaced.
	/// </summary>
	public NextWorkWaves PlanWaves()
	{
		var items = Available.Concat(Blocked).ToDictionary(item => item.Issue.Reference, StringComparer.Ordinal);
		var placed = new HashSet<string>(StringComparer.Ordinal);
		var waves = new List<IReadOnlyList<string>>();
		var remaining = items.Values.Select(item => item.Issue.Reference).Order(StringComparer.Ordinal).ToList();
		while (remaining.Count > 0)
		{
			var wave = remaining.Where(reference => items[reference].Blockers.All(placed.Contains)).ToList();
			if (wave.Count == 0)
			{
				break;
			}

			waves.Add(wave);
			placed.UnionWith(wave);
			remaining = [.. remaining.Where(reference => !placed.Contains(reference))];
		}

		return new NextWorkWaves(waves, remaining);
	}

	/// <summary>Walks up the structural parents of the scope until it reaches an initiative.</summary>
	public static async Task<EntitySummary> ResolveInitiativeAsync(HttpStore store, string scopeId, CancellationToken cancellationToken = default)
	{
		var details = await QueryParentsAsync(store, scopeId, cancellationToken);
		var visited = new HashSet<string>(StringComparer.Ordinal);
		while (details.Entity.Kind != "initiative")
		{
			if (!visited.Add(details.Entity.Id))
			{
				throw new NextWorkException($"Structural parent cycle found while resolving initiative: {scopeId}");
			}

			var parent = (details.Incoming.Count > 0 ? details.Incoming[0].Entity : null)
				?? throw new NextWorkException($"No initiative contains: {scopeId}");
			details = await QueryParentsAsync(store, parent.Id, cancellationToken);
		}

		return details.Entity;
	}

	private static Task<EntityRelations> QueryParentsAsync(HttpStore store, string entityId, CancellationToken cancellationToken) =>
		store.QueryEntityRelationsAsync(
			new QueryEntityRelationsRequest { EntityId = entityId, Direction = "incoming", Types = StructuralParentTypes },
			cancellationToken);

	/// <summary>Splits the unfinished issues of the bundle into available and blocked work.</summary>
	public static NextWork Derive(InitiativeBundle bundle, IReadOnlyDictionary<string, IReadOnlyList<string>> openBlockers)
	{
		static bool Unfinished(EntityRecord issue) => issue.Status is not ("done" or "deferred");
		var unfinished = bundle.Issues.Where(Unfinished).ToList();
		var blockers = unfinished.ToDictionary(
			issue => issue.Reference,
			issue => new HashSet<string>(openBlockers.TryGetValue(issue.Reference, out var list) ? list : [], StringComparer.Ordinal),
			StringComparer.Ordinal);
		foreach (var link in bundle.SubIssueLinks)
		{
			if (Unfinished(link.Parent) && Unfinished(link.Issue) && blockers.TryGetValue(link.Parent.Reference, out var set))
			{
				set.Add(link.Issue.Reference);
			}
		}

		var unblocks = unfinished.ToDictionary(issue => issue.Reference, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
		foreach (var issue in unfinished)
		{
			foreach (var blocker in blockers[issue.Reference])
			{
				if (unblocks.TryGetValue(blocker, out var set))
				{
					set.Add(issue.Reference);
				}
			}
		}

		var items = unfinished
			.Select(issue => new NextWorkItem(
				issue,
				[.. blockers[issue.Reference].Order(StringComparer.Ordinal)],
				[.. unblocks[issue.Reference].Order(StringComparer.Ordinal)]))
			.ToList();
		return new NextWork(bundle.Initiative, [.. items.Where(item => item.Blockers.Count == 0)], [.. items.Where(item => item.Blockers.Count > 0)]);
	}
}
