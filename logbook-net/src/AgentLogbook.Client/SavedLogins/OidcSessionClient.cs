using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>The identity and tokens produced by an OIDC CLI login.</summary>
public sealed record OidcLoginResult(
	string TenantId,
	string UserId,
	string? DisplayName,
	string AccessToken,
	string ExpiresAt,
	OidcRefreshState? OidcRefresh);

/// <summary>A renewed access token with the updated OIDC refresh state.</summary>
public sealed record RefreshedOidcSession(string AccessToken, string ExpiresAt, OidcRefreshState OidcRefresh);

/// <summary>The OIDC exchanges of a remote saved login: PKCE loopback sign-in, device-code fallback, and refresh-token renewal.</summary>
public interface IOidcSessionClient
{
	/// <summary>Runs the browser PKCE loopback sign-in on <c>http://127.0.0.1:&lt;port&gt;/callback</c>.</summary>
	Task<OidcLoginResult> LoginWithPkceAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken);

	/// <summary>Runs the OIDC device-code sign-in using the issuer's <c>device_authorization_endpoint</c>.</summary>
	Task<OidcLoginResult> LoginWithDeviceCodeAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken);

	/// <summary>Renews an access token using the standard OIDC <c>refresh_token</c> grant.</summary>
	Task<RefreshedOidcSession> RefreshAsync(OidcRefreshState state, CancellationToken cancellationToken);
}

/// <summary>Generic OpenID Connect client for CLI sign-in and token refresh without MSAL.</summary>
public sealed class OidcSessionClient(
	HttpClient? httpClient = null,
	Action<string>? openBrowser = null,
	Func<TimeSpan, CancellationToken, Task>? delay = null,
	TimeProvider? clock = null) : IOidcSessionClient
{
	private const string OpenIdConfigPath = "/.well-known/openid-configuration";
	private const string DeviceCodeGrantType = "urn:ietf:params:oauth:grant-type:device_code";
	private const int MaxCallbackRequestBytes = 16 * 1024;
	private static readonly TimeSpan DefaultTokenLifetime = TimeSpan.FromHours(1);

	private readonly Action<string> openBrowser = openBrowser ?? LaunchSystemBrowser;
	private readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? Task.Delay;
	private readonly TimeProvider clock = clock ?? TimeProvider.System;

	public async Task<OidcLoginResult> LoginWithPkceAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(service);
		ArgumentNullException.ThrowIfNull(onPrompt);

		using var ownedHttp = httpClient is null ? new HttpClient() : null;
		var client = httpClient ?? ownedHttp!;
		var provider = await DiscoverProviderAsync(service.Issuer, client, cancellationToken);
		var clientId = service.EffectiveCliClientId;
		var codeVerifier = GenerateRandomBase64Url(32);
		var codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
		var state = GenerateRandomBase64Url(32);

		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var redirectUri = $"http://127.0.0.1:{port}/callback";

		var authorizeUrl = BuildAuthorizeUrl(provider.AuthorizationEndpoint, clientId, redirectUri, service.Scopes, state, codeChallenge);
		onPrompt($"Opening browser to sign in. If it does not open, visit:\n{authorizeUrl}");
		openBrowser(authorizeUrl);

		var code = await WaitForLoopbackCallbackAsync(listener, state, cancellationToken);
		var token = await ExchangeTokenAsync(
			client,
			provider.TokenEndpoint,
			[
				new("grant_type", "authorization_code"),
				new("client_id", clientId),
				new("code", code),
				new("redirect_uri", redirectUri),
				new("code_verifier", codeVerifier),
			],
			cancellationToken);

		return BuildLoginResult(service, clientId, token);
	}

	public async Task<OidcLoginResult> LoginWithDeviceCodeAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(service);
		ArgumentNullException.ThrowIfNull(onPrompt);

		using var ownedHttp = httpClient is null ? new HttpClient() : null;
		var client = httpClient ?? ownedHttp!;
		var provider = await DiscoverProviderAsync(service.Issuer, client, cancellationToken);
		if (string.IsNullOrEmpty(provider.DeviceAuthorizationEndpoint))
		{
			throw new SavedLoginException(
				$"The OIDC provider at {service.Issuer} does not support device-code login (no device_authorization_endpoint in discovery metadata). Run \"alog auth login\" without --device-code to sign in with your browser.");
		}

		var clientId = service.EffectiveCliClientId;
		var device = await StartDeviceAuthorizationAsync(client, provider.DeviceAuthorizationEndpoint, clientId, service.Scopes, cancellationToken);
		var prompt = string.IsNullOrEmpty(device.VerificationUriComplete)
			? $"To sign in, open {device.VerificationUri} and enter the code {device.UserCode}."
			: $"To sign in, open {device.VerificationUri} and enter the code {device.UserCode} (or visit {device.VerificationUriComplete}).";
		onPrompt(prompt);

		var deadline = clock.GetUtcNow().AddSeconds(device.ExpiresInSeconds);
		var interval = TimeSpan.FromSeconds(Math.Max(1, device.IntervalSeconds));
		while (true)
		{
			if (clock.GetUtcNow() >= deadline)
			{
				throw new SavedLoginException("OIDC device-code login timed out before sign-in was completed.");
			}

			var poll = await PostFormAsync(
				client,
				provider.TokenEndpoint,
				[
					new("grant_type", DeviceCodeGrantType),
					new("client_id", clientId),
					new("device_code", device.DeviceCode),
				],
				cancellationToken);

			if (poll.IsSuccess)
			{
				return BuildLoginResult(service, clientId, ParseTokenResponse(poll.Body));
			}

			switch (poll.Error)
			{
				case "authorization_pending":
					await delay(interval, cancellationToken);
					continue;
				case "slow_down":
					interval += TimeSpan.FromSeconds(5);
					await delay(interval, cancellationToken);
					continue;
				case "expired_token":
					throw new SavedLoginException("OIDC device-code login timed out before sign-in was completed.");
				case "access_denied":
					throw new SavedLoginException("OIDC device-code login was denied.");
				default:
					throw new SavedLoginException($"OIDC device-code login failed: {poll.ErrorDescription ?? poll.Error ?? $"HTTP {(int)poll.StatusCode}"}");
			}
		}
	}

	public async Task<RefreshedOidcSession> RefreshAsync(OidcRefreshState state, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(state);

		using var ownedHttp = httpClient is null ? new HttpClient() : null;
		var client = httpClient ?? ownedHttp!;
		var provider = await DiscoverProviderAsync(state.Issuer, client, cancellationToken);

		var fields = new List<KeyValuePair<string, string>>
		{
			new("grant_type", "refresh_token"),
			new("client_id", state.ClientId),
			new("refresh_token", state.RefreshToken),
		};
		if (state.Scopes.Count > 0)
		{
			fields.Add(new("scope", string.Join(' ', state.Scopes)));
		}

		var token = await ExchangeTokenAsync(client, provider.TokenEndpoint, fields, cancellationToken);
		var expiresAt = ComputeExpiresAt(token, clock.GetUtcNow());
		var updatedState = string.IsNullOrEmpty(token.RefreshToken)
			? state
			: state with { RefreshToken = token.RefreshToken };
		return new RefreshedOidcSession(token.AccessToken, FormatUtc(expiresAt), updatedState);
	}

	private static async Task<ProviderMetadata> DiscoverProviderAsync(string issuer, HttpClient client, CancellationToken cancellationToken)
	{
		var configUrl = issuer.TrimEnd('/') + OpenIdConfigPath;
		HttpResponseMessage response;
		try
		{
			response = await client.SendAsync(
				new HttpRequestMessage(HttpMethod.Get, configUrl) { Headers = { { "accept", "application/json" } } },
				cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new SavedLoginException($"Could not reach OIDC discovery document at {configUrl}: {exception.Message}", exception);
		}

		using (response)
		{
			if (!response.IsSuccessStatusCode)
			{
				throw new SavedLoginException($"OIDC discovery failed with HTTP {(int)response.StatusCode} at {configUrl}.");
			}

			JsonElement body;
			try
			{
				await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
				using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
				body = document.RootElement.Clone();
			}
			catch (JsonException exception)
			{
				throw new SavedLoginException($"OIDC discovery document at {configUrl} is malformed.", exception);
			}

			var authorizationEndpoint = ReadString(body, "authorization_endpoint");
			var tokenEndpoint = ReadString(body, "token_endpoint");
			var deviceEndpoint = ReadString(body, "device_authorization_endpoint");
			if (!ServiceDiscovery.TryValidateEndpointUrl(authorizationEndpoint, out var safeAuth)
				|| !ServiceDiscovery.TryValidateEndpointUrl(tokenEndpoint, out var safeToken))
			{
				throw new SavedLoginException($"OIDC discovery document at {configUrl} is missing valid authorization_endpoint or token_endpoint.");
			}

			string? safeDevice = null;
			if (!string.IsNullOrEmpty(deviceEndpoint) && ServiceDiscovery.TryValidateEndpointUrl(deviceEndpoint, out var normalizedDevice))
			{
				safeDevice = normalizedDevice;
			}

			return new ProviderMetadata(safeAuth!, safeToken!, safeDevice);
		}
	}

	private static async Task<DeviceAuthResponse> StartDeviceAuthorizationAsync(
		HttpClient client,
		string endpoint,
		string clientId,
		IReadOnlyList<string> scopes,
		CancellationToken cancellationToken)
	{
		var response = await PostFormAsync(
			client,
			endpoint,
			[
				new("client_id", clientId),
				new("scope", string.Join(' ', scopes)),
			],
			cancellationToken);

		if (!response.IsSuccess)
		{
			throw new SavedLoginException($"OIDC device authorization failed: {response.ErrorDescription ?? response.Error ?? $"HTTP {(int)response.StatusCode}"}");
		}

		var deviceCode = ReadString(response.Body, "device_code");
		var userCode = ReadString(response.Body, "user_code");
		var verificationUri = ReadString(response.Body, "verification_uri") ?? ReadString(response.Body, "verification_url");
		var verificationUriComplete = ReadString(response.Body, "verification_uri_complete");
		var expiresIn = ReadInt(response.Body, "expires_in") ?? 600;
		var interval = ReadInt(response.Body, "interval") ?? 5;
		if (string.IsNullOrEmpty(deviceCode) || string.IsNullOrEmpty(userCode) || string.IsNullOrEmpty(verificationUri))
		{
			throw new SavedLoginException("OIDC device authorization response was missing required fields.");
		}

		return new DeviceAuthResponse(deviceCode, userCode, verificationUri, verificationUriComplete, expiresIn, interval);
	}

	private static async Task<TokenResponse> ExchangeTokenAsync(
		HttpClient client,
		string tokenEndpoint,
		IEnumerable<KeyValuePair<string, string>> fields,
		CancellationToken cancellationToken)
	{
		var response = await PostFormAsync(client, tokenEndpoint, fields, cancellationToken);
		if (!response.IsSuccess)
		{
			throw new SavedLoginException($"OIDC token exchange failed: {response.ErrorDescription ?? response.Error ?? $"HTTP {(int)response.StatusCode}"}");
		}

		return ParseTokenResponse(response.Body);
	}

	private static TokenResponse ParseTokenResponse(JsonElement body)
	{
		var accessToken = ReadString(body, "access_token");
		if (string.IsNullOrEmpty(accessToken))
		{
			throw new SavedLoginException("OIDC token response did not include an access_token.");
		}

		return new TokenResponse(
			accessToken,
			ReadString(body, "id_token"),
			ReadString(body, "refresh_token"),
			ReadInt(body, "expires_in"));
	}

	private static async Task<FormPostResult> PostFormAsync(
		HttpClient client,
		string endpoint,
		IEnumerable<KeyValuePair<string, string>> fields,
		CancellationToken cancellationToken)
	{
		HttpResponseMessage response;
		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
			{
				Content = new FormUrlEncodedContent(fields),
				Headers = { { "accept", "application/json" } },
			};
			response = await client.SendAsync(request, cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new SavedLoginException($"Could not reach OIDC endpoint {endpoint}: {exception.Message}", exception);
		}

		using (response)
		{
			JsonElement body = default;
			var hasJson = false;
			try
			{
				await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
				using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
				body = document.RootElement.Clone();
				hasJson = body.ValueKind == JsonValueKind.Object;
			}
			catch (JsonException)
			{
			}

			var error = hasJson ? ReadString(body, "error") : null;
			var description = hasJson ? ReadString(body, "error_description") : null;
			return new FormPostResult(response.IsSuccessStatusCode && hasJson, response.StatusCode, body, error, description);
		}
	}

	private OidcLoginResult BuildLoginResult(DiscoveredServiceAuth service, string clientId, TokenResponse token)
	{
		var idClaims = TryReadJwtPayload(token.IdToken);
		var accessClaims = TryReadJwtPayload(token.AccessToken);
		var userId = ReadClaim(idClaims, accessClaims, "oid")
			?? ReadClaim(idClaims, accessClaims, "sub")
			?? "unknown";
		var tenantId = ReadClaim(idClaims, accessClaims, "tid")
			?? service.Issuer;
		var displayName = ReadClaim(idClaims, accessClaims, "name")
			?? ReadClaim(idClaims, accessClaims, "preferred_username")
			?? ReadClaim(idClaims, accessClaims, "email");
		var expiresAt = FormatUtc(ComputeExpiresAt(token, clock.GetUtcNow()));
		var refresh = string.IsNullOrEmpty(token.RefreshToken)
			? null
			: new OidcRefreshState(service.Issuer, clientId, token.RefreshToken, service.Scopes);
		return new OidcLoginResult(tenantId, userId, displayName, token.AccessToken, expiresAt, refresh);
	}

	private static DateTimeOffset ComputeExpiresAt(TokenResponse token, DateTimeOffset now)
	{
		if (token.ExpiresInSeconds is > 0)
		{
			return now.AddSeconds(token.ExpiresInSeconds.Value);
		}

		var accessClaims = TryReadJwtPayload(token.AccessToken);
		if (accessClaims is { } claims && claims.TryGetProperty("exp", out var exp) && exp.ValueKind == JsonValueKind.Number && exp.TryGetInt64(out var seconds))
		{
			return DateTimeOffset.FromUnixTimeSeconds(seconds);
		}

		return now.Add(DefaultTokenLifetime);
	}

	private static async Task<string> WaitForLoopbackCallbackAsync(TcpListener listener, string expectedState, CancellationToken cancellationToken)
	{
		while (true)
		{
			using var socket = await listener.AcceptTcpClientAsync(cancellationToken);
			await using var stream = socket.GetStream();
			var requestLine = await ReadRequestLineAsync(stream, cancellationToken);
			if (requestLine is null)
			{
				continue;
			}

			var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.OrdinalIgnoreCase))
			{
				await WriteHttpResponseAsync(stream, 405, "Method Not Allowed", "Method Not Allowed", cancellationToken);
				continue;
			}

			var target = parts[1];
			var queryIndex = target.IndexOf('?');
			var path = queryIndex >= 0 ? target[..queryIndex] : target;
			if (!path.Equals("/callback", StringComparison.Ordinal))
			{
				await WriteHttpResponseAsync(stream, 404, "Not Found", "Not Found", cancellationToken);
				continue;
			}

			var query = queryIndex >= 0 ? ParseQuery(target[(queryIndex + 1)..]) : new Dictionary<string, string>(StringComparer.Ordinal);
			if (query.TryGetValue("error", out var error) && !string.IsNullOrEmpty(error))
			{
				var description = query.GetValueOrDefault("error_description");
				var detail = string.IsNullOrEmpty(description) ? error : description;
				await WriteHttpResponseAsync(stream, 400, "Bad Request", $"Sign-in failed: {WebUtility.HtmlEncode(detail)}", cancellationToken);
				throw new SavedLoginException($"OIDC sign-in failed: {detail}");
			}

			var returnedState = query.GetValueOrDefault("state");
			if (!string.Equals(returnedState, expectedState, StringComparison.Ordinal))
			{
				await WriteHttpResponseAsync(stream, 400, "Bad Request", "Sign-in failed: state mismatch.", cancellationToken);
				throw new SavedLoginException("OIDC sign-in failed: state mismatch.");
			}

			var code = query.GetValueOrDefault("code");
			if (string.IsNullOrEmpty(code))
			{
				await WriteHttpResponseAsync(stream, 400, "Bad Request", "Sign-in failed: missing authorization code.", cancellationToken);
				throw new SavedLoginException("OIDC sign-in failed: missing authorization code.");
			}

			await WriteHttpResponseAsync(stream, 200, "OK", "Sign-in complete. You can close this window and return to the terminal.", cancellationToken);
			return code;
		}
	}

	private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
	{
		var buffer = new byte[MaxCallbackRequestBytes];
		var total = 0;
		while (total < buffer.Length)
		{
			var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
			if (read == 0)
			{
				break;
			}

			total += read;
			var text = Encoding.ASCII.GetString(buffer, 0, total);
			var lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
			if (lineEnd >= 0)
			{
				return text[..lineEnd];
			}

			var lfEnd = text.IndexOf('\n');
			if (lfEnd >= 0)
			{
				return text[..lfEnd];
			}
		}

		return null;
	}

	private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string reason, string bodyText, CancellationToken cancellationToken)
	{
		var html = $"<!doctype html><html><body><p>{bodyText}</p></body></html>";
		var bodyBytes = Encoding.UTF8.GetBytes(html);
		var header = $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
		var headerBytes = Encoding.ASCII.GetBytes(header);
		await stream.WriteAsync(headerBytes, cancellationToken);
		await stream.WriteAsync(bodyBytes, cancellationToken);
		await stream.FlushAsync(cancellationToken);
	}

	private static Dictionary<string, string> ParseQuery(string query)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var separator = part.IndexOf('=');
			var rawKey = separator >= 0 ? part[..separator] : part;
			var rawValue = separator >= 0 ? part[(separator + 1)..] : string.Empty;
			var key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
			var value = Uri.UnescapeDataString(rawValue.Replace('+', ' '));
			result[key] = value;
		}

		return result;
	}

	private static string BuildAuthorizeUrl(
		string authorizationEndpoint,
		string clientId,
		string redirectUri,
		IReadOnlyList<string> scopes,
		string state,
		string codeChallenge)
	{
		var query = string.Join('&',
		[
			$"response_type=code",
			$"client_id={Uri.EscapeDataString(clientId)}",
			$"redirect_uri={Uri.EscapeDataString(redirectUri)}",
			$"scope={Uri.EscapeDataString(string.Join(' ', scopes))}",
			$"state={Uri.EscapeDataString(state)}",
			$"code_challenge={Uri.EscapeDataString(codeChallenge)}",
			$"code_challenge_method=S256",
		]);
		var separator = authorizationEndpoint.Contains('?') ? '&' : '?';
		return $"{authorizationEndpoint}{separator}{query}";
	}

	private static void LaunchSystemBrowser(string url)
	{
		try
		{
			if (OperatingSystem.IsWindows())
			{
				Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
			}
			else if (OperatingSystem.IsMacOS())
			{
				Process.Start(new ProcessStartInfo("open", [url]) { UseShellExecute = false });
			}
			else if (OperatingSystem.IsLinux())
			{
				Process.Start(new ProcessStartInfo("xdg-open", [url]) { UseShellExecute = false });
			}
		}
		catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
		{
			// Headless or restricted environments can still copy the printed URL.
		}
	}

	private static JsonElement? TryReadJwtPayload(string? jwt)
	{
		if (string.IsNullOrEmpty(jwt))
		{
			return null;
		}

		var parts = jwt.Split('.');
		if (parts.Length != 3)
		{
			return null;
		}

		try
		{
			var bytes = Base64UrlDecode(parts[1]);
			using var document = JsonDocument.Parse(bytes);
			return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
		}
		catch (Exception exception) when (exception is FormatException or JsonException)
		{
			return null;
		}
	}

	private static string? ReadClaim(JsonElement? primary, JsonElement? fallback, string name) =>
		(primary is { } first ? ReadString(first, name) : null)
		?? (fallback is { } second ? ReadString(second, name) : null);

	private static string? ReadString(JsonElement parent, string name) =>
		parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static int? ReadInt(JsonElement parent, string name) =>
		parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

	private static string GenerateRandomBase64Url(int byteCount) => Base64UrlEncode(RandomNumberGenerator.GetBytes(byteCount));

	private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
		Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

	private static byte[] Base64UrlDecode(string input)
	{
		var padded = input.Replace('-', '+').Replace('_', '/');
		var remainder = padded.Length % 4;
		if (remainder == 2)
		{
			padded += "==";
		}
		else if (remainder == 3)
		{
			padded += "=";
		}

		return Convert.FromBase64String(padded);
	}

	private static string FormatUtc(DateTimeOffset value) =>
		value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

	private sealed record ProviderMetadata(string AuthorizationEndpoint, string TokenEndpoint, string? DeviceAuthorizationEndpoint);

	private sealed record DeviceAuthResponse(
		string DeviceCode,
		string UserCode,
		string VerificationUri,
		string? VerificationUriComplete,
		int ExpiresInSeconds,
		int IntervalSeconds);

	private sealed record TokenResponse(string AccessToken, string? IdToken, string? RefreshToken, int? ExpiresInSeconds);

	private sealed record FormPostResult(bool IsSuccess, HttpStatusCode StatusCode, JsonElement Body, string? Error, string? ErrorDescription);
}
