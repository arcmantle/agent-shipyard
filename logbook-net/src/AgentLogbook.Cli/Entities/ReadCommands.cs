using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;

namespace AgentLogbook.Cli.Entities;

internal sealed record CompactNextWorkItem(CompactEntity Issue, IReadOnlyList<string> Blockers, IReadOnlyList<string> Unblocks);

internal sealed record CompactNextWork(
	CompactEntity Initiative,
	IReadOnlyList<CompactNextWorkItem> Available,
	IReadOnlyList<CompactNextWorkItem> Blocked)
{
	public static CompactNextWork From(NextWork work)
	{
		static CompactNextWorkItem Item(NextWorkItem item) => new(CompactEntity.From(item.Issue.ToSummary()), item.Blockers, item.Unblocks);
		return new CompactNextWork(CompactEntity.From(work.Initiative.ToSummary()), [.. work.Available.Select(Item)], [.. work.Blocked.Select(Item)]);
	}
}

internal sealed class NextWorkCommand : EntityCommand
{
	public override CommandSpec Spec => ReadSpecs.NextWork;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var scopeId = RequirePositional(invocation, "next-work <initiativeOrDescendantId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var work = await NextWork.ReadAsync(store, scopeId, cancellationToken);
		Print(invocation, CompactNextWork.From(work), Render(work));
		return 0;
	}

	private static string Render(NextWork work)
	{
		static string Line(NextWorkItem item) =>
			$"{item.Issue.Reference} {item.Issue.Status} {item.Issue.Title}"
			+ (item.Blockers.Count > 0 ? $" (blocked by {string.Join(", ", item.Blockers)})" : string.Empty)
			+ (item.Unblocks.Count > 0 ? $" (unblocks {string.Join(", ", item.Unblocks)})" : string.Empty);
		return string.Join("\n", [$"{work.Initiative.Reference} next work", "Available", .. work.Available.Select(Line), "Blocked", .. work.Blocked.Select(Line)]);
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
