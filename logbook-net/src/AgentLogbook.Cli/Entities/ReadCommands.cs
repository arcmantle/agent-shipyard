using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

internal sealed record CompactNextWorkItem(CompactEntity Issue, IReadOnlyList<string> Blockers, IReadOnlyList<string> Unblocks);

internal sealed record CompactNextWork(
	CompactEntity Initiative,
	IReadOnlyList<CompactNextWorkItem> Available,
	IReadOnlyList<CompactNextWorkItem> Blocked);

/// <summary>An unfinished issue of an initiative with its open blockers and the unfinished issues that wait for it.</summary>
internal sealed record NextWorkItem(EntityRecord Issue, IReadOnlyList<string> Blockers, IReadOnlyList<string> Unblocks);

internal sealed record NextWork(EntityRecord Initiative, IReadOnlyList<NextWorkItem> Available, IReadOnlyList<NextWorkItem> Blocked)
{
	private static readonly string[] StructuralParentTypes = ["contains", "owns", "records", "tracks", "creates", "decomposes"];

	/// <summary>Walks up the structural parents of the scope until it reaches an initiative.</summary>
	public static async Task<EntitySummary> ResolveInitiativeAsync(HttpStore store, string scopeId, CancellationToken cancellationToken)
	{
		var details = await QueryParentsAsync(store, scopeId, cancellationToken);
		var visited = new HashSet<string>(StringComparer.Ordinal);
		while (details.Entity.Kind != "initiative")
		{
			if (!visited.Add(details.Entity.Id))
			{
				throw new CommandInputException($"Structural parent cycle found while resolving initiative: {scopeId}");
			}

			var parent = (details.Incoming.Count > 0 ? details.Incoming[0].Entity : null)
				?? throw new CommandInputException($"No initiative contains: {scopeId}");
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

	public CompactNextWork ToCompact()
	{
		static CompactNextWorkItem Item(NextWorkItem item) => new(CompactEntity.From(item.Issue.ToSummary()), item.Blockers, item.Unblocks);
		return new CompactNextWork(CompactEntity.From(Initiative.ToSummary()), [.. Available.Select(Item)], [.. Blocked.Select(Item)]);
	}

	public string Render()
	{
		static string Line(NextWorkItem item) =>
			$"{item.Issue.Reference} {item.Issue.Status} {item.Issue.Title}"
			+ (item.Blockers.Count > 0 ? $" (blocked by {string.Join(", ", item.Blockers)})" : string.Empty)
			+ (item.Unblocks.Count > 0 ? $" (unblocks {string.Join(", ", item.Unblocks)})" : string.Empty);
		return string.Join("\n", [$"{Initiative.Reference} next work", "Available", .. Available.Select(Line), "Blocked", .. Blocked.Select(Line)]);
	}
}

internal sealed class NextWorkCommand : EntityCommand
{
	public override CommandSpec Spec => ReadSpecs.NextWork;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var scopeId = RequirePositional(invocation, "next-work <initiativeOrDescendantId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var initiative = await NextWork.ResolveInitiativeAsync(store, scopeId, cancellationToken);
		var bundle = await store.GetInitiativeBundleAsync(initiative.Id, cancellationToken);
		var issues = await store.QueryEntitiesAsync(new QueryEntitiesRequest { Kind = "issue" }, cancellationToken);
		var work = NextWork.Derive(bundle, issues.OpenBlockers ?? new Dictionary<string, IReadOnlyList<string>>());
		Print(invocation, work.ToCompact(), work.Render());
		return 0;
	}
}

internal sealed class OrphansCommand : EntityCommand
{
	public override CommandSpec Spec => ReadSpecs.Orphans;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var kind = invocation.Positionals.Count > 0 ? invocation.Positionals[0] : null;
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var entities = await store.ListOrphansAsync(kind, cancellationToken);
		Print(
			invocation,
			entities,
			entities.Count == 0
				? "No orphaned entities found."
				: string.Join("\n", entities.Select(entity => $"{entity.Reference} {entity.Kind} {entity.Status} {entity.Title}")),
			keepNulls: true);
		return 0;
	}
}
