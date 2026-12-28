using System.Collections.Concurrent;
using AgentLogbook.Api.Setup;
using Azure.Core;
using Azure.Identity;

namespace AgentLogbook.ProductionApi;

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
