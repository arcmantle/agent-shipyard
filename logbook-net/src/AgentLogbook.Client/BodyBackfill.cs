using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client;

/// <summary>The counts of one entity kind in a body backfill.</summary>
public sealed record BackfillBodiesKindResult(string Kind, int Considered, int Updated, int Skipped);

/// <summary>The result of a body backfill in one tenant.</summary>
public sealed record BackfillBodiesResult(
	string TenantId,
	bool DryRun,
	bool Force,
	IReadOnlyList<string> Kinds,
	int Considered,
	int Updated,
	int Skipped,
	IReadOnlyList<BackfillBodiesKindResult> ByKind);

/// <summary>An unsupported kind in a backfill request. The message is safe to show.</summary>
public sealed class BackfillKindException(string message) : Exception(message);

/// <summary>
/// The body backfill: it gives each entity of the chosen kinds a generated body when the stored body is empty. A stored body that
/// equals the generated body, but has another body source, is marked as generated. <c>force</c> replaces any body. All writes go through
/// <see cref="HttpStore.SetEntityBodyAsync"/>, so each write is a normal revision.
/// </summary>
public static class BodyBackfill
{
	public const string GeneratedSource = "generated";

	private const string DerivedContentMarker = "Not derived from tracker metadata.";

	public static IReadOnlyList<string> Kinds { get; } = ["project", "epic", "version", "initiative", "issue", "prd", "userStory", "adr"];

	/// <summary>The kinds of a request: all kinds when none is named, else the named kinds without duplicates, in the given order.</summary>
	/// <exception cref="BackfillKindException">A name is not a backfillable kind.</exception>
	public static IReadOnlyList<string> ParseKinds(IReadOnlyList<string> values)
	{
		if (values.Count == 0)
		{
			return Kinds;
		}

		var invalid = values.Where(value => !Kinds.Contains(value, StringComparer.Ordinal)).ToList();
		if (invalid.Count > 0)
		{
			throw new BackfillKindException($"Unsupported backfill kinds: {string.Join(", ", invalid)}. Supported kinds: {string.Join(", ", Kinds)}.");
		}

		return [.. values.Distinct(StringComparer.Ordinal)];
	}

	/// <summary>The kinds of an MCP request: all kinds when none is given, else the given list as it is (empty and duplicates stay).</summary>
	/// <exception cref="BackfillKindException">A name is not a backfillable kind.</exception>
	public static IReadOnlyList<string> ValidateKinds(IReadOnlyList<string>? values)
	{
		if (values is null)
		{
			return Kinds;
		}

		var invalid = values.Where(value => !Kinds.Contains(value, StringComparer.Ordinal)).ToList();
		return invalid.Count > 0
			? throw new BackfillKindException($"Unsupported backfill kinds: {string.Join(", ", invalid)}. Supported kinds: {string.Join(", ", Kinds)}.")
			: values;
	}

	public static async Task<BackfillBodiesResult> RunAsync(
		HttpStore store, IReadOnlyList<string> kinds, bool dryRun, bool force, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(kinds);

		var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
		var byKind = new List<BackfillBodiesKindResult>();
		foreach (var kind in kinds)
		{
			var summaries = (await store.ListEntitiesAsync(kind, cancellationToken)).OrderBy(entity => entity.Id, StringComparer.Ordinal).ToList();
			var body = BuildBody(kind);
			var updated = 0;
			var skipped = 0;
			foreach (var summary in summaries)
			{
				var entity = (await store.GetEntityDetailsAsync(summary.Id, cancellationToken)).Entity;
				var hasStoredBody = entity.Body.Trim().Length > 0;
				var matchesGeneratedBody = hasStoredBody && entity.Body == body;
				if (!force && ((hasStoredBody && !matchesGeneratedBody) || (matchesGeneratedBody && entity.BodySource == GeneratedSource)))
				{
					skipped++;
					continue;
				}

				if (!dryRun)
				{
					await store.SetEntityBodyAsync(
						new SetEntityBodyRequest
						{
							EntityId = entity.Id,
							Body = body,
							BodySource = GeneratedSource,
							ExpectedRevision = entity.Revision,
							ExpectedContentHash = entity.ContentHash,
						},
						cancellationToken);
				}

				updated++;
			}

			byKind.Add(new BackfillBodiesKindResult(kind, summaries.Count, updated, skipped));
		}

		return new BackfillBodiesResult(
			workspace.TenantId, dryRun, force, kinds, byKind.Sum(item => item.Considered), byKind.Sum(item => item.Updated), byKind.Sum(item => item.Skipped), byKind);
	}

	private static string BuildBody(string kind) => kind switch
	{
		"project" or "epic" or "initiative" => Lines(
			"## Purpose", "", DerivedContentMarker, "", "## Scope", "", Item, "", "## Success Conditions", "", Item, "", "## Non-Goals", "", Item),
		"version" => Lines("## Release Intent", "", DerivedContentMarker, "", "## Compatibility and Migration Notes", "", Item),
		"issue" => Lines(
			"## Work Mode", "", DerivedContentMarker, "", "## Outcome", "", DerivedContentMarker, "", "## Scope", "", Item, "", "## Work Plan", "", Item,
			"", "## Acceptance Criteria", "", Item, "", "## Verification", "", Item, "", "## Notes", "", DerivedContentMarker),
		"prd" => Lines(
			"## Problem Statement", "", DerivedContentMarker, "", "## Solution", "", DerivedContentMarker, "", "## Implementation Decisions", "", Item,
			"", "## Testing Decisions", "", Item, "", "## Out of Scope", "", Item, "", "## Further Notes", "", DerivedContentMarker),
		"userStory" => Lines(
			$"As an actor, I want {DerivedContentMarker}, so that {DerivedContentMarker}", "", "## Acceptance Criteria", "", Item, "", "## Boundaries", "", Item),
		"adr" => Lines(
			"## Status", "", DerivedContentMarker, "", "## Context", "", DerivedContentMarker, "", "## Decision", "", DerivedContentMarker, "",
			"## Consequences", "", Item),
		_ => throw new BackfillKindException($"Unsupported backfill kinds: {kind}. Supported kinds: {string.Join(", ", Kinds)}."),
	};

	private static string Item => $"- {DerivedContentMarker}";

	private static string Lines(params string[] lines) => string.Join('\n', lines);
}
