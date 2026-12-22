using System.Text.Json.Serialization;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

[JsonSourceGenerationOptions(
	DefaultIgnoreCondition = JsonIgnoreCondition.Never,
	WriteIndented = false)]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class SqliteJsonContext : JsonSerializerContext;
