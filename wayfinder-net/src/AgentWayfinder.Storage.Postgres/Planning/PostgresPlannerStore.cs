using System.Globalization;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Graph;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Planning;

public sealed class PostgresPlannerStore : ISpendStore, IPlannerMetricsStore
{
	private const string CopilotCostEstimateMethod = "used credits / 100";

	private readonly PostgresDatabase _database;

	public PostgresPlannerStore(PostgresGraphStore graphStore)
		: this(ValidateGraphStore(graphStore))
	{
	}

	internal PostgresPlannerStore(PostgresDatabase database)
	{
		ArgumentNullException.ThrowIfNull(database);
		_database = database;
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

		return ReserveSpendCoreAsync(request, cancellationToken);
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
		return ReadCopilotMetricsCoreAsync(start, end, cancellationToken);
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
		return ReadCopilotMetricsCoreAsync(start, end, cancellationToken);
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
		return ReadClaudeMetricsCoreAsync(start, end, cancellationToken);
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
		return ReadClaudeMetricsCoreAsync(start, end, cancellationToken);
	}

	private async ValueTask<SpendReservation> ReserveSpendCoreAsync(
		SpendReservationRequest request,
		CancellationToken cancellationToken)
	{
		return await _database.ExecuteInTransactionAsync(
			async (conn, tx, ct) =>
			{
				await _database.AcquireSpendLockAsync(conn, tx, request.Provider, request.Unit, ct).ConfigureAwait(false);

				var nowUtc = _database.UtcNow();
				var dayStart = new DateTimeOffset(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, TimeSpan.Zero);
				var daysSinceMonday = ((int)nowUtc.DayOfWeek + 6) % 7;
				var weekStart = dayStart.AddDays(-daysSinceMonday);
				var monthStart = new DateTimeOffset(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, TimeSpan.Zero);

				var amount = request.MaximumAmount > 0 ? request.MaximumAmount : double.PositiveInfinity;

				amount = await ApplyPeriodLimitAsync(
					conn,
					tx,
					request.Provider,
					request.Unit,
					request.Limits.Daily,
					dayStart,
					amount,
					ct).ConfigureAwait(false);
				amount = await ApplyPeriodLimitAsync(
					conn,
					tx,
					request.Provider,
					request.Unit,
					request.Limits.Weekly,
					weekStart,
					amount,
					ct).ConfigureAwait(false);
				amount = await ApplyPeriodLimitAsync(
					conn,
					tx,
					request.Provider,
					request.Unit,
					request.Limits.Monthly,
					monthStart,
					amount,
					ct).ConfigureAwait(false);

				if (amount <= 1e-12 || (amount + 1e-12) < request.MinimumAmount || double.IsInfinity(amount))
				{
					throw new StorageException(
						StorageErrorCode.SpendLimitExceeded,
						$"reserve spend: {request.Provider} spend limit exceeded");
				}

				await using var insertCmd = PostgresDatabase.CreateCommand(
					conn,
					tx,
					"""
					INSERT INTO spending_reservations (recorded_at, provider, unit, amount)
					VALUES (@recordedAt, @provider, @unit, @amount)
					RETURNING reservation_id;
					""");
				insertCmd.Parameters.Add(new NpgsqlParameter("recordedAt", NpgsqlDbType.TimestampTz)
				{
					Value = nowUtc.ToUniversalTime(),
				});
				insertCmd.Parameters.AddWithValue("provider", request.Provider);
				insertCmd.Parameters.AddWithValue("unit", request.Unit);
				insertCmd.Parameters.AddWithValue("amount", amount);

				var scalar = await insertCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
				var id = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
				return new SpendReservation(id, amount);
			},
			cancellationToken).ConfigureAwait(false);
	}

	private static async Task<double> ApplyPeriodLimitAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string provider,
		string unit,
		double limitAmount,
		DateTimeOffset periodStart,
		double currentAmount,
		CancellationToken ct)
	{
		if (limitAmount <= 0)
		{
			return currentAmount;
		}

		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			tx,
			"""
			SELECT COALESCE(SUM(amount), 0.0)::double precision
			FROM spending_reservations
			WHERE provider = @provider AND unit = @unit AND recorded_at >= @periodStart;
			""");
		cmd.Parameters.AddWithValue("provider", provider);
		cmd.Parameters.AddWithValue("unit", unit);
		cmd.Parameters.Add(new NpgsqlParameter("periodStart", NpgsqlDbType.TimestampTz)
		{
			Value = periodStart.ToUniversalTime(),
		});

		var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
		var used = scalar is not null and not DBNull
			? Convert.ToDouble(scalar, CultureInfo.InvariantCulture)
			: 0.0;
		return Math.Min(currentAmount, limitAmount - used);
	}

	private async ValueTask SettleSpendCoreAsync(
		long reservationId,
		double exactAmount,
		CancellationToken cancellationToken)
	{
		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"UPDATE spending_reservations SET amount = @exactAmount WHERE reservation_id = @reservationId AND amount >= @exactAmount;");
		cmd.Parameters.AddWithValue("exactAmount", exactAmount);
		cmd.Parameters.AddWithValue("reservationId", reservationId);

		var rowsAffected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		if (rowsAffected != 1)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"settle spend: reservation not found or exact amount exceeds reservation");
		}
	}

	private async ValueTask RecordCopilotMetricCoreAsync(
		CopilotPlannerMetric metric,
		CancellationToken cancellationToken)
	{
		var utc = metric.RecordedAt.ToUniversalTime();

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			INSERT INTO copilot_planner_metrics (
				recorded_at, day, model, max_ai_credits, outcome, duration_ns, prompt_bytes, response_bytes,
				output_tokens, output_tokens_availability, output_tokens_estimate_method,
				session_total_nano_aiu, session_total_nano_aiu_availability, session_total_nano_aiu_estimate_method,
				actual_model, input_tokens, cache_read_tokens, cache_write_tokens, reasoning_tokens,
				premium_request_credits, user_requests, api_duration_ms
			) VALUES (
				@recordedAt, @day, @model, @maxAiCredits, @outcome, @durationNs, @promptBytes, @responseBytes,
				@outputTokens, @outputTokensAvailability, @outputTokensEstimateMethod,
				@sessionTotalNanoAiu, @sessionTotalNanoAiuAvailability, @sessionTotalNanoAiuEstimateMethod,
				@actualModel, @inputTokens, @cacheReadTokens, @cacheWriteTokens, @reasoningTokens,
				@premiumRequestCredits, @userRequests, @apiDurationMs);
			""");
		cmd.Parameters.Add(new NpgsqlParameter("recordedAt", NpgsqlDbType.TimestampTz) { Value = utc });
		cmd.Parameters.AddWithValue("day", utc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		cmd.Parameters.AddWithValue("model", metric.Model);
		cmd.Parameters.AddWithValue("maxAiCredits", metric.MaxAiCredits);
		cmd.Parameters.AddWithValue("outcome", metric.Outcome);
		cmd.Parameters.AddWithValue("durationNs", ToNanoseconds(metric.Duration));
		cmd.Parameters.AddWithValue("promptBytes", metric.PromptBytes);
		cmd.Parameters.AddWithValue("responseBytes", metric.ResponseBytes);
		cmd.Parameters.Add(CreateMetricParameter("outputTokens", metric.OutputTokens));
		cmd.Parameters.AddWithValue("outputTokensAvailability", metric.OutputTokens.Availability);
		cmd.Parameters.AddWithValue("outputTokensEstimateMethod", metric.OutputTokens.EstimateMethod ?? string.Empty);
		cmd.Parameters.Add(CreateMetricParameter("sessionTotalNanoAiu", metric.SessionTotalNanoAiu));
		cmd.Parameters.AddWithValue("sessionTotalNanoAiuAvailability", metric.SessionTotalNanoAiu.Availability);
		cmd.Parameters.AddWithValue("sessionTotalNanoAiuEstimateMethod", metric.SessionTotalNanoAiu.EstimateMethod ?? string.Empty);
		cmd.Parameters.AddWithValue("actualModel", metric.ActualModel ?? string.Empty);
		cmd.Parameters.Add(CreateMetricParameter("inputTokens", metric.InputTokens));
		cmd.Parameters.Add(CreateMetricParameter("cacheReadTokens", metric.CacheReadTokens));
		cmd.Parameters.Add(CreateMetricParameter("cacheWriteTokens", metric.CacheWriteTokens));
		cmd.Parameters.Add(CreateMetricParameter("reasoningTokens", metric.ReasoningTokens));
		cmd.Parameters.Add(CreateMetricParameter("premiumRequestCredits", metric.PremiumRequestCredits));
		cmd.Parameters.Add(CreateMetricParameter("userRequests", metric.UserRequests));
		cmd.Parameters.Add(CreateMetricParameter("apiDurationMs", metric.ApiDurationMilliseconds));

		_ = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	private async ValueTask RecordClaudeMetricCoreAsync(
		ClaudePlannerMetric metric,
		CancellationToken cancellationToken)
	{
		var utc = metric.RecordedAt.ToUniversalTime();

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			INSERT INTO claude_planner_metrics (
				recorded_at, day, model, actual_model, fallback_model, max_budget_usd, effort, outcome,
				duration_ns, prompt_bytes, response_bytes, input_tokens, input_tokens_availability,
				output_tokens, output_tokens_availability, api_duration_ms, api_duration_ms_availability,
				cost_usd, cost_usd_availability
			) VALUES (
				@recordedAt, @day, @model, @actualModel, @fallbackModel, @maxBudgetUsd, @effort, @outcome,
				@durationNs, @promptBytes, @responseBytes, @inputTokens, @inputTokensAvailability,
				@outputTokens, @outputTokensAvailability, @apiDurationMs, @apiDurationMsAvailability,
				@costUsd, @costUsdAvailability);
			""");
		cmd.Parameters.Add(new NpgsqlParameter("recordedAt", NpgsqlDbType.TimestampTz) { Value = utc });
		cmd.Parameters.AddWithValue("day", utc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		cmd.Parameters.AddWithValue("model", metric.Model);
		cmd.Parameters.AddWithValue("actualModel", metric.ActualModel ?? string.Empty);
		cmd.Parameters.AddWithValue("fallbackModel", metric.FallbackModel ?? string.Empty);
		cmd.Parameters.AddWithValue("maxBudgetUsd", metric.MaxBudgetUsd);
		cmd.Parameters.AddWithValue("effort", metric.Effort ?? string.Empty);
		cmd.Parameters.AddWithValue("outcome", metric.Outcome);
		cmd.Parameters.AddWithValue("durationNs", ToNanoseconds(metric.Duration));
		cmd.Parameters.AddWithValue("promptBytes", metric.PromptBytes);
		cmd.Parameters.AddWithValue("responseBytes", metric.ResponseBytes);
		cmd.Parameters.Add(CreateMetricParameter("inputTokens", metric.InputTokens));
		cmd.Parameters.AddWithValue("inputTokensAvailability", metric.InputTokens.Availability);
		cmd.Parameters.Add(CreateMetricParameter("outputTokens", metric.OutputTokens));
		cmd.Parameters.AddWithValue("outputTokensAvailability", metric.OutputTokens.Availability);
		cmd.Parameters.Add(CreateMetricParameter("apiDurationMs", metric.ApiDurationMilliseconds));
		cmd.Parameters.AddWithValue("apiDurationMsAvailability", metric.ApiDurationMilliseconds.Availability);
		cmd.Parameters.Add(CreateDollarParameter("costUsd", metric.CostUsd));
		cmd.Parameters.AddWithValue("costUsdAvailability", metric.CostUsd.Availability);

		_ = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	private async ValueTask<IReadOnlyList<CopilotPlannerDailyMetrics>> ReadCopilotMetricsCoreAsync(
		DateTimeOffset start,
		DateTimeOffset end,
		CancellationToken cancellationToken)
	{
		var results = new List<CopilotPlannerDailyMetrics>();
		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT
				day,
				COALESCE(NULLIF(actual_model, ''), model),
				MAX(max_ai_credits)::integer,
				SUM(CASE WHEN outcome = 'success' THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome NOT IN ('success', 'timeout') THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome = 'timeout' THEN 1 ELSE 0 END)::integer,
				COALESCE(SUM(duration_ns), 0)::bigint,
				COALESCE(SUM(prompt_bytes), 0)::bigint,
				COALESCE(SUM(response_bytes), 0)::bigint,
				COUNT(*)::integer,
				SUM(CASE WHEN output_tokens_availability = 'exact' THEN 1 ELSE 0 END)::integer,
				COALESCE(SUM(CASE WHEN output_tokens_availability = 'exact' THEN output_tokens ELSE 0 END), 0)::bigint,
				SUM(CASE WHEN output_tokens_availability = 'estimate' THEN 1 ELSE 0 END)::integer,
				COALESCE(SUM(CASE WHEN output_tokens_availability = 'estimate' THEN output_tokens ELSE 0 END), 0)::bigint,
				COALESCE(MIN(CASE WHEN output_tokens_availability = 'estimate' THEN output_tokens_estimate_method END), ''),
				COUNT(DISTINCT CASE WHEN output_tokens_availability = 'estimate' THEN output_tokens_estimate_method END)::integer,
				SUM(CASE WHEN session_total_nano_aiu_availability = 'exact' THEN 1 ELSE 0 END)::integer,
				COALESCE(SUM(CASE WHEN session_total_nano_aiu_availability = 'exact' THEN session_total_nano_aiu ELSE 0 END), 0)::bigint,
				SUM(CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN 1 ELSE 0 END)::integer,
				COALESCE(SUM(CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN session_total_nano_aiu ELSE 0 END), 0)::bigint,
				COALESCE(MIN(CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN session_total_nano_aiu_estimate_method END), ''),
				COUNT(DISTINCT CASE WHEN session_total_nano_aiu_availability = 'estimate' THEN session_total_nano_aiu_estimate_method END)::integer,
				COUNT(input_tokens)::integer, COALESCE(SUM(input_tokens), 0)::bigint,
				COUNT(cache_read_tokens)::integer, COALESCE(SUM(cache_read_tokens), 0)::bigint,
				COUNT(cache_write_tokens)::integer, COALESCE(SUM(cache_write_tokens), 0)::bigint,
				COUNT(reasoning_tokens)::integer, COALESCE(SUM(reasoning_tokens), 0)::bigint,
				COUNT(premium_request_credits)::integer, COALESCE(SUM(premium_request_credits), 0)::bigint,
				COUNT(user_requests)::integer, COALESCE(SUM(user_requests), 0)::bigint,
				COUNT(api_duration_ms)::integer, COALESCE(SUM(api_duration_ms), 0)::bigint
			FROM copilot_planner_metrics
			WHERE day >= @startDay AND day < @endDay
			GROUP BY day, COALESCE(NULLIF(actual_model, ''), model)
			ORDER BY day COLLATE "C", COALESCE(NULLIF(actual_model, ''), model) COLLATE "C";
			""");
		cmd.Parameters.AddWithValue("startDay", start.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		cmd.Parameters.AddWithValue("endDay", end.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var parsedDay = ParseUtcDay(reader.GetString(0), "Copilot");
			var actualModel = reader.GetString(1);
			var maxAiCredits = reader.GetInt32(2);
			var successes = reader.GetInt32(3);
			var failures = reader.GetInt32(4);
			var timeouts = reader.GetInt32(5);
			var durationNs = reader.GetInt64(6);
			var promptBytes = reader.GetInt64(7);
			var responseBytes = reader.GetInt64(8);
			var recordCount = reader.GetInt32(9);

			var outputTokens = AggregateMetricValue(
				recordCount,
				reader.GetInt32(10),
				reader.GetInt64(11),
				reader.GetInt32(12),
				reader.GetInt64(13),
				reader.GetString(14),
				reader.GetInt32(15));

			var sessionTotalNanoAiu = AggregateMetricValue(
				recordCount,
				reader.GetInt32(16),
				reader.GetInt64(17),
				reader.GetInt32(18),
				reader.GetInt64(19),
				reader.GetString(20),
				reader.GetInt32(21));

			var inputTokens = AggregateExactMetricValue(recordCount, reader.GetInt32(22), reader.GetInt64(23));
			var cacheReadTokens = AggregateExactMetricValue(recordCount, reader.GetInt32(24), reader.GetInt64(25));
			var cacheWriteTokens = AggregateExactMetricValue(recordCount, reader.GetInt32(26), reader.GetInt64(27));
			var reasoningTokens = AggregateExactMetricValue(recordCount, reader.GetInt32(28), reader.GetInt64(29));
			var premiumRequestCredits = AggregateExactMetricValue(recordCount, reader.GetInt32(30), reader.GetInt64(31));
			var userRequests = AggregateExactMetricValue(recordCount, reader.GetInt32(32), reader.GetInt64(33));
			var apiDurationMs = AggregateExactMetricValue(recordCount, reader.GetInt32(34), reader.GetInt64(35));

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

	private async ValueTask<IReadOnlyList<ClaudePlannerDailyMetrics>> ReadClaudeMetricsCoreAsync(
		DateTimeOffset start,
		DateTimeOffset end,
		CancellationToken cancellationToken)
	{
		var results = new List<ClaudePlannerDailyMetrics>();
		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT
				day,
				model,
				COALESCE(NULLIF(actual_model, ''), model),
				fallback_model,
				MAX(max_budget_usd)::double precision,
				effort,
				SUM(CASE WHEN outcome = 'success' THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome = 'fallback' THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome = 'timeout' THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome = 'budget' THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome = 'model_unavailable' THEN 1 ELSE 0 END)::integer,
				SUM(CASE WHEN outcome = 'unavailable' THEN 1 ELSE 0 END)::integer,
				COALESCE(SUM(duration_ns), 0)::bigint,
				COALESCE(SUM(prompt_bytes), 0)::bigint,
				COALESCE(SUM(response_bytes), 0)::bigint,
				COUNT(input_tokens)::integer, COALESCE(SUM(input_tokens), 0)::bigint,
				COUNT(output_tokens)::integer, COALESCE(SUM(output_tokens), 0)::bigint,
				COUNT(api_duration_ms)::integer, COALESCE(SUM(api_duration_ms), 0)::bigint,
				COUNT(cost_usd)::integer, COALESCE(SUM(cost_usd), 0.0)::double precision
			FROM claude_planner_metrics
			WHERE day >= @startDay AND day < @endDay
			GROUP BY day, model, actual_model, fallback_model, effort
			ORDER BY day COLLATE "C", model COLLATE "C", effort COLLATE "C";
			""");
		cmd.Parameters.AddWithValue("startDay", start.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		cmd.Parameters.AddWithValue("endDay", end.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var parsedDay = ParseUtcDay(reader.GetString(0), "Claude");
			var model = reader.GetString(1);
			var actualModel = reader.GetString(2);
			var fallbackModel = reader.GetString(3);
			var maxBudgetUsd = reader.GetDouble(4);
			var effort = reader.GetString(5);
			var successes = reader.GetInt32(6);
			var fallbacks = reader.GetInt32(7);
			var timeouts = reader.GetInt32(8);
			var budgetFailures = reader.GetInt32(9);
			var modelUnavailables = reader.GetInt32(10);
			var unavailables = reader.GetInt32(11);
			var durationNs = reader.GetInt64(12);
			var promptBytes = reader.GetInt64(13);
			var responseBytes = reader.GetInt64(14);
			var inputCount = reader.GetInt32(15);
			var inputTokens = reader.GetInt64(16);
			var outputCount = reader.GetInt32(17);
			var outputTokens = reader.GetInt64(18);
			var apiCount = reader.GetInt32(19);
			var apiDuration = reader.GetInt64(20);
			var costCount = reader.GetInt32(21);
			var costUsd = reader.GetDouble(22);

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

	private static NpgsqlParameter CreateMetricParameter(string name, MetricValue value)
	{
		var hasValue = string.Equals(value.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal) ||
			string.Equals(value.Availability, MetricValueAvailability.Estimate, StringComparison.Ordinal);
		return new NpgsqlParameter(name, NpgsqlDbType.Bigint)
		{
			Value = hasValue ? value.Value : DBNull.Value,
		};
	}

	private static NpgsqlParameter CreateDollarParameter(string name, DollarValue value)
	{
		var hasValue = string.Equals(value.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal) ||
			string.Equals(value.Availability, MetricValueAvailability.Estimate, StringComparison.Ordinal);
		return new NpgsqlParameter(name, NpgsqlDbType.Double)
		{
			Value = hasValue ? value.Value : DBNull.Value,
		};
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

	private static PostgresDatabase ValidateGraphStore(PostgresGraphStore graphStore)
	{
		ArgumentNullException.ThrowIfNull(graphStore);
		return graphStore.Database;
	}
}
