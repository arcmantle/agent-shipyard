using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

/// <summary>
/// The <c>plan-entry</c> family: add, edit, delete, list and history. The tree has one node for each subcommand and the family has one
/// help text. Each subcommand sends the RPC calls that the TypeScript command sends and prints the same text or JSON.
/// </summary>
internal sealed class PlanEntryCommand : EntityCommand, ISubcommandCommand
{
	private const string AddUsage = "plan-entry add <planId> --role <role> --body-file <path|->";
	private const string EditUsage = "plan-entry edit <planId> <entryId> --body-file <path|->";
	private const string DeleteUsage = "plan-entry delete <planId> <entryId>";

	public override CommandSpec Spec => PlanEntrySpecs.PlanEntry;

	public IReadOnlyDictionary<string, IReadOnlyList<string>> Subcommands { get; } = new Dictionary<string, IReadOnlyList<string>>
	{
		["add"] = ["--body-file", "--reference", "--role", "--scope-direction", "--supersedes"],
		["edit"] = ["--body-file"],
		["delete"] = [],
		["list"] = [],
		["history"] = [],
	};

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken) =>
		invocation.Parse.CommandResult.Command.Name switch
		{
			"add" => AddAsync(invocation, cancellationToken),
			"edit" => EditAsync(invocation, cancellationToken),
			"delete" => DeleteAsync(invocation, cancellationToken),
			"list" => ListAsync(invocation, cancellationToken),
			"history" => HistoryAsync(invocation, cancellationToken),
			_ => throw new CommandInputException("plan-entry needs a subcommand: add, list, edit, delete, or history."),
		};

	private static async Task<int> AddAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var planId = RequirePositional(invocation, AddUsage);
		var role = Option(invocation, "--role") ?? throw new CommandInputException("--role is required for plan-entry add.");
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken)
			?? throw new CommandInputException("--body-file is required for plan-entry add.");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var references = new List<string>();
		foreach (var reference in invocation.Parse.GetValue<string[]>("--reference") ?? [])
		{
			references.Add((await store.GetEntityDetailsAsync(reference, cancellationToken)).Entity.Id);
		}

		var entry = await store.CreatePlanEntryAsync(
			new CreatePlanEntryRequest
			{
				PlanId = planId,
				Role = role,
				Body = body,
				ScopeDirection = Option(invocation, "--scope-direction"),
				ReferencedEntityIds = references,
				SupersededEntryIds = invocation.Parse.GetValue<string[]>("--supersedes") ?? [],
			},
			cancellationToken);
		Print(invocation, entry, Render(entry.Reference, entry.Role, entry.Revision, entry.Tombstone, null), keepNulls: true);
		return 0;
	}

	private static async Task<int> EditAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var planId = RequirePositional(invocation, EditUsage);
		var entryId = RequirePositional(invocation, EditUsage, 1);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var entry = await FindEntryAsync(store, planId, entryId, cancellationToken);
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken)
			?? throw new CommandInputException("--body-file is required for plan-entry edit.");
		var updated = await store.UpdatePlanEntryAsync(new UpdatePlanEntryRequest(entry.Id, body, entry.Revision, entry.ContentHash), cancellationToken);
		Print(invocation, updated, Render(updated), keepNulls: true);
		return 0;
	}

	private static async Task<int> DeleteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var planId = RequirePositional(invocation, DeleteUsage);
		var entryId = RequirePositional(invocation, DeleteUsage, 1);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var entry = await FindEntryAsync(store, planId, entryId, cancellationToken);
		var deleted = await store.DeletePlanEntryAsync(new DeletePlanEntryRequest(entry.Id, entry.Revision, entry.ContentHash), cancellationToken);
		Print(invocation, deleted, Render(deleted), keepNulls: true);
		return 0;
	}

	private static async Task<int> ListAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var planId = RequirePositional(invocation, "plan-entry list <planId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var entries = await store.ListPlanEntriesAsync(planId, cancellationToken);
		Print(invocation, entries, entries.Count == 0 ? "No Plan entries found." : string.Join("\n\n", entries.Select(Render)), keepNulls: true);
		return 0;
	}

	private static async Task<int> HistoryAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var entryId = RequirePositional(invocation, "plan-entry history <entryId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var history = await store.ListPlanEntryHistoryAsync(entryId, cancellationToken);
		Print(
			invocation,
			history,
			history.Count == 0
				? "No Plan entry history found."
				: string.Join("\n\n", history.Select(entry => $"{entry.EntryId} {entry.Role} revision {entry.TargetRevision}{(entry.Tombstone ? " deleted" : string.Empty)}\n{entry.Body}")),
			keepNulls: true);
		return 0;
	}

	/// <summary>The entry of the Plan that the ID or the reference names. A short reference does not match, as in the TypeScript command.</summary>
	private static async Task<PlanEntryRecord> FindEntryAsync(Client.HttpStore store, string planId, string entryId, CancellationToken cancellationToken) =>
		(await store.ListPlanEntriesAsync(planId, cancellationToken)).FirstOrDefault(entry => entry.Id == entryId || entry.Reference == entryId)
		?? throw new CommandInputException($"Plan entry not found: {entryId}");

	private static string Render(PlanEntryRecord entry) => Render(entry.Reference, entry.Role, entry.Revision, entry.Tombstone, entry.Body);

	private static string Render(string reference, string role, int revision, bool tombstone, string? body) =>
		$"{reference} {role} revision {revision}{(tombstone ? " deleted" : string.Empty)}{(body is null ? string.Empty : "\n" + body)}";
}
