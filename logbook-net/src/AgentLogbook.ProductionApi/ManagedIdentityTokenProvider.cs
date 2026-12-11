using System.Collections.Concurrent;
using Azure.Core;
using Azure.Identity;

namespace AgentLogbook.ProductionApi;

/// <summary>The password of a database connection: an access token of a user-assigned managed identity.</summary>
internal interface IDatabaseTokenProvider
{
	/// <summary>A token for the identity with <paramref name="managedIdentityClientId"/>. The caller never stores it; each new physical connection asks again.</summary>
	ValueTask<string> GetTokenAsync(string managedIdentityClientId, CancellationToken cancellationToken);
}

/// <summary>
/// Gets the database token from the managed identity endpoint of the host. It uses <see cref="ManagedIdentityCredential"/> only: no saved
/// login, no developer credential chain, no stored password. The credential caches and renews its tokens.
/// </summary>
internal sealed class ManagedIdentityTokenProvider : IDatabaseTokenProvider
{
	/// <summary>The scope of Azure Database for PostgreSQL.</summary>
	public const string Scope = "https://ossrdbms-aad.database.windows.net/.default";

	private readonly ConcurrentDictionary<string, ManagedIdentityCredential> credentials = new(StringComparer.OrdinalIgnoreCase);

	public async ValueTask<string> GetTokenAsync(string managedIdentityClientId, CancellationToken cancellationToken)
	{
		var credential = credentials.GetOrAdd(
			managedIdentityClientId,
			static clientId => new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId)));
		return (await credential.GetTokenAsync(new TokenRequestContext([Scope]), cancellationToken)).Token;
	}
}
