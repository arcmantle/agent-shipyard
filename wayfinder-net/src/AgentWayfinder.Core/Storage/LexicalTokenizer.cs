using System.Text;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Storage;

public static class LexicalTokenizer
{
	public static string BuildIdentifierTokens(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return string.Empty;
		}

		var builder = new StringBuilder(value.Length + 16);
		var prior = '\0';
		var wroteAny = false;
		var pendingSpace = false;

		for (var i = 0; i < value.Length; i++)
		{
			var ch = value[i];
			if (char.IsLetterOrDigit(ch))
			{
				if (pendingSpace && wroteAny)
				{
					builder.Append(' ');
					pendingSpace = false;
				}
				else if (wroteAny && char.IsUpper(ch) && (char.IsLower(prior) || char.IsDigit(prior)))
				{
					builder.Append(' ');
				}

				builder.Append(char.ToLowerInvariant(ch));
				wroteAny = true;
			}
			else if (wroteAny)
			{
				pendingSpace = true;
			}
			prior = ch;
		}

		return builder.ToString();
	}

	public static IReadOnlyList<string> ExtractTerms(string value)
	{
		var tokens = BuildIdentifierTokens(value);
		if (tokens.Length == 0)
		{
			return [];
		}
		return tokens.Split(' ', StringSplitOptions.RemoveEmptyEntries);
	}

	public static IReadOnlyList<string> GetMatchedFields(
		LexicalSearchRequest request,
		Node node,
		string identifierTokens)
	{
		ArgumentNullException.ThrowIfNull(request);

		var terms = new List<string>(ExtractTerms(request.Text));
		for (var i = 0; i < request.Phrases.Count; i++)
		{
			terms.AddRange(ExtractTerms(request.Phrases[i]));
		}
		for (var i = 0; i < request.TokenGroups.Count; i++)
		{
			terms.AddRange(ExtractTerms(string.Join(' ', request.TokenGroups[i])));
		}

		var matched = new List<string>(5);
		CheckField(matched, "label", BuildIdentifierTokens(node.Label), terms);
		CheckField(matched, "qualifiedName", BuildIdentifierTokens(node.QualifiedName), terms);
		CheckField(matched, "path", BuildIdentifierTokens(node.Evidence.Span.Path), terms);
		CheckField(matched, "kind", BuildIdentifierTokens(node.Kind), terms);
		CheckField(matched, "identifierTokens", identifierTokens, terms);
		return matched;
	}

	private static void CheckField(List<string> matched, string name, string fieldTokens, List<string> terms)
	{
		if (fieldTokens.Length == 0 || terms.Count == 0)
		{
			return;
		}
		var padded = " " + fieldTokens + " ";
		for (var i = 0; i < terms.Count; i++)
		{
			if (padded.Contains(" " + terms[i] + " ", StringComparison.Ordinal))
			{
				matched.Add(name);
				return;
			}
		}
	}
}
