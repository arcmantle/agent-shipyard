using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Storage;

public enum GraphQuerySearchKind
{
	Lexical,
	Vector,
}

public sealed record GraphQuerySearchClause(
	GraphQuerySearchKind Kind,
	string Text,
	string Alias);

public sealed record GraphQueryPropertyPredicate(
	string Alias,
	string Property,
	string Value);

public sealed record GraphQueryNodePattern(
	string Alias,
	string Label,
	IReadOnlyList<GraphQueryPropertyPredicate> Properties);

public sealed record GraphQueryRelationshipPattern(
	string Alias,
	string Type,
	int MinHops,
	int MaxHops,
	bool Incoming);

public sealed record GraphQueryMatchClause(
	IReadOnlyList<GraphQueryNodePattern> Nodes,
	IReadOnlyList<GraphQueryRelationshipPattern> Relationships);

public sealed record GraphQueryProjection(
	string Alias,
	string Property);

public sealed record GraphQueryOrderTerm(
	GraphQueryProjection Projection,
	bool Descending);

public sealed record GraphQuery(
	GraphQuerySearchClause? Search,
	GraphQueryMatchClause Match,
	IReadOnlyList<GraphQueryPropertyPredicate> Where,
	IReadOnlyList<GraphQueryProjection> Return,
	IReadOnlyList<GraphQueryOrderTerm> OrderBy,
	int Limit);

public readonly record struct GraphQueryLimits(
	int MaxDepth,
	int MaxNodes);

public sealed record GraphQuerySchema(
	IReadOnlyList<string> NodeKinds,
	IReadOnlyList<string> Relations);

public sealed class GraphQueryRequest
{
	public required GraphQuery Query { get; init; }

	public GraphQueryLimits Limits { get; init; } = new(1, 100);

	public IReadOnlyList<string> SeedNodeIds { get; init; } = [];

	public bool Diagnostics { get; init; }
}

public sealed record GraphQueryDiagnostics(
	string Sql,
	IReadOnlyList<string> Parameters);

public sealed record GraphQueryResult(
	IReadOnlyList<IReadOnlyList<string>> Rows,
	Facts Facts,
	bool Truncated,
	GraphQueryDiagnostics? Diagnostics = null);

public interface IGraphQueryExecutor
{
	ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(
		Snapshot snapshot,
		CancellationToken cancellationToken);

	ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(
		Snapshot snapshot,
		GraphQueryRequest request,
		CancellationToken cancellationToken);
}
