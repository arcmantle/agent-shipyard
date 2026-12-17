using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the entity lifecycle: edit, status, body, move, archive, delete, history, materialize and restore.</summary>
public static class EntityLifecycleRpc
{
	public const string UpdateMethod = "updateEntity";
	public const string UpdateStatusMethod = "updateEntityStatus";
	public const string SetBodyMethod = "setEntityBody";
	public const string ArchiveMethod = "archiveEntity";
	public const string MoveMethod = "moveEntity";
	public const string DeleteMethod = "deleteEntity";
	public const string ListHistoryMethod = "listEntityHistory";
	public const string MaterializeMethod = "materializeEntityRevision";
	public const string RestoreMethod = "restoreEntityRevision";
}

/// <summary>The parameters of <see cref="EntityLifecycleRpc.UpdateMethod"/>. A field that is not set is left out of the request.</summary>
public sealed record UpdateEntityRequest
{
	public string? EntityId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Title { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Body { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? BodySource { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Category { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Priority { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Type { get; init; }

	/// <summary>True when the request sets <see cref="Type"/>, also to null. A request that does not set it keeps the type.</summary>
	[JsonIgnore]
	public bool TypeIsSet { get; init; }

	public int ExpectedRevision { get; init; }

	public string? ExpectedContentHash { get; init; }
}

/// <summary>The parameters of <see cref="EntityLifecycleRpc.SetBodyMethod"/>.</summary>
public sealed record SetEntityBodyRequest
{
	public string? EntityId { get; init; }

	public string? Body { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? BodySource { get; init; }

	public int ExpectedRevision { get; init; }

	public string? ExpectedContentHash { get; init; }
}

/// <summary>The parameters of <see cref="EntityLifecycleRpc.UpdateStatusMethod"/>.</summary>
public sealed record UpdateEntityStatusRequest(string? EntityId, string? Status);

/// <summary>The parameters of <see cref="EntityLifecycleRpc.ArchiveMethod"/> and <see cref="EntityLifecycleRpc.DeleteMethod"/>.</summary>
public sealed record EntityIdRequest(string? EntityId);

/// <summary>The parameters of <see cref="EntityLifecycleRpc.MoveMethod"/>.</summary>
public sealed record MoveEntityRequest(string? EntityId, string? NewParentId);

/// <summary>The parameters of <see cref="EntityLifecycleRpc.MaterializeMethod"/>.</summary>
public sealed record MaterializeEntityRevisionRequest(string? EntityId, int Revision);

/// <summary>The parameters of <see cref="EntityLifecycleRpc.RestoreMethod"/>.</summary>
public sealed record RestoreEntityRevisionRequest(string? EntityId, int Revision, int ExpectedRevision, string? ExpectedContentHash);

/// <summary>The result of a status change or an archive.</summary>
public sealed record StatusUpdateResult(EntitySummary Entity, string PreviousStatus);

/// <summary>The result of a move. <see cref="PreviousParentId"/> is null when the entity had no structural parent.</summary>
public sealed record MoveResult(EntitySummary Entity, string? PreviousParentId, string NewParentId, string RelationType);

/// <summary>The result of a delete. <see cref="Removed"/> is true when this call removed the entity.</summary>
public sealed record DeleteResult(EntitySummary Entity, bool Removed);

/// <summary>One revision of an entity as <see cref="EntityLifecycleRpc.ListHistoryMethod"/> reports it, oldest first.</summary>
public sealed record HistoryEntryRecord(
	string Id,
	string EntityId,
	int Version,
	string Author,
	string Title,
	string Body,
	string BodySource,
	string? Type,
	string Status,
	string? ParentId,
	string CreatedAt,
	string? OlderVersionsNote = null);

/// <summary>An entity as it was at one revision, with the head revision it was read against.</summary>
public sealed record MaterializedEntityRevision(
	string EntityId,
	int TargetRevision,
	int HeadRevision,
	string Title,
	string Body,
	string BodySource,
	string? Category,
	string? Priority,
	string? Type,
	string Status,
	string? ParentId,
	bool? Tombstone,
	string Author,
	string CreatedAt,
	int? RestoredFromRevision);

/// <summary>A write used a revision or content hash that is not the current head. The error data carries the head so the caller can refresh and retry.</summary>
public sealed class EntityConflictError(string entityId, int currentRevision, string currentContentHash)
	: RpcDomainException($"Stale edit for {entityId}: expected a matching revision/hash but current revision is {currentRevision}.")
{
	public override object? ErrorData => new Dictionary<string, object?>
	{
		["entityId"] = entityId,
		["currentRevision"] = currentRevision,
		["currentContentHash"] = currentContentHash,
	};
}

/// <summary>A revision read failed. <paramref name="reason"/> is <c>entity-not-found</c>, <c>revision-out-of-range</c> or <c>broken-chain</c>.</summary>
public sealed class EntityRevisionError(string entityId, string reason, string message, int? headRevision = null) : RpcDomainException(message)
{
	public override object? ErrorData
	{
		get
		{
			var data = new Dictionary<string, object?> { ["entityId"] = entityId, ["reason"] = reason };
			if (headRevision is { } head)
			{
				data["headRevision"] = head;
			}

			return data;
		}
	}
}
