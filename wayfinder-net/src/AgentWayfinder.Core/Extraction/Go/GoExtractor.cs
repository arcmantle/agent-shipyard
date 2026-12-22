using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.Go;

public sealed class GoExtractor : IExtractor
{
	public ExtractorMetadata Metadata => GoKinds.Metadata;

	public Vocabulary Vocabulary => GoKinds.ExtractorVocabulary;

	public IExtractionWorker CreateWorker() => new GoExtractionWorker();

	public static Contribution Extract(SourceInput source)
	{
		using var worker = new GoExtractionWorker();
		return worker.Extract(source);
	}

	public ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken) =>
		GoResolver.ResolvePageAsync(contributions, projectId, index, fileView, cancellationToken);

	public ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null) =>
		GoResolver.ResolveWorkspace(contributions, fileView);
}
