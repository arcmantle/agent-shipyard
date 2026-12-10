using System.Globalization;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>Where a remote saved login is read from and renewed: the store, the Entra exchanges and the clock.</summary>
public sealed record SavedLoginRouting(SavedLoginStore Store, IEntraSessionClient Entra, TimeProvider? Clock = null)
{
	/// <summary>The saved logins of the Shipyard data folder, with the credential store that the PATH of <paramref name="getEnvironmentVariable"/> reaches.</summary>
	public static SavedLoginRouting Default(Core.ShipyardData.ShipyardLogbookFolder folder, Func<string, string?> getEnvironmentVariable) =>
		new(new SavedLoginStore(folder, new OsCredentialStore(getEnvironmentVariable)), new MsalEntraSessionClient());
}

/// <summary>Gives a remote login with a usable access token.</summary>
public static class SavedLoginRefresh
{
	/// <summary>An access token this close to its end is renewed first.</summary>
	public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

	/// <summary>
	/// Returns <paramref name="login"/> when its token is valid. When the token is near its end and the login has refresh state, the token is renewed with the
	/// saved refresh token and the login is saved again, so a new device-code login is only needed when the refresh token is not valid.
	/// </summary>
	/// <exception cref="SavedLoginException">The token has ended and cannot be renewed.</exception>
	public static async Task<RemoteSavedLogin> EnsureFreshAsync(RemoteSavedLogin login, SavedLoginRouting routing, CancellationToken cancellationToken = default)
	{
		var now = (routing.Clock ?? TimeProvider.System).GetUtcNow();
		var expired = new SavedLoginException(
			$"Saved login \"{login.Name}\" has expired. Run \"agent-logbook auth login --name {login.Name} --url {login.ServiceUrl}\" to refresh it.");
		var expiresAt = DateTimeOffset.TryParse(login.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : DateTimeOffset.MinValue;

		if (login.EntraRefresh is null)
		{
			return expiresAt <= now ? throw expired : login;
		}

		if (expiresAt - RefreshMargin > now)
		{
			return login;
		}

		RefreshedEntraSession refreshed;
		try
		{
			refreshed = await routing.Entra.RefreshAsync(login.EntraRefresh, cancellationToken);
		}
		catch (Exception exception) when (exception is SavedLoginException or HttpRequestException or FormatException)
		{
			throw new SavedLoginException(expired.Message, exception);
		}

		var updated = login with { AccessToken = refreshed.AccessToken, ExpiresAt = refreshed.ExpiresAt, EntraRefresh = refreshed.EntraRefresh };
		await routing.Store.UpdateSecretsAsync(updated, cancellationToken);
		return updated;
	}
}
