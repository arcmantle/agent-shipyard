using AgentLogbook.Core.Mirror;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>The text of a failed tenant read goes into the last result. It must hold no part of a secret, a host, a database name or a user name.</summary>
public class MirrorMessageScrubTests
{
	private static IEnumerable<(string Text, string[] Secrets)> Cases()
	{
		yield return ("Host=db.internal;Port=5432;Database=agent_logbook_work;Username=alice;Password=hunter2hunter2;", ["db.internal", "5432", "agent_logbook_work", "alice", "hunter2"]);
		yield return ("Password=\"a;b-secret\";Host=db.internal", ["b-secret", "a;b", "db.internal"]);
		yield return ("Password='a;b-secret';Host=db.internal", ["b-secret", "a;b", "db.internal"]);
		yield return ("Password=\"say \"\"x;tail-secret\"\" ok\";Host=db.internal", ["tail-secret", "db.internal"]);
		yield return ("Password='it''s;tail-secret';Server=db.internal", ["tail-secret", "db.internal"]);
		yield return ("password: hunter2hunter2", ["hunter2"]);
		yield return ("Pwd : \"hunter2;tail-secret\"", ["hunter2", "tail-secret"]);
		yield return ("connection failed, Password=\"never closed;tail-secret", ["tail-secret"]);
		yield return ("password authentication failed for user \"alice\"", ["alice"]);
		yield return ("role \"alice\" does not exist", ["alice"]);
		yield return ("no pg_hba.conf entry for host \"10.1.2.3\", user \"alice\", database \"agent_logbook_work\"", ["10.1.2.3", "alice", "agent_logbook_work"]);
		yield return ("database \"agent_logbook_work\" does not exist", ["agent_logbook_work"]);
		yield return ("Server=\"db.internal;tail-secret\";Port=5432", ["tail-secret", "db.internal"]);
		yield return ("Host='db.internal;tail-secret';Port=5432", ["tail-secret", "db.internal"]);
		yield return ("Username=\"say \"\"x;tail-secret\"\" ok\";Port=5432", ["tail-secret"]);
		yield return ("Database='it''s;tail-secret';Port=5432", ["tail-secret"]);
		yield return ("Host=\"never closed;tail-secret", ["tail-secret"]);
		yield return ("postgresql://alice:hunter2hunter2@db.internal:5432/agent_logbook_work failed", ["alice", "hunter2", "db.internal"]);
	}

	[Test]
	public async Task A_failure_text_keeps_no_fragment_of_a_connection_string_a_password_or_a_user_name()
	{
		foreach (var (text, secrets) in Cases())
		{
			var clean = GitMirror.Clean($"The data to mirror could not be read: {text}", "https://example.invalid/backup.git");
			foreach (var secret in secrets)
			{
				await Assert.That(clean.Contains(secret, StringComparison.OrdinalIgnoreCase)).IsFalse().Because($"'{secret}' is in: {clean}");
			}
		}
	}
}
