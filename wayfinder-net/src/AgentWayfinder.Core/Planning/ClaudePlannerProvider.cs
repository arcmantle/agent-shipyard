using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentWayfinder.Core.Planning;

public sealed class ClaudePlannerProvider : IPlannerProvider
{
	private static readonly string[] ModelUnavailableMarkers =
	[
		"not available",
		"unavailable",
		"not found",
		"unsupported",
		"not supported",
		"invalid",
	];

	private readonly ClaudePlannerOptions _options;
	private readonly IProcessRunner _processRunner;
	private readonly SpendingGovernance _spending;
	private readonly ISpendStore? _spendStore;
	private readonly IPlannerMetricsStore? _metricsStore;
	private readonly Func<DateTimeOffset> _now;
	private readonly GraphRetrievalCapabilities _capabilities;

	public ClaudePlannerProvider(
		ClaudePlannerOptions options,
		IProcessRunner processRunner,
		SpendingGovernance? spending = null,
		ISpendStore? spendStore = null,
		IPlannerMetricsStore? metricsStore = null,
		Func<DateTimeOffset>? now = null,
		GraphRetrievalCapabilities? capabilities = null)
	{
		ArgumentNullException.ThrowIfNull(options);
		ArgumentNullException.ThrowIfNull(processRunner);
		options.Validate();

		_options = options;
		_processRunner = processRunner;
		_spending = spending ?? SpendingGovernance.Unlimited;
		_spendStore = spendStore;
		_metricsStore = metricsStore;
		_now = now ?? (() => DateTimeOffset.UtcNow);
		_capabilities = capabilities ?? new GraphRetrievalCapabilities(Lexical: true, Vector: false);
	}

	public string Name => PlannerProviderNames.Claude;

	public async ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		var reservation = await _spending.ReserveAsync(
			_spendStore,
			PlannerProviderNames.Claude,
			_options.MaxBudgetUsd,
			0,
			cancellationToken).ConfigureAwait(false);

		var effectiveBudget = reservation.Amount;
		var prompt = GraphPlanningProtocol.BuildPrompt(request, _capabilities);
		var recordedAt = _now().ToUniversalTime();

		var attempt = await ExecuteRunAsync(_options.Model, _options.FallbackModel, effectiveBudget, prompt, recordedAt, cancellationToken).ConfigureAwait(false);

		if (attempt.Error is { ErrorKind: PlannerErrorKind.ModelUnavailable } &&
			!string.IsNullOrEmpty(_options.FallbackModel) &&
			!string.Equals(_options.FallbackModel, _options.Model, StringComparison.Ordinal))
		{
			var fallbackAttempt = await ExecuteRunAsync(
				_options.FallbackModel,
				string.Empty,
				effectiveBudget,
				prompt,
				recordedAt,
				cancellationToken).ConfigureAwait(false);

			attempt = fallbackAttempt with
			{
				UsedFallback = true,
				Duration = attempt.Duration + fallbackAttempt.Duration,
				ActualModel = !string.IsNullOrEmpty(fallbackAttempt.ActualModel)
					? fallbackAttempt.ActualModel
					: _options.FallbackModel,
			};
		}

		IReadOnlyList<string>? candidates = null;
		var finalError = attempt.Error;
		if (finalError is null)
		{
			try
			{
				candidates = GraphPlanningProtocol.ParseCandidates(attempt.ResponseText);
			}
			catch (PlannerException ex)
			{
				finalError = ex;
			}
		}

		if (string.Equals(attempt.CostUsd.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal))
		{
			await SpendingGovernance.SettleAsync(
				_spendStore,
				reservation,
				attempt.CostUsd.Value,
				CancellationToken.None).ConfigureAwait(false);
		}

		var outcome = ResolveOutcome(finalError, attempt.UsedFallback);
		var metric = new ClaudePlannerMetric
		{
			RecordedAt = recordedAt,
			Model = _options.Model,
			ActualModel = attempt.ActualModel,
			FallbackModel = _options.FallbackModel,
			MaxBudgetUsd = effectiveBudget,
			Effort = _options.Effort,
			Outcome = outcome,
			Duration = attempt.Duration,
			PromptBytes = attempt.PromptBytes,
			ResponseBytes = attempt.ResponseBytes,
			InputTokens = attempt.InputTokens,
			OutputTokens = attempt.OutputTokens,
			ApiDurationMilliseconds = attempt.ApiDurationMilliseconds,
			CostUsd = attempt.CostUsd,
		};

		if (_metricsStore is not null)
		{
			await _metricsStore.RecordClaudePlannerMetricAsync(metric, CancellationToken.None).ConfigureAwait(false);
		}

		if (finalError is not null)
		{
			throw finalError;
		}

		var resolvedModel = !string.IsNullOrEmpty(attempt.ActualModel) ? attempt.ActualModel : _options.Model;
		return new PlanResult
		{
			Provider = Name,
			Model = resolvedModel,
			Queries = candidates!,
			SearchTerms = GraphPlanningProtocol.ExtractSearchTerms(request.Question, request.Hints),
			Rationale = attempt.UsedFallback
				? $"Planned {candidates!.Count} candidate queries with Claude fallback model {resolvedModel}."
				: $"Planned {candidates!.Count} candidate queries with Claude model {resolvedModel}.",
			UsedFallback = attempt.UsedFallback,
			Metric = new PlannerMetric
			{
				Provider = Name,
				RecordedAt = recordedAt,
				Model = _options.Model,
				ActualModel = resolvedModel,
				Outcome = outcome,
				Duration = attempt.Duration,
				PromptBytes = attempt.PromptBytes,
				ResponseBytes = attempt.ResponseBytes,
				InputTokens = attempt.InputTokens,
				OutputTokens = attempt.OutputTokens,
				CostUsd = attempt.CostUsd,
			},
		};
	}

	private async ValueTask<ClaudeRunAttempt> ExecuteRunAsync(
		string model,
		string fallbackModel,
		double maxBudgetUsd,
		string prompt,
		DateTimeOffset recordedAt,
		CancellationToken cancellationToken)
	{
		var promptBytes = Encoding.UTF8.GetByteCount(prompt);
		var args = new List<string>(16)
		{
			"-p", prompt,
			"--output-format", "json",
			"--bare",
			"--tools", string.Empty,
			"--model", model,
		};

		if (!string.IsNullOrEmpty(fallbackModel))
		{
			args.Add("--fallback-model");
			args.Add(fallbackModel);
		}
		if (maxBudgetUsd > 0)
		{
			args.Add("--max-budget-usd");
			args.Add(maxBudgetUsd.ToString("G17", CultureInfo.InvariantCulture));
		}
		if (!string.IsNullOrEmpty(_options.Effort))
		{
			args.Add("--effort");
			args.Add(_options.Effort);
		}

		args.Add("--json-schema");
		args.Add(GraphPlanningProtocol.ResponseSchema);
		args.Add("--no-session-persistence");

		ProcessResult processResult;
		try
		{
			processResult = await _processRunner.RunAsync(
				new ProcessRequest(_options.ExecutablePath, args, _options.Timeout),
				cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex) when (ex is not PlannerException)
		{
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				0,
				TimeSpan.Zero,
				new PlannerException(PlannerErrorKind.Unavailable, $"start Claude planner: {ex.Message}", ex));
		}

		var responseBytes = Encoding.UTF8.GetByteCount(processResult.StandardOutput);
		if (processResult.TimedOut)
		{
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				new PlannerException(PlannerErrorKind.Timeout, "Claude planner timed out."));
		}

		if (responseBytes > ClaudePlannerOptions.MaxResponseBytes)
		{
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				new PlannerException(
					PlannerErrorKind.InvalidResponse,
					$"read Claude planner response: exceeds {ClaudePlannerOptions.MaxResponseBytes} bytes"));
		}

		if (processResult.ExitCode != 0)
		{
			var stderr = processResult.StandardError.Trim();
			if (stderr.Contains("budget", StringComparison.OrdinalIgnoreCase))
			{
				return ClaudeRunAttempt.Failed(
					recordedAt,
					promptBytes,
					responseBytes,
					processResult.Duration,
					new PlannerException(PlannerErrorKind.BudgetExceeded, $"Claude planner exceeded its budget: {stderr}"));
			}
			if (IsModelUnavailableMessage(stderr))
			{
				return ClaudeRunAttempt.Failed(
					recordedAt,
					promptBytes,
					responseBytes,
					processResult.Duration,
					new PlannerException(PlannerErrorKind.ModelUnavailable, $"Claude planner model is unavailable: {stderr}"));
			}
			var message = string.IsNullOrEmpty(stderr)
				? $"run Claude planner: process exited with code {processResult.ExitCode}"
				: $"run Claude planner: process exited with code {processResult.ExitCode}: {stderr}";
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				new PlannerException(PlannerErrorKind.Unavailable, message));
		}

		ClaudeCliOutput? output;
		try
		{
			output = JsonSerializer.Deserialize(processResult.StandardOutput, PlanningJsonContext.Default.ClaudeCliOutput);
		}
		catch (JsonException ex)
		{
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				new PlannerException(PlannerErrorKind.InvalidResponse, $"parse Claude planner response: {ex.Message}", ex));
		}

		if (output is null)
		{
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				new PlannerException(PlannerErrorKind.InvalidResponse, "parse Claude planner response: empty payload"));
		}

		if (output.IsError)
		{
			if (IsModelUnavailableMessage(processResult.StandardOutput))
			{
				return ClaudeRunAttempt.Failed(
					recordedAt,
					promptBytes,
					responseBytes,
					processResult.Duration,
					new PlannerException(PlannerErrorKind.ModelUnavailable, "Claude planner model is unavailable: returned an error result"));
			}
			return ClaudeRunAttempt.Failed(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				new PlannerException(PlannerErrorKind.Unavailable, "run Claude planner: returned an error result"));
		}

		var actualModel = ResolveActualModel(output, model, fallbackModel);
		var usedFallback = !string.IsNullOrEmpty(actualModel) && !string.Equals(actualModel, _options.Model, StringComparison.Ordinal);

		var inputTokens = ResolveInputTokens(output, actualModel);
		var outputTokens = ResolveOutputTokens(output, actualModel);
		var apiDuration = output.DurationApiMs > 0
			? MetricValue.Exact(output.DurationApiMs)
			: MetricValue.Unavailable();
		var costUsd = output.TotalCostUsd.HasValue
			? DollarValue.Exact(output.TotalCostUsd.Value)
			: DollarValue.Unavailable();

		string responseText;
		if (output.StructuredOutput.HasValue && output.StructuredOutput.Value.ValueKind != JsonValueKind.Null)
		{
			responseText = output.StructuredOutput.Value.GetRawText();
		}
		else if (!string.IsNullOrWhiteSpace(output.Result))
		{
			responseText = output.Result;
		}
		else
		{
			return new ClaudeRunAttempt(
				recordedAt,
				promptBytes,
				responseBytes,
				processResult.Duration,
				actualModel,
				usedFallback,
				inputTokens,
				outputTokens,
				apiDuration,
				costUsd,
				string.Empty,
				new PlannerException(PlannerErrorKind.InvalidResponse, "parse Claude planner response: missing result"));
		}

		return new ClaudeRunAttempt(
			recordedAt,
			promptBytes,
			responseBytes,
			processResult.Duration,
			actualModel,
			usedFallback,
			inputTokens,
			outputTokens,
			apiDuration,
			costUsd,
			responseText,
			null);
	}

	private static string ResolveOutcome(PlannerException? error, bool usedFallback)
	{
		if (error is null)
		{
			return usedFallback ? ClaudePlannerOutcome.Fallback : ClaudePlannerOutcome.Success;
		}

		return error.ErrorKind switch
		{
			PlannerErrorKind.Timeout => ClaudePlannerOutcome.Timeout,
			PlannerErrorKind.BudgetExceeded => ClaudePlannerOutcome.Budget,
			PlannerErrorKind.ModelUnavailable => ClaudePlannerOutcome.ModelUnavailable,
			_ => ClaudePlannerOutcome.Unavailable,
		};
	}

	private static string ResolveActualModel(ClaudeCliOutput output, string model, string fallbackModel)
	{
		if (!string.IsNullOrEmpty(output.Model))
		{
			return output.Model;
		}
		if (output.ModelUsage is null)
		{
			return string.Empty;
		}
		if (output.ModelUsage.ContainsKey(model))
		{
			return model;
		}
		if (!string.IsNullOrEmpty(fallbackModel) && output.ModelUsage.ContainsKey(fallbackModel))
		{
			return fallbackModel;
		}
		if (output.ModelUsage.Count == 1)
		{
			foreach (var key in output.ModelUsage.Keys)
			{
				return key;
			}
		}
		return string.Empty;
	}

	private static MetricValue ResolveInputTokens(ClaudeCliOutput output, string actualModel)
	{
		if (output.Usage?.InputTokens > 0)
		{
			return MetricValue.Exact(output.Usage.InputTokens);
		}
		if (output.ModelUsage is not null &&
			!string.IsNullOrEmpty(actualModel) &&
			output.ModelUsage.TryGetValue(actualModel, out var modelUsage) &&
			modelUsage.InputTokens > 0)
		{
			return MetricValue.Exact(modelUsage.InputTokens);
		}
		return MetricValue.Unavailable();
	}

	private static MetricValue ResolveOutputTokens(ClaudeCliOutput output, string actualModel)
	{
		if (output.Usage?.OutputTokens > 0)
		{
			return MetricValue.Exact(output.Usage.OutputTokens);
		}
		if (output.ModelUsage is not null &&
			!string.IsNullOrEmpty(actualModel) &&
			output.ModelUsage.TryGetValue(actualModel, out var modelUsage) &&
			modelUsage.OutputTokens > 0)
		{
			return MetricValue.Exact(modelUsage.OutputTokens);
		}
		return MetricValue.Unavailable();
	}

	private static bool IsModelUnavailableMessage(string message)
	{
		if (!message.Contains("model", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		for (var i = 0; i < ModelUnavailableMarkers.Length; i++)
		{
			if (message.Contains(ModelUnavailableMarkers[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private sealed record ClaudeRunAttempt(
		DateTimeOffset RecordedAt,
		long PromptBytes,
		long ResponseBytes,
		TimeSpan Duration,
		string ActualModel,
		bool UsedFallback,
		MetricValue InputTokens,
		MetricValue OutputTokens,
		MetricValue ApiDurationMilliseconds,
		DollarValue CostUsd,
		string ResponseText,
		PlannerException? Error)
	{
		public static ClaudeRunAttempt Failed(
			DateTimeOffset recordedAt,
			long promptBytes,
			long responseBytes,
			TimeSpan duration,
			PlannerException error) =>
			new(
				recordedAt,
				promptBytes,
				responseBytes,
				duration,
				string.Empty,
				false,
				MetricValue.Unavailable(),
				MetricValue.Unavailable(),
				MetricValue.Unavailable(),
				DollarValue.Unavailable(),
				string.Empty,
				error);
	}
}
