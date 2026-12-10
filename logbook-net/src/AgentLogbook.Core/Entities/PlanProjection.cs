using System.Text.RegularExpressions;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Entities;

/// <summary>The roles and scope directions of a Plan entry.</summary>
public static class PlanEntryRules
{
	public static readonly IReadOnlyList<string> Roles = ["question", "decision", "scope", "constraint", "preference", "consideration"];

	public static readonly IReadOnlyList<string> ScopeDirections = ["included", "excluded"];

	public static bool IsRole(string? value) => value is not null && Roles.Contains(value);

	public static bool IsScopeDirection(string? value) => value is not null && ScopeDirections.Contains(value);
}

/// <summary>The entries of one group of the current state of a Plan.</summary>
public sealed record PlanCurrentGroup(string Key, string Title, IReadOnlyList<PlanEntryRecord> Entries);

/// <summary>A Plan as the reviewer sees it: the active entries by group, and the digest that confirms exactly this state.</summary>
public sealed record ProposedPlan(
	string Reference,
	string Title,
	string Goal,
	string Context,
	IReadOnlyList<PlanCurrentGroup> Current,
	bool HasActiveQuestions,
	string SnapshotDigest);

/// <summary>The projection of the entries of a Plan. It ports <c>projectPlanEntries</c> and <c>projectProposedPlan</c>.</summary>
public static partial class PlanProjection
{
	private static readonly (string Key, string Title)[] Groups =
	[
		("questions", "Questions"),
		("decisions", "Decisions"),
		("includedScope", "Included scope"),
		("excludedScope", "Excluded scope"),
		("constraints", "Constraints"),
		("preferences", "Preferences"),
		("considerations", "Considerations"),
	];

	/// <summary>The entries by group, without the superseded entries and the deleted entries, in the order of creation.</summary>
	public static IReadOnlyList<PlanCurrentGroup> ProjectCurrent(IReadOnlyList<PlanEntryRecord> entries)
	{
		ArgumentNullException.ThrowIfNull(entries);
		var history = OrderByCreation(entries);
		var superseded = history.SelectMany(entry => entry.SupersededEntryIds).ToHashSet(StringComparer.Ordinal);
		var active = history.Where(entry => !entry.Tombstone && !superseded.Contains(entry.Id)).ToList();
		return [.. Groups.Select(group => new PlanCurrentGroup(group.Key, group.Title, [.. active.Where(entry => BelongsTo(entry, group.Key))]))];
	}

	/// <summary>All entries, with the superseded and the deleted ones, in the order of creation.</summary>
	public static IReadOnlyList<PlanEntryRecord> ProjectHistory(IReadOnlyList<PlanEntryRecord> entries)
	{
		ArgumentNullException.ThrowIfNull(entries);
		return OrderByCreation(entries);
	}

	/// <summary>The IDs of the entities that the active entries reference, without duplicates.</summary>
	public static IReadOnlyList<string> ActiveReferencedEntityIds(IReadOnlyList<PlanEntryRecord> entries) =>
		[.. ProjectCurrent(entries).SelectMany(group => group.Entries).SelectMany(entry => entry.ReferencedEntityIds).Distinct(StringComparer.Ordinal)];

	public static ProposedPlan ProjectProposed(EntityRecord plan, IReadOnlyList<PlanEntryRecord> entries)
	{
		ArgumentNullException.ThrowIfNull(plan);
		var goal = ExtractSection(plan.Body, "Goal");
		var context = ExtractSection(plan.Body, "Context");
		var all = ProjectCurrent(entries);
		var hasActiveQuestions = all.Any(group => group.Key == "questions" && group.Entries.Count > 0);
		var current = all.Where(group => group.Entries.Count > 0).ToList();
		var digest = ContentHash.ForProposedPlan(
			plan.Reference,
			plan.Title,
			goal,
			context,
			[.. current.Select(group => (group.Key, (IReadOnlyList<(string, string?, string)>)[.. group.Entries.Select(entry => (entry.Role, entry.ScopeDirection, entry.Body ?? string.Empty))]))]);
		return new ProposedPlan(plan.Reference, plan.Title, goal, context, current, hasActiveQuestions, digest);
	}

	private static List<PlanEntryRecord> OrderByCreation(IReadOnlyList<PlanEntryRecord> entries) =>
		[.. entries.OrderBy(entry => entry.CreatedAt, StringComparer.Ordinal).ThenBy(entry => entry.Reference, StringComparer.Ordinal)];

	private static bool BelongsTo(PlanEntryRecord entry, string group) => group switch
	{
		"questions" => entry.Role == "question",
		"decisions" => entry.Role == "decision",
		"includedScope" => entry.Role == "scope" && entry.ScopeDirection == "included",
		"excludedScope" => entry.Role == "scope" && entry.ScopeDirection == "excluded",
		"constraints" => entry.Role == "constraint",
		"preferences" => entry.Role == "preference",
		_ => entry.Role == "consideration",
	};

	// The TypeScript pattern is /^## Heading\s*$\n?([\s\S]*?)(?=^## |$)/m. In that pattern "$" matches before every line end, so the section
	// is the first line of the text that follows the heading. The classes below are the line ends and the white space of JavaScript.
	private static string ExtractSection(string body, string heading)
	{
		const string lineEnd = "\\n\\r\\u2028\\u2029";
		const string space = "\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff";
		var lineStart = $"(?<![^{lineEnd}])";
		var atLineEnd = $"(?=[{lineEnd}]|\\z)";
		var pattern = $"{lineStart}## {heading}[{space}]*{atLineEnd}\\n?([\\s\\S]*?)(?={lineStart}## |{atLineEnd})";
		var match = Regex.Match(body, pattern, RegexOptions.CultureInvariant);
		return match.Success ? JavaScriptWhiteSpace.Trim(match.Groups[1].Value) : string.Empty;
	}
}
