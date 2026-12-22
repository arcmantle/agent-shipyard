using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Planning;

public static class PlannerProviderNames
{
	public const string Ollama = "ollama";
	public const string Claude = "claude";
	public const string Copilot = "copilot";
}

public static class SpendUnits
{
	public const string AiCredits = "ai_credits";
	public const string Usd = "usd";
}

public static class MetricValueAvailability
{
	public const string Exact = "exact";
	public const string Unavailable = "unavailable";
	public const string Estimate = "estimate";
}

public static class CopilotPlannerOutcome
{
	public const string Success = "success";
	public const string Failure = "failure";
	public const string Timeout = "timeout";
}

public static class ClaudePlannerOutcome
{
	public const string Success = "success";
	public const string Fallback = "fallback";
	public const string Timeout = "timeout";
	public const string Budget = "budget";
	public const string ModelUnavailable = "model_unavailable";
	public const string Unavailable = "unavailable";
}

public readonly record struct MetricValue(
	long Value,
	string Availability,
	string EstimateMethod = "")
{
	public static MetricValue Exact(long value) => new(value, MetricValueAvailability.Exact);

	public static MetricValue Unavailable() => new(0, MetricValueAvailability.Unavailable);

	public static MetricValue Estimate(long value, string method) => new(value, MetricValueAvailability.Estimate, method);
}

public readonly record struct DollarValue(
	double Value,
	string Availability,
	string EstimateMethod = "")
{
	public static DollarValue Exact(double value) => new(value, MetricValueAvailability.Exact);

	public static DollarValue Unavailable() => new(0, MetricValueAvailability.Unavailable);
}

public readonly record struct SpendLimits(
	double Daily,
	double Weekly,
	double Monthly)
{
	public bool IsEnabled => Daily > 0 || Weekly > 0 || Monthly > 0;
}

public sealed record SpendReservationRequest(
	string Provider,
	string Unit,
	double MaximumAmount,
	double MinimumAmount,
	SpendLimits Limits);

public readonly record struct SpendReservation(long Id, double Amount);

public sealed record PlanRequest
{
	public required string Question { get; init; }

	public required GraphQuerySchema Schema { get; init; }

	public IReadOnlyList<string> Hints { get; init; } = [];

	public int MaxQueries { get; init; } = 3;

	public int MaxDepth { get; init; } = 2;

	public int MaxNodes { get; init; } = 100;
}

public sealed record PlanResult
{
	public required string Provider { get; init; }

	public string Model { get; init; } = string.Empty;

	public IReadOnlyList<string> Queries { get; init; } = [];

	public IReadOnlyList<string> SearchTerms { get; init; } = [];

	public string Rationale { get; init; } = string.Empty;

	public bool UsedFallback { get; init; }

	public PlannerMetric? Metric { get; init; }
}

public sealed record PlannerMetric
{
	public required string Provider { get; init; }

	public DateTimeOffset RecordedAt { get; init; }

	public string Model { get; init; } = string.Empty;

	public string ActualModel { get; init; } = string.Empty;

	public string Outcome { get; init; } = string.Empty;

	public TimeSpan Duration { get; init; }

	public long PromptBytes { get; init; }

	public long ResponseBytes { get; init; }

	public MetricValue InputTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue OutputTokens { get; init; } = MetricValue.Unavailable();

	public DollarValue CostUsd { get; init; } = DollarValue.Unavailable();
}

public sealed record CopilotPlannerMetric
{
	public DateTimeOffset RecordedAt { get; init; }

	public required string Model { get; init; }

	public string ActualModel { get; init; } = string.Empty;

	public int MaxAiCredits { get; init; }

	public required string Outcome { get; init; }

	public TimeSpan Duration { get; init; }

	public long PromptBytes { get; init; }

	public long ResponseBytes { get; init; }

	public MetricValue InputTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue OutputTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue CacheReadTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue CacheWriteTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue ReasoningTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue SessionTotalNanoAiu { get; init; } = MetricValue.Unavailable();

	public MetricValue PremiumRequestCredits { get; init; } = MetricValue.Unavailable();

	public MetricValue UserRequests { get; init; } = MetricValue.Unavailable();

	public MetricValue ApiDurationMilliseconds { get; init; } = MetricValue.Unavailable();
}

public sealed record CopilotPlannerDailyMetrics
{
	public DateTimeOffset Day { get; init; }

	public string Model { get; init; } = string.Empty;

	public string ActualModel { get; init; } = string.Empty;

	public int MaxAiCredits { get; init; }

	public int Successes { get; init; }

	public int Failures { get; init; }

	public int Timeouts { get; init; }

	public long DurationNs { get; init; }

	public long PromptBytes { get; init; }

	public long ResponseBytes { get; init; }

	public MetricValue InputTokens { get; init; }

	public MetricValue OutputTokens { get; init; }

	public MetricValue CacheReadTokens { get; init; }

	public MetricValue CacheWriteTokens { get; init; }

	public MetricValue ReasoningTokens { get; init; }

	public MetricValue SessionTotalNanoAiu { get; init; }

	public MetricValue PremiumRequestCredits { get; init; }

	public MetricValue UserRequests { get; init; }

	public MetricValue ApiDurationMilliseconds { get; init; }

	public DollarValue CostUsd { get; init; }
}

public sealed record ClaudePlannerMetric
{
	public DateTimeOffset RecordedAt { get; init; }

	public required string Model { get; init; }

	public string ActualModel { get; init; } = string.Empty;

	public string FallbackModel { get; init; } = string.Empty;

	public double MaxBudgetUsd { get; init; }

	public string Effort { get; init; } = string.Empty;

	public required string Outcome { get; init; }

	public TimeSpan Duration { get; init; }

	public long PromptBytes { get; init; }

	public long ResponseBytes { get; init; }

	public MetricValue InputTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue OutputTokens { get; init; } = MetricValue.Unavailable();

	public MetricValue ApiDurationMilliseconds { get; init; } = MetricValue.Unavailable();

	public DollarValue CostUsd { get; init; } = DollarValue.Unavailable();
}

public sealed record ClaudePlannerDailyMetrics
{
	public DateTimeOffset Day { get; init; }

	public string Model { get; init; } = string.Empty;

	public string ActualModel { get; init; } = string.Empty;

	public string FallbackModel { get; init; } = string.Empty;

	public double MaxBudgetUsd { get; init; }

	public string Effort { get; init; } = string.Empty;

	public int Successes { get; init; }

	public int Fallbacks { get; init; }

	public int Timeouts { get; init; }

	public int BudgetFailures { get; init; }

	public int ModelUnavailables { get; init; }

	public int Unavailables { get; init; }

	public long DurationNs { get; init; }

	public long PromptBytes { get; init; }

	public long ResponseBytes { get; init; }

	public MetricValue InputTokens { get; init; }

	public MetricValue OutputTokens { get; init; }

	public MetricValue ApiDurationMilliseconds { get; init; }

	public DollarValue CostUsd { get; init; }
}

public interface IPlannerProvider
{
	string Name { get; }

	ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken);
}

public interface ISpendStore
{
	ValueTask<SpendReservation> ReserveSpendAsync(
		SpendReservationRequest request,
		CancellationToken cancellationToken);

	ValueTask SettleSpendAsync(
		long reservationId,
		double exactAmount,
		CancellationToken cancellationToken);
}

public interface IPlannerMetricsStore
{
	ValueTask RecordCopilotPlannerMetricAsync(
		CopilotPlannerMetric metric,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CopilotPlannerDailyMetrics>> ReadCopilotPlannerDailyMetricsAsync(
		DateTimeOffset day,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<CopilotPlannerDailyMetrics>> ReadCopilotPlannerMonthlyMetricsAsync(
		DateTimeOffset month,
		CancellationToken cancellationToken);

	ValueTask RecordClaudePlannerMetricAsync(
		ClaudePlannerMetric metric,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<ClaudePlannerDailyMetrics>> ReadClaudePlannerDailyMetricsAsync(
		DateTimeOffset day,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<ClaudePlannerDailyMetrics>> ReadClaudePlannerMonthlyMetricsAsync(
		DateTimeOffset month,
		CancellationToken cancellationToken);
}
