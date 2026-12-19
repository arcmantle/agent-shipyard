using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Asana;

/// <summary>One active issue projected into an initiative Progress summary.</summary>
public sealed record ProgressSummaryIssue(
	string Id,
	string Reference,
	string ShortReference,
	string Title,
	string Status);

/// <summary>Issue counts for an initiative Progress summary.</summary>
public sealed record ProgressSummaryCounts(
	int ActiveTotal,
	int Done,
	int InProgress,
	int Blocked,
	int Remaining,
	int Deferred)
{
	public int InProgressAndBlocked => InProgress + Blocked;
}

/// <summary>Concise domain projection of an initiative's active issues for external tracker rendering.</summary>
public sealed record InitiativeProgressSummary(
	string InitiativeId,
	string InitiativeReference,
	string InitiativeShortReference,
	string InitiativeTitle,
	string InitiativeStatus,
	ProgressSummaryCounts Counts,
	IReadOnlyList<ProgressSummaryIssue> Done,
	IReadOnlyList<ProgressSummaryIssue> InProgressAndBlocked,
	IReadOnlyList<ProgressSummaryIssue> Remaining)
{
	/// <summary>Whether the Managed tracker subtask should be marked complete in Asana.</summary>
	public bool ShouldCompleteSubtask => string.Equals(InitiativeStatus, "done", StringComparison.Ordinal);
}

/// <summary>
/// Projects an <see cref="InitiativeBundle"/> into a concise <see cref="InitiativeProgressSummary"/>.
/// Includes only active (non-archived) <c>issue</c> records and excludes PRDs, user stories, ADRs,
/// debt records, plans, handoffs, and any non-issue entity kinds.
/// </summary>
public static class InitiativeProgressSummaryProjector
{
	public static InitiativeProgressSummary Project(InitiativeBundle bundle)
	{
		ArgumentNullException.ThrowIfNull(bundle);
		ArgumentNullException.ThrowIfNull(bundle.Initiative);

		if (!string.Equals(bundle.Initiative.Kind, "initiative", StringComparison.Ordinal))
		{
			throw new ArgumentException($"Expected an initiative record, got kind '{bundle.Initiative.Kind}'.", nameof(bundle));
		}

		var seenIds = new HashSet<string>(StringComparer.Ordinal);
		var done = new List<ProgressSummaryIssue>();
		var inProgress = new List<ProgressSummaryIssue>();
		var blocked = new List<ProgressSummaryIssue>();
		var remaining = new List<ProgressSummaryIssue>();
		var deferredCount = 0;

		foreach (var entity in EnumerateCandidates(bundle))
		{
			if (entity is null || !seenIds.Add(entity.Id))
			{
				continue;
			}

			if (!string.Equals(entity.Kind, "issue", StringComparison.Ordinal))
			{
				continue;
			}

			switch (entity.Status)
			{
				case "done":
					done.Add(ToSummaryIssue(entity));
					break;
				case "in-progress":
					inProgress.Add(ToSummaryIssue(entity));
					break;
				case "blocked":
					blocked.Add(ToSummaryIssue(entity));
					break;
				case "todo":
					remaining.Add(ToSummaryIssue(entity));
					break;
				case "deferred":
					deferredCount++;
					break;
				default:
					// Archived or otherwise non-active statuses are excluded.
					break;
			}
		}

		done.Sort(CompareIssues);
		inProgress.Sort(CompareIssues);
		blocked.Sort(CompareIssues);
		remaining.Sort(CompareIssues);

		var inProgressAndBlocked = new List<ProgressSummaryIssue>(inProgress.Count + blocked.Count);
		inProgressAndBlocked.AddRange(inProgress);
		inProgressAndBlocked.AddRange(blocked);

		var counts = new ProgressSummaryCounts(
			ActiveTotal: done.Count + inProgress.Count + blocked.Count + remaining.Count,
			Done: done.Count,
			InProgress: inProgress.Count,
			Blocked: blocked.Count,
			Remaining: remaining.Count,
			Deferred: deferredCount);

		return new InitiativeProgressSummary(
			InitiativeId: bundle.Initiative.Id,
			InitiativeReference: bundle.Initiative.Reference,
			InitiativeShortReference: bundle.Initiative.ShortReference,
			InitiativeTitle: bundle.Initiative.Title,
			InitiativeStatus: bundle.Initiative.Status,
			Counts: counts,
			Done: done,
			InProgressAndBlocked: inProgressAndBlocked,
			Remaining: remaining);
	}

	private static IEnumerable<EntityRecord> EnumerateCandidates(InitiativeBundle bundle)
	{
		if (bundle.Entities is not null)
		{
			foreach (var entity in bundle.Entities)
			{
				yield return entity;
			}
		}

		if (bundle.Issues is not null)
		{
			foreach (var issue in bundle.Issues)
			{
				yield return issue;
			}
		}
	}

	private static ProgressSummaryIssue ToSummaryIssue(EntityRecord entity) =>
		new(entity.Id, entity.Reference, entity.ShortReference, entity.Title, entity.Status);

	private static int CompareIssues(ProgressSummaryIssue left, ProgressSummaryIssue right)
	{
		var byReference = string.CompareOrdinal(left.Reference, right.Reference);
		return byReference != 0 ? byReference : string.CompareOrdinal(left.Id, right.Id);
	}
}
