using System.Text.Json.Serialization;

namespace AgentWayfinder.Core.Daemon;

internal sealed record LockOwnerMetadata
{
	public string Endpoint { get; init; } = string.Empty;

	public int Pid { get; init; }
}

internal sealed record ControlRequest
{
	public required string Command { get; init; }

	public IReadOnlyList<string>? Paths { get; init; }
}

internal sealed record ControlResponse
{
	public IndexerStatus? Status { get; init; }

	public string Error { get; init; } = string.Empty;
}

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	WriteIndented = false,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LockOwnerMetadata))]
[JsonSerializable(typeof(ControlRequest))]
[JsonSerializable(typeof(ControlResponse))]
[JsonSerializable(typeof(IndexerStatus))]
internal sealed partial class DaemonJsonContext : JsonSerializerContext;
