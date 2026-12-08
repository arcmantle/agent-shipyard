using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

/// <summary>The human text of the <c>context</c> command. It is the text that the TypeScript command prints.</summary>
internal static class ContextOutput
{
	public static string RenderDetails(ContextDetails details)
	{
		var lines = new List<string>
		{
			$"{details.Context.Title} ({details.Context.Key})",
			$"Scope: {details.Context.ScopeKind} {details.Context.ScopeEntityId ?? "default"} {details.Context.ScopeLabel}",
			$"Stored in database: {(details.Context.Exists ? "yes" : "not yet initialized")}",
			$"Summary: {details.Context.Summary}",
			$"Updated: {details.Context.UpdatedAt ?? "never"}",
			"Terms:",
		};
		if (details.Terms.Count == 0)
		{
			lines.Add("none");
			return string.Join("\n", lines);
		}

		foreach (var term in details.Terms)
		{
			lines.Add($"- {term.Term}: {term.Definition}");
			if (term.Avoid.Count > 0)
			{
				lines.Add($"  Avoid: {string.Join(", ", term.Avoid)}");
			}
		}

		return string.Join("\n", lines);
	}

	public static string RenderDirectory(QueryContextDirectoryResult directory)
	{
		var lines = new List<string>
		{
			$"{directory.Shared?.Context.Title ?? "Project Context"} ({directory.Shared?.Context.Key ?? "default"})",
			"Scope: project directory",
			$"View: {directory.View}",
			$"Query: {(directory.Query.Length > 0 ? directory.Query : "none")}",
			$"Conflicts only: {(directory.ConflictsOnly ? "yes" : "no")}",
			$"Shared context stored in database: {(directory.Shared?.Context.Exists == true ? "yes" : "not matched or not initialized")}",
			$"Shared summary: {(directory.Shared?.Context.Summary is { Length: > 0 } summary ? summary : "none")}",
			$"Shared terms: {directory.Shared?.Terms.Count ?? 0}",
			$"Initiative contexts: {directory.Initiatives.Count}",
			$"Discovered terms: {directory.Terms.Count}",
			$"Duplicate labels across scopes: {directory.DuplicateTerms.Count}",
		};
		if (directory.View != "global")
		{
			lines.Add(string.Empty);
			lines.Add("Initiative contexts:");
		}

		if (directory.View != "global" && directory.Initiatives.Count == 0)
		{
			lines.Add("none");
		}
		else if (directory.View != "global")
		{
			foreach (var details in directory.Initiatives)
			{
				lines.Add($"- {details.Context.ScopeLabel} ({details.Context.Key}) {(details.Context.Exists ? "stored" : "implicit")} terms={details.Terms.Count}");
				if (details.Context.Summary.Length > 0)
				{
					lines.Add($"  {details.Context.Summary}");
				}
			}
		}

		lines.Add(string.Empty);
		lines.Add("Discovered terms:");
		if (directory.Terms.Count == 0)
		{
			lines.Add("none");
			return string.Join("\n", lines);
		}

		foreach (var entry in directory.Terms)
		{
			lines.AddRange(RenderTermEntry(entry));
		}

		return string.Join("\n", lines);
	}

	public static string RenderSearchTermsOnly(ContextSearchTermsOnly result)
	{
		var lines = new List<string>
		{
			"Matching context terms",
			$"View: {result.View}",
			$"Query: {(result.Query.Length > 0 ? result.Query : "none")}",
			$"Conflicts only: {(result.ConflictsOnly ? "yes" : "no")}",
			$"Matches: {result.Terms.Count}",
			$"Duplicate labels across scopes: {result.DuplicateTerms.Count}",
			string.Empty,
			"Terms:",
		};
		if (result.Terms.Count == 0)
		{
			lines.Add("none");
			return string.Join("\n", lines);
		}

		foreach (var entry in result.Terms)
		{
			lines.AddRange(RenderTermEntry(entry));
		}

		return string.Join("\n", lines);
	}

	public static string RenderList(ContextListResult result) =>
		result.Contexts.Count == 0
			? "No contexts found."
			: string.Join(
				"\n",
				result.Contexts.Select(item =>
					$"{item.Context.Key} {item.Context.ScopeKind} {item.Context.ScopeEntityId ?? "default"} {(item.Context.Exists ? "stored" : "implicit")} terms={item.TermCount} {item.Context.ScopeLabel}\n  {item.Context.Summary}"));

	public static string RenderTermResult(ContextRecord context, ContextTermRecord term, bool created) =>
		string.Join(
			"\n",
			$"{(created ? "Defined" : "Updated")} {term.Term} in {context.Title} ({context.Key})",
			term.Definition,
			term.Avoid.Count > 0 ? $"Avoid: {string.Join(", ", term.Avoid)}" : "Avoid: none");

	public static string RenderForgetResult(ForgetContextTermResult result) =>
		result.Removed ? $"Removed {result.Term} from {result.Context.Title} ({result.Context.Key})" : $"Context term not found: {result.Term}";

	private static List<string> RenderTermEntry(ContextDirectoryTerm entry)
	{
		var warnings = new List<string>();
		if (entry.HasDuplicates)
		{
			warnings.Add($"defined in {entry.Sources.Count} scopes");
		}

		if (entry.HasConflictingDefinitions)
		{
			warnings.Add("conflicting definitions");
		}

		var lines = new List<string> { $"- {entry.Term}{(warnings.Count > 0 ? $" [{string.Join("; ", warnings)}]" : string.Empty)}" };
		foreach (var source in entry.Sources)
		{
			lines.Add($"  - {source.ScopeLabel}: {source.Definition}");
			if (source.Avoid.Count > 0)
			{
				lines.Add($"    Avoid: {string.Join(", ", source.Avoid)}");
			}
		}

		return lines;
	}
}
