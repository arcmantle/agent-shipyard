using System.Buffers;
using System.Text.RegularExpressions;

namespace AgentLogbook.Core.Mirror;

/// <summary>One kind of secret that was replaced in one file. It never holds the secret text.</summary>
/// <param name="FileName">Name of the file that had the secret.</param>
/// <param name="DetectorName">Name of the detector that found it.</param>
/// <param name="Count">Number of replacements that this detector made in the file.</param>
public sealed record RedactionFinding(string FileName, string DetectorName, int Count);

/// <summary>The redacted text and the findings for logging.</summary>
public sealed record RedactionResult(string Text, IReadOnlyList<RedactionFinding> Findings)
{
	/// <summary>True when at least one secret was replaced.</summary>
	public bool Changed => Findings.Count > 0;
}

/// <summary>
/// Finds secret-like strings with named detectors and replaces each one with
/// <c>[REDACTED:&lt;detector-name&gt;]</c>. There is no hash. Only the git mirror uses this step:
/// live data and export output stay unchanged. The result holds file names and detector names,
/// never the secret.
/// </summary>
public static partial class SecretRedactor
{
	private delegate string Replacer(Match match, string placeholder);

	private sealed record Detector(string Name, Regex Pattern, Replacer Replace, SearchValues<string> Trigger);

	// Every trigger is a literal that each match of its pattern must contain, so a text without it cannot match and the regex is skipped.
	// The scan with SearchValues is vectorized; the credential pattern alone cost about 80 percent of the redaction time before.
	private static SearchValues<string> Literals(StringComparison comparison, params string[] values) => SearchValues.Create(values, comparison);

	// The pattern ignores case, and the regex case table maps k to the Kelvin sign (U+212A) and i to U+0130 as well. Ordinal ignore-case does not,
	// so the keywords list these variants too. Without them a text like "to\u212Aen=..." would pass the pattern but not the trigger.
	private static SearchValues<string> CredentialTrigger()
	{
		var words = new List<string> { "password", "passwd", "pwd", "secret", "token", "to\u212Aen" };
		foreach (var first in new[] { "api", "ap\u0130", "access" })
		{
			foreach (var separator in new[] { "", "_", "-" })
			{
				foreach (var last in new[] { "key", "\u212Aey" })
				{
					words.Add(first + separator + last);
				}
			}
		}

		return Literals(StringComparison.OrdinalIgnoreCase, [.. words]);
	}

	private static string WholeMatch(Match match, string placeholder) => placeholder;

	private static string ValueOnly(Match match, string placeholder) =>
		match.Groups["head"].Value + match.Groups["e"].Value + match.Groups["q"].Value + placeholder;

	// Order matters: a specific detector runs before the generic one.
	private static readonly Detector[] Detectors =
	[
		new("private-key", PrivateKeyPattern(), WholeMatch, Literals(StringComparison.Ordinal, "-----BEGIN ")),
		new("aws-access-key", AwsAccessKeyPattern(), WholeMatch, Literals(StringComparison.Ordinal, "AKIA", "ASIA")),
		new("github-token", GitHubTokenPattern(), WholeMatch, Literals(StringComparison.Ordinal, "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_")),
		new("slack-token", SlackTokenPattern(), WholeMatch, Literals(StringComparison.Ordinal, "xoxa-", "xoxb-", "xoxp-", "xoxr-", "xoxs-")),
		new("api-key", ApiKeyPattern(), WholeMatch, Literals(StringComparison.Ordinal, "sk-")),
		new("bearer-token", BearerTokenPattern(), WholeMatch, Literals(StringComparison.OrdinalIgnoreCase, "bearer")),
		new("jwt", JwtPattern(), WholeMatch, Literals(StringComparison.Ordinal, "eyJ")),
		new("credential-assignment", CredentialAssignmentPattern(), ValueOnly, CredentialTrigger()),
	];

	/// <summary>The names of all detectors, in the order that they run.</summary>
	public static IReadOnlyList<string> DetectorNames { get; } = [.. Detectors.Select(detector => detector.Name)];

	/// <summary>Replaces secret-like strings in <paramref name="text"/>. Text without a secret is returned unchanged.</summary>
	public static RedactionResult Redact(string fileName, string text)
	{
		ArgumentNullException.ThrowIfNull(fileName);
		ArgumentNullException.ThrowIfNull(text);

		List<RedactionFinding>? findings = null;
		var current = text;
		foreach (var detector in Detectors)
		{
			if (!current.AsSpan().ContainsAny(detector.Trigger))
				continue;

			var count = 0;
			var placeholder = $"[REDACTED:{detector.Name}]";
			var next = detector.Pattern.Replace(current, match =>
			{
				count++;
				return detector.Replace(match, placeholder);
			});
			if (count == 0)
				continue;
			current = next;
			(findings ??= []).Add(new RedactionFinding(fileName, detector.Name, count));
		}

		return new RedactionResult(current, findings is null ? [] : findings);
	}

	[GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY(?: BLOCK)?-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY(?: BLOCK)?-----|$)")]
	private static partial Regex PrivateKeyPattern();

	// Each pattern starts at a word start, or right after a JSON escape for a new line, return or tab (a text with
	// \n before the key has no word boundary there).
	[GeneratedRegex(@"(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
	private static partial Regex AwsAccessKeyPattern();

	[GeneratedRegex(@"(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{50,})")]
	private static partial Regex GitHubTokenPattern();

	[GeneratedRegex(@"(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))xox[abprs]-[A-Za-z0-9-]{10,}")]
	private static partial Regex SlackTokenPattern();

	[GeneratedRegex(@"(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))sk-(?:ant-|proj-)?[A-Za-z0-9_-]{20,}")]
	private static partial Regex ApiKeyPattern();

	[GeneratedRegex(@"(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")]
	private static partial Regex JwtPattern();

	[GeneratedRegex(@"(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))Bearer[ \t]+(?!\[REDACTED:)[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase)]
	private static partial Regex BearerTokenPattern();

	// The head (key, separator) and the opening quote are kept. A bare quoted value ends only at the same kind of
	// quote that opened it, and a backslash escape inside it does not end it. In JSON inside JSON the value opens
	// with a backslash and a double quote, and it ends at the next backslash and double quote. An unquoted value
	// has 8 or more characters up to the next space or quote.
	[GeneratedRegex(@"(?<head>(?:(?<![A-Za-z0-9_])|(?<=\\[nrt]))(?:password|passwd|pwd|secret|client[_-]?secret|api[_-]?key|access[_-]?key|auth[_-]?token|token)(?:\\?[""'])?[ \t]*[:=][ \t]*)(?:(?<e>\\"")(?!\[REDACTED:)(?:(?!\\"")[^\r\n])+?(?=\\"")|(?<q>[""'])(?!\[REDACTED:)(?:\\.|(?!\k<q>)[^\\\r\n])+(?=\k<q>)|(?![\\""'])(?!\[REDACTED:)[^\s""']{8,})", RegexOptions.IgnoreCase)]
	private static partial Regex CredentialAssignmentPattern();
}
