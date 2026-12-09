using System.Text.Json.Nodes;

namespace AgentLogbook.Core.Search;

/// <summary>A parsed search expression. The shape and the JSON of <see cref="ToJson"/> are those of the TypeScript <c>SearchExpression</c>.</summary>
public abstract record SearchExpression
{
	/// <summary>The JSON of the expression, with the property names and values of the TypeScript release.</summary>
	public abstract JsonObject ToJson();
}

/// <summary>A single word. A fuzzy word also matches a document word within a typo distance; a strict word does not.</summary>
public sealed record SearchTerm(string Value, bool Fuzzy) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "term", ["value"] = Value, ["expansion"] = Fuzzy ? "fuzzy" : "strict" };
}

/// <summary>A quoted phrase of normalized words, separated by one space.</summary>
public sealed record SearchPhrase(string Value) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "phrase", ["value"] = Value, ["expansion"] = "strict" };
}

/// <summary>A word followed by <c>*</c>: it matches every document word that starts with it.</summary>
public sealed record SearchPrefix(string Value) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "prefix", ["value"] = Value, ["expansion"] = "strict" };
}

public sealed record SearchAnd(IReadOnlyList<SearchExpression> Operands) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "and", ["operands"] = new JsonArray(Operands.Select(operand => (JsonNode?)operand.ToJson()).ToArray()) };
}

public sealed record SearchOr(IReadOnlyList<SearchExpression> Operands) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "or", ["operands"] = new JsonArray(Operands.Select(operand => (JsonNode?)operand.ToJson()).ToArray()) };
}

public sealed record SearchNot(SearchExpression Operand) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "not", ["operand"] = Operand.ToJson() };
}

/// <summary>Two operands (a strict <see cref="SearchTerm"/> or a <see cref="SearchPhrase"/>) within <see cref="Distance"/> words of each other.</summary>
public sealed record SearchNear(SearchExpression Left, SearchExpression Right, int Distance) : SearchExpression
{
	public override JsonObject ToJson() => new() { ["type"] = "near", ["left"] = Left.ToJson(), ["right"] = Right.ToJson(), ["distance"] = Distance };
}

/// <summary>Where a search query is wrong, as UTF-16 offsets of the source.</summary>
public sealed record SearchQueryParseError(string Message, int Start, int End);

/// <summary>The result of <see cref="SearchQueryParser.Parse"/>: an expression, or the first error.</summary>
public sealed record SearchQueryParseResult(SearchExpression? Expression, SearchQueryParseError? Error)
{
	/// <summary>The JSON of the TypeScript result: <c>{ ok: true, query: { source, expression } }</c> or <c>{ ok: false, error }</c>.</summary>
	public JsonObject ToJson(string source) => Expression is not null
		? new JsonObject { ["ok"] = true, ["query"] = new JsonObject { ["source"] = source, ["expression"] = Expression.ToJson() } }
		: new JsonObject { ["ok"] = false, ["error"] = new JsonObject { ["message"] = Error!.Message, ["start"] = Error.Start, ["end"] = Error.End } };
}
