using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Storage.Contracts;

public sealed class StorageContractOptions
{
	public bool DisableNodeFts { get; init; }

	public Func<DateTimeOffset>? Now { get; init; }

	public StoreMemoryLimits? MemoryLimits { get; init; }

	public long? MaxResolverProjectionCacheBytes { get; init; }

	public string? WorkspaceName { get; init; }
}
