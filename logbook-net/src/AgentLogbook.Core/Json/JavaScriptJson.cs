using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentLogbook.Core.Json;

/// <summary>JSON text writing that matches <c>JSON.stringify</c> byte for byte.</summary>
internal static class JavaScriptJson
{
	/// <summary>Appends a JSON string literal with the escapes of <c>JSON.stringify</c>.</summary>
	// Same escapes as JSON.stringify: quote, backslash, the short control escapes, other control
	// characters as lower-case \u00xx, and lone surrogates as lower-case \udxxx. Nothing else is escaped.
	internal static void AppendString(StringBuilder json, string value)
	{
		json.Append('"');
		for (var i = 0; i < value.Length; i++)
		{
			var c = value[i];
			switch (c)
			{
				case '"': json.Append("\\\""); break;
				case '\\': json.Append("\\\\"); break;
				case '\b': json.Append("\\b"); break;
				case '\f': json.Append("\\f"); break;
				case '\n': json.Append("\\n"); break;
				case '\r': json.Append("\\r"); break;
				case '\t': json.Append("\\t"); break;
				case < ' ':
					AppendUnicodeEscape(json, c);
					break;
				default:
					if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
					{
						json.Append(c).Append(value[++i]);
					}
					else if (char.IsSurrogate(c))
					{
						AppendUnicodeEscape(json, c);
					}
					else
					{
						json.Append(c);
					}

					break;
			}
		}

		json.Append('"');
	}

	/// <summary>Appends a JSON value as <c>JSON.stringify</c> writes it: compact, keys in the order of insertion, strings with the escapes above.</summary>
	internal static void AppendNode(StringBuilder json, JsonNode? node)
	{
		switch (node)
		{
			case null:
				json.Append("null");
				break;
			case JsonObject obj:
				json.Append('{');
				var first = true;
				foreach (var (key, value) in obj)
				{
					if (!first)
					{
						json.Append(',');
					}

					first = false;
					AppendString(json, key);
					json.Append(':');
					AppendNode(json, value);
				}

				json.Append('}');
				break;
			case JsonArray array:
				json.Append('[');
				for (var index = 0; index < array.Count; index++)
				{
					if (index > 0)
					{
						json.Append(',');
					}

					AppendNode(json, array[index]);
				}

				json.Append(']');
				break;
			default:
				if (node.GetValueKind() == JsonValueKind.String)
				{
					AppendString(json, node.GetValue<string>());
				}
				else if (node.GetValueKind() == JsonValueKind.Number)
				{
					// JSON.stringify writes 1.0 as 1 and 1e3 as 1000.
					var number = node.GetValue<double>();
					json.Append(number == Math.Floor(number) && Math.Abs(number) < 1e15
						? ((long)number).ToString(System.Globalization.CultureInfo.InvariantCulture)
						: number.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
				}
				else
				{
					json.Append(node.ToJsonString());
				}

				break;
		}
	}

	private static void AppendUnicodeEscape(StringBuilder json, char c) => json.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
}
