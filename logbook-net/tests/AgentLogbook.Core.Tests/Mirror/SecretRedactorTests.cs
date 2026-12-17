using System.Text.Json;
using System.Text.Encodings.Web;
using AgentLogbook.Core.Mirror;

namespace AgentLogbook.Core.Tests.Mirror;

public class SecretRedactorTests
{
	// Samples are built at run time so that no real-looking secret is in the source.
	private static string Rep(char c, int n) => new(c, n);

	public static IEnumerable<(string Detector, string Secret)> Samples()
	{
		yield return ("private-key", "-----BEGIN RSA PRIVATE KEY-----\nabc123\ndef456\n-----END RSA PRIVATE KEY-----");
		yield return ("aws-access-key", "AKIA" + Rep('A', 16));
		yield return ("github-token", "ghp_" + Rep('a', 36));
		yield return ("slack-token", "xoxb-" + Rep('1', 12) + "-" + Rep('b', 12));
		yield return ("api-key", "sk-ant-" + Rep('x', 30));
		yield return ("jwt", "eyJ" + Rep('a', 10) + ".eyJ" + Rep('b', 10) + "." + Rep('c', 10));
	}

	[Test]
	[MethodDataSource(nameof(Samples))]
	public async Task Each_detector_replaces_its_sample(string detector, string secret)
	{
		var result = SecretRedactor.Redact("a.md", $"before {secret} after");

		await Assert.That(result.Text).IsEqualTo($"before [REDACTED:{detector}] after");
		await Assert.That(result.Findings.Single().DetectorName).IsEqualTo(detector);
	}

	[Test]
	public async Task Credential_assignment_replaces_only_the_value()
	{
		var result = SecretRedactor.Redact("a.md", "db password = hunter2hunter2\n");

		await Assert.That(result.Text).IsEqualTo("db password = [REDACTED:credential-assignment]\n");
	}

	[Test]
	public async Task Text_without_a_secret_is_returned_unchanged()
	{
		var text = "Use the token to open the door.\nschema: v2\npassword: short";

		var result = SecretRedactor.Redact("a.md", text);

		await Assert.That(result.Text).IsEqualTo(text);
		await Assert.That(result.Changed).IsFalse();
		await Assert.That(result.Findings).IsEmpty();
	}

	[Test]
	public async Task Redaction_is_stable_when_run_again()
	{
		var once = SecretRedactor.Redact("a.md", "token: " + Rep('z', 20) + " ghp_" + Rep('a', 36));
		var twice = SecretRedactor.Redact("a.md", once.Text);

		await Assert.That(twice.Text).IsEqualTo(once.Text);
		await Assert.That(twice.Changed).IsFalse();
	}

	[Test]
	public async Task Escaped_json_value_is_redacted()
	{
		var result = SecretRedactor.Redact("a.json", "{\"text\":\"{\\\"password\\\": \\\"hunter2hunter2\\\"}\"}");

		await Assert.That(result.Text).DoesNotContain("hunter2");
		await Assert.That(result.Text).Contains("[REDACTED:credential-assignment]");
	}

	[Test]
	public async Task Quoted_value_with_spaces_or_short_is_redacted_whole()
	{
		var spaced = SecretRedactor.Redact("a.md", "password = \"my long secret phrase\" end");
		var shortValue = SecretRedactor.Redact("a.md", "{\"password\": \"abc\"}");

		await Assert.That(spaced.Text).IsEqualTo("password = \"[REDACTED:credential-assignment]\" end");
		await Assert.That(shortValue.Text).IsEqualTo("{\"password\": \"[REDACTED:credential-assignment]\"}");
	}

	[Test]
	public async Task Quoted_value_ends_only_at_the_same_kind_of_quote()
	{
		var apostrophe = SecretRedactor.Redact("a.md", "password = \"it's a long secret\" end");
		var inner = SecretRedactor.Redact("a.md", "password = 'say \"hi\" now' end");

		await Assert.That(apostrophe.Text).IsEqualTo("password = \"[REDACTED:credential-assignment]\" end");
		await Assert.That(inner.Text).IsEqualTo("password = '[REDACTED:credential-assignment]' end");
	}

	[Test]
	public async Task Backslash_escaped_quote_inside_a_value_does_not_end_it()
	{
		var result = SecretRedactor.Redact("a.json", "{\"password\": \"ab\\\"cd-secret\\\"tail\"} end");

		await Assert.That(result.Text).IsEqualTo("{\"password\": \"[REDACTED:credential-assignment]\"} end");
	}

	[Test]
	public async Task Second_run_changes_nothing_for_mixed_quotes()
	{
		var once = SecretRedactor.Redact("a.md", "password = \"it's a long secret\"\ntoken: 'say \"hi\" now'");
		var twice = SecretRedactor.Redact("a.md", once.Text);

		await Assert.That(twice.Text).IsEqualTo(once.Text);
		await Assert.That(twice.Changed).IsFalse();
	}

	[Test]
	public async Task Unquoted_value_with_a_comma_is_redacted_whole()
	{
		var result = SecretRedactor.Redact("a.md", "password=abcdefgh,ijklmnopqrstu");

		await Assert.That(result.Text).IsEqualTo("password=[REDACTED:credential-assignment]");
	}

	[Test]
	public async Task Bearer_token_is_redacted_by_its_own_detector()
	{
		var result = SecretRedactor.Redact("a.md", "Authorization: Bearer abcdefghijklmnop");

		await Assert.That(result.Text).IsEqualTo("Authorization: [REDACTED:bearer-token]");
		await Assert.That(result.Findings.Single().DetectorName).IsEqualTo("bearer-token");
	}

	[Test]
	public async Task Key_and_value_on_different_lines_are_not_joined()
	{
		var text = "token:\n\nSomethingLongEnough";

		var result = SecretRedactor.Redact("a.md", text);

		await Assert.That(result.Text).IsEqualTo(text);
	}

	[Test]
	public async Task Second_run_changes_nothing_for_quoted_and_bearer_values()
	{
		var once = SecretRedactor.Redact("a.md", "password = \"my long secret phrase\"\nBearer abcdefghijklmnop\n{\\\"secret\\\": \\\"zzzzzzzzzz\\\"}");
		var twice = SecretRedactor.Redact("a.md", once.Text);

		await Assert.That(twice.Text).IsEqualTo(once.Text);
		await Assert.That(twice.Changed).IsFalse();
	}

	[Test]
	public async Task Findings_have_file_and_detector_names_and_no_secret()
	{
		var secret = "ghp_" + Rep('q', 36);
		var result = SecretRedactor.Redact("projects/p1/issue.md", $"{secret} and {secret}");

		var finding = result.Findings.Single();
		await Assert.That(finding.FileName).IsEqualTo("projects/p1/issue.md");
		await Assert.That(finding.DetectorName).IsEqualTo("github-token");
		await Assert.That(finding.Count).IsEqualTo(2);
		await Assert.That(finding.ToString()).DoesNotContain(secret);
		await Assert.That(result.Text).DoesNotContain(secret);
	}

	private static readonly JsonSerializerOptions ArchiveOptions = new()
	{
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	private static string AsArchiveJson(string body) =>
		JsonSerializer.Serialize(new { body }, ArchiveOptions);

	public static IEnumerable<(string Body, string Secret, string Detector)> JsonBodies()
	{
		yield return ("Setup:\npassword: \"hunt er2xx\"\nend", "hunt er2xx", "credential-assignment");
		yield return ("Setup:\ntoken=abcdefghij\nend", "abcdefghij", "credential-assignment");
		yield return ("Setup:\ttoken=abcdefghij", "abcdefghij", "credential-assignment");
		yield return ("line\r\nsecret: abcdefghij", "abcdefghij", "credential-assignment");
		yield return ("x\nBearer abcdefghijkl", "abcdefghijkl", "bearer-token");
		yield return ("x\nAKIA" + Rep('A', 16) + "\ny", Rep('A', 16), "aws-access-key");
		yield return ("x\nghp_" + Rep('a', 36), Rep('a', 36), "github-token");
		yield return ("x\nsk-ant-" + Rep('x', 30), Rep('x', 30), "api-key");
	}

	[Test]
	[MethodDataSource(nameof(JsonBodies))]
	public async Task Secret_after_a_json_escape_is_redacted_in_archive_json(string body, string secret, string detector)
	{
		var json = AsArchiveJson(body);

		var once = SecretRedactor.Redact("a.json", json);
		var twice = SecretRedactor.Redact("a.json", once.Text);

		await Assert.That(once.Text).DoesNotContain(secret);
		await Assert.That(once.Findings.Select(finding => finding.DetectorName)).Contains(detector);
		await Assert.That(twice.Text).IsEqualTo(once.Text);
		await Assert.That(twice.Changed).IsFalse();
	}

	// The credential pattern ignores case with the regex case table: U+212A (Kelvin sign) counts as k, and U+0130 counts as i. The cheap pre-check that skips
	// texts without a keyword must keep every one of these spellings, or a secret would stay in the mirror.
	public static IEnumerable<string> CredentialKeywords()
	{
		foreach (var word in new[] { "password", "passwd", "pwd", "secret", "client_secret", "client-secret", "clientsecret", "token", "auth_token", "authtoken", "api_key", "api-key", "apikey", "access_key", "access-key", "accesskey" })
		{
			yield return word;
			yield return word.ToUpperInvariant();
			yield return word.Replace("k", "\u212A", StringComparison.Ordinal);
			yield return word.Replace("i", "\u0130", StringComparison.Ordinal);
			yield return word.Replace("k", "\u212A", StringComparison.Ordinal).Replace("i", "\u0130", StringComparison.Ordinal).ToUpperInvariant();
		}
	}

	[Test]
	[MethodDataSource(nameof(CredentialKeywords))]
	public async Task Credential_assignment_finds_every_spelling_of_a_keyword(string keyword)
	{
		var result = SecretRedactor.Redact("a.md", $"x {keyword}: hunter2hunter2 y");

		await Assert.That(result.Text).IsEqualTo($"x {keyword}: [REDACTED:credential-assignment] y");
	}
}
