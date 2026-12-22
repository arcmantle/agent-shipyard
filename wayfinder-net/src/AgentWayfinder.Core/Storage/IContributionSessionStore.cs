using AgentWayfinder.Core.Extraction;

namespace AgentWayfinder.Core.Storage;

public interface IContributionSessionStore
{
	ValueTask<IContributionSession> BeginContributionSessionAsync(
		string workspace,
		CancellationToken cancellationToken);
}

public interface IGraphStore : IContributionSessionStore, IGraphQueryExecutor, IDisposable
{
	StoreMemoryLimits MemoryLimits { get; }

	bool NodeFtsEnabled { get; }

	bool SupportsVectorSearch { get; }

	ValueTask<Snapshot> OpenSnapshotAsync(OpenSnapshotRequest request, CancellationToken cancellationToken);

	ValueTask<Snapshot> PublishAsync(PublishRequest request, CancellationToken cancellationToken);

	ValueTask<Snapshot> RollbackAsync(RollbackRequest request, CancellationToken cancellationToken);

	ValueTask<PruneResult> PruneAsync(PruneRequest request, CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(
		Snapshot snapshot,
		AffectedSourcesRequest request,
		CancellationToken cancellationToken);

	ValueTask<FactCounts> GetFactCountsAsync(Snapshot snapshot, CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<NodeMatch>> LookupNodesAsync(
		Snapshot snapshot,
		NodeLookupRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(
		Snapshot snapshot,
		string identifier,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<LexicalMatch>> SearchNodesAsync(
		Snapshot snapshot,
		LexicalSearchRequest request,
		CancellationToken cancellationToken);

	ValueTask<TraversalResult> TraverseAsync(
		Snapshot snapshot,
		TraversalRequest request,
		CancellationToken cancellationToken);

	ValueTask<Explanation> ExplainAsync(
		Snapshot snapshot,
		ExplainRequest request,
		CancellationToken cancellationToken);

	ValueTask ExportAsync(
		Snapshot snapshot,
		ExportRequest request,
		IExportSink sink,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		CancellationToken cancellationToken);

	ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
		Snapshot snapshot,
		ResolverTargetRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
		Snapshot snapshot,
		ResolverPackagePageRequest request,
		CancellationToken cancellationToken);
}
