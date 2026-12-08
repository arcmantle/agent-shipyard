using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the relations: link, unlink and query.</summary>
public static class RelationRpc
{
	public const string LinkMethod = "linkEntities";
	public const string UnlinkMethod = "unlinkEntities";
	public const string QueryMethod = "queryEntityRelations";
}

/// <summary>The parameters of <see cref="RelationRpc.LinkMethod"/> and <see cref="RelationRpc.UnlinkMethod"/>.</summary>
public sealed record RelationRequest(string? FromId, string? ToId, string? RelationType);

/// <summary>The parameters of <see cref="RelationRpc.QueryMethod"/>. A direction that is not set reads both directions.</summary>
public sealed record QueryEntityRelationsRequest
{
	public string? EntityId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Direction { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? Types { get; init; }
}

/// <summary>One relation between two entities and the user and time that created it.</summary>
public sealed record RelationRecord(string FromId, string ToId, string Type, string CreatedBy, string CreatedAt);

/// <summary>The result of a link. <see cref="Created"/> is false when the relation already existed.</summary>
public sealed record LinkResult(RelationRecord Relation, bool Created);

/// <summary>The result of an unlink. <see cref="Removed"/> is true when this call removed the relation.</summary>
public sealed record UnlinkResult(RelationRecord Relation, bool Removed);

/// <summary>The result of <see cref="RelationRpc.QueryMethod"/>: the entity and the relations around it.</summary>
public sealed record EntityRelations(
	EntitySummary Entity,
	IReadOnlyList<EntityRelationLink> Incoming,
	IReadOnlyList<EntityRelationLink> Outgoing,
	IReadOnlyList<PlanEntryRecord> PlanEntries);
