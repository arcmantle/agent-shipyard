using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentLogbook.Mcp;

/// <summary>
/// The one-time confirmation tokens of the destructive tools. An inspect call issues a token that is bound to the tool name and to its
/// input. The matching write consumes it: a token works once, for five minutes, and only for the same tool with the same input.
/// </summary>
internal sealed class ConfirmationTokens(Func<DateTimeOffset> now)
{
	private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

	private readonly ConcurrentDictionary<string, Confirmation> tokens = new(StringComparer.Ordinal);

	private sealed record Confirmation(string ToolName, string InputHash, DateTimeOffset ExpiresAt);

	public (string Token, string ExpiresAt) Issue(string toolName, params (string Name, object Value)[] input)
	{
		var token = Guid.NewGuid().ToString("D");
		var expiresAt = now() + Lifetime;
		tokens[token] = new Confirmation(toolName, Hash(input), expiresAt);
		return (token, expiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
	}

	/// <exception cref="InvalidOperationException">The token is unknown, expired, or issued for another tool or input. The message is safe to show.</exception>
	public void Consume(string token, string toolName, params (string Name, object Value)[] input)
	{
		// A token is gone after any attempt, so a wrong guess does not keep a valid token alive.
		tokens.TryRemove(token, out var confirmation);
		if (confirmation is null)
		{
			throw new InvalidOperationException("Invalid confirmation token.");
		}

		if (confirmation.ExpiresAt <= now())
		{
			throw new InvalidOperationException("Confirmation token has expired.");
		}

		if (confirmation.ToolName != toolName || confirmation.InputHash != Hash(input))
		{
			throw new InvalidOperationException("Confirmation token does not authorize this request.");
		}
	}

	private static string Hash(IEnumerable<(string Name, object Value)> input)
	{
		var json = JsonSerializer.Serialize(input.ToDictionary(pair => pair.Name, pair => pair.Value));
		return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
	}
}
