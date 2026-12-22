namespace AgentWayfinder.Core.Storage.Sqlite;

public sealed class SqliteStoreOptions
{
	public const long DefaultMaxDatabaseBytes = 4L << 30;
	public const long DefaultMaxResolverProjectionCacheBytes = 64L << 20;
	public const int DefaultContributionBatchRows = 5_000;
	public const int DefaultContributionBatchBytes = 4 << 20;
	public const int DefaultContributionBatchSources = 64;
	public const int DefaultWorkspaceFactBatchRows = 500;
	public const int DefaultWorkspaceFactBatchBytes = 4 << 20;
	public const int DefaultLexicalBatchRows = 500;
	public const int DefaultLexicalBatchBytes = 4 << 20;

	public bool DisableNodeFts { get; init; }

	public long MaxDatabaseBytes { get; init; } = DefaultMaxDatabaseBytes;

	public long MaxResolverProjectionCacheBytes { get; init; } = DefaultMaxResolverProjectionCacheBytes;

	public Func<DateTimeOffset>? Now { get; init; }

	public StoreMemoryLimits? MemoryLimits { get; init; }

	internal StoreMemoryLimits EffectiveMemoryLimits =>
		MemoryLimits ?? new StoreMemoryLimits(
			DefaultContributionBatchRows,
			DefaultContributionBatchBytes,
			DefaultContributionBatchSources,
			DefaultWorkspaceFactBatchRows,
			DefaultWorkspaceFactBatchBytes,
			DefaultLexicalBatchRows,
			DefaultLexicalBatchBytes);
}
