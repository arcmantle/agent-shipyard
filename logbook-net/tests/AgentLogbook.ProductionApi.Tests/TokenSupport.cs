using System.Net;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AgentLogbook.ProductionApi.Tests;

internal static class TestIds
{
	public const string EntraTenantId = "11111111-1111-4111-8111-111111111111";
	public const string Issuer = "https://auth.example.test";
	public const string Audience = "logbook-api";
	public const string ClientId = "logbook-web";
	public const string CliClientId = "logbook-cli";
	public const string Scopes = "openid profile email";
}

/// <summary>An OIDC signing key pair (RS256 and ES256) with rotation support, so tests need no external OIDC broker.</summary>
internal sealed class TestSigning
{
	private readonly RotatingConfigurationManager configurationManager;
	private RsaSecurityKey rsaKey = new(RSA.Create(2048)) { KeyId = "test-rsa-key-1" };
	private ECDsaSecurityKey ecKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "test-ec-key-1" };

	public TestSigning()
	{
		configurationManager = new RotatingConfigurationManager(BuildConfiguration);
	}

	public IConfigurationManager<OpenIdConnectConfiguration> Keys => configurationManager;

	public int RefreshCount => configurationManager.RefreshCount;

	/// <summary>Rotates the active RSA key so the next token signed with it requires a key refresh.</summary>
	public void RotateRsaKey()
	{
		rsaKey = new RsaSecurityKey(RSA.Create(2048)) { KeyId = $"test-rsa-key-{Guid.NewGuid():N}" };
	}

	private OpenIdConnectConfiguration BuildConfiguration()
	{
		var configuration = new OpenIdConnectConfiguration();
		configuration.SigningKeys.Add(rsaKey);
		configuration.SigningKeys.Add(ecKey);
		return configuration;
	}

	/// <summary>A valid OIDC JWT for the deployment. Each argument changes one part so that a test can exercise or break one rule.</summary>
	public string Token(
		string[]? roles = null,
		string issuer = TestIds.Issuer,
		string audience = TestIds.Audience,
		string? user = "33333333-3333-4333-8333-333333333333",
		string subjectClaim = "sub",
		DateTime? expires = null,
		SecurityKey? signWith = null,
		string? algorithm = null,
		bool useEcdsa = false,
		string? email = null,
		string? preferredUsername = null,
		string? upn = null,
		string? xmsEdov = null,
		object? emailVerified = null,
		string? scope = null)
	{
		var claims = new Dictionary<string, object> { ["name"] = "Test User" };
		if (email is not null)
		{
			claims["email"] = email;
		}

		if (preferredUsername is not null)
		{
			claims["preferred_username"] = preferredUsername;
		}

		if (upn is not null)
		{
			claims["upn"] = upn;
		}

		if (xmsEdov is not null)
		{
			claims["xms_edov"] = xmsEdov;
		}

		if (emailVerified is not null)
		{
			claims["email_verified"] = emailVerified;
		}

		if (user is not null)
		{
			claims[subjectClaim] = user;
		}

		if (scope is not null)
		{
			claims["scp"] = scope;
		}

		if (roles is not null)
		{
			claims["roles"] = roles;
		}

		var signingKey = signWith ?? (useEcdsa ? (SecurityKey)ecKey : rsaKey);
		var signingAlgorithm = algorithm ?? (useEcdsa ? SecurityAlgorithms.EcdsaSha256 : SecurityAlgorithms.RsaSha256);

		return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = issuer,
			Audience = audience,
			Claims = claims,
			NotBefore = DateTime.UtcNow.AddMinutes(-1),
			Expires = expires ?? DateTime.UtcNow.AddHours(1),
			SigningCredentials = new SigningCredentials(signingKey, signingAlgorithm),
		});
	}

	public static RsaSecurityKey OtherKey() => new(RSA.Create(2048)) { KeyId = "other-key" };

	private sealed class RotatingConfigurationManager(Func<OpenIdConnectConfiguration> factory) : IConfigurationManager<OpenIdConnectConfiguration>
	{
		private OpenIdConnectConfiguration? current;

		public int RefreshCount { get; private set; }

		public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
		{
			current ??= factory();
			return Task.FromResult(current);
		}

		public void RequestRefresh()
		{
			RefreshCount++;
			current = null;
		}
	}
}

internal static class HttpHelpers
{
	public static async Task<(HttpStatusCode Status, string Body)> RpcAsync(HttpClient client, Uri url, string method, string? token, string parameters = "{}")
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, "/rpc"))
		{
			Content = new StringContent($$"""{"jsonrpc":"2.0","method":"{{method}}","params":{{parameters}},"id":1}""", System.Text.Encoding.UTF8, "application/json"),
		};
		if (token is not null)
		{
			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		}

		using var response = await client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}
}
