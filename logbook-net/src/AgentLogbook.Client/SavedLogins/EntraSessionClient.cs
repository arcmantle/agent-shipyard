using Microsoft.Identity.Client;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>The identity and token that a device-code login produced.</summary>
public sealed record DeviceCodeLoginResult(
	string TenantId,
	string UserId,
	string? DisplayName,
	string AccessToken,
	string ExpiresAt,
	EntraRefreshState? EntraRefresh);

/// <summary>A renewed access token with the new refresh state.</summary>
public sealed record RefreshedEntraSession(string AccessToken, string ExpiresAt, EntraRefreshState EntraRefresh);

/// <summary>The two Entra ID exchanges of a remote saved login. Tests replace it with a fake: a real device-code login needs a person and a real Azure tenant.</summary>
public interface IEntraSessionClient
{
	/// <summary>Runs the interactive device-code login. <paramref name="onDeviceCode"/> gets the text that tells the person where to sign in.</summary>
	Task<DeviceCodeLoginResult> LoginWithDeviceCodeAsync(string tenantId, string clientId, Action<string> onDeviceCode, CancellationToken cancellationToken);

	/// <summary>Renews the access token silently with the refresh token in the saved cache.</summary>
	Task<RefreshedEntraSession> RefreshAsync(EntraRefreshState state, CancellationToken cancellationToken);
}

/// <summary>The Entra ID exchanges with MSAL. The API accepts only its own delegated scope, never Microsoft Graph tokens.</summary>
public sealed class MsalEntraSessionClient : IEntraSessionClient
{
	public async Task<DeviceCodeLoginResult> LoginWithDeviceCodeAsync(string tenantId, string clientId, Action<string> onDeviceCode, CancellationToken cancellationToken)
	{
		var app = CreateApplication(clientId, tenantId);
		AuthenticationResult result;
		try
		{
			result = await app.AcquireTokenWithDeviceCode(
				Scopes(clientId),
				callback =>
				{
					onDeviceCode(callback.Message);
					return Task.CompletedTask;
				}).ExecuteAsync(cancellationToken);
		}
		catch (MsalException exception)
		{
			throw new SavedLoginException($"Entra ID device-code login failed: {exception.Message}", exception);
		}

		var claims = result.ClaimsPrincipal;
		var userId = claims?.FindFirst("oid")?.Value ?? result.UniqueId;
		var resolvedTenant = claims?.FindFirst("tid")?.Value ?? result.TenantId ?? tenantId;
		var displayName = claims?.FindFirst("name")?.Value ?? result.Account?.Username;
		return new DeviceCodeLoginResult(
			resolvedTenant,
			userId,
			displayName,
			result.AccessToken,
			ToExpiresAt(result),
			result.Account is null
				? null
				: new EntraRefreshState(clientId, tenantId, result.Account.HomeAccountId.Identifier, SerializeCache(app)));
	}

	public async Task<RefreshedEntraSession> RefreshAsync(EntraRefreshState state, CancellationToken cancellationToken)
	{
		var app = CreateApplication(state.ClientId, state.AuthorityTenantId);
		((ITokenCacheSerializer)app.UserTokenCache).DeserializeMsalV3(Convert.FromBase64String(state.TokenCache));
		var account = await app.GetAccountAsync(state.HomeAccountId)
			?? throw new SavedLoginException("The saved Entra ID token cache does not contain the login account.");
		AuthenticationResult result;
		try
		{
			result = await app.AcquireTokenSilent(Scopes(state.ClientId), account).ExecuteAsync(cancellationToken);
		}
		catch (MsalException exception)
		{
			throw new SavedLoginException($"Entra ID token renewal failed: {exception.Message}", exception);
		}

		return new RefreshedEntraSession(result.AccessToken, ToExpiresAt(result), state with { TokenCache = SerializeCache(app) });
	}

	private static IPublicClientApplication CreateApplication(string clientId, string tenantId) =>
		PublicClientApplicationBuilder.Create(clientId).WithAuthority($"https://login.microsoftonline.com/{tenantId}").Build();

	private static string[] Scopes(string clientId) => [$"api://{clientId}/access_as_user"];

	private static string SerializeCache(IPublicClientApplication app) =>
		Convert.ToBase64String(((ITokenCacheSerializer)app.UserTokenCache).SerializeMsalV3());

	private static string ToExpiresAt(AuthenticationResult result) =>
		result.ExpiresOn.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
