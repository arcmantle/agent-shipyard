using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.JavaScript;

public sealed class JavaScriptExtractor : IExtractor
{
	public ExtractorMetadata Metadata => JavaScriptKinds.Metadata;

	public Vocabulary Vocabulary => JavaScriptKinds.ExtractorVocabulary;

	public IExtractionWorker CreateWorker() => new JavaScriptExtractionWorker();

	public static Contribution Extract(SourceInput source)
	{
		using var worker = new JavaScriptExtractionWorker();
		return worker.Extract(source);
	}

	public ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken) =>
		JavaScriptResolver.ResolvePageAsync(contributions, projectId, index, fileView, cancellationToken);

	public ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null) =>
		JavaScriptResolver.ResolveWorkspace(contributions, fileView);
}
