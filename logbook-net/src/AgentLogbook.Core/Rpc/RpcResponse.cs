using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The <c>error</c> member of a JSON-RPC error response. <see cref="Data"/> is null when the response has no <c>data</c> member. A <see cref="JsonElement"/> of kind <see cref="JsonValueKind.Undefined"/> is left out when the response is written.</summary>
public sealed record RpcErrorObject(int Code, string Message, JsonElement? Data = null);

/// <summary>
/// A JSON-RPC response with a <c>result</c>. <see cref="Id"/> is null when the response has no <c>id</c> member.
/// <see cref="Result"/> is any value that serializes to JSON, and a null is the JSON <c>null</c>. A response that is read gives a
/// <see cref="JsonElement"/>: its kind is <see cref="JsonValueKind.Undefined"/> when the response has no <c>result</c> member,
/// and a <see cref="JsonElement"/> of that kind is left out when the response is written.
/// </summary>
public sealed record RpcSuccess(JsonElement? Id, object? Result);

/// <summary>A JSON-RPC response with an <c>error</c>. <see cref="Id"/> is null when the response has no <c>id</c> member.</summary>
public sealed record RpcFailure(JsonElement? Id, RpcErrorObject Error);

/// <summary>
/// The body of an HTTP 200 answer of <c>POST /rpc</c>: a success or a failure. The wire has no tag for the two cases. A response
/// with an <c>error</c> member is a <see cref="RpcFailure"/>, and every other response is an <see cref="RpcSuccess"/>.
/// Use <see cref="RpcWire.JsonOptions"/> to read and write it.
/// </summary>
[JsonConverter(typeof(RpcResponseConverter))]
public union RpcResponse(RpcSuccess, RpcFailure);

/// <summary>Reads and writes <see cref="RpcResponse"/> in the exact JSON that the TypeScript host sends: <c>jsonrpc</c>, <c>id</c>, then <c>result</c> or <c>error</c>.</summary>
public sealed class RpcResponseConverter : JsonConverter<RpcResponse>
{
	public override RpcResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		var root = JsonElement.ParseValue(ref reader);
		if (root.ValueKind != JsonValueKind.Object)
		{
			throw new JsonException("A JSON-RPC response must be a JSON object.");
		}

		JsonElement? id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : null;
		if (root.TryGetProperty("error", out var error))
		{
			return new RpcFailure(id, ReadError(error));
		}

		return new RpcSuccess(id, root.TryGetProperty("result", out var result) ? result.Clone() : default(JsonElement));
	}

	public override void Write(Utf8JsonWriter writer, RpcResponse value, JsonSerializerOptions options)
	{
		writer.WriteStartObject();
		writer.WriteString("jsonrpc", RpcWire.Version);
		switch (value)
		{
			case RpcSuccess success:
				WriteId(writer, success.Id);
				if (success.Result is not JsonElement { ValueKind: JsonValueKind.Undefined })
				{
					writer.WritePropertyName("result");
					JsonSerializer.Serialize(writer, success.Result, options);
				}

				break;
			case RpcFailure failure:
				WriteId(writer, failure.Id);
				writer.WritePropertyName("error");
				writer.WriteStartObject();
				writer.WriteNumber("code", failure.Error.Code);
				writer.WriteString("message", failure.Error.Message);
				if (failure.Error.Data is { ValueKind: not JsonValueKind.Undefined } data)
				{
					writer.WritePropertyName("data");
					data.WriteTo(writer);
				}

				writer.WriteEndObject();
				break;
		}

		writer.WriteEndObject();
	}

	/// <summary>An error that is not an object, or that misses a field, still reads: the code defaults to <see cref="RpcWire.ServerErrorCode"/> and the message to empty.</summary>
	private static RpcErrorObject ReadError(JsonElement error)
	{
		if (error.ValueKind != JsonValueKind.Object)
		{
			return new RpcErrorObject(RpcWire.ServerErrorCode, string.Empty);
		}

		var code = error.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var parsedCode) ? parsedCode : RpcWire.ServerErrorCode;
		var message = error.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String ? messageElement.GetString()! : string.Empty;
		return new RpcErrorObject(code, message, error.TryGetProperty("data", out var data) ? data.Clone() : null);
	}

	private static void WriteId(Utf8JsonWriter writer, JsonElement? id)
	{
		if (id is { } value)
		{
			writer.WritePropertyName("id");
			value.WriteTo(writer);
		}
	}
}
