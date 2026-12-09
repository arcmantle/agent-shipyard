using System.Globalization;
using System.Text;

namespace AgentLogbook.Core.Search;

/// <summary>The text normalization of search: decomposed, without combining marks, lower case, split into letter and digit runs.</summary>
public static class SearchText
{
	/// <summary>NFKD, without combining marks, in lower case. This is the first step of every search term and phrase.</summary>
	public static string Fold(string value)
	{
		var decomposed = value.Normalize(NormalizationForm.FormKD);
		var folded = new StringBuilder(decomposed.Length);
		foreach (var rune in decomposed.EnumerateRunes())
		{
			if (!IsMark(rune))
			{
				folded.Append(rune);
			}
		}

		return folded.ToString().ToLowerInvariant();
	}

	/// <summary>The distinct words of a text in order of first appearance: runs of letters and digits after <see cref="Fold"/>.</summary>
	public static IReadOnlyList<string> Terms(string value) => Words(Fold(value)).Distinct(StringComparer.Ordinal).ToList();

	/// <summary>Every run of letters and digits of an already folded text, with repeats.</summary>
	public static IEnumerable<string> Words(string folded)
	{
		var word = new StringBuilder();
		foreach (var rune in folded.EnumerateRunes())
		{
			if (Rune.IsLetter(rune) || Rune.IsNumber(rune))
			{
				word.Append(rune);
			}
			else if (word.Length > 0)
			{
				yield return word.ToString();
				word.Clear();
			}
		}

		if (word.Length > 0)
		{
			yield return word.ToString();
		}
	}

	private static bool IsMark(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
}
