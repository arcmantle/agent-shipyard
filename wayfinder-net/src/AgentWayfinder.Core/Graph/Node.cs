namespace AgentWayfinder.Core.Graph;

public readonly record struct Node(
	string Id,
	string Kind,
	string Label,
	string QualifiedName,
	FactEvidence Evidence);
