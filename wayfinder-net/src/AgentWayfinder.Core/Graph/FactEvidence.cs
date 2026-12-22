namespace AgentWayfinder.Core.Graph;

public readonly record struct FactEvidence(
	Span Span,
	string FileHash,
	string Extractor,
	string Provenance,
	string Confidence);
