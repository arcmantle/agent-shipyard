using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AgentLogbook.ProductionApi.Auth;

/// <summary>Generic OIDC configuration for the production API host.</summary>
/// <param name="Issuer">The expected OIDC issuer URL (<c>iss</c>), used to fetch discovery keys and validate tokens.</param>
/// <param name="Audience">The expected JWT audience (<c>aud</c>).</param>
/// <param name="ClientId">The OIDC client ID advertised for browser PKCE sign-in.</param>
/// <param name="CliClientId">Optional OIDC client ID advertised for CLI sign-in. Falls back to <paramref name="ClientId"/> when null.</param>
/// <param name="Scopes">The OIDC scopes advertised in <c>/.well-known/agent-logbook</c>.</param>
/// <param name="SubjectClaim">The JWT claim that holds the external subject identity (defaults to <c>sub</c>; e.g. <c>oid</c> for Entra ID v2).</param>
internal sealed record OidcOptions(
	string Issuer,
	string Audience,
	string ClientId,
	string? CliClientId,
	IReadOnlyList<string> Scopes,
	string SubjectClaim = OidcAuthProvider.DefaultSubjectClaim)
{
	public string EffectiveCliClientId => CliClientId ?? ClientId;
}

/// <summary>The <c>auth</c> payload advertised by <c>/.well-known/agent-logbook</c> for generic OIDC deployments.</summary>
internal sealed record OidcAuthMetadata(
	string Provider,
	string Issuer,
	string ClientId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CliClientId,
	IReadOnlyList<string> Scopes,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Audience);

/// <summary>
/// Generic OpenID Connect bearer validation for the production host. A token must be signed by a key published by the issuer's
/// discovery document (RS256 or ES256), match <see cref="OidcOptions.Issuer"/> and <see cref="OidcOptions.Audience"/>, not be expired,
/// and carry a non-empty subject in <see cref="OidcOptions.SubjectClaim"/>. Verified emails are accepted from <c>email_verified: true</c>
/// or Entra <c>xms_edov: "1"</c>. <see cref="AgentLogbook.Api.Tenants.HostedTenantRouter"/> assigns the tenant, tenant role, and
/// <see cref="ApiIdentity.IsInstanceAdmin"/> from the Control database.
/// </summary>
internal sealed class OidcAuthProvider : IAuthProvider
{
	public const string ProviderName = "oidc";
	public const string DefaultSubjectClaim = "sub";

	private static readonly string[] SigningAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256];
	private static readonly TimeSpan UserInfoCacheTtl = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan UserInfoTimeout = TimeSpan.FromSeconds(5);
	private static readonly HttpClient SharedUserInfoClient = new() { Timeout = UserInfoTimeout };

	private readonly OidcOptions options;
	private readonly IConfigurationManager<OpenIdConnectConfiguration> configuration;
	private readonly HttpClient userInfoClient;
	private readonly JsonWebTokenHandler handler = new() { MapInboundClaims = false };
	private readonly ConcurrentDictionary<string, CachedUserInfo> userInfoCache = new(StringComparer.Ordinal);

	/// <param name="options">The OIDC settings for token validation and discovery metadata.</param>
	/// <param name="configuration">The source of the signing keys. Production reads the issuer's discovery document; tests provide a key set.</param>
	/// <param name="userInfoClient">Optional HTTP client for OIDC <c>userinfo_endpoint</c> fallback when the JWT omits profile or email claims.</param>
	public OidcAuthProvider(
		OidcOptions options,
		IConfigurationManager<OpenIdConnectConfiguration>? configuration = null,
		HttpClient? userInfoClient = null)
	{
		ArgumentNullException.ThrowIfNull(options);
		this.options = options;
		this.userInfoClient = userInfoClient ?? SharedUserInfoClient;
		this.configuration = configuration ?? new ConfigurationManager<OpenIdConnectConfiguration>(
			$"{options.Issuer.TrimEnd('/')}/.well-known/openid-configuration",
			new OpenIdConnectConfigurationRetriever(),
			new HttpDocumentRetriever { RequireHttps = true })
		{
			// Default RefreshInterval is 5 minutes, which silently ignores RequestRefresh() right after a periodic fetch
			// when an OIDC broker rotates its signing key.
			RefreshInterval = TimeSpan.FromSeconds(5),
		};
		Metadata = new OidcAuthMetadata(
			ProviderName,
			options.Issuer,
			options.ClientId,
			options.CliClientId,
			options.Scopes,
			options.Audience);
		BrowserAuthOrigin = Uri.TryCreate(options.Issuer, UriKind.Absolute, out var issuerUri)
			? issuerUri.GetLeftPart(UriPartial.Authority)
			: null;
	}

	public object Metadata { get; }

	public bool RequiresLoopback => false;

	public string? BrowserAuthOrigin { get; }

	public async ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
	{
		var header = context.Request.Headers.Authorization.ToString();
		const string scheme = "Bearer ";
		if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || header.Length == scheme.Length)
		{
			return null;
		}

		try
		{
			var token = header[scheme.Length..].Trim();
			var (result, config) = await ValidateAsync(token, context.RequestAborted);
			if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
			{
				// The OIDC broker rotated its keys: refresh discovery once and validate again.
				configuration.RequestRefresh();
				(result, config) = await ValidateAsync(token, context.RequestAborted);
			}

			if (!result.IsValid)
			{
				return null;
			}

			var identity = ToIdentity(result.ClaimsIdentity);
			if (identity is null)
			{
				return null;
			}

			return await EnrichFromUserInfoAsync(identity, result.ClaimsIdentity, token, config.UserInfoEndpoint, context.RequestAborted);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// A bad token and a failed key lookup both answer as a request without a valid login.
			return null;
		}
	}

	private async Task<(TokenValidationResult Result, OpenIdConnectConfiguration Config)> ValidateAsync(string token, CancellationToken cancellationToken)
	{
		var keys = await configuration.GetConfigurationAsync(cancellationToken);
		var result = await handler.ValidateTokenAsync(token, new TokenValidationParameters
		{
			ValidIssuer = options.Issuer,
			ValidAudience = options.Audience,
			ValidAlgorithms = SigningAlgorithms,
			IssuerSigningKeys = keys.SigningKeys,
			ValidateIssuer = true,
			ValidateAudience = true,
			ValidateLifetime = true,
			ValidateIssuerSigningKey = true,
			RequireSignedTokens = true,
			RequireExpirationTime = true,
		});
		return (result, keys);
	}

	private async ValueTask<ApiIdentity> EnrichFromUserInfoAsync(
		ApiIdentity identity,
		ClaimsIdentity tokenClaims,
		string bearerToken,
		string? userInfoEndpoint,
		CancellationToken cancellationToken)
	{
		if ((identity.Email is not null && !string.IsNullOrWhiteSpace(identity.DisplayName)) ||
			string.IsNullOrWhiteSpace(userInfoEndpoint) ||
			!Uri.TryCreate(userInfoEndpoint, UriKind.Absolute, out var endpointUri) ||
			(!string.Equals(endpointUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !endpointUri.IsLoopback))
		{
			return identity;
		}

		var jwtHasUnverifiedEmailClaim =
			tokenClaims.FindFirst("email_verified") is not null ||
			tokenClaims.FindFirst("xms_edov") is not null;

		var cacheKey = $"{identity.Issuer}\0{identity.UserName}";
		var now = DateTimeOffset.UtcNow;
		UserInfoProfile? profile = null;
		if (userInfoCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > now)
		{
			profile = cached.Profile;
		}
		else
		{
			var expectedSub = tokenClaims.FindFirst("sub")?.Value?.Trim();
			profile = await FetchUserInfoAsync(endpointUri, bearerToken, expectedSub, cancellationToken);
			if (profile is not null)
			{
				if (userInfoCache.Count > 1024)
				{
					userInfoCache.Clear();
				}

				userInfoCache[cacheKey] = new CachedUserInfo(profile, now.Add(UserInfoCacheTtl));
			}
		}

		if (profile is null)
		{
			return identity;
		}

		var displayName = !string.IsNullOrWhiteSpace(identity.DisplayName) ? identity.DisplayName : profile.DisplayName;
		var email = identity.Email is not null || jwtHasUnverifiedEmailClaim ? identity.Email : profile.VerifiedEmail;
		var upn = !string.IsNullOrWhiteSpace(identity.Upn) ? identity.Upn : profile.PreferredUsername;
		return identity with
		{
			DisplayName = displayName,
			Email = email,
			Upn = upn,
		};
	}

	private async Task<UserInfoProfile?> FetchUserInfoAsync(
		Uri endpointUri,
		string bearerToken,
		string? expectedSub,
		CancellationToken cancellationToken)
	{
		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, endpointUri);
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
			request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

			using var response = await userInfoClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				return null;
			}

			using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				return null;
			}

			var root = document.RootElement;
			var sub = ReadString(root, "sub");
			if (!string.IsNullOrWhiteSpace(expectedSub) &&
				!string.IsNullOrWhiteSpace(sub) &&
				!string.Equals(sub, expectedSub, StringComparison.Ordinal))
			{
				return null;
			}

			var displayName = ReadString(root, "name") ?? ReadString(root, "preferred_username");
			var preferredUsername = ReadString(root, "preferred_username");
			var verifiedEmail = HasVerifiedEmail(root) ? ReadString(root, "email") : null;
			return new UserInfoProfile(displayName, verifiedEmail, preferredUsername);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return null;
		}
	}

	private static string? ReadString(JsonElement root, string property)
	{
		if (!root.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
		{
			return null;
		}

		var text = value.GetString()?.Trim();
		return string.IsNullOrWhiteSpace(text) ? null : text;
	}

	private static bool HasVerifiedEmail(JsonElement root)
	{
		string? edov = null;
		if (root.TryGetProperty("xms_edov", out var edovProp))
		{
			edov = edovProp.ValueKind == JsonValueKind.String ? edovProp.GetString() : edovProp.ToString();
		}

		string? emailVerified = null;
		if (root.TryGetProperty("email_verified", out var evProp))
		{
			emailVerified = evProp.ValueKind switch
			{
				JsonValueKind.True => "true",
				JsonValueKind.False => "false",
				JsonValueKind.String => evProp.GetString(),
				_ => evProp.ToString(),
			};
		}

		if (edov is not null && !string.Equals(edov, "1", StringComparison.Ordinal))
		{
			return false;
		}

		if (emailVerified is not null && !string.Equals(emailVerified, "true", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		return edov is not null || emailVerified is not null;
	}

	private sealed record UserInfoProfile(string? DisplayName, string? VerifiedEmail, string? PreferredUsername);

	private sealed record CachedUserInfo(UserInfoProfile Profile, DateTimeOffset ExpiresAt);

	private ApiIdentity? ToIdentity(ClaimsIdentity token)
	{
		var subject = token.FindFirst(options.SubjectClaim)?.Value?.Trim();
		if (string.IsNullOrWhiteSpace(subject))
		{
			return null;
		}

		var issuer = token.FindFirst("iss")?.Value?.Trim();
		if (string.IsNullOrWhiteSpace(issuer))
		{
			issuer = options.Issuer;
		}

		return new ApiIdentity(
			TenantId: string.Empty,
			UserName: subject,
			DisplayName: token.FindFirst("name")?.Value,
			Email: HasVerifiedEmail(token) ? token.FindFirst("email")?.Value : null,
			Upn: token.FindFirst("upn")?.Value ?? token.FindFirst("preferred_username")?.Value,
			IsInstanceAdmin: false)
		{
			Issuer = issuer,
		};
	}

	private static bool HasVerifiedEmail(ClaimsIdentity token)
	{
		var edov = token.FindFirst("xms_edov")?.Value;
		var emailVerified = token.FindFirst("email_verified")?.Value;
		if (edov is not null && !string.Equals(edov, "1", StringComparison.Ordinal))
		{
			return false;
		}

		if (emailVerified is not null && !string.Equals(emailVerified, "true", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		return edov is not null || emailVerified is not null;
	}
}
