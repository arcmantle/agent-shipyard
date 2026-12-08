using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Entities;

/// <summary>Groups completion observations by calculated version. It ports <c>deriveVersionCoverage</c>.</summary>
public static class VersionCoverageDerivation
{
	public static IReadOnlyList<VersionCoverage> Derive(IEnumerable<CompletionObservation> observations)
	{
		ArgumentNullException.ThrowIfNull(observations);
		var groups = new Dictionary<(string State, string Version), (string State, string? Version, string Latest, HashSet<string> Issues)>();
		foreach (var observation in observations)
		{
			var key = (observation.CalculatedVersionState, observation.CalculatedVersion ?? string.Empty);
			if (!groups.TryGetValue(key, out var group))
			{
				group = (observation.CalculatedVersionState, observation.CalculatedVersion, observation.CapturedAt, []);
			}

			group.Issues.Add(observation.IssueId);
			if (string.CompareOrdinal(observation.CapturedAt, group.Latest) > 0)
			{
				group.Latest = observation.CapturedAt;
			}

			groups[key] = group;
		}

		return
		[
			.. groups.Values
				.Select(group => new VersionCoverage(group.State, group.Version, group.Issues.Count, group.Latest))
				.OrderBy(coverage => coverage.CalculatedVersionState, StringComparer.Ordinal)
				.ThenBy(coverage => coverage.CalculatedVersion ?? string.Empty, StringComparer.Ordinal),
		];
	}
}
