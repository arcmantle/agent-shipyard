using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Storage.Contracts;

public abstract class PlannerStoreContractTests
{
	protected virtual bool SupportsConcurrentConnections => true;

	protected abstract ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null);

	[Test]
	public async Task CopilotPlannerMetrics_RecordsAndAggregatesDailyAndMonthlyAvailability()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.PlannerMetrics;

		var dayOne = new DateTimeOffset(2026, 5, 10, 14, 0, 0, TimeSpan.Zero);
		var dayTwo = new DateTimeOffset(2026, 5, 11, 14, 0, 0, TimeSpan.Zero);

		await store.RecordCopilotPlannerMetricAsync(
			new CopilotPlannerMetric
			{
				RecordedAt = dayOne,
				Model = "auto",
				ActualModel = "gpt-5.6-luna",
				MaxAiCredits = 30,
				Outcome = CopilotPlannerOutcome.Success,
				Duration = TimeSpan.FromMilliseconds(250),
				PromptBytes = 400,
				ResponseBytes = 200,
				InputTokens = MetricValue.Exact(100),
				OutputTokens = MetricValue.Exact(50),
				CacheReadTokens = MetricValue.Exact(10),
				CacheWriteTokens = MetricValue.Exact(5),
				ReasoningTokens = MetricValue.Exact(20),
				SessionTotalNanoAiu = MetricValue.Estimate(1000, "cli_estimate"),
				PremiumRequestCredits = MetricValue.Exact(2),
				UserRequests = MetricValue.Exact(1),
				ApiDurationMilliseconds = MetricValue.Exact(180),
			},
			CancellationToken.None);

		await store.RecordCopilotPlannerMetricAsync(
			new CopilotPlannerMetric
			{
				RecordedAt = dayOne.AddHours(1),
				Model = "gpt-5.6-luna",
				ActualModel = string.Empty,
				MaxAiCredits = 45,
				Outcome = CopilotPlannerOutcome.Timeout,
				Duration = TimeSpan.FromMilliseconds(500),
				PromptBytes = 600,
				ResponseBytes = 100,
				InputTokens = MetricValue.Exact(120),
				OutputTokens = MetricValue.Exact(30),
				CacheReadTokens = MetricValue.Exact(15),
				CacheWriteTokens = MetricValue.Exact(5),
				ReasoningTokens = MetricValue.Exact(10),
				SessionTotalNanoAiu = MetricValue.Estimate(2000, "cli_estimate"),
				PremiumRequestCredits = MetricValue.Exact(3),
				UserRequests = MetricValue.Exact(1),
				ApiDurationMilliseconds = MetricValue.Exact(420),
			},
			CancellationToken.None);

		await store.RecordCopilotPlannerMetricAsync(
			new CopilotPlannerMetric
			{
				RecordedAt = dayTwo,
				Model = "gpt-5.6-luna",
				ActualModel = "gpt-5.6-luna",
				MaxAiCredits = 30,
				Outcome = CopilotPlannerOutcome.Failure,
				Duration = TimeSpan.FromMilliseconds(100),
				PromptBytes = 300,
				ResponseBytes = 0,
				OutputTokens = MetricValue.Unavailable(),
				SessionTotalNanoAiu = MetricValue.Unavailable(),
			},
			CancellationToken.None);

		var daily = await store.ReadCopilotPlannerDailyMetricsAsync(dayOne, CancellationToken.None);
		await Assert.That(daily.Count).IsEqualTo(1);
		var row = daily[0];
		await Assert.That(row.ActualModel).IsEqualTo("gpt-5.6-luna");
		await Assert.That(row.Model).IsEqualTo("gpt-5.6-luna");
		await Assert.That(row.MaxAiCredits).IsEqualTo(45);
		await Assert.That(row.Successes).IsEqualTo(1);
		await Assert.That(row.Timeouts).IsEqualTo(1);
		await Assert.That(row.Failures).IsEqualTo(0);
		await Assert.That(row.PromptBytes).IsEqualTo(1000);
		await Assert.That(row.ResponseBytes).IsEqualTo(300);
		await Assert.That(row.InputTokens).IsEqualTo(MetricValue.Exact(220));
		await Assert.That(row.OutputTokens).IsEqualTo(MetricValue.Exact(80));
		await Assert.That(row.SessionTotalNanoAiu).IsEqualTo(MetricValue.Estimate(3000, "cli_estimate"));
		await Assert.That(row.PremiumRequestCredits).IsEqualTo(MetricValue.Exact(5));
		await Assert.That(row.CostUsd.Availability).IsEqualTo(MetricValueAvailability.Estimate);
		await Assert.That(row.CostUsd.Value).IsEqualTo(0.05);

		var monthly = await store.ReadCopilotPlannerMonthlyMetricsAsync(dayOne, CancellationToken.None);
		await Assert.That(monthly.Count).IsEqualTo(2);
		await Assert.That(monthly[1].Failures).IsEqualTo(1);
		await Assert.That(monthly[1].CostUsd.Availability).IsEqualTo(MetricValueAvailability.Unavailable);

		var emptyMonth = await store.ReadCopilotPlannerMonthlyMetricsAsync(dayOne.AddMonths(2), CancellationToken.None);
		await Assert.That(emptyMonth.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ClaudePlannerMetrics_RecordsAndAggregatesDailyAndMonthlyOutcomes()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.PlannerMetrics;

		var day = new DateTimeOffset(2026, 4, 20, 8, 0, 0, TimeSpan.Zero);

		await store.RecordClaudePlannerMetricAsync(
			new ClaudePlannerMetric
			{
				RecordedAt = day,
				Model = "sonnet",
				ActualModel = "sonnet",
				FallbackModel = "haiku",
				MaxBudgetUsd = 0.50,
				Effort = "high",
				Outcome = ClaudePlannerOutcome.Success,
				Duration = TimeSpan.FromMilliseconds(300),
				PromptBytes = 500,
				ResponseBytes = 250,
				InputTokens = MetricValue.Exact(100),
				OutputTokens = MetricValue.Exact(40),
				ApiDurationMilliseconds = MetricValue.Exact(210),
				CostUsd = DollarValue.Exact(0.12),
			},
			CancellationToken.None);

		await store.RecordClaudePlannerMetricAsync(
			new ClaudePlannerMetric
			{
				RecordedAt = day.AddMinutes(5),
				Model = "sonnet",
				ActualModel = "sonnet",
				FallbackModel = "haiku",
				MaxBudgetUsd = 0.75,
				Effort = "high",
				Outcome = ClaudePlannerOutcome.Budget,
				Duration = TimeSpan.FromMilliseconds(150),
				PromptBytes = 450,
				ResponseBytes = 80,
				InputTokens = MetricValue.Exact(90),
				OutputTokens = MetricValue.Exact(10),
				ApiDurationMilliseconds = MetricValue.Exact(110),
				CostUsd = DollarValue.Exact(0.08),
			},
			CancellationToken.None);

		await store.RecordClaudePlannerMetricAsync(
			new ClaudePlannerMetric
			{
				RecordedAt = day.AddDays(1),
				Model = "sonnet",
				ActualModel = "haiku",
				FallbackModel = "haiku",
				MaxBudgetUsd = 0.50,
				Effort = "high",
				Outcome = ClaudePlannerOutcome.Fallback,
				Duration = TimeSpan.FromMilliseconds(200),
				PromptBytes = 300,
				ResponseBytes = 120,
				InputTokens = MetricValue.Unavailable(),
				OutputTokens = MetricValue.Exact(25),
				ApiDurationMilliseconds = MetricValue.Unavailable(),
				CostUsd = DollarValue.Unavailable(),
			},
			CancellationToken.None);

		var daily = await store.ReadClaudePlannerDailyMetricsAsync(day, CancellationToken.None);
		await Assert.That(daily.Count).IsEqualTo(1);
		var row = daily[0];
		await Assert.That(row.Successes).IsEqualTo(1);
		await Assert.That(row.BudgetFailures).IsEqualTo(1);
		await Assert.That(row.MaxBudgetUsd).IsEqualTo(0.75);
		await Assert.That(row.InputTokens).IsEqualTo(MetricValue.Exact(190));
		await Assert.That(row.OutputTokens).IsEqualTo(MetricValue.Exact(50));
		await Assert.That(row.ApiDurationMilliseconds).IsEqualTo(MetricValue.Exact(320));
		await Assert.That(row.CostUsd.Availability).IsEqualTo(MetricValueAvailability.Exact);
		await Assert.That(Math.Round(row.CostUsd.Value, 4)).IsEqualTo(0.20);

		var monthly = await store.ReadClaudePlannerMonthlyMetricsAsync(day, CancellationToken.None);
		await Assert.That(monthly.Count).IsEqualTo(2);
		await Assert.That(monthly[1].Fallbacks).IsEqualTo(1);
		await Assert.That(monthly[1].ActualModel).IsEqualTo("haiku");
		await Assert.That(monthly[1].InputTokens.Availability).IsEqualTo(MetricValueAvailability.Unavailable);
		await Assert.That(monthly[1].CostUsd.Availability).IsEqualTo(MetricValueAvailability.Unavailable);

		var emptyDay = await store.ReadClaudePlannerDailyMetricsAsync(day.AddDays(5), CancellationToken.None);
		await Assert.That(emptyDay.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ReserveAndSettleSpend_EnforcesDailyWeeklyMonthlyLimitsAndAdjustsSpend()
	{
		var currentUtc = new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero); // Wednesday
		await using var bundle = await OpenStoreBundleAsync(new StorageContractOptions { Now = () => currentUtc });
		var store = bundle.Spend;

		var limits = new SpendLimits(Daily: 1.0, Weekly: 1.5, Monthly: 2.0);

		// Reserve 0.80 on Wednesday (daily remaining becomes 0.20)
		var first = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.80, 0.10, limits),
			CancellationToken.None);
		await Assert.That(first.Id).IsGreaterThan(0);
		await Assert.That(first.Amount).IsEqualTo(0.80);

		// Settle exact spend to 0.25 -> daily remaining is restored to 0.75
		await store.SettleSpendAsync(first.Id, 0.25, CancellationToken.None);

		// Reserve up to 1.00 -> capped by remaining daily limit 0.75
		var second = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 1.00, 0.50, limits),
			CancellationToken.None);
		await Assert.That(second.Amount).IsEqualTo(0.75);

		// Daily budget is exhausted -> SpendLimitExceeded
		var dailyEx = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.ReserveSpendAsync(
				new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.20, 0.05, limits),
				CancellationToken.None));
		await Assert.That(dailyEx!.ErrorCode).IsEqualTo(StorageErrorCode.SpendLimitExceeded);

		// Separate provider/unit is isolated and unaffected
		var otherProvider = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Copilot, SpendUnits.AiCredits, 10, 1, new SpendLimits(20, 0, 0)),
			CancellationToken.None);
		await Assert.That(otherProvider.Amount).IsEqualTo(10);

		// Advance to Thursday (same ISO week): daily resets, weekly used = 1.00, remaining weekly = 0.50
		currentUtc = new DateTimeOffset(2026, 6, 18, 9, 0, 0, TimeSpan.Zero);
		var third = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.90, 0.10, limits),
			CancellationToken.None);
		await Assert.That(third.Amount).IsEqualTo(0.50);

		// Advance to Sunday (same ISO week starting Monday June 15): weekly remaining = 0
		currentUtc = new DateTimeOffset(2026, 6, 21, 23, 0, 0, TimeSpan.Zero);
		var weeklyEx = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.ReserveSpendAsync(
				new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.10, 0.05, limits),
				CancellationToken.None));
		await Assert.That(weeklyEx!.ErrorCode).IsEqualTo(StorageErrorCode.SpendLimitExceeded);

		// Advance to Monday June 22 (new ISO week, same month): monthly used = 1.50, remaining monthly = 0.50
		currentUtc = new DateTimeOffset(2026, 6, 22, 1, 0, 0, TimeSpan.Zero);
		var minExceedEx = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.ReserveSpendAsync(
				new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.80, 0.60, limits),
				CancellationToken.None));
		await Assert.That(minExceedEx!.ErrorCode).IsEqualTo(StorageErrorCode.SpendLimitExceeded);

		var fourth = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.80, 0.25, limits),
			CancellationToken.None);
		await Assert.That(fourth.Amount).IsEqualTo(0.50);

		// Advance to July 1 (new month): full daily limit available again
		currentUtc = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
		var fifth = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.90, 0.10, limits),
			CancellationToken.None);
		await Assert.That(fifth.Amount).IsEqualTo(0.90);
	}

	[Test]
	public async Task ReserveAndSettleSpend_ValidatesInputsAndDisabledLimits()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Spend;

		var disabled = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Copilot, SpendUnits.AiCredits, 30, 30, default),
			CancellationToken.None);
		await Assert.That(disabled.Id).IsEqualTo(0);
		await Assert.That(disabled.Amount).IsEqualTo(30);

		var reservation = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Copilot, SpendUnits.AiCredits, 30, 30, new SpendLimits(100, 0, 0)),
			CancellationToken.None);

		var overSettle = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.SettleSpendAsync(reservation.Id, 31, CancellationToken.None));
		await Assert.That(overSettle!.ErrorCode).IsEqualTo(StorageErrorCode.InvalidRequest);

		var missingSettle = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.SettleSpendAsync(999_999, 1, CancellationToken.None));
		await Assert.That(missingSettle!.ErrorCode).IsEqualTo(StorageErrorCode.InvalidRequest);
	}

	[Test]
	public async Task ReserveSpendAsync_ConcurrentReservationsNeverExceedSpendLimits()
	{
		if (!SupportsConcurrentConnections)
		{
			return;
		}

		var fixedUtc = new DateTimeOffset(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);
		await using var bundle = await OpenStoreBundleAsync(new StorageContractOptions { Now = () => fixedUtc });
		var store = bundle.Spend;

		var limits = new SpendLimits(Daily: 1.00, Weekly: 1.00, Monthly: 1.00);
		var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		const int workerCount = 16;
		var tasks = new Task<(bool Succeeded, double Amount, StorageErrorCode? ErrorCode)>[workerCount];
		for (var i = 0; i < workerCount; i++)
		{
			tasks[i] = Task.Run(async () =>
			{
				await startGate.Task.ConfigureAwait(false);
				try
				{
					var reserved = await store.ReserveSpendAsync(
						new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.25, 0.25, limits),
						CancellationToken.None).ConfigureAwait(false);
					return (true, reserved.Amount, (StorageErrorCode?)null);
				}
				catch (StorageException ex)
				{
					return (false, 0.0, ex.ErrorCode);
				}
			});
		}

		startGate.SetResult();
		var results = await Task.WhenAll(tasks);

		var succeededCount = 0;
		var totalReserved = 0.0;
		var limitExceededCount = 0;

		for (var i = 0; i < results.Length; i++)
		{
			if (results[i].Succeeded)
			{
				succeededCount++;
				totalReserved += results[i].Amount;
			}
			else
			{
				await Assert.That(results[i].ErrorCode).IsEqualTo(StorageErrorCode.SpendLimitExceeded);
				limitExceededCount++;
			}
		}

		await Assert.That(succeededCount).IsEqualTo(4);
		await Assert.That(limitExceededCount).IsEqualTo(workerCount - 4);
		await Assert.That(Math.Round(totalReserved, 6)).IsEqualTo(1.00);
	}
}
