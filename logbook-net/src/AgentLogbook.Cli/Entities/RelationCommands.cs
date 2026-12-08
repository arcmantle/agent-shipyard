using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

internal sealed record LinkAcknowledgement(string Operation, string FromId, string ToId, string Type, bool Created);

internal sealed record UnlinkAcknowledgement(string Operation, string FromId, string ToId, string Type, bool Removed);

internal sealed record CompactRelation(string Type, CompactEntity Entity);

internal sealed record CompactRelations(
	CompactEntity Entity,
	IReadOnlyList<CompactRelation> Incoming,
	IReadOnlyList<CompactRelation> Outgoing,
	IReadOnlyList<AgentLogbook.Core.Rpc.PlanEntryRecord> PlanEntries);

internal sealed class LinkCommand : EntityCommand
{
	public override CommandSpec Spec => RelationSpecs.Link;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		const string usage = "link <fromId> <relationType> <toId>";
		var fromId = RequirePositional(invocation, usage);
		var relationType = RequirePositional(invocation, usage, 1);
		var toId = RequirePositional(invocation, usage, 2);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.LinkEntitiesAsync(fromId, toId, relationType, cancellationToken);
		Print(
			invocation,
			new LinkAcknowledgement("link", result.Relation.FromId, result.Relation.ToId, result.Relation.Type, result.Created),
			result.Created ? $"Linked {fromId} -> {toId} as {relationType}" : $"Relation already existed: {fromId} -> {toId} as {relationType}",
			keepNulls: true);
		return 0;
	}
}

internal sealed class UnlinkCommand : EntityCommand
{
	public override CommandSpec Spec => RelationSpecs.Unlink;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		const string usage = "unlink <fromId> <relationType> <toId>";
		var fromId = RequirePositional(invocation, usage);
		var relationType = RequirePositional(invocation, usage, 1);
		var toId = RequirePositional(invocation, usage, 2);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.UnlinkEntitiesAsync(fromId, toId, relationType, cancellationToken);
		Print(
			invocation,
			new UnlinkAcknowledgement("unlink", result.Relation.FromId, result.Relation.ToId, result.Relation.Type, result.Removed),
			result.Removed ? $"Unlinked {fromId} -> {toId} as {relationType}" : $"Relation did not exist: {fromId} -> {toId} as {relationType}",
			keepNulls: true);
		return 0;
	}
}

internal sealed class RelationsCommand : EntityCommand
{
	public override CommandSpec Spec => RelationSpecs.Relations;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var direction = Option(invocation, "--direction") ?? "both";
		if (direction is not ("incoming" or "outgoing" or "both"))
		{
			throw new CommandInputException($"Unknown relation direction: {direction}");
		}

		var types = (Option(invocation, "--type") ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		if (types.FirstOrDefault(type => !RelationSpecs.RelationTypes.Contains(type)) is { } invalid)
		{
			throw new CommandInputException($"Unknown relation type: {invalid}");
		}

		var entityId = RequirePositional(invocation, "relations <id>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var relations = await store.QueryEntityRelationsAsync(
			new QueryEntityRelationsRequest { EntityId = entityId, Direction = direction, Types = types },
			cancellationToken);
		Print(
			invocation,
			new CompactRelations(
				CompactEntity.From(relations.Entity),
				[.. relations.Incoming.Select(link => new CompactRelation(link.RelationType, CompactEntity.From(link.Entity)))],
				[.. relations.Outgoing.Select(link => new CompactRelation(link.RelationType, CompactEntity.From(link.Entity)))],
				relations.PlanEntries),
			EntityOutput.RenderRelations(relations),
			keepNulls: true);
		return 0;
	}
}
