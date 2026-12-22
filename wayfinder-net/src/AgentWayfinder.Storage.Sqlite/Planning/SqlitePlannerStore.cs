using System.Globalization;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Planning;

public sealed class SqlitePlannerStore : ISpendStore, IPlannerMetricsStore
{
	private const string CopilotCostEstimateMethod = "used credits / 100";

	private readonly SqliteContributionSessionStore _store;

	public SqlitePlannerStore(SqliteContributionSessionStore store)
	{
		ArgumentNullException.ThrowIfNull(store);
		_store = store;
	}

	public ValueTask<SpendReservation> ReserveSpendAsync(
		SpendReservationRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		if (string.IsNullOrEmpty(request.Provider) ||
			string.IsNullOrEmpty(request.Unit) ||
			!IsValidNonNegativeFinite(request.MaximumAmount) ||
			!IsValidNonNegativeFinite(request.MinimumAmount) ||
			(request.MaximumAmount > 0 && request.MinimumAmount > request.MaximumAmount) ||
			!IsValidNonNegativeFinite(request.Limits.Daily) ||
			!IsValidNonNegativeFinite(request.Limits.Weekly) ||
			!IsValidNonNegativeFinite(request.Limits.Monthly))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "reserve spend: invalid request");
		}

		if (!request.Limits.IsEnabled)
		{
			return ValueTask.FromResult(new SpendReservation(0, request.MaximumAmount));
		}

		return _store.WithWriteConnectionAsync(
			db => ReserveSpendCore(db, request, _store.UtcNow()),
			cancellationToken);
	}

	public ValueTask SettleSpendAsync(
		long reservationId,
		double exactAmount,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		if (reservationId <= 0 || !IsValidNonNegativeFinite(exactAmount))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "settle spend: invalid reservation or amount");
		}

		return SettleSpendCoreAsync(reservationId, exactAmount, cancellationToken);
	}

	public ValueTask RecordCopilotPlannerMetricAsync(
		CopilotPlannerMetric metric,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(metric);
		cancellationToken.ThrowIfCancellationRequested();

		var normalized = NormalizeCopilotMetric(metric);
		ValidateCopilotMetric(normalized);

		return RecordCopilotMetricCoreAsync(normalized, cancellationToken);
	}

	public ValueTask<IReadOnlyList<CopilotPlannerDailyMetrics>> ReadCopilotPlannerDailyMetricsAsync(
		DateTimeOffset day,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (day == default)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read Copilot planner daily metrics: day is required");
		}

		var utc = day.ToUniversalTime();
		var start = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
		var end = start.AddDays(1);
		var results = _store.WithReadConnection(db => ReadCopilotMetricsCore(db, start, end));
		return ValueTask.FromResult<IReadOnlyList<CopilotPlannerDailyMetrics>>(results);
	}

	public ValueTask<IReadOnlyList<CopilotPlannerDailyMetrics>> ReadCopilotPlannerMonthlyMetricsAsync(
		DateTimeOffset month,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (month == default)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read Copilot planner monthly metrics: month is required");
		}

		var utc = month.ToUniversalTime();
		var start = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
		var end = start.AddMonths(1);
		var results = _store.WithReadConnection(db => ReadCopilotMetricsCore(db, start, end));
		return ValueTask.FromResult<IReadOnlyList<CopilotPlannerDailyMetrics>>(results);
	}

	public ValueTask RecordClaudePlannerMetricAsync(
		ClaudePlannerMetric metric,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(metric);
		cancellationToken.ThrowIfCancellationRequested();

		var normalized = NormalizeClaudeMetric(metric);
		ValidateClaudeMetric(normalized);

		return RecordClaudeMetricCoreAsync(normalized, cancellationToken);
	}

	public ValueTask<IReadOnlyList<ClaudePlannerDailyMetrics>> ReadClaudePlannerDailyMetricsAsync(
		DateTimeOffset day,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (day == default)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read Claude planner daily metrics: day is required");
		}

		var utc = day.ToUniversalTime();
		var start = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
		var end = start.AddDays(1);
		var results = _store.WithReadConnection(db => ReadClaudeMetricsCore(db, start, end));
		return ValueTask.FromResult<IReadOnlyList<ClaudePlannerDailyMetrics>>(results);
	}

	public ValueTask<IReadOnlyList<ClaudePlannerDailyMetrics>> ReadClaudePlannerMonthlyMetricsAsync(
		DateTimeOffset month,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (month == default)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read Claude planner monthly metrics: month is required");
		}

		var utc = month.ToUniversalTime();
		var start = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
		var end = start.AddMonths(1);
		var results = _store.WithReadConnection(db => ReadClaudeMetricsCore(db, start, end));
		return ValueTask.FromResult<IReadOnlyList<ClaudePlannerDailyMetrics>>(results);
	}

	private async ValueTask SettleSpendCoreAsync(
		long reservationId,
		double exactAmount,
		CancellationToken cancellationToken)
	{
		_ = await _store.WithWriteConnectionAsync(
			db =>
			{
				using var stmt = SqliteNative.Prepare(
					db,
					"UPDATE spending_reservations SET amount = ?1 WHERE reservation_id = ?2 AND amount >= ?3;");
				SqliteNative.BindDouble(db, stmt, 1, exactAmount);
				SqliteNative.BindInt64(db, stmt, 2, reservationId);
				SqliteNative.BindDouble(db, stmt, 3, exactAmount);
				SqliteNative.StepDone(db, stmt);

				if (raw.sqlite3_changes(db) != 1)
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						"settle spend: reservation not found or exact amount exceeds reservation");
				}

				return 0;
			},
			cancellationToken).ConfigureAwait(false);
	}

	private async ValueTask RecordCopilotMetricCoreAsync(
		CopilotPlannerMetric metric,
		CancellationToken cancellationToken)
	{
		_ = await _store.WithWriteConnectionAsync(
			db =>
			{
				var utc = metric.RecordedAt.ToUniversalTime();
				using var stmt = SqliteNative.Prepare(
					db,
					"""
					INSERT INTO copilot_planner_metrics (
						recorded_at, day, model, max_ai_credits, outcome, duration_ns, prompt_bytes, response_bytes,
						output_tokens, output_tokens_availability, output_tokens_estimate_method,
						session_total_nano_aiu, session_total_nano_aiu_availability, session_total_nano_aiu_estimate_method,
						actual_model, input_tokens, cache_read_tokens, cache_write_tokens, reasoning_tokens,
						premium_request_credits, user_requests, api_duration_ms
					) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18, ?19, ?20, ?21, ?22);
					""");

				SqliteNative.BindText(db, stmt, 1, utc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
				SqliteNative.BindText(db, stmt, 2, utc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
				SqliteNative.BindText(db, stmt, 3, metric.Model);
				SqliteNative.BindInt(db, stmt, 4, metric.MaxAiCredits);
				SqliteNative.BindText(db, stmt, 5, metric.Outcome);
				SqliteNative.BindInt64(db, stmt, 6, ToNanoseconds(metric.Duration));
				SqliteNative.BindInt64(db, stmt, 7, metric.PromptBytes);
				SqliteNative.BindInt64(db, stmt, 8, metric.ResponseBytes);
				BindMetricValue(db, stmt, 9, metric.OutputTokens);
				SqliteNative.BindText(db, stmt, 10, metric.OutputTokens.Availability);
				SqliteNative.BindText(db, stmt, 11, metric.OutputTokens.EstimateMethod);
				BindMetricValue(db, stmt, 12, metric.SessionTotalNanoAiu);
				SqliteNative.BindText(db, stmt, 13, metric.SessionTotalNanoAiu.Availability);
				SqliteNative.BindText(db, stmt, 14, metric.SessionTotalNanoAiu.EstimateMethod);
				SqliteNative.BindText(db, stmt, 15, metric.ActualModel);
				BindMetricValue(db, stmt, 16, metric.InputTokens);
				BindMetricValue(db, stmt, 17, metric.CacheReadTokens);
				BindMetricValue(db, stmt, 18, metric.CacheWriteTokens);
				BindMetricValue(db, stmt, 19, metric.ReasoningTokens);
				BindMetricValue(db, stmt, 20, metric.PremiumRequestCredits);
				BindMetricValue(db, stmt, 21, metric.UserRequests);
				BindMetricValue(db, stmt, 22, metric.ApiDurationMilliseconds);

				SqliteNative.StepDone(db, stmt);
				return 0;
			},
			cancellationToken).ConfigureAwait(false);
	}

	private async ValueTask RecordClaudeMetricCoreAsync(
		ClaudePlannerMetric metric,
		CancellationToken cancellationToken)
	{
		_ = await _store.WithWriteConnectionAsync(
			db =>
			{
				var utc = metric.RecordedAt.ToUniversalTime();
				using var stmt = SqliteNative.Prepare(
					db,
					"""
					INSERT INTO claude_planner_metrics (
						recorded_at, day, model, actual_model, fallback_model, max_budget_usd, effort, outcome,
						duration_ns, prompt_bytes, response_bytes, input_tokens, input_tokens_availability,
						output_tokens, output_tokens_availability, api_duration_ms, api_duration_ms_availability,
						cost_usd, cost_usd_availability
					) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18, ?19);
					""");

				SqliteNative.BindText(db, stmt, 1, utc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
				SqliteNative.BindText(db, stmt, 2, utc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
				SqliteNative.BindText(db, stmt, 3, metric.Model);
				SqliteNative.BindText(db, stmt, 4, metric.ActualModel);
				SqliteNative.BindText(db, stmt, 5, metric.FallbackModel);
				SqliteNative.BindDouble(db, stmt, 6, metric.MaxBudgetUsd);
				SqliteNative.BindText(db, stmt, 7, metric.Effort);
				SqliteNative.BindText(db, stmt, 8, metric.Outcome);
				SqliteNative.BindInt64(db, stmt, 9, ToNanoseconds(metric.Duration));
				SqliteNative.BindInt64(db, stmt, 10, metric.PromptBytes);
				SqliteNative.BindInt64(db, stmt, 11, metric.ResponseBytes);
				BindMetricValue(db, stmt, 12, metric.InputTokens);
				SqliteNative.BindText(db, stmt, 13, metric.InputTokens.Availability);
				BindMetricValue(db, stmt, 14, metric.OutputTokens);
				SqliteNative.BindText(db, stmt, 15, metric.OutputTokens.Availability);
				BindMetricValue(db, stmt, 16, metric.ApiDurationMilliseconds);
				SqliteNative.BindText(db, stmt, 17, metric.ApiDurationMilliseconds.Availability);
				BindDollarValue(db, stmt, 18, metric.CostUsd);
				SqliteNative.BindText(db, stmt, 19, metric.CostUsd.Availability);

				SqliteNative.StepDone(db, stmt);
				return 0;
			},
			cancellationToken).ConfigureAwait(false);
	}

	private static SpendReservation ReserveSpendCore(
		sqlite3 db,
		SpendReservationRequest request,
		DateTimeOffset nowUtc)
	{
		SqliteNative.Exec(db, "BEGIN IMMEDIATE;");
		try
		{
			var dayStart = new DateTimeOffset(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, TimeSpan.Zero);
			var daysSinceMonday = ((int)nowUtc.DayOfWeek + 6) % 7;
			var weekStart = dayStart.AddDays(-daysSinceMonday);
			var monthStart = new DateTimeOffset(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, TimeSpan.Zero);

			var amount = request.MaximumAmount > 0 ? request.MaximumAmount : double.PositiveInfinity;

			amount = ApplyPeriodLimit(db, request.Provider, request.Unit, request.Limits.Daily, dayStart, amount);
			amount = ApplyPeriodLimit(db, request.Provider, request.Unit, request.Limits.Weekly, weekStart, amount);
			amount = ApplyPeriodLimit(db, request.Provider, request.Unit, request.Limits.Monthly, monthStart, amount);

			if (amount <= 1e-12 || (amount + 1e-12) < request.MinimumAmount || double.IsInfinity(amount))
			{
				throw new StorageException(
					StorageErrorCode.SpendLimitExceeded,
					$"reserve spend: {request.Provider} spend limit exceeded");
			}

			using (var insertStmt = SqliteNative.Prepare(
				db,
				"INSERT INTO spending_reservations (recorded_at, provider, unit, amount) VALUES (?1, ?2, ?3, ?4);"))
			{
				SqliteNative.BindText(db, insertStmt, 1, nowUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
				SqliteNative.BindText(db, insertStmt, 2, request.Provider);
				SqliteNative.BindText(db, insertStmt, 3, request.Unit);
				SqliteNative.BindDouble(db, insertStmt, 4, amount);
				SqliteNative.StepDone(db, insertStmt);
			}

			var id = raw.sqlite3_last_insert_rowid(db);
			SqliteNative.Exec(db, "COMMIT;");
			return new SpendReservation(id, amount);
		}
		catch
		{
			try
			{
				SqliteNative.Exec(db, "ROLLBACK;");
			}
			catch
			{
				// Ignore rollback failure while surfacing the root error.
			}
			throw;
		}
	}

	private static double ApplyPeriodLimit(
		sqlite3 db,
		string provider,
		string unit,
		double limitAmount,
		DateTimeOffset periodStart,
		double currentAmount)
	{
		if (limitAmount <= 0)
		{
			return currentAmount;
		}

		using var stmt = SqliteNative.Prepare(
			db,
			"SELECT COALESCE(SUM(amount), 0) FROM spending_reservations WHERE provider = ?1 AND unit = ?2 AND recorded_at >= ?3;");
		SqliteNative.BindText(db, stmt, 1, provider);
		SqliteNative.BindText(db, stmt, 2, unit);
		SqliteNative.BindText(db, stmt, 3, periodStart.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

		var used = SqliteNative.StepRow(db, stmt) ? SqliteNative.GetDouble(stmt, 0) : 0.0;
		return Math.Min(currentAmount, limitAmount - used);
	}

	private static List<CopilotPlannerDailyMetrics> ReadCopilotMetricsCore(
		sqlite3 db,
		DateTimeOffset start,
		DateTimeOffset end)
	{
		var results = new List<CopilotPlannerDailyMetrics>();
		using var stmt = SqliteNative.Prepare(
			db,
			"""
			SELECT
				day,
				COALESCE(NULLIF(actual_model, ''), model),
				MAX(max_ai_credits),
				SUM(CASE WHEN outcome = 'success' THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome NOT IN ('success', 'timeout') THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome = 'timeout' THEN 1 ELSE 0 END),
				SUM(duration_ns),
				SUM(prompt_bytes),
				SUM(response_bytes),
				COUNT(*),
				SUM(CASE WHEN output_tokens_availability = 'exact' THEN 1 ELSE 0 END),
				COALESCE(SUM(CASE WHEN output_tokens_availability = 'exact' THEN output_tokens ELSE 0 END), 0),
				SUM(CASE WHEN output_tokens_availability = 'estimate' THEN 1 ELSE 0 END),
				COALESCE(SUM(CASE WHEN output_tokens_availability = 'estimate' THEN output_tokens ELSE 0 END), 0),
				COALESCE(MIN(CASE WHEN output_tokens_availability = 'estimate' THEN output_tokens_estimate_method END), ''),
				COUNT(DISTINCT CASE WHEN output_tokens_availability = 'estimate' THEN output_tokens_estimate_method END),
				SUM(CASE WHEN session_total_nano_aiu_availability = 'exact' THEN 1 ELSE 0 END),
				COALESCE(SUM(CASE WHEN session_total_nano_aiu_availability = 'exact' THEN session_total_nano_aiu ELSE 0 END), 0),
				SUM(CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN 1 ELSE 0 END),
				COALESCE(SUM(CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN session_total_nano_aiu ELSE 0 END), 0),
				COALESCE(MIN(CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN session_total_nano_aiu_estimate_method END), ''),
				COUNT(DISTINCT CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN session_total_nano_aiu_estimate_method END),
				COUNT(input_tokens), COALESCE(SUM(input_tokens), 0),
				COUNT(cache_read_tokens), COALESCE(SUM(cache_read_tokens), 0),
				COUNT(cache_write_tokens), COALESCE(SUM(cache_write_tokens), 0),
				COUNT(reasoning_tokens), COALESCE(SUM(reasoning_tokens), 0),
				COUNT(premium_request_credits), COALESCE(SUM(premium_request_credits), 0),
				COUNT(user_requests), COALESCE(SUM(user_requests), 0),
				COUNT(api_duration_ms), COALESCE(SUM(api_duration_ms), 0)
			FROM copilot_planner_metrics
			WHERE day >= ?1 AND day < ?2
			GROUP BY day, COALESCE(NULLIF(actual_model, ''), model)
			ORDER BY day, COALESCE(NULLIF(actual_model, ''), model);
			""");

		SqliteNative.BindText(db, stmt, 1, start.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		SqliteNative.BindText(db, stmt, 2, end.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

		while (SqliteNative.StepRow(db, stmt))
		{
			var dayText = SqliteNative.GetText(stmt, 0);
			var parsedDay = ParseUtcDay(dayText, "Copilot");
			var actualModel = SqliteNative.GetText(stmt, 1);
			var maxAiCredits = SqliteNative.GetInt(stmt, 2);
			var successes = SqliteNative.GetInt(stmt, 3);
			var failures = SqliteNative.GetInt(stmt, 4);
			var timeouts = SqliteNative.GetInt(stmt, 5);
			var durationNs = SqliteNative.GetInt64(stmt, 6);
			var promptBytes = SqliteNative.GetInt64(stmt, 7);
			var responseBytes = SqliteNative.GetInt64(stmt, 8);
			var recordCount = SqliteNative.GetInt(stmt, 9);

			var outputTokens = AggregateMetricValue(
				recordCount,
				SqliteNative.GetInt(stmt, 10),
				SqliteNative.GetInt64(stmt, 11),
				SqliteNative.GetInt(stmt, 12),
				SqliteNative.GetInt64(stmt, 13),
				SqliteNative.GetText(stmt, 14),
				SqliteNative.GetInt(stmt, 15));

			var sessionTotalNanoAiu = AggregateMetricValue(
				recordCount,
				SqliteNative.GetInt(stmt, 16),
				SqliteNative.GetInt64(stmt, 17),
				SqliteNative.GetInt(stmt, 18),
				SqliteNative.GetInt64(stmt, 19),
				SqliteNative.GetText(stmt, 20),
				SqliteNative.GetInt(stmt, 21));

			var inputTokens = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 22), SqliteNative.GetInt64(stmt, 23));
			var cacheReadTokens = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 24), SqliteNative.GetInt64(stmt, 25));
			var cacheWriteTokens = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 26), SqliteNative.GetInt64(stmt, 27));
			var reasoningTokens = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 28), SqliteNative.GetInt64(stmt, 29));
			var premiumRequestCredits = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 30), SqliteNative.GetInt64(stmt, 31));
			var userRequests = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 32), SqliteNative.GetInt64(stmt, 33));
			var apiDurationMs = AggregateExactMetricValue(recordCount, SqliteNative.GetInt(stmt, 34), SqliteNative.GetInt64(stmt, 35));

			results.Add(new CopilotPlannerDailyMetrics
			{
				Day = parsedDay,
				Model = actualModel,
				ActualModel = actualModel,
				MaxAiCredits = maxAiCredits,
				Successes = successes,
				Failures = failures,
				Timeouts = timeouts,
				DurationNs = durationNs,
				PromptBytes = promptBytes,
				ResponseBytes = responseBytes,
				InputTokens = inputTokens,
				OutputTokens = outputTokens,
				CacheReadTokens = cacheReadTokens,
				CacheWriteTokens = cacheWriteTokens,
				ReasoningTokens = reasoningTokens,
				SessionTotalNanoAiu = sessionTotalNanoAiu,
				PremiumRequestCredits = premiumRequestCredits,
				UserRequests = userRequests,
				ApiDurationMilliseconds = apiDurationMs,
				CostUsd = EstimateCopilotCostUsd(premiumRequestCredits),
			});
		}

		return results;
	}

	private static List<ClaudePlannerDailyMetrics> ReadClaudeMetricsCore(
		sqlite3 db,
		DateTimeOffset start,
		DateTimeOffset end)
	{
		var results = new List<ClaudePlannerDailyMetrics>();
		using var stmt = SqliteNative.Prepare(
			db,
			"""
			SELECT
				day,
				model,
				COALESCE(NULLIF(actual_model, ''), model),
				fallback_model,
				MAX(max_budget_usd),
				effort,
				SUM(CASE WHEN outcome = 'success' THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome = 'fallback' THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome = 'timeout' THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome = 'budget' THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome = 'model_unavailable' THEN 1 ELSE 0 END),
				SUM(CASE WHEN outcome = 'unavailable' THEN 1 ELSE 0 END),
				SUM(duration_ns),
				SUM(prompt_bytes),
				SUM(response_bytes),
				COUNT(input_tokens), COALESCE(SUM(input_tokens), 0),
				COUNT(output_tokens), COALESCE(SUM(output_tokens), 0),
				COUNT(api_duration_ms), COALESCE(SUM(api_duration_ms), 0),
				COUNT(cost_usd), COALESCE(SUM(cost_usd), 0)
			FROM claude_planner_metrics
			WHERE day >= ?1 AND day < ?2
			GROUP BY day, model, actual_model, fallback_model, effort
			ORDER BY day, model, effort;
			""");

		SqliteNative.BindText(db, stmt, 1, start.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		SqliteNative.BindText(db, stmt, 2, end.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

		while (SqliteNative.StepRow(db, stmt))
		{
			var parsedDay = ParseUtcDay(SqliteNative.GetText(stmt, 0), "Claude");
			var model = SqliteNative.GetText(stmt, 1);
			var actualModel = SqliteNative.GetText(stmt, 2);
			var fallbackModel = SqliteNative.GetText(stmt, 3);
			var maxBudgetUsd = SqliteNative.GetDouble(stmt, 4);
			var effort = SqliteNative.GetText(stmt, 5);
			var successes = SqliteNative.GetInt(stmt, 6);
			var fallbacks = SqliteNative.GetInt(stmt, 7);
			var timeouts = SqliteNative.GetInt(stmt, 8);
			var budgetFailures = SqliteNative.GetInt(stmt, 9);
			var modelUnavailables = SqliteNative.GetInt(stmt, 10);
			var unavailables = SqliteNative.GetInt(stmt, 11);
			var durationNs = SqliteNative.GetInt64(stmt, 12);
			var promptBytes = SqliteNative.GetInt64(stmt, 13);
			var responseBytes = SqliteNative.GetInt64(stmt, 14);
			var inputCount = SqliteNative.GetInt(stmt, 15);
			var inputTokens = SqliteNative.GetInt64(stmt, 16);
			var outputCount = SqliteNative.GetInt(stmt, 17);
			var outputTokens = SqliteNative.GetInt64(stmt, 18);
			var apiCount = SqliteNative.GetInt(stmt, 19);
			var apiDuration = SqliteNative.GetInt64(stmt, 20);
			var costCount = SqliteNative.GetInt(stmt, 21);
			var costUsd = SqliteNative.GetDouble(stmt, 22);

			var requests = successes + fallbacks + timeouts + budgetFailures + modelUnavailables + unavailables;

			results.Add(new ClaudePlannerDailyMetrics
			{
				Day = parsedDay,
				Model = model,
				ActualModel = actualModel,
				FallbackModel = fallbackModel,
				MaxBudgetUsd = maxBudgetUsd,
				Effort = effort,
				Successes = successes,
				Fallbacks = fallbacks,
				Timeouts = timeouts,
				BudgetFailures = budgetFailures,
				ModelUnavailables = modelUnavailables,
				Unavailables = unavailables,
				DurationNs = durationNs,
				PromptBytes = promptBytes,
				ResponseBytes = responseBytes,
				InputTokens = AggregateExactMetricValue(requests, inputCount, inputTokens),
				OutputTokens = AggregateExactMetricValue(requests, outputCount, outputTokens),
				ApiDurationMilliseconds = AggregateExactMetricValue(requests, apiCount, apiDuration),
				CostUsd = costCount > 0 && costCount == requests
					? DollarValue.Exact(costUsd)
					: DollarValue.Unavailable(),
			});
		}

		return results;
	}

	private static CopilotPlannerMetric NormalizeCopilotMetric(CopilotPlannerMetric metric) =>
		metric with
		{
			InputTokens = NormalizeMetricValue(metric.InputTokens),
			OutputTokens = NormalizeMetricValue(metric.OutputTokens),
			CacheReadTokens = NormalizeMetricValue(metric.CacheReadTokens),
			CacheWriteTokens = NormalizeMetricValue(metric.CacheWriteTokens),
			ReasoningTokens = NormalizeMetricValue(metric.ReasoningTokens),
			SessionTotalNanoAiu = NormalizeMetricValue(metric.SessionTotalNanoAiu),
			PremiumRequestCredits = NormalizeMetricValue(metric.PremiumRequestCredits),
			UserRequests = NormalizeMetricValue(metric.UserRequests),
			ApiDurationMilliseconds = NormalizeMetricValue(metric.ApiDurationMilliseconds),
		};

	private static ClaudePlannerMetric NormalizeClaudeMetric(ClaudePlannerMetric metric) =>
		metric with
		{
			InputTokens = NormalizeMetricValue(metric.InputTokens),
			OutputTokens = NormalizeMetricValue(metric.OutputTokens),
			ApiDurationMilliseconds = NormalizeMetricValue(metric.ApiDurationMilliseconds),
			CostUsd = NormalizeDollarValue(metric.CostUsd),
		};

	private static MetricValue NormalizeMetricValue(MetricValue value) =>
		string.IsNullOrEmpty(value.Availability) && value.Value == 0 && string.IsNullOrEmpty(value.EstimateMethod)
			? MetricValue.Unavailable()
			: value;

	private static DollarValue NormalizeDollarValue(DollarValue value) =>
		string.IsNullOrEmpty(value.Availability) && value.Value == 0 && string.IsNullOrEmpty(value.EstimateMethod)
			? DollarValue.Unavailable()
			: value;

	private static void ValidateCopilotMetric(CopilotPlannerMetric metric)
	{
		if (metric.RecordedAt == default ||
			string.IsNullOrEmpty(metric.Model) ||
			metric.MaxAiCredits < 1 ||
			metric.Duration < TimeSpan.Zero ||
			metric.PromptBytes < 0 ||
			metric.ResponseBytes < 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "record Copilot planner metric: invalid metric fields");
		}

		if (!string.Equals(metric.Outcome, CopilotPlannerOutcome.Success, StringComparison.Ordinal) &&
			!string.Equals(metric.Outcome, CopilotPlannerOutcome.Failure, StringComparison.Ordinal) &&
			!string.Equals(metric.Outcome, CopilotPlannerOutcome.Timeout, StringComparison.Ordinal))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"record Copilot planner metric: unsupported outcome \"{metric.Outcome}\"");
		}

		if (!IsValidMetricValue(metric.InputTokens) ||
			!IsValidMetricValue(metric.OutputTokens) ||
			!IsValidMetricValue(metric.CacheReadTokens) ||
			!IsValidMetricValue(metric.CacheWriteTokens) ||
			!IsValidMetricValue(metric.ReasoningTokens) ||
			!IsValidMetricValue(metric.SessionTotalNanoAiu) ||
			!IsValidMetricValue(metric.PremiumRequestCredits) ||
			!IsValidMetricValue(metric.UserRequests) ||
			!IsValidMetricValue(metric.ApiDurationMilliseconds))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "record Copilot planner metric: invalid metric value");
		}
	}

	private static void ValidateClaudeMetric(ClaudePlannerMetric metric)
	{
		if (metric.RecordedAt == default ||
			string.IsNullOrEmpty(metric.Model) ||
			string.IsNullOrEmpty(metric.Outcome) ||
			metric.Duration < TimeSpan.Zero ||
			metric.PromptBytes < 0 ||
			metric.ResponseBytes < 0 ||
			!IsValidNonNegativeFinite(metric.MaxBudgetUsd))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"record Claude planner metric: recorded time, model, and outcome are required");
		}

		if (!IsValidMetricValue(metric.InputTokens) ||
			!IsValidMetricValue(metric.OutputTokens) ||
			!IsValidMetricValue(metric.ApiDurationMilliseconds) ||
			!IsValidDollarValue(metric.CostUsd))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "record Claude planner metric: invalid metric value");
		}
	}

	private static bool IsValidMetricValue(MetricValue value)
	{
		if (value.Value < 0)
		{
			return false;
		}

		return value.Availability switch
		{
			MetricValueAvailability.Exact or MetricValueAvailability.Unavailable => string.IsNullOrEmpty(value.EstimateMethod),
			MetricValueAvailability.Estimate => !string.IsNullOrEmpty(value.EstimateMethod),
			_ => false,
		};
	}

	private static bool IsValidDollarValue(DollarValue value)
	{
		if (!IsValidNonNegativeFinite(value.Value))
		{
			return false;
		}

		return value.Availability switch
		{
			MetricValueAvailability.Exact or MetricValueAvailability.Unavailable => string.IsNullOrEmpty(value.EstimateMethod),
			MetricValueAvailability.Estimate => !string.IsNullOrEmpty(value.EstimateMethod),
			_ => false,
		};
	}

	private static void BindMetricValue(sqlite3 db, sqlite3_stmt stmt, int index, MetricValue value)
	{
		if (string.Equals(value.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal) ||
			string.Equals(value.Availability, MetricValueAvailability.Estimate, StringComparison.Ordinal))
		{
			SqliteNative.BindInt64(db, stmt, index, value.Value);
		}
		else
		{
			SqliteNative.BindNull(db, stmt, index);
		}
	}

	private static void BindDollarValue(sqlite3 db, sqlite3_stmt stmt, int index, DollarValue value)
	{
		if (string.Equals(value.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal) ||
			string.Equals(value.Availability, MetricValueAvailability.Estimate, StringComparison.Ordinal))
		{
			SqliteNative.BindDouble(db, stmt, index, value.Value);
		}
		else
		{
			SqliteNative.BindNull(db, stmt, index);
		}
	}

	private static MetricValue AggregateMetricValue(
		int recordCount,
		int exactCount,
		long exactValue,
		int estimatedCount,
		long estimatedValue,
		string estimateMethod,
		int estimateMethodCount)
	{
		if (recordCount > 0 && recordCount == exactCount)
		{
			return MetricValue.Exact(exactValue);
		}
		if (recordCount > 0 && recordCount == estimatedCount && estimateMethodCount == 1)
		{
			return MetricValue.Estimate(estimatedValue, estimateMethod);
		}
		return MetricValue.Unavailable();
	}

	private static MetricValue AggregateExactMetricValue(int recordCount, int exactCount, long value) =>
		recordCount > 0 && recordCount == exactCount
			? MetricValue.Exact(value)
			: MetricValue.Unavailable();

	private static DollarValue EstimateCopilotCostUsd(MetricValue credits) =>
		string.Equals(credits.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal)
			? new DollarValue(credits.Value / 100.0, MetricValueAvailability.Estimate, CopilotCostEstimateMethod)
			: DollarValue.Unavailable();

	private static DateTimeOffset ParseUtcDay(string dayText, string providerName)
	{
		if (!DateOnly.TryParseExact(dayText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
		{
			throw new StorageException(
				StorageErrorCode.Unknown,
				$"read {providerName} planner metrics: invalid day value \"{dayText}\"");
		}
		return new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.Zero);
	}

	private static long ToNanoseconds(TimeSpan duration) => duration.Ticks * 100L;

	private static bool IsValidNonNegativeFinite(double value) =>
		!double.IsNaN(value) && !double.IsInfinity(value) && value >= 0;
}
