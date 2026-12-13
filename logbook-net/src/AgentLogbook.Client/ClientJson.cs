using System.Text.Json.Serialization;

namespace AgentLogbook.Client;

/// <summary>The body of a request to <c>/direct-query</c>.</summary>
internal sealed record DirectQueryRequest(string Statement);

/// <summary>The generated JSON metadata of the bodies that the client writes outside the RPC wire: camelCase names.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DirectQueryRequest))]
internal sealed partial class ClientJson : JsonSerializerContext;
