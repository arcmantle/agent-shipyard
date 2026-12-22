namespace AgentWayfinder.Core.Graph;

public readonly record struct Facts(
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges)
{
	public static Facts Empty { get; } = new([], []);
}
