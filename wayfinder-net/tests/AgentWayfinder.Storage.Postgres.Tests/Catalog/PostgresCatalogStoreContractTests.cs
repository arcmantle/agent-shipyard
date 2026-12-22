using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Tests.Infrastructure;
using AgentWayfinder.Tests.Storage.Contracts;

namespace AgentWayfinder.Storage.Postgres.Tests.Catalog;

[InheritsTests]
public sealed class PostgresCatalogStoreContractTests : CatalogStoreContractTests
{
	protected override ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null) =>
		PostgresContainerFixture.OpenIsolatedBundleAsync(options);
}
