using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentLogbook.Mcp;

/// <summary>
/// The continuation tokens of paged tool results. A token holds the request hash and the last key of the page, signed with a secret that lives as
/// long as the server process, so a token works only for the same request in the same process.
/// </summary>
internal sealed class PageContinuations
{
	private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);

	/// <summary>The hash that binds a continuation to one request.</summary>
	public static string RequestHash(JsonNode request) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.ToJsonString())));

	/// <summary>The token that continues after <paramref name="lastKey"/>.</summary>
	public string Issue(string requestHash, string lastKey)
	{
		var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { requestHash, after = lastKey }));
		return $"{payload}.{Sign(payload)}";
	}

	/// <summary>The last key that a token names, or null when no token is given.</summary>
	/// <exception cref="InvalidOperationException">The token is malformed, is not signed by this process, or belongs to another request.</exception>
	public string? Read(string? continuation, string requestHash, string operation)
	{
		if (continuation is null)
		{
			return null;
		}

		try
		{
			var parts = continuation.Split('.');
			if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
			{
				throw new FormatException();
			}

			if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(Sign(parts[0]))))
			{
				throw new FormatException();
			}

			var cursor = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!;
			return cursor["requestHash"]?.GetValue<string>() == requestHash && cursor["after"]?.GetValue<string>() is { } after
				? after
				: throw new FormatException();
		}
		catch (Exception exception) when (exception is FormatException or JsonException or InvalidOperationException or NullReferenceException)
		{
			throw new InvalidOperationException($"Invalid {operation} continuation or changed request. Restart without continuation.");
		}
	}

	private string Sign(string payload) => Base64Url.EncodeToString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(payload)));
}
