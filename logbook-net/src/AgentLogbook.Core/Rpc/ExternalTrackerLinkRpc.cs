using System.Text.Json.Serialization;
using AgentLogbook.Core.Asana;

namespace AgentLogbook.Core.Rpc;

/// <summary>The JSON-RPC method names for External-tracker link operations.</summary>
public static class ExternalTrackerLinkRpc
{
	public const string LinkMethod = "linkExternalTracker";
	public const string RelinkMethod = "relinkExternalTracker";
	public const string GetMethod = "getExternalTrackerLink";
	public const string UnlinkMethod = "unlinkExternalTracker";
	public const string PreviewMethod = "previewExternalTrackerProgress";
	public const string PushMethod = "pushExternalTrackerProgress";
}

/// <summary>One stored External-tracker link connecting a Logbook initiative to a parent external task for a provider.</summary>
public sealed record ExternalTrackerLinkRecord(
	string Id,
	string InitiativeId,
	string InitiativeReference,
	string Provider,
	string ParentExternalId,
	string? ManagedSubtaskId,
	string? LastPushAt,
	string? LastPushHash,
	string CreatedAt,
	string UpdatedAt);

/// <summary>Input to create a new External-tracker link for an initiative and provider.</summary>
public sealed record CreateExternalTrackerLinkRequest
{
	public string? InitiativeId { get; init; }

	public string? Provider { get; init; }

	public string? ParentExternalId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ManagedSubtaskId { get; init; }
}

/// <summary>Input to explicitly relink an existing External-tracker link to a new parent external task.</summary>
public sealed record RelinkExternalTrackerLinkRequest
{
	public string? InitiativeId { get; init; }

	public string? Provider { get; init; }

	public string? ParentExternalId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ManagedSubtaskId { get; init; }
}

/// <summary>Input to record the Managed tracker subtask ID and last-push metadata after pushing a Progress summary.</summary>
public sealed record UpdateExternalTrackerLinkPushRequest
{
	public string? InitiativeId { get; init; }

	public string? Provider { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ManagedSubtaskId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? LastPushAt { get; init; }

	public string? LastPushHash { get; init; }
}

/// <summary>An External-tracker link request that the rules or data do not allow. The message is safe to show to the caller.</summary>
public sealed class ExternalTrackerLinkException(string message) : RpcDomainException(message);

/// <summary>The typed error data of an <see cref="ExternalTrackerLinkConflictError"/>.</summary>
public sealed record ExternalTrackerLinkConflictErrorData(
	bool ExternalTrackerLinkConflict,
	string InitiativeId,
	string InitiativeReference,
	string Provider,
	string ExistingLinkId,
	string ExistingParentExternalId);

/// <summary>Creating an External-tracker link failed because a link already exists for the same provider and initiative.</summary>
public sealed class ExternalTrackerLinkConflictError(
	string message,
	string initiativeId,
	string initiativeReference,
	string provider,
	string existingLinkId,
	string existingParentExternalId) : RpcDomainException(message)
{
	public string InitiativeId { get; } = initiativeId;

	public string InitiativeReference { get; } = initiativeReference;

	public string Provider { get; } = provider;

	public string ExistingLinkId { get; } = existingLinkId;

	public string ExistingParentExternalId { get; } = existingParentExternalId;

	public override object ErrorData => new ExternalTrackerLinkConflictErrorData(
		true, InitiativeId, InitiativeReference, Provider, ExistingLinkId, ExistingParentExternalId);
}

/// <summary>Wire request to link an initiative to a verified external parent task.</summary>
public sealed record LinkExternalTrackerRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Provider { get; init; }

	public string? Target { get; init; }
}

/// <summary>Wire request to explicitly relink an already linked initiative to a new verified external parent task.</summary>
public sealed record RelinkExternalTrackerRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Provider { get; init; }

	public string? Target { get; init; }
}

/// <summary>Wire request to inspect the External-tracker link of an initiative for a provider.</summary>
public sealed record GetExternalTrackerLinkRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Provider { get; init; }
}

/// <summary>Wire request to unlink an initiative from an external tracker without modifying the external tracker.</summary>
public sealed record UnlinkExternalTrackerRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Provider { get; init; }
}

/// <summary>Verified parent task details returned when linking or relinking.</summary>
public sealed record ExternalTrackerVerifiedTask(
	string Gid,
	string Name,
	bool Completed,
	string? PermalinkUrl);

/// <summary>Result of linking or relinking an initiative to a verified external parent task.</summary>
public sealed record ExternalTrackerLinkResult(
	ExternalTrackerLinkRecord Link,
	ExternalTrackerVerifiedTask VerifiedTask);

/// <summary>Result of showing the External-tracker link for an initiative and provider.</summary>
public sealed record ExternalTrackerLinkShowResult(
	bool Linked,
	ExternalTrackerLinkRecord? Link);

/// <summary>Result of unlinking an initiative from an external tracker in Logbook.</summary>
public sealed record ExternalTrackerUnlinkResult(
	bool Unlinked,
	string InitiativeId,
	string Provider);

/// <summary>Wire request to preview the projected Progress summary for an initiative in dry-run mode without writing to the external tracker.</summary>
public sealed record PreviewExternalTrackerProgressRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Provider { get; init; }
}

/// <summary>Dry-run preview result containing the projected Progress summary, rendered html_notes, content hash, timestamp, and current External-tracker link state.</summary>
public sealed record ExternalTrackerProgressPreviewResult(
	bool DryRun,
	string Provider,
	bool Linked,
	ExternalTrackerLinkRecord? Link,
	InitiativeProgressSummary Summary,
	string HtmlNotes,
	string ContentHash,
	string LastUpdatedAt);

/// <summary>Wire request to push an initiative's Progress summary to its Managed tracker subtask in the external tracker.</summary>
public sealed record PushExternalTrackerProgressRequest
{
	public string? InitiativeId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Provider { get; init; }
}

/// <summary>Result of pushing an initiative's Progress summary to a Managed tracker subtask.</summary>
public sealed record ExternalTrackerProgressPushResult(
	string Provider,
	ExternalTrackerLinkRecord Link,
	ExternalTrackerVerifiedTask Subtask,
	bool Created,
	bool Recreated,
	bool Completed,
	InitiativeProgressSummary Summary,
	string HtmlNotes,
	string ContentHash,
	string LastUpdatedAt);
