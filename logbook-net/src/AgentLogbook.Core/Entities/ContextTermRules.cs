using System.Text;
using AgentLogbook.Core.Json;

namespace AgentLogbook.Core.Entities;

/// <summary>The rules for the words that a glossary term says to avoid.</summary>
public static class ContextTermRules
{
	/// <summary>Trims each word, drops empty words, the term itself and repeats (ignoring case), and keeps the first spelling and the order.</summary>
	public static IReadOnlyList<string> NormalizeAvoid(IReadOnlyList<string>? avoid, string term)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var normalized = new List<string>();
		foreach (var candidate in avoid ?? [])
		{
			var cleaned = JavaScriptWhiteSpace.Trim(candidate);
#pragma warning disable CA1862 // The TypeScript code compares the lower-case forms, not the upper-case forms.
			if (cleaned.Length == 0 || cleaned.ToLowerInvariant() == term.ToLowerInvariant())
#pragma warning restore CA1862
			{
				continue;
			}

			if (seen.Add(cleaned.ToLowerInvariant()))
			{
				normalized.Add(cleaned);
			}
		}

		return normalized;
	}

	/// <summary>The stored text of the avoid list: a JSON array with the escapes that <c>JSON.stringify</c> writes.</summary>
	public static string AvoidJson(IReadOnlyList<string> avoid)
	{
		var json = new StringBuilder("[");
		for (var i = 0; i < avoid.Count; i++)
		{
			if (i > 0)
			{
				json.Append(',');
			}

			JavaScriptJson.AppendString(json, avoid[i]);
		}

		return json.Append(']').ToString();
	}
}
