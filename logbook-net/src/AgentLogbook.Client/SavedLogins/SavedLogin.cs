using System.Text.Json.Serialization;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>The failures of the saved login store, the credential store and the remote sign-in. The message is safe to show: it never holds a token.</summary>
public class SavedLoginException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>The operating-system credential tool is not installed or not found in PATH.</summary>
public sealed class CredentialToolUnavailableException(string message) : SavedLoginException(message);

/// <summary>The state that renews an expired access token via the standard OIDC <c>refresh_token</c> grant.</summary>
/// <param name="Issuer">The OIDC issuer URL whose discovery document provides the token endpoint.</param>
/// <param name="ClientId">The OIDC client ID used for the login.</param>
/// <param name="RefreshToken">The OIDC refresh token.</param>
/// <param name="Scopes">The scopes requested when renewing the token.</param>
public sealed record OidcRefreshState(
	string Issuer,
	string ClientId,
	string RefreshToken,
	IReadOnlyList<string> Scopes)
{
	public bool Equals(OidcRefreshState? other) =>
		other is not null
		&& Issuer == other.Issuer
		&& ClientId == other.ClientId
		&& RefreshToken == other.RefreshToken
		&& Scopes.SequenceEqual(other.Scopes, StringComparer.Ordinal);

	public override int GetHashCode()
	{
		var hash = new HashCode();
		hash.Add(Issuer, StringComparer.Ordinal);
		hash.Add(ClientId, StringComparer.Ordinal);
		hash.Add(RefreshToken, StringComparer.Ordinal);
		foreach (var scope in Scopes)
		{
			hash.Add(scope, StringComparer.Ordinal);
		}

		return hash.ToHashCode();
	}
}

/// <summary>A remote saved login with its secrets. Never print it: use <see cref="SavedLoginView"/>.</summary>
public sealed record RemoteSavedLogin(
	string Name,
	string ServiceUrl,
	string TenantId,
	string UserId,
	string? DisplayName,
	string AccessToken,
	string ExpiresAt,
	OidcRefreshState? OidcRefresh)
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
