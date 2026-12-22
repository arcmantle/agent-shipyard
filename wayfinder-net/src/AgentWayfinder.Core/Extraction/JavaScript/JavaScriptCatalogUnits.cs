using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.JavaScript;

internal static class JavaScriptCatalogUnits
{
	private const int DefaultDeclarationSourceLimit = 4 * 1024;

	internal static IReadOnlyList<CatalogUnit> Build(SourceInput source, Facts facts)
	{
		if (source.OmitCatalogUnits)
		{
			return [];
		}

		var contents = source.Contents.Span;
		var nodes = facts.Nodes;
		List<int>? lineStarts = null;
		List<CatalogUnit>? units = null;

		for (var i = 0; i < nodes.Count; i++)
		{
			var node = nodes[i];
			if (!IsCatalogKind(node.Kind))
			{
				continue;
			}

			lineStarts ??= ComputeLineStarts(contents);
			if (!TryGetSpanOffsets(lineStarts, contents.Length, node.Evidence.Span, out var start, out var end))
			{
				continue;
			}

			var declaration = contents.Slice(start, end - start);
			var signature = ExtractSignature(declaration);
			if (signature.Length == 0)
			{
				continue;
			}

			units ??= new List<CatalogUnit>();
			units.Add(new CatalogUnit(
				NodeId: node.Id,
				Name: node.Label,
				Kind: node.Kind,
				Owner: GetCatalogUnitOwner(node),
				Signature: signature,
				DeclarationSource: ExtractBoundedDeclarationSource(declaration),
				Comments: ExtractLeadingComments(contents, start),
				IdentifierTokens: SplitIdentifierTokens(node.Label)));
		}

		return units is null ? [] : units;
	}

	private static bool IsCatalogKind(string kind) =>
		kind.EndsWith(":function", StringComparison.Ordinal) ||
		kind.EndsWith(":type", StringComparison.Ordinal) ||
		kind.EndsWith(":struct", StringComparison.Ordinal) ||
		kind.EndsWith(":class", StringComparison.Ordinal) ||
		kind.EndsWith(":interface", StringComparison.Ordinal) ||
		kind.EndsWith(":method", StringComparison.Ordinal) ||
		kind.EndsWith(":record", StringComparison.Ordinal) ||
		kind.EndsWith(":enum", StringComparison.Ordinal) ||
		kind.EndsWith(":delegate", StringComparison.Ordinal) ||
		kind.EndsWith(":constructor", StringComparison.Ordinal);

	private static List<int> ComputeLineStarts(ReadOnlySpan<byte> contents)
	{
		var lineStarts = new List<int> { 0 };
		for (var i = 0; i < contents.Length; i++)
		{
			if (contents[i] == (byte)'\n')
			{
				lineStarts.Add(i + 1);
			}
		}
		return lineStarts;
	}

	private static bool TryGetSpanOffsets(List<int> lineStarts, int contentLength, Span span, out int start, out int end)
	{
		start = 0;
		end = 0;
		if (span.StartLine < 1 || span.StartColumn < 1 || span.EndLine < span.StartLine || span.EndColumn < 1)
		{
			return false;
		}
		if (span.EndLine > lineStarts.Count || span.StartLine > lineStarts.Count)
		{
			return false;
		}

		start = lineStarts[span.StartLine - 1] + span.StartColumn - 1;
		end = lineStarts[span.EndLine - 1] + span.EndColumn - 1;
		return start >= 0 && end >= start && end <= contentLength;
	}

	private static string ExtractSignature(ReadOnlySpan<byte> declaration)
	{
		var bodyStart = declaration.IndexOf((byte)'{');
		if (bodyStart >= 0)
		{
			declaration = declaration[..bodyStart];
		}
		return Encoding.UTF8.GetString(declaration).Trim();
	}

	private static string ExtractBoundedDeclarationSource(ReadOnlySpan<byte> declaration)
	{
		if (declaration.Length > DefaultDeclarationSourceLimit)
		{
			declaration = declaration[..DefaultDeclarationSourceLimit];
		}
		return Encoding.UTF8.GetString(declaration);
	}

	private static List<string> ExtractLeadingComments(ReadOnlySpan<byte> contents, int declarationStart)
	{
		if (declarationStart <= 0)
		{
			return [];
		}

		var prefix = Encoding.UTF8.GetString(contents[..declarationStart]).TrimEnd();
		if (prefix.EndsWith("*/", StringComparison.Ordinal))
		{
			var blockStart = prefix.LastIndexOf("/*", StringComparison.Ordinal);
			if (blockStart >= 0)
			{
				return [NormalizeBlockComment(prefix.AsSpan(blockStart + 2, prefix.Length - blockStart - 4))];
			}
		}

		var lines = prefix.Split('\n');
		List<string>? comments = null;
		for (var i = lines.Length - 1; i >= 0; i--)
		{
			var line = lines[i].Trim();
			if (!line.StartsWith("//", StringComparison.Ordinal))
			{
				break;
			}
			comments ??= new List<string>();
			comments.Add(NormalizeWhitespace(line[2..].Trim()));
		}

		if (comments is null)
		{
			return [];
		}

		comments.Reverse();
		return comments;
	}

	private static string NormalizeBlockComment(ReadOnlySpan<char> comment)
	{
		var builder = new StringBuilder(comment.Length);
		var remaining = comment;
		var first = true;
		while (true)
		{
			var newline = remaining.IndexOf('\n');
			var rawLine = newline >= 0 ? remaining[..newline] : remaining;
			var trimmed = rawLine.Trim();
			if (trimmed.StartsWith('*'))
			{
				trimmed = trimmed[1..].Trim();
			}
			if (!first)
			{
				builder.Append(' ');
			}
			builder.Append(trimmed);
			first = false;
			if (newline < 0)
			{
				break;
			}
			remaining = remaining[(newline + 1)..];
		}

		return NormalizeWhitespace(builder.ToString());
	}

	private static string NormalizeWhitespace(string value)
	{
		if (value.Length == 0)
		{
			return string.Empty;
		}
		var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
		return string.Join(' ', parts);
	}

	private static List<string> SplitIdentifierTokens(string identifier)
	{
		if (string.IsNullOrEmpty(identifier))
		{
			return [];
		}

		var tokens = new List<string>();
		var runes = new List<Rune>(identifier.Length);
		foreach (var rune in identifier.EnumerateRunes())
		{
			runes.Add(rune);
		}

		var current = new StringBuilder();
		for (var i = 0; i < runes.Count; i++)
		{
			var rune = runes[i];
			if (!Rune.IsLetter(rune) && !Rune.IsDigit(rune))
			{
				FlushToken(tokens, current);
				continue;
			}
			if (current.Length > 0 &&
				Rune.IsUpper(rune) &&
				(Rune.IsLower(runes[i - 1]) || (i + 1 < runes.Count && Rune.IsLower(runes[i + 1]))))
			{
				FlushToken(tokens, current);
			}
			current.Append(rune);
		}
		FlushToken(tokens, current);
		return tokens;
	}

	private static void FlushToken(List<string> tokens, StringBuilder current)
	{
		if (current.Length == 0)
		{
			return;
		}
		tokens.Add(current.ToString().ToLower(CultureInfo.InvariantCulture));
		current.Clear();
	}

	private static string GetCatalogUnitOwner(Node node)
	{
		if (!node.Kind.EndsWith(":method", StringComparison.Ordinal) &&
			!node.Kind.EndsWith(":constructor", StringComparison.Ordinal))
		{
			return string.Empty;
		}

		var qualifiedName = node.QualifiedName;
		var separator = qualifiedName.LastIndexOf("::", StringComparison.Ordinal);
		if (separator >= 0)
		{
			qualifiedName = qualifiedName[(separator + 2)..];
		}

		var lastDot = qualifiedName.LastIndexOf('.');
		if (lastDot < 0)
		{
			return string.Empty;
		}

		var prevDot = qualifiedName.LastIndexOf('.', lastDot - 1);
		return prevDot < 0 ? qualifiedName[..lastDot] : qualifiedName[(prevDot + 1)..lastDot];
	}
}
