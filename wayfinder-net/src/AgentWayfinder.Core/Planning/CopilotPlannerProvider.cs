using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentWayfinder.Core.Planning;

public sealed class CopilotPlannerProvider : IPlannerProvider
{
	private const string DefaultLunaReasoningEffort = "high";

	private static readonly string[] ModelUnavailableMarkers =
	[
		"not available",
		"unavailable",
		"not found",
		"unsupported",
		"not supported",
		"invalid",
	];

	private readonly CopilotPlannerOptions _options;
	private readonly IProcessRunner _processRunner;
	private readonly SpendingGovernance _spending;
	private readonly ISpendStore? _spendStore;
	private readonly IPlannerMetricsStore? _metricsStore;
	private readonly Func<DateTimeOffset> _now;
	private readonly GraphRetrievalCapabilities _capabilities;
	private readonly string _usageFileDirectory;

	public CopilotPlannerProvider(
		CopilotPlannerOptions options,
		IProcessRunner processRunner,
		SpendingGovernance? spending = null,
		ISpendStore? spendStore = null,
		IPlannerMetricsStore? metricsStore = null,
		Func<DateTimeOffset>? now = null,
		GraphRetrievalCapabilities? capabilities = null,
		string? usageFileDirectory = null)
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
		_usageFileDirectory = string.IsNullOrWhiteSpace(usageFileDirectory)
			? Path.Combine(Path.GetTempPath(), "wayfinder-copilot-usage")
			: usageFileDirectory;
	}

	public string Name => PlannerProviderNames.Copilot;

	public async ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		var recordedAt = _now().ToUniversalTime();
		var prompt = GraphPlanningProtocol.BuildPrompt(request, _capabilities);
		var promptBytes = Encoding.UTF8.GetByteCount(prompt);

		if (promptBytes >= _options.TokenBudget)
		{
			var budgetError = new PlannerException(
				PlannerErrorKind.PromptBudgetExceeded,
				"Copilot prompt exceeds token budget.");
			await RecordMetricAsync(
				new CopilotPlannerMetric
				{
					RecordedAt = recordedAt,
					Model = _options.Model,
					MaxAiCredits = _options.MaxAiCredits,
					Outcome = CopilotPlannerOutcome.Failure,
					Duration = TimeSpan.Zero,
					PromptBytes = promptBytes,
					ResponseBytes = 0,
				}).ConfigureAwait(false);
			throw budgetError;
		}

		var reservation = await _spending.ReserveAsync(
			_spendStore,
			PlannerProviderNames.Copilot,
			_options.MaxAiCredits,
			CopilotPlannerOptions.MinimumAiCredits,
			cancellationToken).ConfigureAwait(false);

		var effectiveCredits = Math.Max(1, (int)reservation.Amount);
		var settled = false;
		var usagePath = string.Empty;

		try
		{
			Directory.CreateDirectory(_usageFileDirectory);
			usagePath = Path.Combine(_usageFileDirectory, $"copilot-usage-{Guid.NewGuid():N}.json");

			var args = new List<string>(16)
			{
				"--silent",
				"--output-format", "json",
				"--available-tools",
				"--disable-builtin-mcps",
				"--no-ask-user",
				"--no-custom-instructions",
			};

			if (!string.Equals(_options.Model, CopilotPlannerOptions.AutomaticModel, StringComparison.Ordinal))
			{
				args.Add("--model");
				args.Add(_options.Model);
			}
			if (string.Equals(_options.Model, CopilotPlannerOptions.DefaultModel, StringComparison.Ordinal))
			{
				args.Add("--reasoning-effort");
				args.Add(DefaultLunaReasoningEffort);
			}

			args.Add("--max-ai-credits");
			args.Add(effectiveCredits.ToString(CultureInfo.InvariantCulture));
			args.Add("--usage-output-file");
			args.Add(usagePath);
			args.Add("--prompt");
			args.Add(prompt);

			ProcessResult? processResult = null;
			PlannerException? error = null;

			try
			{
				processResult = await _processRunner.RunAsync(
					new ProcessRequest(_options.ExecutablePath, args, _options.Timeout),
					cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				await SpendingGovernance.SettleAsync(_spendStore, reservation, 0, CancellationToken.None).ConfigureAwait(false);
				settled = true;
				throw;
			}
			catch (Exception ex) when (ex is not PlannerException)
			{
				await SpendingGovernance.SettleAsync(_spendStore, reservation, 0, CancellationToken.None).ConfigureAwait(false);
				settled = true;
				error = new PlannerException(PlannerErrorKind.Unavailable, $"start Copilot planner: {ex.Message}", ex);
			}

			var duration = processResult?.Duration ?? TimeSpan.Zero;
			var stdout = processResult?.StandardOutput ?? string.Empty;
			var stderr = processResult?.StandardError ?? string.Empty;
			var responseBytes = Encoding.UTF8.GetByteCount(stdout);

			var parsedEvents = ParseEvents(stdout);
			var outputTokens = parsedEvents.OutputTokens;
			var sessionNanoAiu = parsedEvents.SessionTotalNanoAiu;

			var usage = TryReadUsageReport(usagePath);
			var usageAvailable = usage is not null;
			if (usageAvailable)
			{
				outputTokens = MetricValue.Exact(usage!.OutputTokens);
				sessionNanoAiu = MetricValue.Exact(usage.TotalNanoAiu);
			}

			IReadOnlyList<string>? candidates = null;

			if (error is null)
			{
				if (processResult!.TimedOut)
				{
					error = new PlannerException(PlannerErrorKind.Timeout, "Copilot planner timed out.");
				}
				else if (processResult.ExitCode != 0)
				{
					if (IsModelUnavailableMessage(stderr))
					{
						error = new PlannerException(
							PlannerErrorKind.ModelUnavailable,
							$"Copilot planner model is unavailable: {stderr.Trim()}");
					}
					else
					{
						error = new PlannerException(
							PlannerErrorKind.Unavailable,
							$"run Copilot planner: process exited with code {processResult.ExitCode}");
					}
				}
				else if (parsedEvents.Error is not null)
				{
					error = parsedEvents.Error;
				}
				else if (promptBytes + Encoding.UTF8.GetByteCount(parsedEvents.Content) > _options.TokenBudget)
				{
					error = new PlannerException(
						PlannerErrorKind.ResponseBudgetExceeded,
						"Copilot response exceeds token budget.");
				}
				else
				{
					try
					{
						candidates = GraphPlanningProtocol.ParseCandidates(parsedEvents.Content);
					}
					catch (PlannerException ex)
					{
						error = ex;
					}
				}
			}

			if (!settled && usageAvailable)
			{
				await SpendingGovernance.SettleAsync(
					_spendStore,
					reservation,
					usage!.PremiumRequestCredits,
					CancellationToken.None).ConfigureAwait(false);
				settled = true;
			}

			var outcome = error is null
				? CopilotPlannerOutcome.Success
				: error.ErrorKind == PlannerErrorKind.Timeout
					? CopilotPlannerOutcome.Timeout
					: CopilotPlannerOutcome.Failure;

			var metric = new CopilotPlannerMetric
			{
				RecordedAt = recordedAt,
				Model = _options.Model,
				ActualModel = usage?.ActualModel ?? string.Empty,
				MaxAiCredits = effectiveCredits,
				Outcome = outcome,
				Duration = duration,
				PromptBytes = promptBytes,
				ResponseBytes = responseBytes,
				InputTokens = usageAvailable ? MetricValue.Exact(usage!.InputTokens) : MetricValue.Unavailable(),
				OutputTokens = outputTokens,
				CacheReadTokens = usageAvailable ? MetricValue.Exact(usage!.CacheReadTokens) : MetricValue.Unavailable(),
				CacheWriteTokens = usageAvailable ? MetricValue.Exact(usage!.CacheWriteTokens) : MetricValue.Unavailable(),
				ReasoningTokens = usageAvailable ? MetricValue.Exact(usage!.ReasoningTokens) : MetricValue.Unavailable(),
				SessionTotalNanoAiu = sessionNanoAiu,
				PremiumRequestCredits = usageAvailable ? MetricValue.Exact(usage!.PremiumRequestCredits) : MetricValue.Unavailable(),
				UserRequests = usageAvailable ? MetricValue.Exact(usage!.UserRequests) : MetricValue.Unavailable(),
				ApiDurationMilliseconds = usageAvailable ? MetricValue.Exact(usage!.ApiDurationMs) : MetricValue.Unavailable(),
			};

			await RecordMetricAsync(metric).ConfigureAwait(false);

			if (error is not null)
			{
				throw error;
			}

			var resolvedModel = !string.IsNullOrEmpty(metric.ActualModel) ? metric.ActualModel : _options.Model;
			return new PlanResult
			{
				Provider = Name,
				Model = resolvedModel,
				Queries = candidates!,
				SearchTerms = GraphPlanningProtocol.ExtractSearchTerms(request.Question, request.Hints),
				Rationale = $"Planned {candidates!.Count} candidate queries with Copilot model {resolvedModel}.",
				UsedFallback = false,
				Metric = new PlannerMetric
				{
					Provider = Name,
					RecordedAt = recordedAt,
					Model = _options.Model,
					ActualModel = resolvedModel,
					Outcome = outcome,
					Duration = duration,
					PromptBytes = promptBytes,
					ResponseBytes = responseBytes,
					InputTokens = metric.InputTokens,
					OutputTokens = metric.OutputTokens,
					CostUsd = usageAvailable
						? new DollarValue(usage!.PremiumRequestCredits / 100.0, MetricValueAvailability.Estimate, "used credits / 100")
						: DollarValue.Unavailable(),
				},
			};
		}
		catch (Exception ex) when (ex is not PlannerException && !settled)
		{
			await SpendingGovernance.SettleAsync(_spendStore, reservation, 0, CancellationToken.None).ConfigureAwait(false);
			throw;
		}
		finally
		{
			if (!string.IsNullOrEmpty(usagePath))
			{
				TryDeleteFile(usagePath);
			}
		}
	}

	private async ValueTask RecordMetricAsync(CopilotPlannerMetric metric)
	{
		if (_metricsStore is not null)
		{
			await _metricsStore.RecordCopilotPlannerMetricAsync(metric, CancellationToken.None).ConfigureAwait(false);
		}
	}

	private static ParsedCopilotEvents ParseEvents(string stdout)
	{
		var outputTokens = MetricValue.Unavailable();
		var sessionNanoAiu = MetricValue.Unavailable();
		var content = string.Empty;

		using var reader = new StringReader(stdout);
		string? line;
		while ((line = reader.ReadLine()) is not null)
		{
			if (string.IsNullOrWhiteSpace(line))
			{
				continue;
			}

			CopilotEventEnvelope? envelope;
			try
			{
				envelope = JsonSerializer.Deserialize(line, PlanningJsonContext.Default.CopilotEventEnvelope);
			}
			catch (JsonException ex)
			{
				return new ParsedCopilotEvents(
					string.Empty,
					outputTokens,
					sessionNanoAiu,
					new PlannerException(PlannerErrorKind.InvalidResponse, $"read Copilot planner event: {ex.Message}", ex));
			}

			if (envelope?.Data is null)
			{
				continue;
			}

			if (envelope.Data.OutputTokens.HasValue)
			{
				outputTokens = MetricValue.Exact(envelope.Data.OutputTokens.Value);
			}
			if (envelope.Data.TotalNanoAiu.HasValue)
			{
				sessionNanoAiu = MetricValue.Exact(envelope.Data.TotalNanoAiu.Value);
			}

			if (string.Equals(envelope.Type, "assistant.message", StringComparison.Ordinal) ||
				string.Equals(envelope.Type, "assistant_message", StringComparison.Ordinal))
			{
				content = envelope.Data.Content ?? string.Empty;
			}
		}

		if (string.IsNullOrEmpty(content))
		{
			return new ParsedCopilotEvents(
				string.Empty,
				outputTokens,
				sessionNanoAiu,
				new PlannerException(PlannerErrorKind.InvalidResponse, "read Copilot planner event: assistant response is missing"));
		}

		return new ParsedCopilotEvents(content, outputTokens, sessionNanoAiu, null);
	}

	private static ParsedUsageReport? TryReadUsageReport(string usagePath)
	{
		if (!File.Exists(usagePath))
		{
			return null;
		}

		try
		{
			var bytes = File.ReadAllBytes(usagePath);
			if (bytes.Length == 0)
			{
				return null;
			}

			var report = JsonSerializer.Deserialize(bytes, PlanningJsonContext.Default.CopilotUsageReport);
			if (report is null ||
				string.IsNullOrEmpty(report.CurrentModel) ||
				report.ModelMetrics is null ||
				!report.ModelMetrics.TryGetValue(report.CurrentModel, out var modelMetrics))
			{
				return null;
			}

			var usage = modelMetrics.Usage ?? new CopilotModelUsageTokens();
			return new ParsedUsageReport(
				report.CurrentModel,
				usage.InputTokens,
				usage.OutputTokens,
				usage.CacheReadTokens,
				usage.CacheWriteTokens,
				usage.ReasoningTokens,
				report.TotalNanoAiu,
				report.TotalPremiumRequestCost,
				report.TotalUserRequests,
				report.TotalApiDurationMs);
		}
		catch (IOException)
		{
			return null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static bool IsModelUnavailableMessage(string stderr)
	{
		if (!stderr.Contains("model", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		for (var i = 0; i < ModelUnavailableMarkers.Length; i++)
		{
			if (stderr.Contains(ModelUnavailableMarkers[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static void TryDeleteFile(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (IOException)
		{
			// Best-effort cleanup.
		}
	}

	private sealed record ParsedCopilotEvents(
		string Content,
		MetricValue OutputTokens,
		MetricValue SessionTotalNanoAiu,
		PlannerException? Error);

	private sealed record ParsedUsageReport(
		string ActualModel,
		long InputTokens,
		long OutputTokens,
		long CacheReadTokens,
		long CacheWriteTokens,
		long ReasoningTokens,
		long TotalNanoAiu,
		long PremiumRequestCredits,
		long UserRequests,
		long ApiDurationMs);
}
