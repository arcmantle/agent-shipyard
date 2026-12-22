using System.Net;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Core.Catalog;

namespace AgentWayfinder.Tests.Catalog;

public sealed class CatalogHttpEmbeddingProviderTests
{
	private static readonly float[] FirstLegacyVector = [1.0f, 0.0f];
	private static readonly float[] SecondLegacyVector = [0.0f, 1.0f];

	[Test]
	public async Task OllamaProvider_CallsApiEmbedAndChunksBatches()
	{
		var seenRequests = new List<(string Url, string Body)>();
		using var handler = new FakeHttpMessageHandler(async (req, ct) =>
		{
			var body = await req.Content!.ReadAsStringAsync(ct);
			seenRequests.Add((req.RequestUri!.ToString(), body));

			using var doc = JsonDocument.Parse(body);
			var inputs = doc.RootElement.GetProperty("input");
			var count = inputs.GetArrayLength();
			var embeddings = new List<float[]>(count);
			for (var i = 0; i < count; i++)
			{
				embeddings.Add([i + 1.0f, 0.5f]);
			}

			var json = JsonSerializer.Serialize(new { embeddings });
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(json, Encoding.UTF8, "application/json"),
			};
		});

		using var provider = new HttpEmbeddingProvider(
			new HttpEmbeddingProviderOptions
			{
				Format = EmbeddingEndpointFormat.Ollama,
				Endpoint = "http://127.0.0.1:11434/",
				Model = "qwen3-embedding:4b",
				MaxBatchSize = 2,
			},
			handler);

		var vectors = await provider.EmbedAsync(["alpha", "beta", "gamma"], CancellationToken.None);

		await Assert.That(provider.Name).IsEqualTo("ollama");
		await Assert.That(seenRequests.Count).IsEqualTo(2);
		await Assert.That(seenRequests[0].Url).IsEqualTo("http://127.0.0.1:11434/api/embed");
		await Assert.That(seenRequests[0].Body).Contains("\"num_thread\":1");
		await Assert.That(seenRequests[0].Body).Contains("\"keep_alive\":\"5m\"");
		await Assert.That(vectors.Count).IsEqualTo(3);
		await Assert.That(vectors[0][0]).IsEqualTo(1.0f);
		await Assert.That(vectors[1][0]).IsEqualTo(2.0f);
		await Assert.That(vectors[2][0]).IsEqualTo(1.0f);

		// Verify ReleaseModelAsync posts keep_alive=0 to /api/generate.
		using var releaseHandler = new FakeHttpMessageHandler(async (req, ct) =>
		{
			var body = await req.Content!.ReadAsStringAsync(ct);
			seenRequests.Add((req.RequestUri!.ToString(), body));
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent("{}", Encoding.UTF8, "application/json"),
			};
		});
		using var releaseProvider = HttpEmbeddingProvider.CreateOllama(handler: releaseHandler);
		await releaseProvider.ReleaseModelAsync(CancellationToken.None);
		await Assert.That(seenRequests[^1].Url).IsEqualTo("http://127.0.0.1:11434/api/generate");
		await Assert.That(seenRequests[^1].Body).Contains("\"keep_alive\":\"0\"");
	}

	[Test]
	public async Task OllamaProvider_FallsBackToLegacyApiEmbeddingsOn404()
	{
		var seenPaths = new List<string>();
		using var handler = new FakeHttpMessageHandler(async (req, ct) =>
		{
			var path = req.RequestUri!.AbsolutePath;
			seenPaths.Add(path);
			if (path == "/api/embed")
			{
				return new HttpResponseMessage(HttpStatusCode.NotFound);
			}

			var body = await req.Content!.ReadAsStringAsync(ct);
			using var doc = JsonDocument.Parse(body);
			var prompt = doc.RootElement.GetProperty("prompt").GetString();
			var vec = prompt == "first" ? FirstLegacyVector : SecondLegacyVector;
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(JsonSerializer.Serialize(new { embedding = vec }), Encoding.UTF8, "application/json"),
			};
		});

		using var provider = HttpEmbeddingProvider.CreateOllama(handler: handler);
		var vectors = await provider.EmbedAsync(["first", "second"], CancellationToken.None);

		await Assert.That(seenPaths.Count).IsEqualTo(3);
		await Assert.That(seenPaths[0]).IsEqualTo("/api/embed");
		await Assert.That(seenPaths[1]).IsEqualTo("/api/embeddings");
		await Assert.That(seenPaths[2]).IsEqualTo("/api/embeddings");
		await Assert.That(vectors[0][0]).IsEqualTo(1.0f);
		await Assert.That(vectors[1][1]).IsEqualTo(1.0f);
	}

	[Test]
	public async Task OpenAiCompatibleProvider_SendsBearerAuthAndOrdersByIndex()
	{
		string? seenAuth = null;
		string? seenUrl = null;
		using var handler = new FakeHttpMessageHandler((req, _) =>
		{
			seenAuth = req.Headers.Authorization?.ToString();
			seenUrl = req.RequestUri!.ToString();

			// Intentionally return indices out of order (1 before 0).
			const string payload = """
				{
					"data": [
						{ "index": 1, "embedding": [0.0, 1.0] },
						{ "index": 0, "embedding": [1.0, 0.0] }
					]
				}
				""";
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(payload, Encoding.UTF8, "application/json"),
			});
		});

		using var provider = HttpEmbeddingProvider.CreateOpenAiCompatible(
			model: "text-embedding-3-small",
			endpoint: "https://api.example.test/v1",
			apiKey: "secret-key",
			handler: handler);

		var vectors = await provider.EmbedAsync(["alpha", "beta"], CancellationToken.None);

		await Assert.That(provider.Name).IsEqualTo("openai");
		await Assert.That(seenUrl).IsEqualTo("https://api.example.test/v1/embeddings");
		await Assert.That(seenAuth).IsEqualTo("Bearer secret-key");
		await Assert.That(vectors.Count).IsEqualTo(2);
		await Assert.That(vectors[0][0]).IsEqualTo(1.0f);
		await Assert.That(vectors[1][1]).IsEqualTo(1.0f);
	}

	[Test]
	public async Task Provider_RejectsInvalidResponsesAndOversizedPayloads()
	{
		using var oversizeHandler = new FakeHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(new string(' ', 512), Encoding.UTF8, "application/json"),
			}));

		using var oversizeProvider = new HttpEmbeddingProvider(
			new HttpEmbeddingProviderOptions
			{
				Format = EmbeddingEndpointFormat.Ollama,
				MaxResponseBytes = 64,
			},
			oversizeHandler);

		var sizeError = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
			await oversizeProvider.EmbedAsync(["hello"], CancellationToken.None));
		await Assert.That(sizeError!.Message).Contains("exceeds 64 bytes");

		using var errorHandler = new FakeHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
		using var errorProvider = HttpEmbeddingProvider.CreateOllama(handler: errorHandler);

		var httpError = await Assert.ThrowsAsync<HttpRequestException>(async () =>
			await errorProvider.EmbedAsync(["hello"], CancellationToken.None));
		await Assert.That(httpError!.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);

		var urlError = Assert.Throws<ArgumentException>(() =>
			_ = HttpEmbeddingProvider.CreateOllama(endpoint: "not-a-url"));
		await Assert.That(urlError).IsNotNull();
	}

	private sealed class FakeHttpMessageHandler(
		Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
		: HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken) =>
			responder(request, cancellationToken);
	}
}
