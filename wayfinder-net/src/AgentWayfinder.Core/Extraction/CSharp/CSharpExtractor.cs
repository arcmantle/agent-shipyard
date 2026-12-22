using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.CSharp;

public sealed class CSharpExtractor : IExtractor
{
	public ExtractorMetadata Metadata => CSharpKinds.Metadata;

	public Vocabulary Vocabulary => CSharpKinds.ExtractorVocabulary;

	public IExtractionWorker CreateWorker() => new CSharpExtractionWorker();

	public static Contribution Extract(SourceInput source)
	{
		using var worker = new CSharpExtractionWorker();
		return worker.Extract(source);
	}

	public ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken) =>
		CSharpResolver.ResolvePageAsync(contributions, projectId, index, fileView, cancellationToken);

	public ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null) =>
		CSharpResolver.ResolveWorkspace(contributions, fileView);
}
