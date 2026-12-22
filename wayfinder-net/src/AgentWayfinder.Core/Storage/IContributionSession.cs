using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Storage;

public interface IContributionSession : IAsyncDisposable, IDisposable
{
	ValueTask StageSourceAsync(string sourcePath, CancellationToken cancellationToken);

	ValueTask WriteContributionAsync(Contribution contribution, CancellationToken cancellationToken);

	ValueTask SealContributionsAsync(CancellationToken cancellationToken);

	ValueTask ReplaceContributionDependenciesAsync(
		IReadOnlyList<Contribution> contributions,
		CancellationToken cancellationToken);

	ValueTask WriteWorkspaceFactsAsync(Facts facts, CancellationToken cancellationToken);

	ValueTask<FactCounts> SealWorkspaceFactsAsync(CancellationToken cancellationToken);

	ValueTask<Snapshot> CommitAsync(CommitRequest request, CancellationToken cancellationToken);

	ValueTask RollbackAsync(CancellationToken cancellationToken);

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
