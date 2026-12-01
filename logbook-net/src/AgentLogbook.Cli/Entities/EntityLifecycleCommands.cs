using System.Globalization;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

internal sealed record StatusAcknowledgement(string Operation, string Reference, string PreviousStatus, string Status, int Revision);

internal sealed record EditAcknowledgement(string Operation, string Reference, int Revision);

internal sealed record DeleteAcknowledgement(string Operation, string Reference, bool Removed);

internal sealed record MoveAcknowledgement(string Operation, string Reference, string? PreviousParentId, string NewParentId, string Type, int Revision);

internal sealed record RestoreAcknowledgement(string Operation, string Id, int Revision, int? RestoredFromRevision);

internal sealed class StatusCommand : EntityCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.Status;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		const string usage = "status <id> <status>";
		var entityId = RequirePositional(invocation, usage);
		var status = RequirePositional(invocation, usage, 1);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		// The TypeScript command reads the entity first, so a missing or foreign entity reports the read error.
		await store.GetEntityDetailsAsync(entityId, cancellationToken);
		var result = await store.UpdateEntityStatusAsync(entityId, status, cancellationToken);
		Print(
			invocation,
			new StatusAcknowledgement("status", result.Entity.Reference, result.PreviousStatus, result.Entity.Status, result.Entity.Revision),
			$"Updated {result.Entity.Id} from {result.PreviousStatus} to {result.Entity.Status}",
			keepNulls: true);
		return 0;
	}
}

internal sealed class EditCommand : EntityCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.Edit;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var entityId = RequirePositional(invocation, "edit <id> (--title <text> | --body-file <path|->)");
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken);
		var (title, category, priority, type) = (Option(invocation, "--title"), Option(invocation, "--category"), Option(invocation, "--priority"), Option(invocation, "--type"));
		if (title is null && body is null && category is null && priority is null && type is null)
		{
			throw new CommandInputException("--title, --body-file, --category, --priority, or --type is required for edit.");
		}

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var current = (await store.GetEntityDetailsAsync(entityId, cancellationToken)).Entity;
		var entity = await store.UpdateEntityAsync(
			new UpdateEntityRequest
			{
				EntityId = entityId,
				Title = title,
				Body = body,
				Category = category,
				Priority = priority,
				Type = type,
				ExpectedRevision = current.Revision,
				ExpectedContentHash = current.ContentHash,
			},
			cancellationToken);
		Print(invocation, new EditAcknowledgement("edit", entity.Reference, entity.Revision), $"Updated {entity.Id} {entity.Kind} {entity.Title}", keepNulls: true);
		return 0;
	}
}

internal sealed class ArchiveCommand : EntityCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.Archive;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var entityId = RequirePositional(invocation, "archive <id>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.ArchiveEntityAsync(entityId, cancellationToken);
		Print(
			invocation,
			new StatusAcknowledgement("archive", result.Entity.Reference, result.PreviousStatus, result.Entity.Status, result.Entity.Revision),
			$"Archived {result.Entity.Id} from {result.PreviousStatus} to {result.Entity.Status}",
			keepNulls: true);
		return 0;
	}
}

internal sealed class DeleteCommand : EntityCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.Delete;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var entityId = RequirePositional(invocation, "delete <id>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.DeleteEntityAsync(entityId, cancellationToken);
		Print(
			invocation,
			new DeleteAcknowledgement("delete", result.Entity.Reference, result.Removed),
			$"Deleted {result.Entity.Id} {result.Entity.Kind} {result.Entity.Title}",
			keepNulls: true);
		return 0;
	}
}

internal sealed class MoveCommand : EntityCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.Move;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		const string usage = "move <id> <newParentId>";
		var entityId = RequirePositional(invocation, usage);
		var newParentId = RequirePositional(invocation, usage, 1);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.MoveEntityAsync(entityId, newParentId, cancellationToken);
		Print(
			invocation,
			new MoveAcknowledgement("move", result.Entity.Reference, result.PreviousParentId, result.NewParentId, result.RelationType, result.Entity.Revision),
			$"Moved {result.Entity.Id} from {result.PreviousParentId ?? "none"} to {result.NewParentId} as {result.RelationType}",
			keepNulls: true);
		return 0;
	}
}

/// <summary>The commands that read or restore a revision. The context forms belong to the context port slice and are refused here.</summary>
internal abstract class RevisionCommand : EntityCommand
{
	protected static int ParseRevision(string? value)
	{
		return value is not null
			&& double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
			&& number >= 1 && number <= int.MaxValue && number == Math.Floor(number)
			? (int)number
			: throw new CommandInputException($"Revision must be a positive integer: {value}");
	}

	protected static void RefuseContext(CliInvocation invocation)
	{
		if (Option(invocation, "--context") is not null)
		{
			throw new CommandInputException("Context history is not available in this release.");
		}

		if (Option(invocation, "--term") is not null)
		{
			throw new CommandInputException("--term requires --context <scope>.");
		}
	}
}

internal sealed class HistoryCommand : RevisionCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.History;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var revision = ParseRevision(Option(invocation, "--revision"));
		RefuseContext(invocation);
		var entityId = RequirePositional(invocation, "history <id> --revision <revision>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var materialized = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
		Print(
			invocation,
			materialized,
			$"{materialized.EntityId} revision {materialized.TargetRevision}/{materialized.HeadRevision} {materialized.Status} {materialized.Title}\n{materialized.Body}",
			keepNulls: true);
		return 0;
	}
}

internal sealed class RestoreCommand : RevisionCommand
{
	public override CommandSpec Spec => EntityLifecycleSpecs.Restore;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		if (Option(invocation, "--context") is null && Option(invocation, "--view") is not null)
		{
			throw new CommandInputException("--view is only valid for context restore.");
		}

		var revision = ParseRevision(Option(invocation, "--revision"));
		RefuseContext(invocation);
		var entityId = RequirePositional(invocation, "restore <id> --revision <revision>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var source = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
		var head = await store.MaterializeEntityRevisionAsync(entityId, source.HeadRevision, cancellationToken);
		var restored = await store.RestoreEntityRevisionAsync(
			new RestoreEntityRevisionRequest(entityId, revision, head.HeadRevision, ContentHash.ForEntity(head.Title, head.Body)),
			cancellationToken);
		Print(
			invocation,
			new RestoreAcknowledgement("restore", restored.EntityId, restored.HeadRevision, restored.RestoredFromRevision),
			$"Restored {entityId} revision {revision} as revision {restored.HeadRevision}",
			keepNulls: true);
		return 0;
	}
}
