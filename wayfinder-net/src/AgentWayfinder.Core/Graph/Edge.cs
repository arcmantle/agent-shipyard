namespace AgentWayfinder.Core.Graph;

public readonly record struct Edge(
	string SourceId,
	string TargetId,
	string Relation,
	FactEvidence Evidence);
