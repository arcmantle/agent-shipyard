using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Tests.Infrastructure;
using AgentWayfinder.Tests.Storage.Contracts;

namespace AgentWayfinder.Storage.Postgres.Tests.Graph;

[InheritsTests]
public sealed class PostgresGraphStoreContractTests : GraphStoreContractTests
{
	protected override ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null) =>
		PostgresContainerFixture.OpenIsolatedBundleAsync(options);
}
