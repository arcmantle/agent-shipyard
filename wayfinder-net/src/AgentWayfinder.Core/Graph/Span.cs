namespace AgentWayfinder.Core.Graph;

public readonly record struct Span(
	string Path,
	int StartLine,
	int StartColumn,
	int EndLine,
	int EndColumn);
