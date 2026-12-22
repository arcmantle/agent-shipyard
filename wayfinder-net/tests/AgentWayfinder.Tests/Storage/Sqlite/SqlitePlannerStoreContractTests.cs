using AgentWayfinder.Core.Storage;
using AgentWayfinder.Tests.Storage.Contracts;

namespace AgentWayfinder.Tests.Storage.Sqlite;

[InheritsTests]
public sealed class SqlitePlannerStoreContractTests : PlannerStoreContractTests
{
	protected override ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null) =>
		SqliteContractTestSupport.OpenStoreBundleAsync(options);
}
