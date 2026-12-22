using System.Net;
using System.Text;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using AgentWayfinder.Storage.Sqlite.Planning;

namespace AgentWayfinder.Tests.Planning;

public sealed class PlanningProvidersTests
{
	private static readonly GraphQuerySchema SampleSchema = new(
		["Function", "Class"],
		["calls", "imports"]);

	private static PlanRequest SampleRequest() => new()
	{
		Question = "Where is main defined?",
		Schema = SampleSchema,
		MaxQueries = 3,
		MaxDepth = 2,
		MaxNodes = 20,
	};

	[Test]
	public async Task GraphPlanningProtocol_ValidatesStrictResponseContract()
	{
		var prompt = GraphPlanningProtocol.BuildPrompt(
			SampleRequest(),
			new GraphRetrievalCapabilities(Lexical: true, Vector: false));
		await Assert.That(prompt).Contains("Function");
		await Assert.That(prompt).Contains("MATCH");
		await Assert.That(prompt).Contains("candidates");

		var valid = GraphPlanningProtocol.ParseCandidates("""{"candidates":["MATCH (n:Function) RETURN n LIMIT 5"]}""");
		await Assert.That(valid.Count).IsEqualTo(1);

		string[] invalidPayloads =
		[
			"""{"candidates":[]}""",
			"""{}""",
			"""{"candidates":["   "]}""",
			"""{"candidates":["a","b","c","d"]}""",
			"""{"candidates":["a"],"confidence":0.9}""",
			"""{"candidates":["a"]} {}""",
			"not-json",
			"{\"candidates\":[\"" + new string('x', GraphPlanningProtocol.MaxResponseBytes) + "\"]}",
		];

		for (var i = 0; i < invalidPayloads.Length; i++)
		{
			var payload = invalidPayloads[i];
			var ex = Assert.Throws<PlannerException>(() => GraphPlanningProtocol.ParseCandidates(payload));
			await Assert.That(ex!.ErrorKind).IsEqualTo(PlannerErrorKind.InvalidResponse);
		}
	}

	[Test]
	public async Task PlanningConfiguration_ValidatesProvidersLimitsAndStoreRequirement()
	{
		var invalidProviderConfig = new WayfinderConfig
		{
			Planning = new PlanningConfig { Provider = "unknown-ai" },
		};
		Assert.Throws<ArgumentException>(() => PlanningConfiguration.FromConfig(invalidProviderConfig));

		var negativeLimitConfig = new WayfinderConfig
		{
			Planning = new PlanningConfig { Provider = PlannerProviderNames.Claude },
			Spending = new SpendingConfig
			{
				Claude = new ClaudeSpendingConfig { DailyUsd = -1 },
			},
		};
		Assert.Throws<ArgumentException>(() => PlanningConfiguration.FromConfig(negativeLimitConfig));

		var needsStoreConfig = PlanningConfiguration.FromConfig(new WayfinderConfig
		{
			Planning = new PlanningConfig { Provider = PlannerProviderNames.Copilot },
			Spending = new SpendingConfig
			{
				Copilot = new CopilotSpendingConfig { DailyAiCredits = 100 },
			},
		});
		Assert.Throws<InvalidOperationException>(() => needsStoreConfig.CreateProvider(spendStore: null));

		var emptyConfig = PlanningConfiguration.FromConfig(new WayfinderConfig());
		var fallback = emptyConfig.CreateProvider(allowDeterministicFallback: true);
		await Assert.That(fallback.Name).IsEqualTo(DeterministicFallbackPlanner.ProviderName);
	}

	[Test]
	public async Task OllamaPlannerProvider_HandlesSuccessHttpErrorTimeoutAndOversizedResponse()
	{
		string? capturedBody = null;
		Uri? capturedUri = null;
		using var handler = new FakeHttpMessageHandler(async (req, ct) =>
		{
			capturedUri = req.RequestUri;
			capturedBody = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					"""{"message":{"content":"{\"candidates\":[\"MATCH (n:Function {name: \\\"main\\\"}) RETURN n LIMIT 1\"]}"},"prompt_eval_count":120,"eval_count":24}""",
					Encoding.UTF8,
					"application/json"),
			};
		});

		using var provider = new OllamaPlannerProvider(
			new OllamaPlannerOptions
			{
				Model = "qwen3:8b",
				Endpoint = "http://127.0.0.1:11434",
				Timeout = TimeSpan.FromSeconds(5),
			},
			handler);

		var result = await provider.PlanAsync(SampleRequest(), CancellationToken.None);
		await Assert.That(capturedUri?.AbsolutePath).IsEqualTo("/api/chat");
		await Assert.That(capturedBody).Contains("Function");
		await Assert.That(result.Provider).IsEqualTo(PlannerProviderNames.Ollama);
		await Assert.That(result.Queries.Count).IsEqualTo(1);
		await Assert.That(result.Metric?.InputTokens).IsEqualTo(MetricValue.Exact(120));
		await Assert.That(result.Metric?.OutputTokens).IsEqualTo(MetricValue.Exact(24));

		using var errorHandler = new FakeHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
		using var errorProvider = new OllamaPlannerProvider(new OllamaPlannerOptions(), errorHandler);
		var unavailableEx = await Assert.ThrowsAsync<PlannerException>(async () =>
			await errorProvider.PlanAsync(SampleRequest(), CancellationToken.None));
		await Assert.That(unavailableEx!.ErrorKind).IsEqualTo(PlannerErrorKind.Unavailable);

		using var slowHandler = new FakeHttpMessageHandler(async (_, ct) =>
		{
			await Task.Delay(TimeSpan.FromSeconds(5), ct);
			return new HttpResponseMessage(HttpStatusCode.OK);
		});
		using var timeoutProvider = new OllamaPlannerProvider(
			new OllamaPlannerOptions { Timeout = TimeSpan.FromMilliseconds(40) },
			slowHandler);
		var timeoutEx = await Assert.ThrowsAsync<PlannerException>(async () =>
			await timeoutProvider.PlanAsync(SampleRequest(), CancellationToken.None));
		await Assert.That(timeoutEx!.ErrorKind).IsEqualTo(PlannerErrorKind.Timeout);

		using var oversizedHandler = new FakeHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(new string('a', OllamaPlannerOptions.MaxResponseBytes + 10)),
			}));
		using var oversizedProvider = new OllamaPlannerProvider(new OllamaPlannerOptions(), oversizedHandler);
		var oversizedEx = await Assert.ThrowsAsync<PlannerException>(async () =>
			await oversizedProvider.PlanAsync(SampleRequest(), CancellationToken.None));
		await Assert.That(oversizedEx!.ErrorKind).IsEqualTo(PlannerErrorKind.InvalidResponse);
	}

	[Test]
	public async Task ClaudePlannerProvider_HandlesSuccessFallbackTimeoutSpendLimitAndMetrics()
	{
		var fixedNow = new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);
		using var sessionStore = SqliteContributionSessionStore.Open(
			":memory:",
			new SqliteStoreOptions { Now = () => fixedNow });
		var plannerStore = new SqlitePlannerStore(sessionStore);
		var spending = new SpendingGovernance(default, new SpendLimits(Daily: 1.0, Weekly: 0, Monthly: 0));

		// 1. Success with spend settlement and metrics recorded
		var successRunner = new FakeProcessRunner(_ => new ProcessResult(
			ExitCode: 0,
			StandardOutput: """{"structured_output":{"candidates":["MATCH (n:Function) RETURN n LIMIT 1"]},"model":"sonnet","duration_api_ms":140,"total_cost_usd":0.25,"usage":{"input_tokens":80,"output_tokens":20}}""",
			StandardError: string.Empty,
			TimedOut: false,
			Duration: TimeSpan.FromMilliseconds(200)));

		var claude = new ClaudePlannerProvider(
			new ClaudePlannerOptions
			{
				Model = "sonnet",
				FallbackModel = "haiku",
				MaxBudgetUsd = 0.75,
				Effort = "medium",
			},
			successRunner,
			spending,
			plannerStore,
			plannerStore,
			() => fixedNow);

		var success = await claude.PlanAsync(SampleRequest(), CancellationToken.None);
		await Assert.That(success.Provider).IsEqualTo(PlannerProviderNames.Claude);
		await Assert.That(success.UsedFallback).IsFalse();
		await Assert.That(success.Queries.Count).IsEqualTo(1);
		await Assert.That(successRunner.Requests.Count).IsEqualTo(1);
		await Assert.That(successRunner.Requests[0].Arguments).Contains("--max-budget-usd");

		// 2. Model unavailable triggers fallback model execution
		var fallbackCall = 0;
		var fallbackRunner = new FakeProcessRunner(_ =>
		{
			fallbackCall++;
			if (fallbackCall == 1)
			{
				return new ProcessResult(1, string.Empty, "model sonnet is unavailable", false, TimeSpan.FromMilliseconds(30));
			}
			return new ProcessResult(
				0,
				"""{"structured_output":{"candidates":["MATCH (n:Function) RETURN n LIMIT 2"]},"model":"haiku","duration_api_ms":90,"total_cost_usd":0.10,"usage":{"input_tokens":70,"output_tokens":15}}""",
				string.Empty,
				false,
				TimeSpan.FromMilliseconds(120));
		});

		var fallbackProvider = new ClaudePlannerProvider(
			new ClaudePlannerOptions { Model = "sonnet", FallbackModel = "haiku", MaxBudgetUsd = 0.50 },
			fallbackRunner,
			spending,
			plannerStore,
			plannerStore,
			() => fixedNow);

		var fallbackResult = await fallbackProvider.PlanAsync(SampleRequest(), CancellationToken.None);
		await Assert.That(fallbackResult.UsedFallback).IsTrue();
		await Assert.That(fallbackResult.Model).IsEqualTo("haiku");
		await Assert.That(fallbackRunner.Requests.Count).IsEqualTo(2);

		// 3. Timeout records timeout metric
		var timeoutRunner = new FakeProcessRunner(_ => new ProcessResult(-1, string.Empty, string.Empty, TimedOut: true, TimeSpan.FromSeconds(5)));
		var timeoutProvider = new ClaudePlannerProvider(
			new ClaudePlannerOptions { Model = "sonnet", MaxBudgetUsd = 0.20 },
			timeoutRunner,
			spending,
			plannerStore,
			plannerStore,
			() => fixedNow);

		var timeoutEx = await Assert.ThrowsAsync<PlannerException>(async () =>
			await timeoutProvider.PlanAsync(SampleRequest(), CancellationToken.None));
		await Assert.That(timeoutEx!.ErrorKind).IsEqualTo(PlannerErrorKind.Timeout);

		// 4. Exhaust remaining daily budget (0.25 + 0.10 + 0.20 reserved = 0.55 used -> reserve remaining 0.45)
		_ = await plannerStore.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.45, 0.45, new SpendLimits(1.0, 0, 0)),
			CancellationToken.None);

		var blockedRunner = new FakeProcessRunner(_ => throw new InvalidOperationException("must not run"));
		var blockedProvider = new ClaudePlannerProvider(
			new ClaudePlannerOptions { Model = "sonnet", MaxBudgetUsd = 0.25 },
			blockedRunner,
			spending,
			plannerStore,
			plannerStore,
			() => fixedNow);

		var spendEx = await Assert.ThrowsAsync<PlannerException>(async () =>
			await blockedProvider.PlanAsync(SampleRequest(), CancellationToken.None));
		await Assert.That(spendEx!.ErrorKind).IsEqualTo(PlannerErrorKind.SpendLimitExceeded);
		await Assert.That(blockedRunner.Requests.Count).IsEqualTo(0);

		var dailyMetrics = await plannerStore.ReadClaudePlannerDailyMetricsAsync(fixedNow, CancellationToken.None);
		await Assert.That(dailyMetrics.Sum(static m => m.Successes)).IsEqualTo(1);
		await Assert.That(dailyMetrics.Sum(static m => m.Fallbacks)).IsEqualTo(1);
		await Assert.That(dailyMetrics.Sum(static m => m.Timeouts)).IsEqualTo(1);
	}

	[Test]
	public async Task CopilotPlannerProvider_HandlesSuccessUsageFileSettlementFailureTimeoutAndSpendLimit()
	{
		var fixedNow = new DateTimeOffset(2026, 6, 12, 12, 0, 0, TimeSpan.Zero);
		var usageDir = Path.Combine(AppContext.BaseDirectory, "planning-test-runs", $"copilot-{Guid.NewGuid():N}");
		Directory.CreateDirectory(usageDir);

		try
		{
			using var sessionStore = SqliteContributionSessionStore.Open(
				":memory:",
				new SqliteStoreOptions { Now = () => fixedNow });
			var plannerStore = new SqlitePlannerStore(sessionStore);
			var spending = new SpendingGovernance(new SpendLimits(Daily: 50, Weekly: 0, Monthly: 0), default);

			var runner = new FakeProcessRunner(req =>
			{
				var usageIndex = -1;
				for (var i = 0; i < req.Arguments.Count - 1; i++)
				{
					if (string.Equals(req.Arguments[i], "--usage-output-file", StringComparison.Ordinal))
					{
						usageIndex = i + 1;
						break;
					}
				}
				if (usageIndex >= 0)
				{
					File.WriteAllText(
						req.Arguments[usageIndex],
						"""{"currentModel":"gpt-5.6-luna","totalNanoAiu":5000,"totalPremiumRequestCost":2,"totalUserRequests":1,"totalApiDurationMs":130,"modelMetrics":{"gpt-5.6-luna":{"usage":{"inputTokens":110,"outputTokens":45,"cacheReadTokens":12,"cacheWriteTokens":4,"reasoningTokens":18}}}}""");
				}

				return new ProcessResult(
					ExitCode: 0,
					StandardOutput: """{"type":"assistant.message","data":{"content":"{\"candidates\":[\"MATCH (n:Function) RETURN n LIMIT 1\"]}","outputTokens":45,"totalNanoAiu":5000}}""",
					StandardError: string.Empty,
					TimedOut: false,
					Duration: TimeSpan.FromMilliseconds(180));
			});

			var provider = new CopilotPlannerProvider(
				new CopilotPlannerOptions
				{
					Model = CopilotPlannerOptions.DefaultModel,
					MaxAiCredits = 30,
					TokenBudget = 8_192,
				},
				runner,
				spending,
				plannerStore,
				plannerStore,
				() => fixedNow,
				usageFileDirectory: usageDir);

			var plan = await provider.PlanAsync(SampleRequest(), CancellationToken.None);
			await Assert.That(plan.Provider).IsEqualTo(PlannerProviderNames.Copilot);
			await Assert.That(plan.Model).IsEqualTo("gpt-5.6-luna");
			await Assert.That(plan.Queries.Count).IsEqualTo(1);
			await Assert.That(runner.Requests[0].Arguments).Contains("--reasoning-effort");

			// Settled exact 2 credits out of 50 daily -> 48 remaining; reserving 30 succeeds, then 30 fails!
			var secondTimeoutRunner = new FakeProcessRunner(_ => new ProcessResult(-1, string.Empty, string.Empty, TimedOut: true, TimeSpan.FromSeconds(1)));
			var timeoutProvider = new CopilotPlannerProvider(
				new CopilotPlannerOptions { Model = "gpt-5.6-luna", MaxAiCredits = 30, TokenBudget = 8_192 },
				secondTimeoutRunner,
				spending,
				plannerStore,
				plannerStore,
				() => fixedNow,
				usageFileDirectory: usageDir);

			var timeoutEx = await Assert.ThrowsAsync<PlannerException>(async () =>
				await timeoutProvider.PlanAsync(SampleRequest(), CancellationToken.None));
			await Assert.That(timeoutEx!.ErrorKind).IsEqualTo(PlannerErrorKind.Timeout);

			// Now 2 + 30 = 32 credits used out of 50 -> remaining 18 < minimum 30 -> SpendLimitExceeded
			var blockedProvider = new CopilotPlannerProvider(
				new CopilotPlannerOptions { Model = "gpt-5.6-luna", MaxAiCredits = 30, TokenBudget = 8_192 },
				new FakeProcessRunner(_ => throw new InvalidOperationException("must not execute")),
				spending,
				plannerStore,
				plannerStore,
				() => fixedNow,
				usageFileDirectory: usageDir);

			var spendEx = await Assert.ThrowsAsync<PlannerException>(async () =>
				await blockedProvider.PlanAsync(SampleRequest(), CancellationToken.None));
			await Assert.That(spendEx!.ErrorKind).IsEqualTo(PlannerErrorKind.SpendLimitExceeded);

			// Prompt budget exceeded throws without running process and records failure metric
			var tinyBudgetProvider = new CopilotPlannerProvider(
				new CopilotPlannerOptions { Model = "gpt-5.6-luna", MaxAiCredits = 30, TokenBudget = 16 },
				new FakeProcessRunner(_ => throw new InvalidOperationException("must not execute")),
				SpendingGovernance.Unlimited,
				spendStore: null,
				metricsStore: plannerStore,
				now: () => fixedNow,
				usageFileDirectory: usageDir);

			var promptEx = await Assert.ThrowsAsync<PlannerException>(async () =>
				await tinyBudgetProvider.PlanAsync(SampleRequest(), CancellationToken.None));
			await Assert.That(promptEx!.ErrorKind).IsEqualTo(PlannerErrorKind.PromptBudgetExceeded);

			var daily = await plannerStore.ReadCopilotPlannerDailyMetricsAsync(fixedNow, CancellationToken.None);
			await Assert.That(daily.Count).IsEqualTo(1);
			await Assert.That(daily[0].Successes).IsEqualTo(1);
			await Assert.That(daily[0].Timeouts).IsEqualTo(1);
			await Assert.That(daily[0].Failures).IsEqualTo(1);
		}
		finally
		{
			if (Directory.Exists(usageDir))
			{
				Directory.Delete(usageDir, recursive: true);
			}
		}
	}

	private sealed class FakeHttpMessageHandler(
		Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			handler(request, cancellationToken);
	}

	private sealed class FakeProcessRunner(Func<ProcessRequest, ProcessResult> handler) : IProcessRunner
	{
		public List<ProcessRequest> Requests { get; } = [];

		public ValueTask<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			Requests.Add(request);
			return ValueTask.FromResult(handler(request));
		}
	}
}
