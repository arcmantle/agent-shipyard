using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction;

public interface IExtractionWorker : IDisposable
{
	Contribution Extract(SourceInput source);
}

public interface IResolverIndex
{
	ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
		ResolverTargetRequest request,
		CancellationToken cancellationToken);

	ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
		ResolverPackagePageRequest request,
		CancellationToken cancellationToken);
}

public interface IExtractor
{
	ExtractorMetadata Metadata { get; }

	Vocabulary Vocabulary { get; }

	IExtractionWorker CreateWorker();

	ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken);

	ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null);
}

public sealed class PageResolverIndex : IResolverIndex
{
	private readonly IResolverIndex _inner;
	private readonly Dictionary<ResolverTargetRequest, (ResolverTarget? Target, bool Found)> _targets = [];
	private readonly Dictionary<ResolverPackagePageRequest, IReadOnlyList<ResolverTarget>> _packages = [];

	public PageResolverIndex(IResolverIndex inner)
	{
		ArgumentNullException.ThrowIfNull(inner);
		_inner = inner;
	}

	public async ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
		ResolverTargetRequest request,
		CancellationToken cancellationToken)
	{
		if (_targets.TryGetValue(request, out var cached))
		{
			return cached;
		}
		var result = await _inner.TryGetResolverTargetAsync(request, cancellationToken).ConfigureAwait(false);
		_targets[request] = result;
		return result;
	}

	public async ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
		ResolverPackagePageRequest request,
		CancellationToken cancellationToken)
	{
		if (_packages.TryGetValue(request, out var cached))
		{
			return cached;
		}
		var result = await _inner.GetResolverPackagePageAsync(request, cancellationToken).ConfigureAwait(false);
		_packages[request] = result;
		return result;
	}
}
