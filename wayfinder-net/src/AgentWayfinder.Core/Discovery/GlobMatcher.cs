namespace AgentWayfinder.Core.Discovery;

internal static class GlobMatcher
{
	public static void ValidatePattern(string pattern)
	{
		ArgumentNullException.ThrowIfNull(pattern);

		var braceDepth = 0;
		var inClass = false;
		var classStart = -1;

		for (var i = 0; i < pattern.Length; i++)
		{
			var ch = pattern[i];
			if (ch == '\\')
			{
				if (i + 1 >= pattern.Length)
				{
					throw new FormatException($"invalid glob pattern \"{pattern}\": trailing escape");
				}
				i++;
				continue;
			}

			if (inClass)
			{
				if (ch == ']' && i > classStart + 1)
				{
					inClass = false;
				}
				continue;
			}

			switch (ch)
			{
				case '[':
					inClass = true;
					classStart = i;
					if (i + 1 < pattern.Length && (pattern[i + 1] is '!' or '^'))
					{
						classStart++;
						i++;
					}
					break;
				case '{':
					braceDepth++;
					break;
				case '}':
					if (braceDepth == 0)
					{
						throw new FormatException($"invalid glob pattern \"{pattern}\": unmatched '}}'");
					}
					braceDepth--;
					break;
			}
		}

		if (inClass)
		{
			throw new FormatException($"invalid glob pattern \"{pattern}\": unclosed character class");
		}
		if (braceDepth != 0)
		{
			throw new FormatException($"invalid glob pattern \"{pattern}\": unclosed brace group");
		}
	}

	public static bool IsMatch(string pattern, string path)
	{
		if (string.IsNullOrEmpty(pattern))
		{
			return string.IsNullOrEmpty(path);
		}

		var variants = ExpandBraces(pattern);
		var pathSegments = SplitSegments(path);
		for (var i = 0; i < variants.Count; i++)
		{
			var patternSegments = SplitSegments(variants[i]);
			if (MatchSegments(patternSegments, pathSegments))
			{
				return true;
			}
		}

		return false;
	}

	public static bool MatchSegment(ReadOnlySpan<char> pattern, ReadOnlySpan<char> value)
	{
		var p = 0;
		var v = 0;
		var starP = -1;
		var starV = -1;

		while (v < value.Length)
		{
			if (p < pattern.Length && pattern[p] == '*')
			{
				while (p < pattern.Length && pattern[p] == '*')
				{
					p++;
				}
				starP = p;
				starV = v;
				continue;
			}

			if (p < pattern.Length && TryMatchSingle(pattern, ref p, value[v]))
			{
				v++;
				continue;
			}

			if (starP >= 0)
			{
				starV++;
				v = starV;
				p = starP;
				continue;
			}

			return false;
		}

		while (p < pattern.Length && pattern[p] == '*')
		{
			p++;
		}

		return p == pattern.Length;
	}

	private static bool TryMatchSingle(ReadOnlySpan<char> pattern, ref int index, char value)
	{
		var ch = pattern[index];
		if (ch == '?')
		{
			index++;
			return true;
		}

		if (ch == '\\')
		{
			if (index + 1 >= pattern.Length)
			{
				return false;
			}
			if (pattern[index + 1] != value)
			{
				return false;
			}
			index += 2;
			return true;
		}

		if (ch == '[')
		{
			return TryMatchCharacterClass(pattern, ref index, value);
		}

		if (ch == value)
		{
			index++;
			return true;
		}

		return false;
	}

	private static bool TryMatchCharacterClass(ReadOnlySpan<char> pattern, ref int index, char value)
	{
		var i = index + 1;
		if (i >= pattern.Length)
		{
			return false;
		}

		var negated = false;
		if (pattern[i] is '!' or '^')
		{
			negated = true;
			i++;
		}

		var matched = false;
		var first = true;
		while (i < pattern.Length)
		{
			if (pattern[i] == ']' && !first)
			{
				index = i + 1;
				return negated ? !matched : matched;
			}
			first = false;

			var low = ReadClassChar(pattern, ref i);
			if (i + 1 < pattern.Length && pattern[i] == '-' && pattern[i + 1] != ']')
			{
				i++;
				var high = ReadClassChar(pattern, ref i);
				if (value >= low && value <= high)
				{
					matched = true;
				}
			}
			else if (value == low)
			{
				matched = true;
			}
		}

		return false;
	}

	private static char ReadClassChar(ReadOnlySpan<char> pattern, ref int index)
	{
		if (pattern[index] == '\\' && index + 1 < pattern.Length)
		{
			index += 2;
			return pattern[index - 1];
		}
		return pattern[index++];
	}

	private static bool MatchSegments(string[] patternSegments, string[] pathSegments)
	{
		var pLen = patternSegments.Length;
		var sLen = pathSegments.Length;
		var stride = sLen + 1;
		var visited = new bool[(pLen + 1) * stride];
		var stack = new Stack<(int Pi, int Si)>();
		stack.Push((0, 0));

		while (stack.Count > 0)
		{
			var (pi, si) = stack.Pop();
			if (pi == pLen && si == sLen)
			{
				return true;
			}
			if (pi == pLen)
			{
				continue;
			}

			var key = (pi * stride) + si;
			if (visited[key])
			{
				continue;
			}
			visited[key] = true;

			var segment = patternSegments[pi];
			if (string.Equals(segment, "**", StringComparison.Ordinal))
			{
				stack.Push((pi + 1, si));
				if (si < sLen)
				{
					stack.Push((pi, si + 1));
				}
				continue;
			}

			if (si < sLen && MatchSegment(segment, pathSegments[si]))
			{
				stack.Push((pi + 1, si + 1));
			}
		}

		return false;
	}

	private static string[] SplitSegments(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return [];
		}
		return value.Split('/');
	}

	private static List<string> ExpandBraces(string pattern)
	{
		var openIndex = FindTopLevelBrace(pattern, out var closeIndex);
		if (openIndex < 0 || closeIndex < 0)
		{
			return [pattern];
		}

		var prefix = pattern[..openIndex];
		var suffix = pattern[(closeIndex + 1)..];
		var body = pattern[(openIndex + 1)..closeIndex];
		var alternatives = SplitTopLevelAlternatives(body);
		var results = new List<string>(alternatives.Count);

		for (var i = 0; i < alternatives.Count; i++)
		{
			var combined = prefix + alternatives[i] + suffix;
			results.AddRange(ExpandBraces(combined));
		}

		return results;
	}

	private static int FindTopLevelBrace(string pattern, out int closeIndex)
	{
		closeIndex = -1;
		var inClass = false;
		var openIndex = -1;
		var depth = 0;

		for (var i = 0; i < pattern.Length; i++)
		{
			var ch = pattern[i];
			if (ch == '\\')
			{
				i++;
				continue;
			}
			if (inClass)
			{
				if (ch == ']')
				{
					inClass = false;
				}
				continue;
			}
			if (ch == '[')
			{
				inClass = true;
				continue;
			}
			if (ch == '{')
			{
				if (depth == 0)
				{
					openIndex = i;
				}
				depth++;
			}
			else if (ch == '}' && depth > 0)
			{
				depth--;
				if (depth == 0)
				{
					closeIndex = i;
					return openIndex;
				}
			}
		}

		return -1;
	}

	private static List<string> SplitTopLevelAlternatives(string body)
	{
		var parts = new List<string>();
		var depth = 0;
		var inClass = false;
		var start = 0;

		for (var i = 0; i < body.Length; i++)
		{
			var ch = body[i];
			if (ch == '\\')
			{
				i++;
				continue;
			}
			if (inClass)
			{
				if (ch == ']')
				{
					inClass = false;
				}
				continue;
			}
			if (ch == '[')
			{
				inClass = true;
			}
			else if (ch == '{')
			{
				depth++;
			}
			else if (ch == '}')
			{
				depth--;
			}
			else if (ch == ',' && depth == 0)
			{
				parts.Add(body[start..i]);
				start = i + 1;
			}
		}

		parts.Add(body[start..]);
		return parts;
	}
}
