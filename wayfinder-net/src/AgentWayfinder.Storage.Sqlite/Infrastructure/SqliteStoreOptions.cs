using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

public sealed class SqliteStoreOptions
{
	public const long DefaultMaxDatabaseBytes = 4L << 30;
	public const long DefaultMaxResolverProjectionCacheBytes = StoreMemoryLimits.DefaultMaxResolverProjectionCacheBytes;
	public const int DefaultContributionBatchRows = StoreMemoryLimits.DefaultContributionBatchRows;
	public const int DefaultContributionBatchBytes = StoreMemoryLimits.DefaultContributionBatchBytes;
	public const int DefaultContributionBatchSources = StoreMemoryLimits.DefaultContributionBatchSources;
	public const int DefaultWorkspaceFactBatchRows = StoreMemoryLimits.DefaultWorkspaceFactBatchRows;
	public const int DefaultWorkspaceFactBatchBytes = StoreMemoryLimits.DefaultWorkspaceFactBatchBytes;
	public const int DefaultLexicalBatchRows = StoreMemoryLimits.DefaultLexicalBatchRows;
	public const int DefaultLexicalBatchBytes = StoreMemoryLimits.DefaultLexicalBatchBytes;

	public bool DisableNodeFts { get; init; }

	public long MaxDatabaseBytes { get; init; } = DefaultMaxDatabaseBytes;

	public long MaxResolverProjectionCacheBytes { get; init; } = DefaultMaxResolverProjectionCacheBytes;

	public Func<DateTimeOffset>? Now { get; init; }

	public StoreMemoryLimits? MemoryLimits { get; init; }

	internal StoreMemoryLimits EffectiveMemoryLimits =>
		MemoryLimits ?? StoreMemoryLimits.Default;
}
