using System.Globalization;
using AgentLogbook.Core.Entities;

namespace AgentLogbook.Core.Search;

/// <summary>
/// The search grammar: words (fuzzy), <c>"phrases"</c>, <c>word*</c> prefixes, <c>AND</c>, <c>OR</c>, <c>NOT</c> or a leading <c>-</c>,
/// parentheses, and <c>a NEAR/n b</c>. Words next to each other mean AND. A query that is only filler words has those words removed.
/// This is the TypeScript <c>parseSearchQuery</c>, rule for rule, with the same error messages and offsets.
/// </summary>
public static class SearchQueryParser
{
	private const string NearDistanceMessage = "NEAR distance must be an integer from 1 through 100.";

	private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal)
	{
		"a", "an", "are", "as", "at", "be", "by", "do", "for", "from", "how", "i", "in", "is", "it", "of", "on", "the", "to", "was", "what", "when", "where", "which", "who", "with",
	};

	private enum TokenType
	{
		Word,
		Phrase,
		And,
		Or,
		Not,
		Near,
		Minus,
		OpenParenthesis,
		CloseParenthesis,
		Prefix,
		Slash,
	}

	private sealed record Token(TokenType Type, string? Value, int Start, int End);

	/// <summary>Carries the first error out of the recursive descent.</summary>
	private sealed class ParseFailure(SearchQueryParseError error) : Exception(error.Message)
	{
		public SearchQueryParseError Error { get; } = error;
	}

	public static SearchQueryParseResult Parse(string source)
	{
		ArgumentNullException.ThrowIfNull(source);
		try
		{
			var tokens = Tokenize(source);
			if (tokens.All(token => token.Type == TokenType.Word))
			{
				tokens = tokens.Where(token => !FillerWords.Contains(token.Value!)).ToList();
			}

			if (tokens.Count == 0)
			{
				throw Fail("Enter a search term.", 0, source.Length);
			}

			var state = new ParserState(tokens, source.Length);
			var expression = ParseOr(state);
			if (state.Current is { } remaining)
			{
				throw Fail("Unexpected search syntax.", remaining.Start, remaining.End);
			}

			return new SearchQueryParseResult(expression, null);
		}
		catch (ParseFailure failure)
		{
			return new SearchQueryParseResult(null, failure.Error);
		}
	}

	private sealed class ParserState(List<Token> tokens, int sourceLength)
	{
		public int SourceLength { get; } = sourceLength;

		public int Index { get; set; }

		public Token? Current => Index < tokens.Count ? tokens[Index] : null;

		public bool Consume(TokenType type)
		{
			if (Current?.Type != type)
			{
				return false;
			}

			Index++;
			return true;
		}
	}

	private static ParseFailure Fail(string message, int start, int end) => new(new SearchQueryParseError(message, start, end));

	private static SearchExpression ParseOr(ParserState state)
	{
		var operands = new List<SearchExpression> { ParseAnd(state) };
		while (state.Consume(TokenType.Or))
		{
			operands.Add(ParseAnd(state));
		}

		return operands.Count == 1 ? operands[0] : new SearchOr(operands);
	}

	private static SearchExpression ParseAnd(ParserState state)
	{
		var operands = new List<SearchExpression> { ParseUnary(state) };
		while (true)
		{
			if (state.Consume(TokenType.And))
			{
				operands.Add(ParseUnary(state));
				continue;
			}

			if (!CanStartUnary(state.Current))
			{
				break;
			}

			operands.Add(ParseUnary(state));
		}

		return operands.Count == 1 ? operands[0] : new SearchAnd(operands);
	}

	private static SearchExpression ParseUnary(ParserState state)
	{
		if (state.Consume(TokenType.Not) || state.Consume(TokenType.Minus))
		{
			return new SearchNot(MakeStrict(ParseUnary(state)));
		}

		return ParseNear(state);
	}

	private static SearchExpression ParseNear(ParserState state)
	{
		var left = ParsePrimary(state);
		var nearToken = state.Current;
		if (nearToken?.Type != TokenType.Near)
		{
			return left;
		}

		state.Index++;
		var leftOperand = AsNearOperand(left) ?? throw Fail("NEAR requires a term or quoted phrase on the left.", nearToken.Start, nearToken.End);
		var distance = 10;
		if (state.Consume(TokenType.Slash))
		{
			var distanceToken = state.Current ?? throw Fail(NearDistanceMessage, state.SourceLength, state.SourceLength);
			if (distanceToken.Type != TokenType.Word || !IsAsciiDigits(distanceToken.Value!))
			{
				throw Fail(NearDistanceMessage, distanceToken.Start, distanceToken.End);
			}

			// A run of digits that is longer than an int is larger than 100 too.
			distance = distanceToken.Value!.TrimStart('0').Length > 9 ? int.MaxValue : int.Parse(distanceToken.Value, CultureInfo.InvariantCulture);
			if (distance is < 1 or > 100)
			{
				throw Fail(NearDistanceMessage, distanceToken.Start, distanceToken.End);
			}

			state.Index++;
		}

		var right = ParsePrimary(state);
		var rightOperand = AsNearOperand(right) ?? throw Fail("NEAR requires a term or quoted phrase on the right.", nearToken.Start, nearToken.End);
		return new SearchNear(leftOperand, rightOperand, distance);
	}

	private static SearchExpression ParsePrimary(ParserState state)
	{
		var token = state.Current ?? throw Fail("Expected a search term.", state.SourceLength, state.SourceLength);
		if (token.Type == TokenType.Word)
		{
			state.Index++;
			return state.Consume(TokenType.Prefix) ? new SearchPrefix(token.Value!) : new SearchTerm(token.Value!, Fuzzy: true);
		}

		if (token.Type == TokenType.Phrase)
		{
			state.Index++;
			return new SearchPhrase(token.Value!);
		}

		if (state.Consume(TokenType.OpenParenthesis))
		{
			var expression = ParseOr(state);
			if (!state.Consume(TokenType.CloseParenthesis))
			{
				throw Fail("Expected a closing parenthesis.", token.Start, token.End);
			}

			return expression;
		}

		throw Fail("Expected a search term.", token.Start, token.End);
	}

	/// <summary>A negated expression and a NEAR operand never match by typo.</summary>
	private static SearchExpression MakeStrict(SearchExpression expression) => expression switch
	{
		SearchTerm term => term with { Fuzzy = false },
		SearchAnd and => new SearchAnd(and.Operands.Select(MakeStrict).ToList()),
		SearchOr or => new SearchOr(or.Operands.Select(MakeStrict).ToList()),
		SearchNot not => new SearchNot(MakeStrict(not.Operand)),
		_ => expression,
	};

	private static SearchExpression? AsNearOperand(SearchExpression expression) => expression switch
	{
		SearchPhrase => expression,
		SearchTerm term => term with { Fuzzy = false },
		_ => null,
	};

	private static bool CanStartUnary(Token? token) =>
		token?.Type is TokenType.Word or TokenType.Phrase or TokenType.OpenParenthesis or TokenType.Not or TokenType.Minus;

	private static bool IsAsciiDigits(string value) => value.Length > 0 && value.All(character => character is >= '0' and <= '9');

	private static List<Token> Tokenize(string source)
	{
		var tokens = new List<Token>();
		var index = 0;
		while (index < source.Length)
		{
			var character = source[index];
			if (JavaScriptWhiteSpace.IsWhiteSpace(character))
			{
				index++;
				continue;
			}

			if (character == '"')
			{
				var end = source.IndexOf('"', index + 1);
				if (end == -1)
				{
					throw Fail("Expected a closing quote.", index, source.Length);
				}

				var value = string.Join(' ', SearchText.Words(SearchText.Fold(source[(index + 1)..end])));
				if (value.Length == 0)
				{
					throw Fail("A phrase must contain text.", index, end + 1);
				}

				tokens.Add(new Token(TokenType.Phrase, value, index, end + 1));
				index = end + 1;
				continue;
			}

			var punctuation = character switch
			{
				'(' => TokenType.OpenParenthesis,
				')' => TokenType.CloseParenthesis,
				'*' => TokenType.Prefix,
				'/' => TokenType.Slash,
				'-' when IsNegationPrefix(source, index) => TokenType.Minus,
				_ => (TokenType?)null,
			};
			if (punctuation is { } type)
			{
				tokens.Add(new Token(type, null, index, index + 1));
				index++;
				continue;
			}

			if (IsWordCharacter(character))
			{
				var start = index;
				while (index < source.Length && IsWordCharacter(source[index]))
				{
					index++;
				}

				var value = NormalizeTerm(source[start..index]);
				if (value.Length > 0)
				{
					tokens.Add(new Token(ClassifyWord(value), value, start, index));
				}

				continue;
			}

			index++;
		}

		return tokens;
	}

	/// <summary>A UTF-16 unit that is a letter, a digit, an underscore or a hyphen. A surrogate is none of them, so a letter outside the basic plane is skipped, as the TypeScript tokenizer skips it.</summary>
	private static bool IsWordCharacter(char character) => character is '_' or '-' || char.IsLetter(character) || char.IsNumber(character);

	private static string NormalizeTerm(string value) => SearchText.Fold(value).Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);

	private static TokenType ClassifyWord(string value) => value switch
	{
		"and" => TokenType.And,
		"or" => TokenType.Or,
		"not" => TokenType.Not,
		"near" => TokenType.Near,
		_ => TokenType.Word,
	};

	private static bool IsNegationPrefix(string source, int index) => index == 0 || JavaScriptWhiteSpace.IsWhiteSpace(source[index - 1]) || source[index - 1] == '(';
}
