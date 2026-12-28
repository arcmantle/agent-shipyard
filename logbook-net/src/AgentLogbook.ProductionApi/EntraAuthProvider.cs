using System.Security.Claims;
using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AgentLogbook.ProductionApi;

/// <summary>
/// Entra ID v2 bearer validation of the production host. A token must be signed by a key of the tenant, be issued by
/// <c>https://login.microsoftonline.com/&lt;tenant&gt;/v2.0</c> for the audience <c>ENTRA_CLIENT_ID</c>, not be expired, carry the tenant in <c>tid</c>
/// and a user in <c>oid</c>, and carry the delegated scope <c>access_as_user</c>. The token proves who the user is. The only app role that
/// counts is <see cref="InstanceAdminRole"/>. <see cref="AgentLogbook.Api.Tenants.HostedTenantRouter"/> gives the identity its tenant and tenant role.
/// </summary>
internal sealed class EntraAuthProvider : IAuthProvider
{
	/// <summary>The delegated scope that the API app registration exposes.</summary>
	public const string RequiredScope = "access_as_user";

	/// <summary>The app role of an instance admin.</summary>
	public const string InstanceAdminRole = "Logbook.Admin";

	private static readonly string[] SigningAlgorithms = [SecurityAlgorithms.RsaSha256];

	private readonly string tenantId;
	private readonly string clientId;
	private readonly IConfigurationManager<OpenIdConnectConfiguration> configuration;
	private readonly JsonWebTokenHandler handler = new() { MapInboundClaims = false };

	/// <param name="tenantId">The tenant that the host trusts.</param>
	/// <param name="clientId">The API audience.</param>
	/// <param name="configuration">The source of the signing keys. The deployment reads the tenant's own discovery document; a test gives a fixed key set.</param>
	public EntraAuthProvider(string tenantId, string clientId, IConfigurationManager<OpenIdConnectConfiguration>? configuration = null)
	{
		this.tenantId = tenantId;
		this.clientId = clientId;
		this.configuration = configuration ?? new ConfigurationManager<OpenIdConnectConfiguration>(
			$"https://login.microsoftonline.com/{tenantId}/v2.0/.well-known/openid-configuration",
			new OpenIdConnectConfigurationRetriever(),
			new HttpDocumentRetriever { RequireHttps = true });
	}

	public object Metadata => new { provider = "entra", tenantId, clientId };

	public bool RequiresLoopback => false;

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
			var result = await ValidateAsync(token, context.RequestAborted);
			if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
			{
				// Entra rotated its keys: read the key set again once and validate again.
				configuration.RequestRefresh();
				result = await ValidateAsync(token, context.RequestAborted);
			}

			return result.IsValid ? ToIdentity(result.ClaimsIdentity) : null;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// A bad token and a failed key lookup both answer as a request without a valid login.
			return null;
		}
	}

	private async Task<TokenValidationResult> ValidateAsync(string token, CancellationToken cancellationToken)
	{
		var keys = await configuration.GetConfigurationAsync(cancellationToken);
		return await handler.ValidateTokenAsync(token, new TokenValidationParameters
		{
			ValidIssuer = $"https://login.microsoftonline.com/{tenantId}/v2.0",
			ValidAudience = clientId,
			ValidAlgorithms = SigningAlgorithms,
			IssuerSigningKeys = keys.SigningKeys,
			ValidateIssuer = true,
			ValidateAudience = true,
			ValidateLifetime = true,
			ValidateIssuerSigningKey = true,
			RequireSignedTokens = true,
			RequireExpirationTime = true,
		});
	}

	private ApiIdentity? ToIdentity(ClaimsIdentity token)
	{
		var user = token.FindFirst("oid")?.Value;
		var tenant = token.FindFirst("tid")?.Value;
		if (string.IsNullOrWhiteSpace(user) || !string.Equals(tenant, tenantId, StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		var scopes = token.FindFirst("scp")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
		if (!scopes.Contains(RequiredScope, StringComparer.Ordinal))
		{
			return null;
		}

		var roles = token.FindAll("roles").Select(claim => claim.Value);
		return new ApiIdentity(
			tenantId,
			user,
			token.FindFirst("name")?.Value,
			Email: HasVerifiedEmail(token) ? token.FindFirst("email")?.Value : null,
			Upn: token.FindFirst("upn")?.Value ?? token.FindFirst("preferred_username")?.Value,
			IsInstanceAdmin: roles.Contains(InstanceAdminRole, StringComparer.Ordinal));
	}

	private static bool HasVerifiedEmail(ClaimsIdentity token)
	{
		var edov = token.FindFirst("xms_edov")?.Value;
		var emailVerified = token.FindFirst("email_verified")?.Value;
		if (edov is not null && !IsVerifiedFlag(edov))
		{
			return false;
		}

		if (emailVerified is not null && !IsVerifiedFlag(emailVerified))
		{
			return false;
		}

		return edov is not null || emailVerified is not null;
	}

	private static bool IsVerifiedFlag(string value) =>
		string.Equals(value, "1", StringComparison.Ordinal)
		|| string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
