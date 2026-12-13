using AgentLogbook.Core.Json;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentLogbook.Mcp;

/// <summary>
/// The one-time confirmation tokens of the destructive tools. An inspect call issues a token that is bound to the tool name and to its
/// input. The matching write consumes it: a token works once, for five minutes, and only for the same tool with the same input.
/// The tokens are in memory, or in files in <paramref name="folder"/> when each call is a process of its own (the <c>tool</c> command): the inspect call and the write call then share them.
/// </summary>
internal sealed class ConfirmationTokens(Func<DateTimeOffset> now, string? folder = null)
{
	private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

	private readonly ConcurrentDictionary<string, Confirmation> tokens = new(StringComparer.Ordinal);

	internal sealed record Confirmation(string ToolName, string InputHash, DateTimeOffset ExpiresAt);

	public (string Token, string ExpiresAt) Issue(string toolName, params (string Name, object Value)[] input)
	{
		var token = Guid.NewGuid().ToString("D");
		var expiresAt = now() + Lifetime;
		var confirmation = new Confirmation(toolName, Hash(input), expiresAt);
		if (folder is null)
		{
			tokens[token] = confirmation;
		}
		else
		{
			Save(token, confirmation);
		}

		return (token, expiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
	}

	/// <exception cref="InvalidOperationException">The token is unknown, expired, or issued for another tool or input. The message is safe to show.</exception>
	public void Consume(string token, string toolName, params (string Name, object Value)[] input)
	{
		// A token is gone after any attempt, so a wrong guess does not keep a valid token alive.
		var confirmation = folder is null ? (tokens.TryRemove(token, out var found) ? found : null) : Take(token);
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

	private void Save(string token, Confirmation confirmation)
	{
		Directory.CreateDirectory(folder!);
		// The folder ignores itself, so a token file never shows up in the Git status of the workspace.
		var ignoreFile = Path.Combine(folder!, ".gitignore");
		if (!File.Exists(ignoreFile))
		{
			File.WriteAllText(ignoreFile, "*\n");
		}

		foreach (var old in Directory.EnumerateFiles(folder!, "*.json"))
		{
			if (File.GetLastWriteTimeUtc(old) < now().UtcDateTime - Lifetime)
			{
				File.Delete(old);
			}
		}

		File.WriteAllText(TokenFile(token), JsonTypes.Serialize(confirmation, McpJson.Plain));
	}

	/// <summary>Reads and removes the file of a token. A token that is not a GUID has no file: it cannot name a path outside the folder.</summary>
	private Confirmation? Take(string token)
	{
		if (!Guid.TryParseExact(token, "D", out _) || !File.Exists(TokenFile(token)))
		{
			return null;
		}

		// The move is atomic: of two calls with the same token, only one gets the file.
		var taken = Path.Combine(folder!, $".{Guid.NewGuid():N}.taken");
		try
		{
			File.Move(TokenFile(token), taken);
			return JsonTypes.Deserialize<Confirmation>(File.ReadAllText(taken), McpJson.Plain);
		}
		catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
		{
			return null;
		}
		finally
		{
			File.Delete(taken);
		}
	}

	private string TokenFile(string token) => Path.Combine(folder!, $"{token}.json");

	private static string Hash(IEnumerable<(string Name, object Value)> input)
	{
		var json = JsonTypes.Serialize(input.ToDictionary(pair => pair.Name, pair => pair.Value is not string and IEnumerable<string> strings ? strings.ToArray() : pair.Value), McpJson.Plain);
		return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
	}
}
