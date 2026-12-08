using System.Text.Json.Serialization;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

/// <summary>The compact JSON of <c>context set</c>.</summary>
internal sealed record ContextSetAcknowledgement(string Operation, string Reference, int Revision);

/// <summary>The compact JSON of <c>context define</c>.</summary>
internal sealed record ContextDefineAcknowledgement(string Operation, string Reference, string ContextReference, string Term, bool Created, int Revision);

/// <summary>The compact JSON of <c>context forget</c>. The revision is set when the term exists.</summary>
internal sealed record ContextForgetAcknowledgement(string Operation, string Reference, string Term, bool Removed)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Revision { get; init; }
}

/// <summary>The JSON of <c>context search --terms-only</c>.</summary>
internal sealed record ContextSearchTermsOnly(string Query, string View, bool ConflictsOnly, IReadOnlyList<string> DuplicateTerms, IReadOnlyList<ContextDirectoryTerm> Terms);

/// <summary>
/// The <c>context</c> command: list, show, search, conflicts, set, define and forget. It sends the RPC calls that the TypeScript command
/// sends and prints the same text or JSON.
/// </summary>
internal sealed class ContextCommand : EntityCommand
{
	private static readonly string[] Subcommands = ["list", "show", "search", "conflicts", "set", "define", "forget"];

	public override CommandSpec Spec => ContextSpecs.Context;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var positionals = invocation.Positionals;
		var first = positionals.Count > 0 ? positionals[0] : null;
		var subcommand = string.IsNullOrEmpty(first) || Subcommands.Contains(first) ? first ?? "show" : "show";
		var viewOption = Option(invocation, "--view");
		var isMutation = subcommand is "set" or "define" or "forget";
		if (!isMutation && viewOption is "compact" or "full")
		{
			throw new CommandInputException($"--view {viewOption} is only valid for context set, define, and forget.");
		}

		var compact = isMutation ? ParseEntityView(viewOption) : false;
		var contextView = isMutation ? "all" : ParseContextView(viewOption);
		var scope = Option(invocation, "--scope");
		var query = Option(invocation, "--query");
		var termsOnly = invocation.Parse.GetValue<bool>("--terms-only");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);

		switch (subcommand)
		{
			case "list":
			{
				var result = await store.ListContextsAsync(cancellationToken);
				Print(invocation, result, ContextOutput.RenderList(result), keepNulls: true);
				return 0;
			}

			case "show":
			{
				var showScope = scope ?? (!string.IsNullOrEmpty(first) && !Subcommands.Contains(first) ? first : positionals.Count > 1 ? positionals[1] : null);
				if (!string.IsNullOrEmpty(showScope) && (!string.IsNullOrEmpty(query) || contextView != "all"))
				{
					throw new CommandInputException("`context show <scope>` does not support --query or --view. Use `context search` for filtered project-wide discovery.");
				}

				if (!string.IsNullOrEmpty(showScope))
				{
					var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(showScope), cancellationToken);
					Print(invocation, details, ContextOutput.RenderDetails(details), keepNulls: true);
					return 0;
				}

				var directory = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(null, query, contextView), cancellationToken);
				Print(invocation, directory, ContextOutput.RenderDirectory(directory), keepNulls: true);
				return 0;
			}

			case "search":
			{
				var text = !string.IsNullOrEmpty(query) ? query : positionals.Count > 1 ? positionals[1] : null;
				if (string.IsNullOrEmpty(text))
				{
					throw new CommandInputException("Missing argument. Usage: context search <query> [--view <all|global|initiatives>]");
				}

				var result = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(null, text, contextView), cancellationToken);
				if (termsOnly)
				{
					var terms = new ContextSearchTermsOnly(result.Query, result.View, result.ConflictsOnly, result.DuplicateTerms, result.Terms);
					Print(invocation, terms, ContextOutput.RenderSearchTermsOnly(terms), keepNulls: true);
					return 0;
				}

				Print(invocation, result, ContextOutput.RenderDirectory(result), keepNulls: true);
				return 0;
			}
		}

		if (termsOnly)
		{
			throw new CommandInputException("`--terms-only` is only supported for `context search`.");
		}

		switch (subcommand)
		{
			case "conflicts":
			{
				if (contextView == "global")
				{
					throw new CommandInputException("`context conflicts` does not support --view global because shared-only context cannot conflict across scopes.");
				}

				var text = !string.IsNullOrEmpty(query) ? query : positionals.Count > 1 ? positionals[1] : null;
				var result = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(true, text, contextView), cancellationToken);
				Print(invocation, result, ContextOutput.RenderDirectory(result), keepNulls: true);
				return 0;
			}

			case "set":
			{
				var current = await store.GetContextDetailsAsync(new GetContextDetailsRequest(scope), cancellationToken);
				var title = Option(invocation, "--title");
				if (string.IsNullOrEmpty(title))
				{
					throw new CommandInputException("--title is required for context set.");
				}

				var summary = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken);
				if (string.IsNullOrEmpty(summary))
				{
					throw new CommandInputException("--body-file is required for context set.");
				}

				var result = await store.UpsertContextAsync(
					new UpsertContextRequest(
						scope, title, summary, null,
						current.Context.Exists ? current.Context.Revision : null,
						current.Context.Exists ? current.Context.ContentHash : null),
					cancellationToken);
				var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(scope), cancellationToken);
				Print(
					invocation,
					invocation.Json && compact ? new ContextSetAcknowledgement("context-set", result.Context.Reference ?? result.Context.Key, result.Context.Revision) : details,
					ContextOutput.RenderDetails(details),
					keepNulls: true);
				return 0;
			}

			case "define":
			{
				var term = RequirePositional(invocation, "context define <term> --body-file <path|-> [--avoid <comma-separated terms>]", 1);
				var current = (await store.GetContextDetailsAsync(new GetContextDetailsRequest(scope), cancellationToken)).Terms.FirstOrDefault(candidate => candidate.Term == term);
				var definition = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken);
				if (string.IsNullOrEmpty(definition))
				{
					throw new CommandInputException("--body-file is required for context define.");
				}

				var input = new DefineContextTermRequest(scope, term, definition, ParseCsv(Option(invocation, "--avoid")), null, current?.Revision, current?.ContentHash);
				DefineContextTermAcknowledgement result;
				try
				{
					result = await store.DefineContextTermAsync(input, cancellationToken);
				}
				catch (ContextTermConflictException conflict) when (current is null)
				{
					var activeAfterConflict = (await store.GetContextDetailsAsync(new GetContextDetailsRequest(scope), cancellationToken)).Terms.Any(candidate => candidate.Term == term);
					if (activeAfterConflict)
					{
						throw;
					}

					result = await store.DefineContextTermAsync(input with { ExpectedRevision = conflict.CurrentRevision, ExpectedContentHash = conflict.CurrentContentHash }, cancellationToken);
				}

				var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(scope), cancellationToken);
				var stored = details.Terms.FirstOrDefault(candidate => candidate.Id == result.Term.Id)
					?? throw new CommandInputException($"Context term not found after definition: {result.Term.Id}");
				var full = new { context = details.Context, term = stored, created = result.Created };
				Print(
					invocation,
					invocation.Json && compact
						? new ContextDefineAcknowledgement("context-define", result.Term.Reference, result.Context.Reference ?? result.Context.Key, result.Term.Term, result.Created, result.Term.Revision)
						: full,
					ContextOutput.RenderTermResult(details.Context, stored, result.Created),
					keepNulls: true);
				return 0;
			}

			case "forget":
			{
				var term = RequirePositional(invocation, "context forget <term>", 1);
				var current = (await store.GetContextDetailsAsync(new GetContextDetailsRequest(scope), cancellationToken)).Terms.FirstOrDefault(candidate => candidate.Term == term);
				var input = new ForgetContextTermRequest(scope, term, null, current?.Revision, current?.ContentHash);
				ForgetContextTermResult result;
				try
				{
					result = await store.ForgetContextTermAsync(input, cancellationToken);
				}
				catch (ContextTermConflictException conflict) when (current is null)
				{
					result = await store.ForgetContextTermAsync(input with { ExpectedRevision = conflict.CurrentRevision, ExpectedContentHash = conflict.CurrentContentHash }, cancellationToken);
				}

				Print(
					invocation,
					invocation.Json && compact
						? new ContextForgetAcknowledgement("context-forget", result.Context.Reference ?? result.Context.Key, result.Term, result.Removed) { Revision = result.CurrentRevision }
						: result,
					ContextOutput.RenderForgetResult(result),
					keepNulls: true);
				return 0;
			}

			default:
				throw new CommandInputException($"Unknown context subcommand: {subcommand}");
		}
	}

	private static string ParseContextView(string? value) =>
		value is null or "" ? "all"
		: value is "all" or "global" or "initiatives" ? value
		: throw new CommandInputException($"Unknown context view: {value}");

	/// <summary>True for the compact view, false for the full view.</summary>
	private static bool ParseEntityView(string? value) =>
		value is null or "compact" ? true
		: value == "full" ? false
		: throw new CommandInputException($"Unknown entity view: {value}");

	private static string[] ParseCsv(string? value) =>
		string.IsNullOrEmpty(value) ? [] : [.. value.Split(',').Select(item => AgentLogbook.Core.Entities.JavaScriptWhiteSpace.Trim(item)).Where(item => item.Length > 0)];
}
