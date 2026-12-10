using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

/// <summary>
/// The <c>issue-breakdown</c> family: create, show, latest and approve. The tree has one node for each subcommand and the family has one
/// help text. Each subcommand sends the RPC calls that the TypeScript command sends and prints the same text or JSON.
/// </summary>
internal sealed partial class IssueBreakdownCommand : EntityCommand, ISubcommandCommand
{
	public override CommandSpec Spec => IssueBreakdownSpecs.IssueBreakdown;

	public IReadOnlyDictionary<string, IReadOnlyList<string>> Subcommands { get; } = new Dictionary<string, IReadOnlyList<string>>
	{
		["create"] = ["--input-file"],
		["show"] = [],
		["latest"] = [],
		["approve"] = ["--snapshot-digest"],
	};

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken) =>
		invocation.Parse.CommandResult.Command.Name switch
		{
			"create" => CreateAsync(invocation, cancellationToken),
			"show" => ShowAsync(invocation, cancellationToken),
			"latest" => LatestAsync(invocation, cancellationToken),
			"approve" => ApproveAsync(invocation, cancellationToken),
			_ => Task.FromResult(PrintHelp(invocation)),
		};

	/// <summary>The command without a subcommand prints its help and succeeds, as the TypeScript command does. The JSON is the help payload of the whole CLI with this command in it.</summary>
	private static int PrintHelp(CliInvocation invocation)
	{
		CliOutput.Write(invocation, MetadataPayloads.Help(invocation.Catalog, IssueBreakdownSpecs.IssueBreakdown), MetadataRenderer.RenderHelp);
		return 0;
	}

	private static async Task<int> CreateAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var targetId = RequirePositional(invocation, "issue-breakdown create <targetId> --input-file <path>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var target = await store.GetEntityDetailsAsync(targetId, cancellationToken);
		var inputFile = Option(invocation, "--input-file") ?? throw new CommandInputException("--input-file is required for issue-breakdown create.");
		var issues = await ReadInputAsync(inputFile, invocation.Runtime.WorkingDirectory, cancellationToken);
		var draft = await store.CreateIssueBreakdownDraftAsync(target.Entity.Id, issues, cancellationToken);
		Print(invocation, draft, Render(draft), keepNulls: true);
		return 0;
	}

	private static async Task<int> ShowAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var draftId = RequirePositional(invocation, "issue-breakdown show <draftId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var draft = await store.GetIssueBreakdownDraftAsync(draftId, cancellationToken);
		Print(invocation, draft, Render(draft), keepNulls: true);
		return 0;
	}

	private static async Task<int> LatestAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var targetId = RequirePositional(invocation, "issue-breakdown latest <targetId>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var target = await store.GetEntityDetailsAsync(targetId, cancellationToken);
		var draft = await store.GetLatestIssueBreakdownDraftAsync(target.Entity.Id, cancellationToken);
		Print(invocation, draft, Render(draft), keepNulls: true);
		return 0;
	}

	private static async Task<int> ApproveAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var digest = Option(invocation, "--snapshot-digest") ?? throw new CommandInputException("--snapshot-digest is required for issue-breakdown approve.");
		if (!DigestPattern().IsMatch(digest))
		{
			throw new CommandInputException("--snapshot-digest must be a 64-character lowercase SHA-256 digest.");
		}

		var draftId = RequirePositional(invocation, "issue-breakdown approve <draftId> --snapshot-digest <digest>");
		var result = await store.ApproveIssueBreakdownDraftAsync(draftId, digest, cancellationToken);
		Print(
			invocation,
			result,
			result.Status == "approved"
				? $"Approved issue breakdown for {result.TargetReference}: {string.Join(", ", result.CreatedIssueReferences ?? [])}"
				: Render(result.Draft!),
			keepNulls: true);
		return 0;
	}

	private static string Render(IssueBreakdownDraft draft) =>
		$"{draft.Id} {draft.Status} {draft.TargetReference}\nSnapshot: {draft.SnapshotDigest}\n{string.Join("\n", draft.Issues.OfType<JsonObject>().Select(issue => $"{issue["key"]}: {issue["title"]}"))}";

	private static async Task<JsonArray> ReadInputAsync(string path, string workingDirectory, CancellationToken cancellationToken)
	{
		JsonNode? parsed;
		try
		{
			var text = await File.ReadAllTextAsync(Path.GetFullPath(path, workingDirectory), cancellationToken);
			parsed = JsonNode.Parse(text);
		}
		catch (FileNotFoundException)
		{
			throw new CommandInputException($"Could not read issue-breakdown input {path}: ENOENT: no such file or directory, open '{path}'");
		}
		catch (DirectoryNotFoundException)
		{
			throw new CommandInputException($"Could not read issue-breakdown input {path}: ENOENT: no such file or directory, open '{path}'");
		}
		catch (Exception exception) when (exception is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
		{
			throw new CommandInputException($"Could not read issue-breakdown input {path}: {exception.Message}");
		}

		if (parsed is not JsonObject root || root["issues"] is not JsonArray { Count: > 0 } issues)
		{
			throw new CommandInputException("Issue-breakdown input must be a JSON object with a non-empty issues array.");
		}

		for (var index = 0; index < issues.Count; index++)
		{
			if (!IsIssue(issues[index]))
			{
				throw new CommandInputException($"Issue-breakdown input has an invalid issue at index {index}.");
			}
		}

		return issues;
	}

	private static bool IsIssue(JsonNode? node) =>
		node is JsonObject issue
		&& NonEmpty(issue["key"]) && NonEmpty(issue["title"]) && NonEmpty(issue["outcome"]) && NonEmpty(issue["workMode"])
		&& IsTextArray(issue["scope"]) && IsTextArray(issue["acceptanceCriteria"])
		&& issue["relationReferences"] is JsonArray relations && relations.All(IsRelation)
		&& (!issue.ContainsKey("parentKey") || NonEmpty(issue["parentKey"]));

	private static bool IsRelation(JsonNode? node) =>
		node is JsonObject relation
		&& NonEmpty(relation["relationType"])
		&& (!relation.ContainsKey("targetId") || NonEmpty(relation["targetId"]))
		&& (!relation.ContainsKey("targetKey") || NonEmpty(relation["targetKey"]))
		&& (!relation.ContainsKey("targetReference") || NonEmpty(relation["targetReference"]));

	private static bool IsTextArray(JsonNode? node) => node is JsonArray array && array.All(NonEmpty);

	private static bool NonEmpty(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0;

	[GeneratedRegex("^[a-f0-9]{64}\\z")]
	private static partial Regex DigestPattern();
}
