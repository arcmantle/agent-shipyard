using System.Text.Json.Serialization;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

[JsonSourceGenerationOptions(
	DefaultIgnoreCondition = JsonIgnoreCondition.Never,
	WriteIndented = false)]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class PostgresJsonContext : JsonSerializerContext;
