using AgentWayfinder.Core.Planning;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using AgentWayfinder.Storage.Sqlite.Planning;

namespace AgentWayfinder.Tests.Planning;

public sealed class PlanningSqliteStoreTests
{
	[Test]
	public async Task SqlitePlannerStore_WorksOverSharedInMemoryConnection()
	{
		var currentUtc = new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero);
		using var sessionStore = SqliteContributionSessionStore.Open(
			":memory:",
			new SqliteStoreOptions { Now = () => currentUtc });
		var store = new SqlitePlannerStore(sessionStore);

		var reservation = await store.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.50, 0.10, new SpendLimits(1.0, 2.0, 5.0)),
			CancellationToken.None);
		await Assert.That(reservation.Id).IsGreaterThan(0);
		await Assert.That(reservation.Amount).IsEqualTo(0.50);

		await store.SettleSpendAsync(reservation.Id, 0.20, CancellationToken.None);

		await store.RecordCopilotPlannerMetricAsync(
			new CopilotPlannerMetric
			{
				RecordedAt = currentUtc,
				Model = "auto",
				ActualModel = "gpt-5.6-luna",
				MaxAiCredits = 30,
				Outcome = CopilotPlannerOutcome.Success,
				Duration = TimeSpan.FromMilliseconds(120),
				PromptBytes = 200,
				ResponseBytes = 100,
				InputTokens = MetricValue.Exact(50),
				OutputTokens = MetricValue.Exact(25),
			},
			CancellationToken.None);

		var daily = await store.ReadCopilotPlannerDailyMetricsAsync(currentUtc, CancellationToken.None);
		await Assert.That(daily.Count).IsEqualTo(1);
		await Assert.That(daily[0].Successes).IsEqualTo(1);
	}
}
