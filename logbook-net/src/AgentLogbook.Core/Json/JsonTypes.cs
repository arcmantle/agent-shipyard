using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace AgentLogbook.Core.Json;

/// <summary>
/// Serializes through the type metadata of a <see cref="JsonSerializerOptions"/>, so that no call needs reflection.
/// The options list the generated contexts that know the type. A value whose static type is <see cref="object"/> uses its own type.
/// A type that no context lists throws <see cref="NotSupportedException"/> where reflection is off (the native client), and uses reflection where it is on.
/// </summary>
public static class JsonTypes
{
	/// <summary>
	/// Adds generated contexts to the options, first in the list. A host that allows reflection (the managed host, the tests) then falls back to reflection for a type that no context lists.
	/// The native client has reflection off, so the fallback is not in its list.
	/// </summary>
	[UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = "Added only where JsonSerializer.IsReflectionEnabledByDefault is true.")]
	[UnconditionalSuppressMessage("AOT", "IL3050:RequiresDynamicCode", Justification = "Added only where JsonSerializer.IsReflectionEnabledByDefault is true.")]
	public static JsonSerializerOptions WithMetadata(JsonSerializerOptions options, params IJsonTypeInfoResolver[] contexts)
	{
		foreach (var context in contexts)
		{
			options.TypeInfoResolverChain.Add(context);
		}

		if (JsonSerializer.IsReflectionEnabledByDefault)
		{
			options.TypeInfoResolverChain.Add(new DefaultJsonTypeInfoResolver());
		}

		return options;
	}

	public static string Serialize<T>(T value, JsonSerializerOptions options) =>
		JsonSerializer.Serialize(value, InfoOf(value, options));

	public static byte[] SerializeToUtf8Bytes<T>(T value, JsonSerializerOptions options) =>
		JsonSerializer.SerializeToUtf8Bytes(value, InfoOf(value, options));

	public static JsonNode? SerializeToNode<T>(T value, JsonSerializerOptions options) =>
		JsonSerializer.SerializeToNode(value, InfoOf(value, options));

	public static JsonElement SerializeToElement<T>(T value, JsonSerializerOptions options) =>
		JsonSerializer.SerializeToElement(value, InfoOf(value, options));

	/// <summary>Writes a value of any type to a writer, through the metadata of its own type.</summary>
	public static void Write(Utf8JsonWriter writer, object? value, JsonSerializerOptions options)
	{
		if (value is null)
		{
			writer.WriteNullValue();
			return;
		}

		JsonSerializer.Serialize(writer, value, options.GetTypeInfo(value.GetType()));
	}

	public static T? Deserialize<T>(string json, JsonSerializerOptions options) =>
		JsonSerializer.Deserialize(json, Info<T>(options));

	public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Json, JsonSerializerOptions options) =>
		JsonSerializer.Deserialize(utf8Json, Info<T>(options));

	public static T? Deserialize<T>(JsonElement element, JsonSerializerOptions options) =>
		element.Deserialize(Info<T>(options));

	public static T? Deserialize<T>(JsonNode? node, JsonSerializerOptions options) =>
		node.Deserialize(Info<T>(options));

	public static T? Deserialize<T>(Stream utf8Json, JsonSerializerOptions options) =>
		JsonSerializer.Deserialize(utf8Json, Info<T>(options));

	public static ValueTask<T?> DeserializeAsync<T>(Stream utf8Json, JsonSerializerOptions options, CancellationToken cancellationToken = default) =>
		JsonSerializer.DeserializeAsync(utf8Json, Info<T>(options), cancellationToken);

	public static JsonTypeInfo<T> Info<T>(JsonSerializerOptions options) => options.GetTypeInfo<T>();

	/// <summary>The metadata of the static type, or of the runtime type when the static type is <see cref="object"/>.</summary>
	private static JsonTypeInfo InfoOf<T>(T value, JsonSerializerOptions options) =>
		typeof(T) == typeof(object) && value is not null && value.GetType() != typeof(object)
			? options.GetTypeInfo(value.GetType())
			: Info<T>(options);
}
