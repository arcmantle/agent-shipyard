using System.Text.Json;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>The Entra settings that a service announces in its discovery document.</summary>
public sealed record DiscoveredServiceAuth(string ServiceUrl, string TenantId, string ClientId);

/// <summary>Reads <c>/.well-known/agent-logbook</c> of a remote service and returns the Entra tenant and client that a device-code login needs.</summary>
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
				throw new SavedLoginException("Service returned malformed agent-logbook auth metadata.", exception);
			}

			var auth = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("auth", out var element) && element.ValueKind == JsonValueKind.Object
				? element
				: (JsonElement?)null;
			var provider = auth is { } found && found.TryGetProperty("provider", out var providerElement) ? providerElement : (JsonElement?)null;
			if (provider is { } named && !(named.ValueKind == JsonValueKind.String && named.GetString() == "entra"))
			{
				throw new SavedLoginException($"Unsupported service authentication provider: \"{Describe(named)}\".");
			}

			var tenantId = ReadText(auth, "tenantId");
			var clientId = ReadText(auth, "clientId");
			return provider is null || !IsSafeId(tenantId) || !IsSafeId(clientId)
				? throw new SavedLoginException("Service returned malformed agent-logbook auth metadata.")
				: new DiscoveredServiceAuth(normalized, tenantId!, clientId!);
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

	private static bool IsLoopbackHost(string host) =>
		host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
		|| (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address));

	/// <summary>The tenant and client go into the authority URL and the scope, so only letters, digits, dots and dashes are allowed.</summary>
	private static bool IsSafeId(string? value) => !string.IsNullOrEmpty(value) && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-');

	private static string? ReadText(JsonElement? parent, string name) =>
		parent is { } element && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static string Describe(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ToString();

	private static async Task<JsonElement> ReadFromJsonAsync(this HttpContent content, CancellationToken cancellationToken)
	{
		await using var stream = await content.ReadAsStreamAsync(cancellationToken);
		using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
		return document.RootElement.Clone();
	}
}
