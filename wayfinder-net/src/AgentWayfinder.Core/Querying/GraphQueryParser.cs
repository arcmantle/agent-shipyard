using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Querying;

public static class GraphQueryParser
{
	public static GraphQuery Parse(string source)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(source);

		var tokens = Tokenize(source);
		var position = 0;

		GraphQuerySearchClause? search = null;
		if (IsKeyword(tokens, position, "SEARCH"))
		{
			position++;
			var kindToken = ExpectIdentifier(tokens, ref position, "search kind");
			var kind = kindToken.ToUpperInvariant() switch
			{
				"LEXICAL" => GraphQuerySearchKind.Lexical,
				"VECTOR" => GraphQuerySearchKind.Vector,
				_ => throw new FormatException($"unsupported search kind \"{kindToken}\""),
			};
			var text = ExpectString(tokens, ref position, "search text");
			ExpectKeyword(tokens, ref position, "AS");
			var alias = ExpectIdentifier(tokens, ref position, "search alias");
			search = new GraphQuerySearchClause(kind, text, alias);
		}

		var matchNodes = new List<GraphQueryNodePattern>();
		var matchRelationships = new List<GraphQueryRelationshipPattern>();
		if (search is null || IsKeyword(tokens, position, "MATCH"))
		{
			ExpectKeyword(tokens, ref position, "MATCH");
			matchNodes.Add(ParseNodePattern(tokens, ref position));
			while (position < tokens.Count && (tokens[position].Kind is TokenKind.Dash or TokenKind.LeftArrow))
			{
				matchRelationships.Add(ParseRelationshipPattern(tokens, ref position));
				matchNodes.Add(ParseNodePattern(tokens, ref position));
			}
		}

		var where = new List<GraphQueryPropertyPredicate>();
		if (IsKeyword(tokens, position, "WHERE"))
		{
			position++;
			while (true)
			{
				where.Add(ParsePropertyPredicate(tokens, ref position));
				if (!IsKeyword(tokens, position, "AND"))
				{
					break;
				}
				position++;
			}
		}

		ExpectKeyword(tokens, ref position, "RETURN");
		var projections = new List<GraphQueryProjection>();
		while (true)
		{
			projections.Add(ParseProjection(tokens, ref position));
			if (position < tokens.Count && tokens[position].Kind == TokenKind.Comma)
			{
				position++;
				continue;
			}
			break;
		}

		var orderBy = new List<GraphQueryOrderTerm>();
		if (IsKeyword(tokens, position, "ORDER"))
		{
			position++;
			ExpectKeyword(tokens, ref position, "BY");
			while (true)
			{
				var projection = ParseProjection(tokens, ref position);
				var descending = false;
				if (IsKeyword(tokens, position, "DESC"))
				{
					descending = true;
					position++;
				}
				else if (IsKeyword(tokens, position, "ASC"))
				{
					position++;
				}
				orderBy.Add(new GraphQueryOrderTerm(projection, descending));
				if (position < tokens.Count && tokens[position].Kind == TokenKind.Comma)
				{
					position++;
					continue;
				}
				break;
			}
		}

		var limit = 100;
		if (IsKeyword(tokens, position, "LIMIT"))
		{
			position++;
			var limitToken = ExpectNumber(tokens, ref position, "limit");
			limit = int.Parse(limitToken, CultureInfo.InvariantCulture);
		}

		if (position != tokens.Count)
		{
			throw new FormatException($"unexpected token \"{tokens[position].Text}\" in graph query");
		}

		return new GraphQuery(
			search,
			new GraphQueryMatchClause(matchNodes, matchRelationships),
			where,
			projections,
			orderBy,
			limit);
	}

	private static GraphQueryNodePattern ParseNodePattern(List<Token> tokens, ref int position)
	{
		Expect(tokens, ref position, TokenKind.LParen, "(");
		var alias = string.Empty;
		if (position < tokens.Count && tokens[position].Kind == TokenKind.Identifier)
		{
			alias = tokens[position++].Text;
		}
		var label = string.Empty;
		if (position < tokens.Count && tokens[position].Kind == TokenKind.Colon)
		{
			position++;
			label = ExpectIdentifier(tokens, ref position, "node label");
			if (position < tokens.Count && tokens[position].Kind == TokenKind.Colon)
			{
				position++;
				label += ":" + ExpectIdentifier(tokens, ref position, "qualified node label");
			}
		}

		var properties = new List<GraphQueryPropertyPredicate>();
		if (position < tokens.Count && tokens[position].Kind == TokenKind.LBrace)
		{
			position++;
			while (position < tokens.Count && tokens[position].Kind != TokenKind.RBrace)
			{
				var property = ExpectIdentifier(tokens, ref position, "property name");
				Expect(tokens, ref position, TokenKind.Colon, ":");
				var value = ExpectScalar(tokens, ref position);
				properties.Add(new GraphQueryPropertyPredicate(alias, property, value));
				if (position < tokens.Count && tokens[position].Kind == TokenKind.Comma)
				{
					position++;
					continue;
				}
				break;
			}
			Expect(tokens, ref position, TokenKind.RBrace, "}");
		}

		Expect(tokens, ref position, TokenKind.RParen, ")");
		return new GraphQueryNodePattern(alias, label, properties);
	}

	private static GraphQueryRelationshipPattern ParseRelationshipPattern(List<Token> tokens, ref int position)
	{
		var incoming = false;
		if (tokens[position].Kind == TokenKind.LeftArrow)
		{
			incoming = true;
			position++;
		}
		else
		{
			Expect(tokens, ref position, TokenKind.Dash, "-");
		}

		Expect(tokens, ref position, TokenKind.LBracket, "[");
		var alias = string.Empty;
		var type = string.Empty;
		var minHops = 1;
		var maxHops = 1;

		if (position < tokens.Count && tokens[position].Kind == TokenKind.Identifier)
		{
			alias = tokens[position++].Text;
		}
		if (position < tokens.Count && tokens[position].Kind == TokenKind.Colon)
		{
			position++;
			type = ExpectIdentifier(tokens, ref position, "relationship type");
			if (position < tokens.Count && tokens[position].Kind == TokenKind.Colon)
			{
				position++;
				type += ":" + ExpectIdentifier(tokens, ref position, "qualified relationship type");
			}
		}
		if (position < tokens.Count && tokens[position].Kind == TokenKind.Star)
		{
			position++;
			minHops = 1;
			maxHops = 3;
			if (position < tokens.Count && tokens[position].Kind == TokenKind.DotDot)
			{
				throw new FormatException("expected minimum hops before '..'");
			}
			if (position < tokens.Count && tokens[position].Kind == TokenKind.Number)
			{
				minHops = int.Parse(tokens[position++].Text, CultureInfo.InvariantCulture);
				maxHops = minHops;
				if (position < tokens.Count && tokens[position].Kind == TokenKind.DotDot)
				{
					position++;
					maxHops = int.Parse(ExpectNumber(tokens, ref position, "max hops"), CultureInfo.InvariantCulture);
				}
			}
		}
		Expect(tokens, ref position, TokenKind.RBracket, "]");

		if (incoming)
		{
			Expect(tokens, ref position, TokenKind.Dash, "-");
		}
		else
		{
			Expect(tokens, ref position, TokenKind.RightArrow, "->");
		}

		return new GraphQueryRelationshipPattern(alias, type, minHops, maxHops, incoming);
	}

	private static GraphQueryPropertyPredicate ParsePropertyPredicate(List<Token> tokens, ref int position)
	{
		var projection = ParseProjection(tokens, ref position);
		Expect(tokens, ref position, TokenKind.Equals, "=");
		var value = ExpectScalar(tokens, ref position);
		return new GraphQueryPropertyPredicate(projection.Alias, projection.Property, value);
	}

	private static GraphQueryProjection ParseProjection(List<Token> tokens, ref int position)
	{
		var alias = ExpectIdentifier(tokens, ref position, "projection alias");
		var property = string.Empty;
		if (position < tokens.Count && tokens[position].Kind == TokenKind.Dot)
		{
			position++;
			property = ExpectIdentifier(tokens, ref position, "projection property");
		}
		return new GraphQueryProjection(alias, property);
	}

	private static bool IsKeyword(List<Token> tokens, int position, string keyword) =>
		position < tokens.Count &&
		tokens[position].Kind == TokenKind.Identifier &&
		string.Equals(tokens[position].Text, keyword, StringComparison.OrdinalIgnoreCase);

	private static void ExpectKeyword(List<Token> tokens, ref int position, string keyword)
	{
		if (!IsKeyword(tokens, position, keyword))
		{
			var found = position < tokens.Count ? tokens[position].Text : "<eof>";
			throw new FormatException($"expected keyword {keyword}, found \"{found}\"");
		}
		position++;
	}

	private static void Expect(List<Token> tokens, ref int position, TokenKind kind, string description)
	{
		if (position >= tokens.Count || tokens[position].Kind != kind)
		{
			var found = position < tokens.Count ? tokens[position].Text : "<eof>";
			throw new FormatException($"expected {description}, found \"{found}\"");
		}
		position++;
	}

	private static string ExpectIdentifier(List<Token> tokens, ref int position, string description)
	{
		if (position >= tokens.Count || tokens[position].Kind != TokenKind.Identifier)
		{
			var found = position < tokens.Count ? tokens[position].Text : "<eof>";
			throw new FormatException($"expected {description}, found \"{found}\"");
		}
		return tokens[position++].Text;
	}

	private static string ExpectString(List<Token> tokens, ref int position, string description)
	{
		if (position >= tokens.Count || tokens[position].Kind != TokenKind.String)
		{
			var found = position < tokens.Count ? tokens[position].Text : "<eof>";
			throw new FormatException($"expected {description}, found \"{found}\"");
		}
		return tokens[position++].Text;
	}

	private static string ExpectNumber(List<Token> tokens, ref int position, string description)
	{
		if (position >= tokens.Count || tokens[position].Kind != TokenKind.Number)
		{
			var found = position < tokens.Count ? tokens[position].Text : "<eof>";
			throw new FormatException($"expected {description}, found \"{found}\"");
		}
		return tokens[position++].Text;
	}

	private static string ExpectScalar(List<Token> tokens, ref int position)
	{
		if (position >= tokens.Count)
		{
			throw new FormatException("expected scalar value, found <eof>");
		}
		var token = tokens[position];
		if (token.Kind is TokenKind.String or TokenKind.Number or TokenKind.Identifier)
		{
			position++;
			return token.Text;
		}
		throw new FormatException($"expected scalar value, found \"{token.Text}\"");
	}

	private static List<Token> Tokenize(string source)
	{
		var tokens = new List<Token>();
		var i = 0;
		while (i < source.Length)
		{
			var ch = source[i];
			if (char.IsWhiteSpace(ch))
			{
				i++;
				continue;
			}
			switch (ch)
			{
				case '(':
					tokens.Add(new Token(TokenKind.LParen, "("));
					i++;
					continue;
				case ')':
					tokens.Add(new Token(TokenKind.RParen, ")"));
					i++;
					continue;
				case '{':
					tokens.Add(new Token(TokenKind.LBrace, "{"));
					i++;
					continue;
				case '}':
					tokens.Add(new Token(TokenKind.RBrace, "}"));
					i++;
					continue;
				case '[':
					tokens.Add(new Token(TokenKind.LBracket, "["));
					i++;
					continue;
				case ']':
					tokens.Add(new Token(TokenKind.RBracket, "]"));
					i++;
					continue;
				case ':':
					tokens.Add(new Token(TokenKind.Colon, ":"));
					i++;
					continue;
				case ',':
					tokens.Add(new Token(TokenKind.Comma, ","));
					i++;
					continue;
				case '=':
					tokens.Add(new Token(TokenKind.Equals, "="));
					i++;
					continue;
				case '*':
					tokens.Add(new Token(TokenKind.Star, "*"));
					i++;
					continue;
				case '.':
					if (i + 1 < source.Length && source[i + 1] == '.')
					{
						tokens.Add(new Token(TokenKind.DotDot, ".."));
						i += 2;
					}
					else
					{
						tokens.Add(new Token(TokenKind.Dot, "."));
						i++;
					}
					continue;
				case '<':
					if (i + 1 < source.Length && source[i + 1] == '-')
					{
						tokens.Add(new Token(TokenKind.LeftArrow, "<-"));
						i += 2;
						continue;
					}
					throw new FormatException("unexpected '<' in graph query");
				case '-':
					if (i + 1 < source.Length && source[i + 1] == '>')
					{
						tokens.Add(new Token(TokenKind.RightArrow, "->"));
						i += 2;
					}
					else
					{
						tokens.Add(new Token(TokenKind.Dash, "-"));
						i++;
					}
					continue;
				case '"':
				case '\'':
					tokens.Add(new Token(TokenKind.String, ReadQuotedString(source, ref i, ch)));
					continue;
				case '`':
					tokens.Add(new Token(TokenKind.Identifier, ReadBacktickIdentifier(source, ref i)));
					continue;
			}

			if (char.IsDigit(ch))
			{
				var start = i;
				while (i < source.Length && char.IsDigit(source[i]))
				{
					i++;
				}
				tokens.Add(new Token(TokenKind.Number, source[start..i]));
				continue;
			}

			if (char.IsLetter(ch) || ch == '_')
			{
				var start = i;
				while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] is '_' or '-'))
				{
					i++;
				}
				tokens.Add(new Token(TokenKind.Identifier, source[start..i]));
				continue;
			}

			throw new FormatException($"unexpected character '{ch}' in graph query");
		}
		return tokens;
	}

	private static string ReadQuotedString(string source, ref int index, char quote)
	{
		index++;
		var builder = new StringBuilder();
		while (index < source.Length)
		{
			var ch = source[index++];
			if (ch == '\\' && index < source.Length)
			{
				var escaped = source[index++];
				builder.Append(escaped switch
				{
					'n' => '\n',
					'r' => '\r',
					't' => '\t',
					'\\' => '\\',
					'"' => '"',
					'\'' => '\'',
					_ => escaped,
				});
				continue;
			}
			if (ch == quote)
			{
				return builder.ToString();
			}
			builder.Append(ch);
		}
		throw new FormatException("unterminated string literal in graph query");
	}

	private static string ReadBacktickIdentifier(string source, ref int index)
	{
		index++;
		var builder = new StringBuilder();
		while (index < source.Length)
		{
			var ch = source[index++];
			if (ch == '`')
			{
				if (index < source.Length && source[index] == '`')
				{
					builder.Append('`');
					index++;
					continue;
				}
				if (builder.Length == 0)
				{
					throw new FormatException("empty backtick identifier in graph query");
				}
				return builder.ToString();
			}
			builder.Append(ch);
		}
		throw new FormatException("unterminated backtick identifier in graph query");
	}

	private enum TokenKind
	{
		Identifier,
		String,
		Number,
		LParen,
		RParen,
		LBrace,
		RBrace,
		LBracket,
		RBracket,
		Colon,
		Comma,
		Dot,
		DotDot,
		Equals,
		Dash,
		LeftArrow,
		RightArrow,
		Star,
	}

	private readonly record struct Token(TokenKind Kind, string Text);
}

public static class GraphQueryOperations
{
	public static ValueTask<PathResult> FindPathAsync(
		IGraphStore store,
		Snapshot snapshot,
		PathRequest request,
		CancellationToken cancellationToken) =>
		GraphPathFinder.FindPathAsync(store, snapshot, request, cancellationToken);

	public static async ValueTask<Explanation> ExplainTermAsync(
		IGraphStore store,
		Snapshot snapshot,
		string identifier,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentException.ThrowIfNullOrEmpty(identifier);

		var exact = await store.LookupExactNodesAsync(snapshot, identifier, cancellationToken).ConfigureAwait(false);
		var matches = exact.Count > 0
			? exact
			: await store.LookupNodesAsync(
				snapshot,
				new NodeLookupRequest { Text = identifier, Limit = 25 },
				cancellationToken).ConfigureAwait(false);
		if (matches.Count == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"no node matches \"{identifier}\"");
		}
		return await store.ExplainAsync(snapshot, new ExplainRequest(matches[0].Node.Id), cancellationToken).ConfigureAwait(false);
	}
}
