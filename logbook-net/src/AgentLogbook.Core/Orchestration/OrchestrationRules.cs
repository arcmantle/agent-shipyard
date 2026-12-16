using System.Globalization;

namespace AgentLogbook.Core.Orchestration;

/// <summary>The domain rules of live orchestration runs and sub-runs.</summary>
public static class OrchestrationRules
{
	public const string StaleMinutesEnvironmentVariable = "AGENT_LOGBOOK_ORCHESTRATION_STALE_MINUTES";

	public const int DefaultStaleMinutes = 45;

	public const string StaleSupersessionReason = "Superseded after inactivity timeout";

	public const string ForcedSupersessionReason = "Superseded by forced start";

	public static bool IsRunStatus(string? status) => status is "running" or "blocked" or "completed" or "stopped" or "cancelled";

	public static bool IsClosedRunStatus(string? status) => status is "blocked" or "completed" or "stopped" or "cancelled";

	public static bool IsStopRunStatus(string? status) => status is "stopped" or "cancelled";

	public static bool IsPhase(string? phase) => phase is "planning" or "executing" or "gap-check" or "completeness-check";

	public static bool IsEndedBy(string? endedBy) => endedBy is "orchestrator" or "stop-hook" or "user" or "superseded";

	public static bool IsSubRunRole(string? role) => role is "builder" or "gap-checker" or "completeness-checker";

	public static bool IsSubRunStatus(string? status) => status is "running" or "completed" or "blocked" or "failed" or "cancelled";

	public static bool IsClosedSubRunStatus(string? status) => status is "completed" or "blocked" or "failed" or "cancelled";

	/// <summary>The configured stale inactivity threshold from <see cref="StaleMinutesEnvironmentVariable"/>, or 45 minutes when unset or invalid.</summary>
	public static TimeSpan ResolveStaleThreshold() => ResolveStaleThreshold(Environment.GetEnvironmentVariable(StaleMinutesEnvironmentVariable));

	/// <summary>Parses a positive whole-minute threshold, falling back to <see cref="DefaultStaleMinutes"/> when empty or invalid.</summary>
	public static TimeSpan ResolveStaleThreshold(string? rawValue)
	{
		if (int.TryParse(rawValue?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
		{
			return TimeSpan.FromMinutes(minutes);
		}

		return TimeSpan.FromMinutes(DefaultStaleMinutes);
	}

	/// <summary>Whether a run is currently stale: only a <c>running</c> run whose <paramref name="lastActivityAt"/> exceeds <paramref name="threshold"/>.</summary>
	public static bool IsStale(string status, string lastActivityAt, DateTimeOffset now, TimeSpan threshold)
	{
		if (!string.Equals(status, "running", StringComparison.Ordinal))
		{
			return false;
		}

		if (!DateTimeOffset.TryParse(lastActivityAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var lastActivity))
		{
			return false;
		}

		return now - lastActivity > threshold;
	}
}
