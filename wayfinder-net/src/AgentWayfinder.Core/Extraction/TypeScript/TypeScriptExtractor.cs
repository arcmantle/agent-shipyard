using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.TypeScript;

public sealed class TypeScriptExtractor : IExtractor
{
	public ExtractorMetadata Metadata => TypeScriptKinds.Metadata;

	public Vocabulary Vocabulary => TypeScriptKinds.ExtractorVocabulary;

	public IExtractionWorker CreateWorker() => new TypeScriptExtractionWorker();

	public static Contribution Extract(SourceInput source)
	{
		using var worker = new TypeScriptExtractionWorker();
		return worker.Extract(source);
	}

	public ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken) =>
		TypeScriptResolver.ResolvePageAsync(contributions, projectId, index, fileView, cancellationToken);

	public ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null) =>
		TypeScriptResolver.ResolveWorkspace(contributions, fileView);
}
