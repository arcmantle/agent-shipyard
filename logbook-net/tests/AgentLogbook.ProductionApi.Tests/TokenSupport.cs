using System.Net;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AgentLogbook.ProductionApi.Tests;

internal static class TestIds
{
	public const string TenantId = "11111111-1111-4111-8111-111111111111";
	public const string ClientId = "22222222-2222-4222-8222-222222222222";
}

/// <summary>A tenant signing key and the tokens that it signs, so the tests need no Entra tenant.</summary>
internal sealed class TestSigning
{
	private readonly RsaSecurityKey key = new(RSA.Create(2048)) { KeyId = "test-key" };

	public TestSigning()
	{
		var configuration = new OpenIdConnectConfiguration();
		configuration.SigningKeys.Add(key);
		Keys = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
	}

	public IConfigurationManager<OpenIdConnectConfiguration> Keys { get; }

	/// <summary>A valid Entra v2 token for the deployment. Each argument changes one part so that a test can break exactly one rule.</summary>
	public string Token(
		string[]? roles = null,
		string tenant = TestIds.TenantId,
		string audience = TestIds.ClientId,
		string issuerTenant = TestIds.TenantId,
		string? scope = "access_as_user",
		string? user = "33333333-3333-4333-8333-333333333333",
		DateTime? expires = null,
		SecurityKey? signWith = null,
		string? email = null,
		string? preferredUsername = null,
		string? upn = null,
		string? xmsEdov = null,
		string? emailVerified = null)
	{
		var claims = new Dictionary<string, object> { ["tid"] = tenant, ["name"] = "Test User" };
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
			claims["oid"] = user;
		}

		if (scope is not null)
		{
			claims["scp"] = scope;
		}

		if (roles is not null)
		{
			claims["roles"] = roles;
		}

		return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = $"https://login.microsoftonline.com/{issuerTenant}/v2.0",
			Audience = audience,
			Claims = claims,
			NotBefore = DateTime.UtcNow.AddMinutes(-1),
			Expires = expires ?? DateTime.UtcNow.AddHours(1),
			SigningCredentials = new SigningCredentials(signWith ?? key, SecurityAlgorithms.RsaSha256),
		});
	}

	public static RsaSecurityKey OtherKey() => new(RSA.Create(2048)) { KeyId = "test-key" };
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
