using System.Text.Json;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>The generic OIDC settings that a service announces in its discovery document.</summary>
public sealed record DiscoveredServiceAuth(
	string ServiceUrl,
	string Issuer,
	string ClientId,
	IReadOnlyList<string> Scopes,
	string? CliClientId = null,
	string? Audience = null)
{
	/// <summary>The OIDC client ID used for CLI sign-in (<see cref="CliClientId"/> when advertised, otherwise <see cref="ClientId"/>).</summary>
	public string EffectiveCliClientId => CliClientId ?? ClientId;

	public bool Equals(DiscoveredServiceAuth? other) =>
		other is not null
		&& ServiceUrl == other.ServiceUrl
		&& Issuer == other.Issuer
		&& ClientId == other.ClientId
		&& CliClientId == other.CliClientId
		&& Audience == other.Audience
		&& Scopes.SequenceEqual(other.Scopes, StringComparer.Ordinal);

	public override int GetHashCode()
	{
		var hash = new HashCode();
		hash.Add(ServiceUrl, StringComparer.Ordinal);
		hash.Add(Issuer, StringComparer.Ordinal);
		hash.Add(ClientId, StringComparer.Ordinal);
		hash.Add(CliClientId, StringComparer.Ordinal);
		hash.Add(Audience, StringComparer.Ordinal);
		foreach (var scope in Scopes)
		{
			hash.Add(scope, StringComparer.Ordinal);
		}

		return hash.ToHashCode();
	}
}

/// <summary>Reads <c>/.well-known/agent-logbook</c> of a remote service and returns the OIDC settings that a CLI login needs.</summary>
public static class ServiceDiscovery
{
	public const string Path = "/.well-known/agent-logbook";

	public static async Task<DiscoveredServiceAuth> DiscoverAsync(string serviceUrl, HttpClient client, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(client);
		var normalized = Normalize(serviceUrl);
		var discoveryUrl = normalized + Path;

		HttpResponseMessage response;
		try
		{
			response = await client.SendAsync(
				new HttpRequestMessage(HttpMethod.Get, discoveryUrl) { Headers = { { "accept", "application/json" } } },
				cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new SavedLoginException($"Could not reach {discoveryUrl}: {exception.Message}", exception);
		}

		using (response)
		{
			if (!response.IsSuccessStatusCode)
			{
				throw new SavedLoginException($"Service discovery failed with HTTP {(int)response.StatusCode} at {discoveryUrl}.");
			}

			JsonElement body;
			try
			{
				body = await response.Content.ReadFromJsonAsync(cancellationToken);
			}
			catch (JsonException exception)
			{
				throw new SavedLoginException("Service returned malformed alog auth metadata.", exception);
			}

			var auth = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("auth", out var element) && element.ValueKind == JsonValueKind.Object
				? element
				: (JsonElement?)null;
			var provider = auth is { } found && found.TryGetProperty("provider", out var providerElement) ? providerElement : (JsonElement?)null;
			if (provider is { } named && !(named.ValueKind == JsonValueKind.String && named.GetString() == "oidc"))
			{
				throw new SavedLoginException($"Unsupported service authentication provider: \"{Describe(named)}\".");
			}

			if (provider is null || auth is not { } authObject)
			{
				throw new SavedLoginException("Service returned malformed alog auth metadata.");
			}

			var issuerText = ReadText(authObject, "issuer");
			var clientId = ReadText(authObject, "clientId");
			var scopes = ReadScopes(authObject);
			if (!TryNormalizeSafeUrl(issuerText, out var issuer) || !IsSafeClientId(clientId) || scopes is null)
			{
				throw new SavedLoginException("Service returned malformed alog auth metadata.");
			}

			string? cliClientId = null;
			if (authObject.TryGetProperty("cliClientId", out var cliClientElement) && cliClientElement.ValueKind != JsonValueKind.Null)
			{
				var value = cliClientElement.ValueKind == JsonValueKind.String ? cliClientElement.GetString() : null;
				if (!IsSafeClientId(value))
				{
					throw new SavedLoginException("Service returned malformed alog auth metadata.");
				}

				cliClientId = value;
			}

			string? audience = null;
			if (authObject.TryGetProperty("audience", out var audienceElement) && audienceElement.ValueKind != JsonValueKind.Null)
			{
				var value = audienceElement.ValueKind == JsonValueKind.String ? audienceElement.GetString()?.Trim() : null;
				if (string.IsNullOrEmpty(value))
				{
					throw new SavedLoginException("Service returned malformed alog auth metadata.");
				}

				audience = value;
			}

			return new DiscoveredServiceAuth(normalized, issuer!, clientId!, scopes, cliClientId, audience);
		}
	}

	/// <summary>The URL without a trailing slash, query or fragment. Only https, or http for a loopback host, without embedded credentials is allowed.</summary>
	public static string Normalize(string serviceUrl)
	{
		if (!Uri.TryCreate(serviceUrl.Trim(), UriKind.Absolute, out var url))
		{
			throw new SavedLoginException($"Invalid service URL: {serviceUrl.Trim()}");
		}

		if (url.Scheme is not ("http" or "https"))
		{
			throw new SavedLoginException($"Unsupported service URL protocol: {url.Scheme}:");
		}

		if (url.Scheme == "http" && !IsLoopbackHost(url.Host))
		{
			throw new SavedLoginException("Service URL must use https unless the host is a loopback address (localhost, 127.0.0.1 or ::1).");
		}

		if (url.UserInfo.Length > 0)
		{
			throw new SavedLoginException("Service URL must not contain embedded credentials.");
		}

		return (url.GetLeftPart(UriPartial.Path)).TrimEnd('/');
	}

	internal static bool TryNormalizeSafeUrl(string? candidate, out string? normalized)
	{
		normalized = null;
		if (!TryParseSafeUri(candidate, out var url))
		{
			return false;
		}

		normalized = url!.GetLeftPart(UriPartial.Path).TrimEnd('/');
		return true;
	}

	internal static bool TryValidateEndpointUrl(string? candidate, out string? endpoint)
	{
		endpoint = null;
		if (!TryParseSafeUri(candidate, out var url))
		{
			return false;
		}

		endpoint = url!.GetLeftPart(UriPartial.Query);
		return true;
	}

	private static bool TryParseSafeUri(string? candidate, out Uri? url)
	{
		url = null;
		if (string.IsNullOrWhiteSpace(candidate)
			|| !Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var parsed)
			|| parsed.Scheme is not ("http" or "https")
			|| (parsed.Scheme == "http" && !IsLoopbackHost(parsed.Host))
			|| parsed.UserInfo.Length > 0)
		{
			return false;
		}

		url = parsed;
		return true;
	}

	private static bool IsLoopbackHost(string host) =>
		host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
		|| (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address));

	private static bool IsSafeClientId(string? value) =>
		!string.IsNullOrEmpty(value) && value.All(character => !char.IsWhiteSpace(character) && !char.IsControl(character));

	private static List<string>? ReadScopes(JsonElement parent)
	{
		if (!parent.TryGetProperty("scopes", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			return null;
		}

		var scopes = new List<string>();
		foreach (var item in value.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.String)
			{
				return null;
			}

			var text = item.GetString()?.Trim();
			if (string.IsNullOrEmpty(text) || text.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
			{
				return null;
			}

			scopes.Add(text);
		}

		return scopes.Count > 0 ? scopes : null;
	}

	private static string? ReadText(JsonElement parent, string name) =>
		parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static string Describe(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ToString();

	private static async Task<JsonElement> ReadFromJsonAsync(this HttpContent content, CancellationToken cancellationToken)
	{
		await using var stream = await content.ReadAsStreamAsync(cancellationToken);
		using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
		return document.RootElement.Clone();
	}
}
