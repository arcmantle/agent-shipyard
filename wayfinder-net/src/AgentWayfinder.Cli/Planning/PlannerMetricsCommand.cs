using System.CommandLine;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Cli.Planning;

internal static class PlannerMetricsCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the metrics database",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var dayOption = new Option<string?>("--day")
		{
			Description = "UTC day in YYYY-MM-DD format",
		};
		var monthOption = new Option<string?>("--month")
		{
			Description = "UTC month in YYYY-MM format (defaults to current UTC month)",
		};
		var providerOption = new Option<string>("--provider")
		{
			Description = "Planner provider filter (all, copilot, or claude)",
			DefaultValueFactory = _ => "all",
		};
		var verboseOption = new Option<bool>("--verbose")
		{
			Description = "Include token, timing, and byte details",
			DefaultValueFactory = _ => false,
		};
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("planner-metrics", "Show local Copilot and Claude planner metrics");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(dbOption);
		command.Options.Add(dayOption);
		command.Options.Add(monthOption);
		command.Options.Add(providerOption);
		command.Options.Add(verboseOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				var dayValue = parseResult.GetValue(dayOption)?.Trim() ?? string.Empty;
				var monthValue = parseResult.GetValue(monthOption)?.Trim() ?? string.Empty;
				var rawProvider = (parseResult.GetValue(providerOption) ?? "all").Trim();
				var provider = NormalizeProvider(rawProvider);
				var verbose = parseResult.GetValue(verboseOption);

				if (provider is null)
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						$"unsupported provider \"{rawProvider}\"; expected all, copilot, or claude");
				}

				if (!string.IsNullOrEmpty(dayValue) && !string.IsNullOrEmpty(monthValue))
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"--day and --month cannot be used together");
				}

				DateTimeOffset? dayFilter = null;
				DateTimeOffset? monthFilter = null;
				string? formattedDay = null;
				string? formattedMonth = null;

				if (!string.IsNullOrEmpty(dayValue))
				{
					if (!DateOnly.TryParseExact(dayValue, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDay))
					{
						return CliOutput.WriteInvalidArgument(resolvedIo.Error, "--day must use YYYY-MM-DD format");
					}
					dayFilter = new DateTimeOffset(parsedDay.Year, parsedDay.Month, parsedDay.Day, 0, 0, 0, TimeSpan.Zero);
					formattedDay = parsedDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				}
				else
				{
					var utcNow = DateTimeOffset.UtcNow;
					DateOnly parsedMonth;
					if (!string.IsNullOrEmpty(monthValue))
					{
						if (!DateOnly.TryParseExact(monthValue + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedMonth))
						{
							return CliOutput.WriteInvalidArgument(resolvedIo.Error, "--month must use YYYY-MM format");
						}
					}
					else
					{
						parsedMonth = new DateOnly(utcNow.Year, utcNow.Month, 1);
					}
					monthFilter = new DateTimeOffset(parsedMonth.Year, parsedMonth.Month, 1, 0, 0, 0, TimeSpan.Zero);
					formattedMonth = parsedMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
				}

				CopilotMetricsSectionDto? copilotSection = null;
				ClaudeMetricsSectionDto? claudeSection = null;
				if (!WayfinderRuntime.DatabaseExists(dbPath))
				{
					if (provider is "all" or PlannerProviderNames.Copilot)
					{
						copilotSection = new CopilotMetricsSectionDto([], SummarizeCopilot([]));
					}
					if (provider is "all" or PlannerProviderNames.Claude)
					{
						claudeSection = new ClaudeMetricsSectionDto([], SummarizeClaude([]));
					}
				}
				else
				{
					using var store = WayfinderRuntime.OpenSqliteStore(dbPath, ftsEnabled: true);
					var plannerStore = new SqlitePlannerStore(store);

					if (provider is "all" or PlannerProviderNames.Copilot)
					{
						var copilotMetrics = dayFilter.HasValue
							? await plannerStore.ReadCopilotPlannerDailyMetricsAsync(dayFilter.Value, cancellationToken).ConfigureAwait(false)
							: await plannerStore.ReadCopilotPlannerMonthlyMetricsAsync(monthFilter!.Value, cancellationToken).ConfigureAwait(false);
						copilotSection = new CopilotMetricsSectionDto(copilotMetrics, SummarizeCopilot(copilotMetrics));
					}

					if (provider is "all" or PlannerProviderNames.Claude)
					{
						var claudeMetrics = dayFilter.HasValue
							? await plannerStore.ReadClaudePlannerDailyMetricsAsync(dayFilter.Value, cancellationToken).ConfigureAwait(false)
							: await plannerStore.ReadClaudePlannerMonthlyMetricsAsync(monthFilter!.Value, cancellationToken).ConfigureAwait(false);
						claudeSection = new ClaudeMetricsSectionDto(claudeMetrics, SummarizeClaude(claudeMetrics));
					}
				}

				var payload = new PlannerMetricsCommandOutput(
					provider,
					formattedDay,
					formattedMonth,
					copilotSection,
					claudeSection);

				CliOutput.Render(
					resolvedIo.Out,
					FormatMetricsText(payload, verbose),
					payload,
					CliJsonContext.Default.CliResultEnvelopePlannerMetricsCommandOutput,
					format);

				return 0;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex);
			}
		});

		return command;
	}

	private static CopilotMetricsTotalDto SummarizeCopilot(IReadOnlyList<CopilotPlannerDailyMetrics> metrics)
	{
		if (metrics.Count == 0)
		{
			return new CopilotMetricsTotalDto(0, MetricValue.Unavailable(), DollarValue.Unavailable());
		}

		var requests = 0;
		long credits = 0;
		var hasAnyExactCredits = false;
		var allExactCredits = true;

		for (var i = 0; i < metrics.Count; i++)
		{
			var metric = metrics[i];
			requests += metric.Successes + metric.Failures + metric.Timeouts;
			if (string.Equals(metric.PremiumRequestCredits.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal))
			{
				credits += metric.PremiumRequestCredits.Value;
				hasAnyExactCredits = true;
			}
			else
			{
				allExactCredits = false;
			}
		}

		var creditValue = hasAnyExactCredits && allExactCredits
			? MetricValue.Exact(credits)
			: MetricValue.Unavailable();
		var costValue = hasAnyExactCredits && allExactCredits
			? new DollarValue(credits / 100.0, MetricValueAvailability.Estimate, "used credits / 100")
			: DollarValue.Unavailable();

		return new CopilotMetricsTotalDto(requests, creditValue, costValue);
	}

	private static ClaudeMetricsTotalDto SummarizeClaude(IReadOnlyList<ClaudePlannerDailyMetrics> metrics)
	{
		if (metrics.Count == 0)
		{
			return new ClaudeMetricsTotalDto(0, MetricValue.Unavailable(), MetricValue.Unavailable(), DollarValue.Unavailable());
		}

		var requests = 0;
		long inputTokens = 0;
		long outputTokens = 0;
		var costUsd = 0.0;
		var allInput = true;
		var allOutput = true;
		var allCost = true;

		for (var i = 0; i < metrics.Count; i++)
		{
			var metric = metrics[i];
			requests += ClaudeRequests(metric);
			if (string.Equals(metric.InputTokens.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal))
			{
				inputTokens += metric.InputTokens.Value;
			}
			else
			{
				allInput = false;
			}
			if (string.Equals(metric.OutputTokens.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal))
			{
				outputTokens += metric.OutputTokens.Value;
			}
			else
			{
				allOutput = false;
			}
			if (string.Equals(metric.CostUsd.Availability, MetricValueAvailability.Exact, StringComparison.Ordinal))
			{
				costUsd += metric.CostUsd.Value;
			}
			else
			{
				allCost = false;
			}
		}

		return new ClaudeMetricsTotalDto(
			requests,
			allInput ? MetricValue.Exact(inputTokens) : MetricValue.Unavailable(),
			allOutput ? MetricValue.Exact(outputTokens) : MetricValue.Unavailable(),
			allCost ? DollarValue.Exact(costUsd) : DollarValue.Unavailable());
	}

	private static int ClaudeRequests(ClaudePlannerDailyMetrics metric) =>
		metric.Successes + metric.Fallbacks + metric.Timeouts + metric.BudgetFailures + metric.ModelUnavailables + metric.Unavailables;

	private static string FormatMetricsText(PlannerMetricsCommandOutput data, bool verbose)
	{
		var period = data.Month ?? data.Day ?? string.Empty;
		var builder = new StringBuilder();

		if (data.Copilot is not null)
		{
			builder.AppendLine($"Copilot planner metrics: {period}");
			if (data.Copilot.Metrics.Count == 0)
			{
				builder.AppendLine("No metrics recorded.");
			}
			else
			{
				builder.AppendLine("DAY        MODEL                REQUESTS  CREDITS  COST");
				for (var i = 0; i < data.Copilot.Metrics.Count; i++)
				{
					var m = data.Copilot.Metrics[i];
					var reqs = m.Successes + m.Failures + m.Timeouts;
					builder.AppendLine(string.Create(
						CultureInfo.InvariantCulture,
						$"{m.Day.ToUniversalTime():yyyy-MM-dd} {DisplayModel(m.ActualModel, m.Model),-20} {reqs,8}  {DisplayMetric(m.PremiumRequestCredits),7}  {DisplayDollar(m.CostUsd)}"));
					if (verbose)
					{
						builder.AppendLine(string.Create(
							CultureInfo.InvariantCulture,
							$"  ok={m.Successes} fail={m.Failures} to={m.Timeouts} in={DisplayMetric(m.InputTokens)} out={DisplayMetric(m.OutputTokens)} wall={m.DurationNs / 1_000_000.0:F0}ms prompt={m.PromptBytes}B resp={m.ResponseBytes}B"));
					}
				}
				var label = data.Month is not null ? "MONTH TOTAL" : "TOTAL";
				builder.AppendLine(string.Create(
					CultureInfo.InvariantCulture,
					$"{label,-31} {data.Copilot.Total.Requests,8}  {DisplayMetric(data.Copilot.Total.PremiumRequestCredits),7}  {DisplayDollar(data.Copilot.Total.CostUsd)}"));
			}
		}

		if (data.Claude is not null)
		{
			if (builder.Length > 0)
			{
				builder.AppendLine();
			}
			builder.AppendLine($"Claude planner metrics: {period}");
			if (data.Claude.Metrics.Count == 0)
			{
				builder.AppendLine("No metrics recorded.");
			}
			else
			{
				builder.AppendLine("DAY        MODEL                REQUESTS  BUDGET   COST");
				for (var i = 0; i < data.Claude.Metrics.Count; i++)
				{
					var m = data.Claude.Metrics[i];
					builder.AppendLine(string.Create(
						CultureInfo.InvariantCulture,
						$"{m.Day.ToUniversalTime():yyyy-MM-dd} {DisplayModel(m.ActualModel, m.Model),-20} {ClaudeRequests(m),8}  ${m.MaxBudgetUsd:F2}    {DisplayDollar(m.CostUsd)}"));
					if (verbose)
					{
						builder.AppendLine(string.Create(
							CultureInfo.InvariantCulture,
							$"  ok={m.Successes} fb={m.Fallbacks} to={m.Timeouts} budget={m.BudgetFailures} unavail={m.Unavailables} in={DisplayMetric(m.InputTokens)} out={DisplayMetric(m.OutputTokens)} wall={m.DurationNs / 1_000_000.0:F0}ms prompt={m.PromptBytes}B resp={m.ResponseBytes}B"));
					}
				}
				var label = data.Month is not null ? "MONTH TOTAL" : "TOTAL";
				builder.AppendLine(string.Create(
					CultureInfo.InvariantCulture,
					$"{label,-31} {data.Claude.Total.Requests,8}           {DisplayDollar(data.Claude.Total.CostUsd)}"));
			}
		}

		return builder.ToString().TrimEnd();
	}

	private static string? NormalizeProvider(string value)
	{
		if (string.IsNullOrEmpty(value) || string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
		{
			return "all";
		}
		if (string.Equals(value, PlannerProviderNames.Copilot, StringComparison.OrdinalIgnoreCase))
		{
			return PlannerProviderNames.Copilot;
		}
		if (string.Equals(value, PlannerProviderNames.Claude, StringComparison.OrdinalIgnoreCase))
		{
			return PlannerProviderNames.Claude;
		}
		return null;
	}

	private static string DisplayModel(string actualModel, string requestedModel)
	{
		if (!string.IsNullOrWhiteSpace(actualModel))
		{
			return actualModel;
		}
		return string.IsNullOrWhiteSpace(requestedModel) ? "-" : requestedModel;
	}

	private static string DisplayMetric(MetricValue value) =>
		string.Equals(value.Availability, MetricValueAvailability.Unavailable, StringComparison.Ordinal) ||
		string.IsNullOrEmpty(value.Availability)
			? "-"
			: value.Value.ToString(CultureInfo.InvariantCulture);

	private static string DisplayDollar(DollarValue value) =>
		string.Equals(value.Availability, MetricValueAvailability.Unavailable, StringComparison.Ordinal) ||
		string.IsNullOrEmpty(value.Availability)
			? "-"
			: string.Create(CultureInfo.InvariantCulture, $"${value.Value:F2}");
}
