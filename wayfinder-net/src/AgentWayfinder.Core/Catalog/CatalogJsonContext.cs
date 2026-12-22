using System.Text.Json.Serialization;

namespace AgentWayfinder.Core.Catalog;

internal sealed record OllamaEmbedOptions(
	[property: JsonPropertyName("num_thread")] int NumThread);

internal sealed record OllamaEmbedRequest(
	[property: JsonPropertyName("model")] string Model,
	[property: JsonPropertyName("input")] IReadOnlyList<string> Input,
	[property: JsonPropertyName("options")] OllamaEmbedOptions Options,
	[property: JsonPropertyName("keep_alive")] string KeepAlive);

internal sealed record OllamaEmbedResponse(
	[property: JsonPropertyName("embeddings")] float[][]? Embeddings);

internal sealed record OllamaLegacyEmbeddingsRequest(
	[property: JsonPropertyName("model")] string Model,
	[property: JsonPropertyName("prompt")] string Prompt,
	[property: JsonPropertyName("options")] OllamaEmbedOptions Options,
	[property: JsonPropertyName("keep_alive")] string KeepAlive);

internal sealed record OllamaLegacyEmbeddingsResponse(
	[property: JsonPropertyName("embedding")] float[]? Embedding);

internal sealed record OllamaReleaseRequest(
	[property: JsonPropertyName("model")] string Model,
	[property: JsonPropertyName("keep_alive")] string KeepAlive);

internal sealed record OpenAiEmbeddingRequest(
	[property: JsonPropertyName("model")] string Model,
	[property: JsonPropertyName("input")] IReadOnlyList<string> Input);

internal sealed record OpenAiEmbeddingData(
	[property: JsonPropertyName("index")] int Index,
	[property: JsonPropertyName("embedding")] float[]? Embedding);

internal sealed record OpenAiEmbeddingResponse(
	[property: JsonPropertyName("data")] List<OpenAiEmbeddingData>? Data);

[JsonSourceGenerationOptions(
	DefaultIgnoreCondition = JsonIgnoreCondition.Never,
	WriteIndented = false)]
[JsonSerializable(typeof(CatalogSynopsisInput))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(OllamaEmbedRequest))]
[JsonSerializable(typeof(OllamaEmbedResponse))]
[JsonSerializable(typeof(OllamaLegacyEmbeddingsRequest))]
[JsonSerializable(typeof(OllamaLegacyEmbeddingsResponse))]
[JsonSerializable(typeof(OllamaReleaseRequest))]
[JsonSerializable(typeof(OpenAiEmbeddingRequest))]
[JsonSerializable(typeof(OpenAiEmbeddingResponse))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext;
