using System.Text.Json.Serialization;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>The failures of the saved login store, the credential store and the remote sign-in. The message is safe to show: it never holds a token.</summary>
public class SavedLoginException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>The operating-system credential tool is not installed or not found in PATH.</summary>
public sealed class CredentialToolUnavailableException(string message) : SavedLoginException(message);

/// <summary>The state that renews an expired access token without a new device-code login.</summary>
/// <param name="ClientId">The client ID of the app registration.</param>
/// <param name="AuthorityTenantId">The tenant of the authority that issued the login.</param>
/// <param name="HomeAccountId">The MSAL home account ID of the login.</param>
/// <param name="TokenCache">The serialized MSAL token cache (Base64). It holds the refresh token.</param>
public sealed record EntraRefreshState(string ClientId, string AuthorityTenantId, string HomeAccountId, string TokenCache);

/// <summary>A remote saved login with its secrets. Never print it: use <see cref="SavedLoginView"/>.</summary>
public sealed record RemoteSavedLogin(
	string Name,
	string ServiceUrl,
	string TenantId,
	string UserId,
	string? DisplayName,
	string AccessToken,
	string ExpiresAt,
	EntraRefreshState? EntraRefresh)
{
	public SavedLoginView ToView() => new(Name, SavedLoginView.RemoteKind, ServiceUrl, TenantId, UserId, DisplayName, ExpiresAt);
}

/// <summary>
/// A saved login without secrets, as <c>auth list</c> and <c>auth status</c> print it. The permanent <c>local</c> login has a name and a kind only;
/// a remote login adds the service URL, the identity and the expiry.
/// </summary>
public sealed record SavedLoginView(
	string Name,
	string Kind,
	string? ServiceUrl = null,
	string? TenantId = null,
	string? UserId = null,
	string? DisplayName = null,
	string? ExpiresAt = null)
{
	public const string LocalName = "local";
	public const string LocalKind = "local";
	public const string RemoteKind = "remote";

	public static SavedLoginView Local { get; } = new(LocalName, LocalKind);

	[JsonIgnore]
	public bool IsLocal => Kind == LocalKind;
}
