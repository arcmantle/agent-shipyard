using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AgentWayfinder.Core.Planning;

public sealed class OllamaPlannerProvider : IPlannerProvider, IDisposable
{
	private const string SystemInstruction =
		"Return only JSON query candidates. Do not use tools or report confidence.";

	private static readonly JsonElement ResponseSchemaElement = ParseSchemaElement();

	private readonly OllamaPlannerOptions _options;
	private readonly HttpClient _httpClient;
	private readonly Func<DateTimeOffset> _now;
	private readonly GraphRetrievalCapabilities _capabilities;

	public OllamaPlannerProvider(
		OllamaPlannerOptions options,
		HttpMessageHandler? httpMessageHandler = null,
		Func<DateTimeOffset>? now = null,
		GraphRetrievalCapabilities? capabilities = null)
	{
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();

		_options = options;
		_now = now ?? (() => DateTimeOffset.UtcNow);
		_capabilities = capabilities ?? new GraphRetrievalCapabilities(Lexical: true, Vector: false);
		_httpClient = httpMessageHandler is not null
			? new HttpClient(httpMessageHandler, disposeHandler: false)
			: new HttpClient();
		_httpClient.Timeout = Timeout.InfiniteTimeSpan;
	}

	public string Name => PlannerProviderNames.Ollama;

	public async ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		var recordedAt = _now().ToUniversalTime();
		var started = Stopwatch.GetTimestamp();
		var prompt = GraphPlanningProtocol.BuildPrompt(request, _capabilities);
		var promptBytes = Encoding.UTF8.GetByteCount(prompt);

		var chatRequest = new OllamaChatRequest
		{
			Model = _options.Model,
			Messages =
			[
				new OllamaChatMessage { Role = "system", Content = SystemInstruction },
				new OllamaChatMessage { Role = "user", Content = prompt },
			],
			Format = ResponseSchemaElement,
			Options = new OllamaChatOptions
			{
				NumCtx = OllamaPlannerOptions.DefaultContextTokens,
				NumPredict = OllamaPlannerOptions.DefaultPredictionTokens,
				NumThread = OllamaPlannerOptions.DefaultThreadLimit,
			},
			Think = false,
			KeepAlive = "0",
			Stream = false,
		};

		var payload = JsonSerializer.SerializeToUtf8Bytes(chatRequest, PlanningJsonContext.Default.OllamaChatRequest);
		var endpoint = _options.Endpoint.Trim().TrimEnd('/');
		var requestUri = new Uri(endpoint + "/api/chat", UriKind.Absolute);

		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutCts.CancelAfter(_options.Timeout);

		using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri);
		httpRequest.Content = new ByteArrayContent(payload);
		httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

		HttpResponseMessage httpResponse;
		try
		{
			httpResponse = await _httpClient.SendAsync(
				httpRequest,
				HttpCompletionOption.ResponseHeadersRead,
				timeoutCts.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
		{
			throw new PlannerException(
				PlannerErrorKind.Timeout,
				$"Ollama planner timed out after {_options.Timeout.TotalSeconds:0.##}s.",
				ex);
		}
		catch (HttpRequestException ex)
		{
			throw new PlannerException(
				PlannerErrorKind.Unavailable,
				$"run Ollama planner: {ex.Message}",
				ex);
		}

		using (httpResponse)
		{
			var statusCode = (int)httpResponse.StatusCode;
			if (statusCode < 200 || statusCode >= 300)
			{
				throw new PlannerException(
					PlannerErrorKind.Unavailable,
					$"run Ollama planner: unexpected HTTP status {statusCode} {httpResponse.ReasonPhrase}");
			}

			byte[] responseBytes;
			try
			{
				responseBytes = await ReadBoundedBytesAsync(
					httpResponse.Content,
					OllamaPlannerOptions.MaxResponseBytes,
					timeoutCts.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
			{
				throw new PlannerException(
					PlannerErrorKind.Timeout,
					$"Ollama planner timed out while reading response.",
					ex);
			}

			OllamaChatResponse? parsed;
			try
			{
				parsed = JsonSerializer.Deserialize(responseBytes, PlanningJsonContext.Default.OllamaChatResponse);
			}
			catch (JsonException ex)
			{
				throw new PlannerException(
					PlannerErrorKind.InvalidResponse,
					$"parse Ollama planner response: {ex.Message}",
					ex);
			}

			var content = !string.IsNullOrWhiteSpace(parsed?.Message?.Content)
				? parsed.Message.Content
				: parsed?.Response;
			if (string.IsNullOrWhiteSpace(content))
			{
				throw new PlannerException(
					PlannerErrorKind.InvalidResponse,
					"parse Ollama planner response: missing message content");
			}

			var candidates = GraphPlanningProtocol.ParseCandidates(content);
			var duration = Stopwatch.GetElapsedTime(started);
			var inputTokens = parsed?.PromptEvalCount is > 0
				? MetricValue.Exact(parsed.PromptEvalCount.Value)
				: MetricValue.Unavailable();
			var outputTokens = parsed?.EvalCount is > 0
				? MetricValue.Exact(parsed.EvalCount.Value)
				: MetricValue.Unavailable();

			return new PlanResult
			{
				Provider = Name,
				Model = _options.Model,
				Queries = candidates,
				SearchTerms = GraphPlanningProtocol.ExtractSearchTerms(request.Question, request.Hints),
				Rationale = $"Planned {candidates.Count} candidate queries with Ollama model {_options.Model}.",
				UsedFallback = false,
				Metric = new PlannerMetric
				{
					Provider = Name,
					RecordedAt = recordedAt,
					Model = _options.Model,
					ActualModel = _options.Model,
					Outcome = "success",
					Duration = duration,
					PromptBytes = promptBytes,
					ResponseBytes = responseBytes.Length,
					InputTokens = inputTokens,
					OutputTokens = outputTokens,
					CostUsd = DollarValue.Unavailable(),
				},
			};
		}
	}

	public void Dispose()
	{
		_httpClient.Dispose();
	}

	private static async ValueTask<byte[]> ReadBoundedBytesAsync(
		HttpContent content,
		int maxBytes,
		CancellationToken cancellationToken)
	{
		await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
		using var memory = new MemoryStream();
		var buffer = new byte[1024];
		var total = 0;

		while (true)
		{
			var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
			if (read == 0)
			{
				break;
			}
			total += read;
			if (total > maxBytes)
			{
				throw new PlannerException(
					PlannerErrorKind.InvalidResponse,
					$"read Ollama planner response: exceeds {maxBytes} bytes");
			}
			memory.Write(buffer, 0, read);
		}

		return memory.ToArray();
	}

	private static JsonElement ParseSchemaElement()
	{
		using var doc = JsonDocument.Parse(GraphPlanningProtocol.ResponseSchema);
		return doc.RootElement.Clone();
	}
}
