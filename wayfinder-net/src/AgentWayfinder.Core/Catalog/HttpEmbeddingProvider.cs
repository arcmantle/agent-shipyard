using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AgentWayfinder.Core.Catalog;

public enum EmbeddingEndpointFormat
{
	Ollama,
	OpenAiCompatible,
}

public sealed class HttpEmbeddingProviderOptions
{
	public const string DefaultOllamaEndpoint = "http://127.0.0.1:11434";
	public const string DefaultOllamaModel = "qwen3-embedding:4b";
	public const int DefaultMaxBatchSize = 32;
	public const int DefaultMaxResponseBytes = 4 * 1024 * 1024;
	public const int DefaultOllamaThreadLimit = 1;
	public const string DefaultOllamaKeepAlive = "5m";

	public EmbeddingEndpointFormat Format { get; init; } = EmbeddingEndpointFormat.Ollama;

	public string Endpoint { get; init; } = DefaultOllamaEndpoint;

	public string Model { get; init; } = DefaultOllamaModel;

	public string? ApiKey { get; init; }

	public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

	public int MaxBatchSize { get; init; } = DefaultMaxBatchSize;

	public int OllamaThreadLimit { get; init; } = DefaultOllamaThreadLimit;

	public string OllamaKeepAlive { get; init; } = DefaultOllamaKeepAlive;

	public int MaxResponseBytes { get; init; } = DefaultMaxResponseBytes;
}

public sealed class HttpEmbeddingProvider : IEmbeddingProvider, IDisposable
{
	private readonly HttpClient _httpClient;
	private readonly EmbeddingEndpointFormat _format;
	private readonly string _endpoint;
	private readonly string _model;
	private readonly string? _apiKey;
	private readonly TimeSpan _timeout;
	private readonly int _maxBatchSize;
	private readonly int _ollamaThreadLimit;
	private readonly string _ollamaKeepAlive;
	private readonly int _maxResponseBytes;
	private int _disposed;

	public HttpEmbeddingProvider(
		HttpEmbeddingProviderOptions? options = null,
		HttpMessageHandler? handler = null,
		bool disposeHandler = false)
	{
		options ??= new HttpEmbeddingProviderOptions();

		var endpoint = (options.Endpoint ?? string.Empty).Trim();
		if (endpoint.Length == 0 && options.Format == EmbeddingEndpointFormat.Ollama)
		{
			endpoint = HttpEmbeddingProviderOptions.DefaultOllamaEndpoint;
		}

		if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var parsedUri) ||
			(!string.Equals(parsedUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
			 !string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
			string.IsNullOrEmpty(parsedUri.Host))
		{
			throw new ArgumentException("Embedding provider endpoint must be an absolute HTTP or HTTPS URL.", nameof(options));
		}

		var model = (options.Model ?? string.Empty).Trim();
		if (model.Length == 0)
		{
			if (options.Format == EmbeddingEndpointFormat.Ollama)
			{
				model = HttpEmbeddingProviderOptions.DefaultOllamaModel;
			}
			else
			{
				throw new ArgumentException("Embedding provider model is required.", nameof(options));
			}
		}

		if (options.MaxBatchSize <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(options), "Embedding batch size must be positive.");
		}
		if (options.MaxResponseBytes <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(options), "Maximum embedding response bytes must be positive.");
		}

		_format = options.Format;
		_endpoint = endpoint.TrimEnd('/');
		_model = model;
		_apiKey = string.IsNullOrWhiteSpace(options.ApiKey) ? null : options.ApiKey.Trim();
		_timeout = options.Timeout > TimeSpan.Zero ? options.Timeout : TimeSpan.FromSeconds(10);
		_maxBatchSize = options.MaxBatchSize;
		_ollamaThreadLimit = options.OllamaThreadLimit > 0 ? options.OllamaThreadLimit : HttpEmbeddingProviderOptions.DefaultOllamaThreadLimit;
		_ollamaKeepAlive = string.IsNullOrWhiteSpace(options.OllamaKeepAlive)
			? HttpEmbeddingProviderOptions.DefaultOllamaKeepAlive
			: options.OllamaKeepAlive.Trim();
		_maxResponseBytes = options.MaxResponseBytes;

		_httpClient = handler is not null
			? new HttpClient(handler, disposeHandler)
			: new HttpClient();
		_httpClient.Timeout = Timeout.InfiniteTimeSpan;
	}

	public static HttpEmbeddingProvider CreateOllama(
		string? model = null,
		string? endpoint = null,
		TimeSpan? timeout = null,
		HttpMessageHandler? handler = null,
		bool disposeHandler = false) =>
		new(
			new HttpEmbeddingProviderOptions
			{
				Format = EmbeddingEndpointFormat.Ollama,
				Model = string.IsNullOrWhiteSpace(model) ? HttpEmbeddingProviderOptions.DefaultOllamaModel : model,
				Endpoint = string.IsNullOrWhiteSpace(endpoint) ? HttpEmbeddingProviderOptions.DefaultOllamaEndpoint : endpoint,
				Timeout = timeout ?? TimeSpan.FromSeconds(10),
			},
			handler,
			disposeHandler);

	public static HttpEmbeddingProvider CreateOpenAiCompatible(
		string model,
		string endpoint,
		string? apiKey = null,
		TimeSpan? timeout = null,
		HttpMessageHandler? handler = null,
		bool disposeHandler = false) =>
		new(
			new HttpEmbeddingProviderOptions
			{
				Format = EmbeddingEndpointFormat.OpenAiCompatible,
				Model = model,
				Endpoint = endpoint,
				ApiKey = apiKey,
				Timeout = timeout ?? TimeSpan.FromSeconds(10),
			},
			handler,
			disposeHandler);

	public string Name => _format == EmbeddingEndpointFormat.Ollama ? "ollama" : "openai";

	public async ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedAsync(
		IReadOnlyList<string> texts,
		CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
		ArgumentNullException.ThrowIfNull(texts);
		if (texts.Count == 0)
		{
			throw new ArgumentException("At least one text is required for embedding generation.", nameof(texts));
		}

		for (var i = 0; i < texts.Count; i++)
		{
			if (string.IsNullOrWhiteSpace(texts[i]))
			{
				throw new ArgumentException("Embedding input text must be non-empty.", nameof(texts));
			}
		}

		var results = new List<IReadOnlyList<float>>(texts.Count);
		var keepAlive = texts.Count == 1 ? "0" : _ollamaKeepAlive;

		for (var start = 0; start < texts.Count; start += _maxBatchSize)
		{
			var count = Math.Min(_maxBatchSize, texts.Count - start);
			var batch = new string[count];
			for (var i = 0; i < count; i++)
			{
				batch[i] = texts[start + i];
			}

			var batchVectors = _format switch
			{
				EmbeddingEndpointFormat.Ollama => await EmbedOllamaBatchAsync(batch, keepAlive, cancellationToken).ConfigureAwait(false),
				EmbeddingEndpointFormat.OpenAiCompatible => await EmbedOpenAiBatchAsync(batch, cancellationToken).ConfigureAwait(false),
				_ => throw new InvalidOperationException($"Unsupported embedding endpoint format {_format}."),
			};

			results.AddRange(batchVectors);
		}

		return results;
	}

	public async ValueTask ReleaseModelAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
		if (_format != EmbeddingEndpointFormat.Ollama)
		{
			return;
		}

		using var timeoutCts = CreateLinkedTimeout(cancellationToken);
		var payload = new OllamaReleaseRequest(_model, "0");
		var json = JsonSerializer.Serialize(payload, CatalogJsonContext.Default.OllamaReleaseRequest);

		using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint + "/api/generate");
		request.Content = new StringContent(json, Encoding.UTF8, "application/json");

		using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
		{
			throw new HttpRequestException(
				$"Release Ollama embedding model failed with status {(int)response.StatusCode} ({response.StatusCode}).",
				inner: null,
				response.StatusCode);
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0)
		{
			_httpClient.Dispose();
		}
	}

	private async Task<IReadOnlyList<IReadOnlyList<float>>> EmbedOllamaBatchAsync(
		string[] batch,
		string keepAlive,
		CancellationToken cancellationToken)
	{
		using var timeoutCts = CreateLinkedTimeout(cancellationToken);
		var payload = new OllamaEmbedRequest(
			_model,
			batch,
			new OllamaEmbedOptions(_ollamaThreadLimit),
			keepAlive);
		var json = JsonSerializer.Serialize(payload, CatalogJsonContext.Default.OllamaEmbedRequest);

		using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint + "/api/embed");
		request.Content = new StringContent(json, Encoding.UTF8, "application/json");

		using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return await EmbedOllamaLegacyAsync(batch, keepAlive, cancellationToken).ConfigureAwait(false);
		}

		if (!response.IsSuccessStatusCode)
		{
			throw new HttpRequestException(
				$"Request Ollama embedding failed with status {(int)response.StatusCode} ({response.StatusCode}).",
				inner: null,
				response.StatusCode);
		}

		var bytes = await ReadBoundedResponseAsync(response, timeoutCts.Token).ConfigureAwait(false);
		var decoded = JsonSerializer.Deserialize(bytes, CatalogJsonContext.Default.OllamaEmbedResponse)
			?? throw new InvalidOperationException("Decode Ollama embedding response: empty payload.");

		if (decoded.Embeddings is null || decoded.Embeddings.Length != batch.Length)
		{
			throw new InvalidOperationException($"Decode Ollama embedding response: expected {batch.Length} embeddings.");
		}

		var vectors = new IReadOnlyList<float>[batch.Length];
		for (var i = 0; i < decoded.Embeddings.Length; i++)
		{
			ValidateVector(decoded.Embeddings[i], "Ollama");
			vectors[i] = decoded.Embeddings[i];
		}
		return vectors;
	}

	private async Task<IReadOnlyList<IReadOnlyList<float>>> EmbedOllamaLegacyAsync(
		string[] batch,
		string keepAlive,
		CancellationToken cancellationToken)
	{
		var vectors = new IReadOnlyList<float>[batch.Length];
		for (var i = 0; i < batch.Length; i++)
		{
			using var timeoutCts = CreateLinkedTimeout(cancellationToken);
			var payload = new OllamaLegacyEmbeddingsRequest(
				_model,
				batch[i],
				new OllamaEmbedOptions(_ollamaThreadLimit),
				keepAlive);
			var json = JsonSerializer.Serialize(payload, CatalogJsonContext.Default.OllamaLegacyEmbeddingsRequest);

			using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint + "/api/embeddings");
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");

			using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpRequestException(
					$"Request Ollama legacy embedding failed with status {(int)response.StatusCode} ({response.StatusCode}).",
					inner: null,
					response.StatusCode);
			}

			var bytes = await ReadBoundedResponseAsync(response, timeoutCts.Token).ConfigureAwait(false);
			var decoded = JsonSerializer.Deserialize(bytes, CatalogJsonContext.Default.OllamaLegacyEmbeddingsResponse)
				?? throw new InvalidOperationException("Decode Ollama legacy embedding response: empty payload.");

			ValidateVector(decoded.Embedding, "Ollama");
			vectors[i] = decoded.Embedding!;
		}

		return vectors;
	}

	private async Task<IReadOnlyList<IReadOnlyList<float>>> EmbedOpenAiBatchAsync(
		string[] batch,
		CancellationToken cancellationToken)
	{
		using var timeoutCts = CreateLinkedTimeout(cancellationToken);
		var payload = new OpenAiEmbeddingRequest(_model, batch);
		var json = JsonSerializer.Serialize(payload, CatalogJsonContext.Default.OpenAiEmbeddingRequest);

		var url = ResolveOpenAiEmbeddingsUrl(_endpoint);
		using var request = new HttpRequestMessage(HttpMethod.Post, url);
		request.Content = new StringContent(json, Encoding.UTF8, "application/json");
		if (_apiKey is not null)
		{
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
		}

		using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
		{
			throw new HttpRequestException(
				$"Request OpenAI-compatible embedding failed with status {(int)response.StatusCode} ({response.StatusCode}).",
				inner: null,
				response.StatusCode);
		}

		var bytes = await ReadBoundedResponseAsync(response, timeoutCts.Token).ConfigureAwait(false);
		var decoded = JsonSerializer.Deserialize(bytes, CatalogJsonContext.Default.OpenAiEmbeddingResponse)
			?? throw new InvalidOperationException("Decode OpenAI-compatible embedding response: empty payload.");

		if (decoded.Data is null || decoded.Data.Count != batch.Length)
		{
			throw new InvalidOperationException($"Decode OpenAI-compatible embedding response: expected {batch.Length} embeddings.");
		}

		var vectors = new IReadOnlyList<float>?[batch.Length];
		for (var i = 0; i < decoded.Data.Count; i++)
		{
			var item = decoded.Data[i];
			if (item.Index < 0 || item.Index >= batch.Length)
			{
				throw new InvalidOperationException($"Decode OpenAI-compatible embedding response: invalid embedding index {item.Index}.");
			}
			if (vectors[item.Index] is not null)
			{
				throw new InvalidOperationException($"Decode OpenAI-compatible embedding response: duplicate embedding index {item.Index}.");
			}
			ValidateVector(item.Embedding, "OpenAI-compatible");
			vectors[item.Index] = item.Embedding!;
		}

		var result = new IReadOnlyList<float>[batch.Length];
		for (var i = 0; i < vectors.Length; i++)
		{
			result[i] = vectors[i] ?? throw new InvalidOperationException($"Decode OpenAI-compatible embedding response: missing embedding at index {i}.");
		}
		return result;
	}

	private static string ResolveOpenAiEmbeddingsUrl(string endpoint)
	{
		if (endpoint.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase))
		{
			return endpoint;
		}
		if (endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
		{
			return endpoint + "/embeddings";
		}
		return endpoint + "/v1/embeddings";
	}

	private async Task<byte[]> ReadBoundedResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
	{
		await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
		using var memory = new MemoryStream();
		var buffer = new byte[8192];
		var totalRead = 0;

		while (true)
		{
			var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
			if (read == 0)
			{
				break;
			}

			totalRead += read;
			if (totalRead > _maxResponseBytes)
			{
				throw new InvalidOperationException($"Read embedding response: exceeds {_maxResponseBytes} bytes.");
			}

			memory.Write(buffer, 0, read);
		}

		return memory.ToArray();
	}

	private static void ValidateVector(float[]? vector, string providerName)
	{
		if (vector is null || vector.Length == 0)
		{
			throw new InvalidOperationException($"Decode {providerName} embedding response: embeddings must be non-empty.");
		}
		for (var i = 0; i < vector.Length; i++)
		{
			if (!float.IsFinite(vector[i]))
			{
				throw new InvalidOperationException($"Decode {providerName} embedding response: embedding contains non-finite values.");
			}
		}
	}

	private CancellationTokenSource CreateLinkedTimeout(CancellationToken cancellationToken)
	{
		var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		cts.CancelAfter(_timeout);
		return cts;
	}
}
