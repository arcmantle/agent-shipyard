using System.Text.RegularExpressions;
using AgentWayfinder.Core.Configuration;

namespace AgentWayfinder.Core.Planning;

public sealed record OllamaPlannerOptions
{
	public const string DefaultModel = "qwen3:8b";
	public const string DefaultEndpoint = "http://127.0.0.1:11434";
	public const int DefaultContextTokens = 8_192;
	public const int DefaultPredictionTokens = 2_048;
	public const int DefaultThreadLimit = 1;
	public const int MaxResponseBytes = 8 * 1024;
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
	public static readonly TimeSpan MaximumTimeout = TimeSpan.FromSeconds(30);

	public string Model { get; init; } = DefaultModel;

	public string Endpoint { get; init; } = ResolveDefaultEndpoint();

	public TimeSpan Timeout { get; init; } = DefaultTimeout;

	public void Validate()
	{
		if (string.IsNullOrWhiteSpace(Model) || !PlanningValidation.OllamaModelRegex().IsMatch(Model))
		{
			throw new ArgumentException($"Invalid Ollama planner model \"{Model}\".");
		}
		if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) ||
			string.IsNullOrEmpty(uri.Scheme) ||
			string.IsNullOrEmpty(uri.Host))
		{
			throw new ArgumentException("Invalid Ollama planner endpoint: use an absolute URL.");
		}
		if (Timeout <= TimeSpan.Zero || Timeout > MaximumTimeout)
		{
			throw new ArgumentException("Invalid Ollama planner timeout: use a duration from 1ns through 30s.");
		}
	}

	public static string ResolveDefaultEndpoint()
	{
		var host = Environment.GetEnvironmentVariable("OLLAMA_HOST")?.Trim();
		if (string.IsNullOrEmpty(host))
		{
			return DefaultEndpoint;
		}
		return host.Contains("://", StringComparison.Ordinal) ? host : "http://" + host;
	}
}

public sealed record ClaudePlannerOptions
{
	public const string DefaultExecutablePath = "claude";
	public const string DefaultModel = "sonnet";
	public const int MaxResponseBytes = 8 * 1024;
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
	public static readonly TimeSpan MaximumTimeout = TimeSpan.FromSeconds(30);

	public string ExecutablePath { get; init; } = DefaultExecutablePath;

	public string Model { get; init; } = DefaultModel;

	public string FallbackModel { get; init; } = string.Empty;

	public double MaxBudgetUsd { get; init; }

	public string Effort { get; init; } = string.Empty;

	public TimeSpan Timeout { get; init; } = DefaultTimeout;

	public void Validate()
	{
		if (string.IsNullOrWhiteSpace(ExecutablePath))
		{
			throw new ArgumentException("Invalid Claude planner path.");
		}
		if (string.IsNullOrWhiteSpace(Model) || !PlanningValidation.CliModelRegex().IsMatch(Model))
		{
			throw new ArgumentException($"Invalid Claude planner model \"{Model}\".");
		}
		if (!string.IsNullOrEmpty(FallbackModel) && !PlanningValidation.CliModelRegex().IsMatch(FallbackModel))
		{
			throw new ArgumentException($"Invalid Claude planner fallback model \"{FallbackModel}\".");
		}
		if (double.IsNaN(MaxBudgetUsd) || double.IsInfinity(MaxBudgetUsd) || MaxBudgetUsd < 0)
		{
			throw new ArgumentException("Invalid Claude planner maximum budget: use zero or a finite positive amount.");
		}
		if (!string.IsNullOrEmpty(Effort) &&
			Effort is not ("low" or "medium" or "high" or "xhigh" or "max"))
		{
			throw new ArgumentException($"Invalid Claude planner effort \"{Effort}\".");
		}
		if (Timeout <= TimeSpan.Zero || Timeout > MaximumTimeout)
		{
			throw new ArgumentException("Invalid Claude planner timeout: use a duration from 1ns through 30s.");
		}
	}
}

public sealed record CopilotPlannerOptions
{
	public const string DefaultExecutablePath = "copilot";
	public const string DefaultModel = "gpt-5.6-luna";
	public const string AutomaticModel = "auto";
	public const int MinimumAiCredits = 30;
	public const int DefaultAiCredits = MinimumAiCredits;
	public const int DefaultTokenBudget = 4_096;
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
	public static readonly TimeSpan MaximumTimeout = TimeSpan.FromSeconds(30);

	public string ExecutablePath { get; init; } = DefaultExecutablePath;

	public string Model { get; init; } = DefaultModel;

	public int MaxAiCredits { get; init; } = DefaultAiCredits;

	public int TokenBudget { get; init; } = DefaultTokenBudget;

	public TimeSpan Timeout { get; init; } = DefaultTimeout;

	public void Validate()
	{
		if (string.IsNullOrWhiteSpace(ExecutablePath))
		{
			throw new ArgumentException("Invalid Copilot planner path.");
		}
		if (string.IsNullOrWhiteSpace(Model) || !PlanningValidation.CliModelRegex().IsMatch(Model))
		{
			throw new ArgumentException($"Invalid Copilot model \"{Model}\".");
		}
		if (MaxAiCredits < MinimumAiCredits)
		{
			throw new ArgumentException($"Invalid max AI credits: use an integer of at least {MinimumAiCredits}.");
		}
		if (TokenBudget <= 0)
		{
			throw new ArgumentException("Invalid token budget: use a positive integer.");
		}
		if (Timeout <= TimeSpan.Zero || Timeout > MaximumTimeout)
		{
			throw new ArgumentException("Invalid Copilot timeout: use a duration from 1ns through 30s.");
		}
	}
}

public sealed class PlanningConfiguration
{
	public required string Provider { get; init; }

	public required OllamaPlannerOptions Ollama { get; init; }

	public required ClaudePlannerOptions Claude { get; init; }

	public required CopilotPlannerOptions Copilot { get; init; }

	public required SpendingGovernance Spending { get; init; }

	public static PlanningConfiguration Load(string workspaceRoot)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		return FromConfig(WayfinderConfig.Load(workspaceRoot));
	}

	public static PlanningConfiguration FromConfig(WayfinderConfig config)
	{
		ArgumentNullException.ThrowIfNull(config);
		var planning = config.Planning;
		var provider = NormalizeProvider(planning?.Provider);
		var spending = SpendingGovernance.FromConfig(config.Spending);

		var timeout = planning is not null && planning.TimeoutSeconds > 0
			? TimeSpan.FromSeconds(planning.TimeoutSeconds)
			: TimeSpan.FromSeconds(30);

		var ollama = new OllamaPlannerOptions
		{
			Model = !string.IsNullOrWhiteSpace(planning?.Model) ? planning.Model : OllamaPlannerOptions.DefaultModel,
			Endpoint = !string.IsNullOrWhiteSpace(planning?.Endpoint) ? planning.Endpoint : OllamaPlannerOptions.ResolveDefaultEndpoint(),
			Timeout = timeout,
		};

		var claude = new ClaudePlannerOptions
		{
			Model = !string.IsNullOrWhiteSpace(planning?.Model) ? planning.Model : ClaudePlannerOptions.DefaultModel,
			FallbackModel = planning?.FallbackModel ?? string.Empty,
			MaxBudgetUsd = planning?.MaxBudgetUsd ?? 0,
			Effort = planning?.Effort ?? string.Empty,
			Timeout = timeout,
		};

		var copilot = new CopilotPlannerOptions
		{
			Model = !string.IsNullOrWhiteSpace(planning?.Model) ? planning.Model : CopilotPlannerOptions.DefaultModel,
			MaxAiCredits = planning is not null && planning.MaxAiCredits > 0
				? planning.MaxAiCredits
				: CopilotPlannerOptions.DefaultAiCredits,
			Timeout = timeout,
		};

		switch (provider)
		{
			case PlannerProviderNames.Ollama:
				ollama.Validate();
				break;
			case PlannerProviderNames.Claude:
				claude.Validate();
				break;
			case PlannerProviderNames.Copilot:
				copilot.Validate();
				break;
		}

		return new PlanningConfiguration
		{
			Provider = provider,
			Ollama = ollama,
			Claude = claude,
			Copilot = copilot,
			Spending = spending,
		};
	}

	public static string NormalizeProvider(string? provider)
	{
		var trimmed = provider?.Trim() ?? string.Empty;
		return trimmed switch
		{
			"" => string.Empty,
			PlannerProviderNames.Ollama => PlannerProviderNames.Ollama,
			PlannerProviderNames.Claude => PlannerProviderNames.Claude,
			PlannerProviderNames.Copilot => PlannerProviderNames.Copilot,
			_ => throw new ArgumentException(
				$"Invalid planning provider \"{trimmed}\": use ollama, claude, or copilot."),
		};
	}

	public IPlannerProvider CreateProvider(
		ISpendStore? spendStore = null,
		IPlannerMetricsStore? metricsStore = null,
		IProcessRunner? processRunner = null,
		HttpMessageHandler? httpMessageHandler = null,
		bool allowDeterministicFallback = false)
	{
		if (string.IsNullOrEmpty(Provider))
		{
			if (allowDeterministicFallback)
			{
				return DeterministicFallbackPlanner.Instance;
			}
			throw new InvalidOperationException("Set planning.provider to ollama, claude, or copilot.");
		}

		return Provider switch
		{
			PlannerProviderNames.Ollama => new OllamaPlannerProvider(Ollama, httpMessageHandler),
			PlannerProviderNames.Claude => CreateClaudeProvider(spendStore, metricsStore, processRunner),
			PlannerProviderNames.Copilot => CreateCopilotProvider(spendStore, metricsStore, processRunner),
			_ => throw new InvalidOperationException($"Unsupported planning provider \"{Provider}\"."),
		};
	}

	private ClaudePlannerProvider CreateClaudeProvider(
		ISpendStore? spendStore,
		IPlannerMetricsStore? metricsStore,
		IProcessRunner? processRunner)
	{
		Spending.ValidateStoreRequirement(PlannerProviderNames.Claude, spendStore);
		return new ClaudePlannerProvider(
			Claude,
			processRunner ?? SystemProcessRunner.Shared,
			Spending,
			spendStore,
			metricsStore);
	}

	private CopilotPlannerProvider CreateCopilotProvider(
		ISpendStore? spendStore,
		IPlannerMetricsStore? metricsStore,
		IProcessRunner? processRunner)
	{
		Spending.ValidateStoreRequirement(PlannerProviderNames.Copilot, spendStore);
		return new CopilotPlannerProvider(
			Copilot,
			processRunner ?? SystemProcessRunner.Shared,
			Spending,
			spendStore,
			metricsStore);
	}
}

internal static partial class PlanningValidation
{
	[GeneratedRegex("^[A-Za-z0-9._/-]+$")]
	internal static partial Regex CliModelRegex();

	[GeneratedRegex("^[A-Za-z0-9._:/-]+$")]
	internal static partial Regex OllamaModelRegex();
}
