using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Planning;

public sealed class SpendingGovernance
{
	public SpendingGovernance(SpendLimits copilot, SpendLimits claude)
	{
		ValidateLimits(PlannerProviderNames.Copilot, copilot);
		ValidateLimits(PlannerProviderNames.Claude, claude);
		Copilot = copilot;
		Claude = claude;
	}

	public static SpendingGovernance Unlimited { get; } = new(default, default);

	public SpendLimits Copilot { get; }

	public SpendLimits Claude { get; }

	public static SpendingGovernance FromConfig(SpendingConfig? config)
	{
		if (config is null)
		{
			return Unlimited;
		}

		var copilot = config.Copilot is not null
			? new SpendLimits(
				config.Copilot.DailyAiCredits ?? 0,
				config.Copilot.WeeklyAiCredits ?? 0,
				config.Copilot.MonthlyAiCredits ?? 0)
			: default;

		var claude = config.Claude is not null
			? new SpendLimits(
				config.Claude.DailyUsd ?? 0,
				config.Claude.WeeklyUsd ?? 0,
				config.Claude.MonthlyUsd ?? 0)
			: default;

		return new SpendingGovernance(copilot, claude);
	}

	public SpendLimits GetLimits(string provider) =>
		string.Equals(provider, PlannerProviderNames.Claude, StringComparison.Ordinal)
			? Claude
			: Copilot;

	public static string GetUnit(string provider) =>
		string.Equals(provider, PlannerProviderNames.Claude, StringComparison.Ordinal)
			? SpendUnits.Usd
			: SpendUnits.AiCredits;

	public void ValidateStoreRequirement(string provider, ISpendStore? store)
	{
		if (store is null && GetLimits(provider).IsEnabled)
		{
			throw new InvalidOperationException(
				$"A spending store is required for configured {provider} spending limits.");
		}
	}

	public async ValueTask<SpendReservation> ReserveAsync(
		ISpendStore? store,
		string provider,
		double maximumAmount,
		double minimumAmount,
		CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(provider);
		var limits = GetLimits(provider);
		if (!limits.IsEnabled)
		{
			return new SpendReservation(0, maximumAmount);
		}

		if (store is null)
		{
			throw new InvalidOperationException(
				$"A spending store is required for configured {provider} spending limits.");
		}

		try
		{
			return await store.ReserveSpendAsync(
				new SpendReservationRequest(
					provider,
					GetUnit(provider),
					maximumAmount,
					minimumAmount,
					limits),
				cancellationToken).ConfigureAwait(false);
		}
		catch (StorageException ex) when (ex.ErrorCode == StorageErrorCode.SpendLimitExceeded)
		{
			throw new PlannerException(
				PlannerErrorKind.SpendLimitExceeded,
				$"ask planning {provider} spending limit: {ex.Message}",
				ex);
		}
	}

	public static ValueTask SettleAsync(
		ISpendStore? store,
		SpendReservation reservation,
		double exactAmount,
		CancellationToken cancellationToken)
	{
		if (store is null || reservation.Id == 0)
		{
			return ValueTask.CompletedTask;
		}

		return store.SettleSpendAsync(reservation.Id, exactAmount, cancellationToken);
	}

	private static void ValidateLimits(string provider, SpendLimits limits)
	{
		ValidatePeriodLimit(provider, "daily", limits.Daily);
		ValidatePeriodLimit(provider, "weekly", limits.Weekly);
		ValidatePeriodLimit(provider, "monthly", limits.Monthly);
	}

	private static void ValidatePeriodLimit(string provider, string period, double limit)
	{
		if (limit < 0 || double.IsNaN(limit) || double.IsInfinity(limit))
		{
			throw new ArgumentException(
				$"Invalid {provider} {period} spending limit: use a nonnegative finite number.");
		}
	}
}
