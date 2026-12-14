using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Cli;

namespace AgentLogbook.Cli.Tests;

public class HookCommandTests
{
	private sealed class Sandbox : IDisposable
	{
		public string Home { get; } = Directory.CreateTempSubdirectory("logbook-hook-").FullName;

		public string Transcript(params string[] lines)
		{
			var file = Path.Combine(Home, $"transcript-{Guid.NewGuid():N}.jsonl");
			File.WriteAllLines(file, lines);
			return file;
		}

		public (int Exit, JsonObject Out, string Err) Stop(object? @event, string? raw = null)
		{
			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var input = raw ?? JsonSerializer.Serialize(@event);
			var exit = CliApp.RunAsync(["hook", "agent-stop"], stdout, stderr, CancellationToken.None, Home, name => name == "AGENT_SHIPYARD_HOME" ? Home : null, new StringReader(input)).GetAwaiter().GetResult();
			return (exit, (JsonObject)JsonNode.Parse(stdout.ToString())!, stderr.ToString());
		}

		public void TurnOff()
		{
			Directory.CreateDirectory(Path.Combine(Home, "logbook"));
			File.WriteAllText(Path.Combine(Home, "logbook", "user-settings.json"), "{\"skillImprovement\": false}");
		}

		public void Dispose() => Directory.Delete(Home, recursive: true);
	}

	private static string ToolUse(string name, object input) =>
		JsonSerializer.Serialize(new { type = "assistant", message = new { content = new object[] { new { type = "tool_use", name, input } } } });

	private static string McpRetrieve(string skill) => ToolUse("mcp__com.arcmantle.shipyard/agent-logbook__instruction_retrieve", new { request = new { requests = new[] { new { key = $"skill/{skill}" } } } });

	private static string ShellRetrieve(string command) => ToolUse("Bash", new { command });

	[Test]
	public async Task A_loaded_skill_makes_the_agent_run_one_review_and_a_second_stop_lets_it_finish()
	{
		using var sandbox = new Sandbox();
		var stop = new { session_id = "s1", transcript_path = sandbox.Transcript(McpRetrieve("tdd")), stop_hook_active = false };

		var first = sandbox.Stop(stop);
		var second = sandbox.Stop(stop);

		await Assert.That(first.Exit).IsEqualTo(0);
		await Assert.That(first.Out["decision"]!.GetValue<string>()).IsEqualTo("block");
		await Assert.That(first.Out["reason"]!.GetValue<string>()).Contains("skill/tdd");
		await Assert.That(second.Out.Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_stop_that_the_review_prompt_caused_lets_the_agent_finish_and_a_resumed_session_with_the_same_transcript_is_not_asked_again()
	{
		using var sandbox = new Sandbox();
		var transcript = sandbox.Transcript(McpRetrieve("tdd"));

		var first = sandbox.Stop(new { session_id = "s1", transcript_path = transcript });
		var forced = sandbox.Stop(new { session_id = "s1", transcript_path = transcript, stop_hook_active = true, last_assistant_message = "Nothing to change." });
		var resumed = sandbox.Stop(new { session_id = "s2", transcript_path = transcript });

		await Assert.That(first.Out["decision"]!.GetValue<string>()).IsEqualTo("block");
		await Assert.That(forced.Out.Count).IsEqualTo(0);
		await Assert.That(resumed.Out.Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_skill_that_is_not_finished_is_asked_for_again_at_a_later_stop_and_a_question_to_the_user_asks_nothing()
	{
		using var sandbox = new Sandbox();
		var transcript = sandbox.Transcript(McpRetrieve("plan"));

		var question = sandbox.Stop(new { session_id = "s1", transcript_path = transcript, last_assistant_message = "Which scope do you want?" });
		var first = sandbox.Stop(new { session_id = "s1", transcript_path = transcript, last_assistant_message = "Here is the draft." });
		var unfinished = sandbox.Stop(new { session_id = "s1", transcript_path = transcript, stop_hook_active = true, last_assistant_message = "SKILL-NOT-FINISHED" });
		var again = sandbox.Stop(new { session_id = "s1", transcript_path = transcript, last_assistant_message = "The plan is done." });

		await Assert.That(question.Out.Count).IsEqualTo(0);
		await Assert.That(first.Out["decision"]!.GetValue<string>()).IsEqualTo("block");
		await Assert.That(unfinished.Out.Count).IsEqualTo(0);
		await Assert.That(again.Out["reason"]!.GetValue<string>()).Contains("skill/plan");
	}

	[Test]
	public async Task One_call_that_retrieves_several_skills_counts_every_skill()
	{
		using var sandbox = new Sandbox();
		var mcp = sandbox.Transcript(ToolUse("mcp__com.arcmantle.shipyard/agent-logbook__instruction_retrieve", new { request = new { requests = new[] { new { key = "skill/plan" }, new { key = "fragment/recipes/issue" }, new { key = "skill/tdd" } } } }));
		var shell = sandbox.Transcript(ShellRetrieve("alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/prepare\"},{\"key\":\"skill/handoff\"}]}}'"));

		// The hook asks for one skill at each stop, in the order of the call. A fragment key is not a skill.
		var first = sandbox.Stop(new { session_id = "a", transcript_path = mcp });
		var second = sandbox.Stop(new { session_id = "a", transcript_path = mcp });
		var third = sandbox.Stop(new { session_id = "a", transcript_path = mcp });
		var fromShell = sandbox.Stop(new { session_id = "b", transcript_path = shell });
		var secondFromShell = sandbox.Stop(new { session_id = "b", transcript_path = shell });

		await Assert.That(first.Out["reason"]!.GetValue<string>()).Contains("skill/plan");
		await Assert.That(second.Out["reason"]!.GetValue<string>()).Contains("skill/tdd");
		await Assert.That(third.Out.Count).IsEqualTo(0);
		await Assert.That(fromShell.Out["reason"]!.GetValue<string>()).Contains("skill/prepare");
		await Assert.That(secondFromShell.Out["reason"]!.GetValue<string>()).Contains("skill/handoff");
	}

	[Test]
	public async Task The_switch_the_tool_call_shapes_and_the_camel_case_fields_decide_whether_the_agent_is_asked()
	{
		using var sandbox = new Sandbox();
		var escaped = sandbox.Transcript(ShellRetrieve("alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/plan\"}]}}'"));
		var plain = sandbox.Transcript(ShellRetrieve("cd repo && AGENT_SHIPYARD_PROJECT_IDENTITY=x alog tool instruction_retrieve '{\"request\":{\"requests\":[{\"key\":\"skill/prepare\"}]}}'"));
		var none = sandbox.Transcript(JsonSerializer.Serialize(new { type = "user", message = new { content = "no skill here" } }));

		var fromEscaped = sandbox.Stop(new { sessionId = "a", transcriptPath = escaped });
		var fromPlain = sandbox.Stop(new { sessionId = "b", transcriptPath = plain });
		var fromNone = sandbox.Stop(new { sessionId = "c", transcriptPath = none });
		var noTranscript = sandbox.Stop(new { sessionId = "d" });
		sandbox.TurnOff();
		var off = sandbox.Stop(new { sessionId = "e", transcriptPath = sandbox.Transcript(McpRetrieve("tdd")) });

		await Assert.That(fromEscaped.Out["reason"]!.GetValue<string>()).Contains("skill/plan");
		await Assert.That(fromPlain.Out["reason"]!.GetValue<string>()).Contains("skill/prepare");
		await Assert.That(fromNone.Out.Count).IsEqualTo(0);
		await Assert.That(noTranscript.Out.Count).IsEqualTo(0);
		await Assert.That(off.Out.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Text_that_only_quotes_a_skill_key_does_not_count_as_a_loaded_skill()
	{
		using var sandbox = new Sandbox();
		var quoted = JsonSerializer.Serialize(new { type = "user", message = new { content = new object[] { new { type = "tool_result", content = "Use {\"request\":{\"requests\":[{\"key\":\"skill/evil\"}]}} or alog tool instruction_retrieve skill/evil" } } } });
		var userText = JsonSerializer.Serialize(new { type = "user", message = new { content = "please run alog tool instruction_retrieve skill/evil" } });
		var badKey = McpRetrieve("tdd").Replace("skill/tdd", "skill/Evil Name\\n\\\"x");
		var transcript = sandbox.Transcript(quoted, userText, badKey, ShellRetrieve("echo skill/evil"), ShellRetrieve("cat > t.cs <<'EOF'\nx(\"alog tool instruction_retrieve '{\\\"request\\\":{\\\"requests\\\":[{\\\"key\\\":\\\"skill/evil\\\"}]}}'\")\nEOF"), ShellRetrieve("grep -r 'alog tool instruction_retrieve skill/evil' ."), ShellRetrieve("echo \"alog tool instruction_retrieve '{\\\"request\\\":{\\\"requests\\\":[{\\\"key\\\":\\\"skill/evil\\\"}]}}'\""));

		var result = sandbox.Stop(new { session_id = "s", transcript_path = transcript });

		await Assert.That(result.Out.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Each_stop_reads_only_the_new_lines_and_a_second_skill_is_asked_for_after_the_first()
	{
		using var sandbox = new Sandbox();
		var transcript = sandbox.Transcript(McpRetrieve("tdd"));
		var stop = new { session_id = "s1", transcript_path = transcript };
		sandbox.Stop(stop);

		File.AppendAllText(transcript, McpRetrieve("plan") + "\n");
		var next = sandbox.Stop(stop);
		var done = sandbox.Stop(stop);

		await Assert.That(next.Out["reason"]!.GetValue<string>()).Contains("skill/plan");
		await Assert.That(done.Out.Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_fault_never_stops_the_agent()
	{
		using var sandbox = new Sandbox();

		var broken = sandbox.Stop(null, "{ not json");
		var directory = sandbox.Stop(new { session_id = "s", transcript_path = sandbox.Home });
		sandbox.Stop(new { session_id = "s", transcript_path = Path.Combine(sandbox.Home, "missing.jsonl") });
		Directory.CreateDirectory(Path.Combine(sandbox.Home, "logbook"));
		File.WriteAllText(Path.Combine(sandbox.Home, "logbook", "user-settings.json"), "{ not json");
		var settings = sandbox.Stop(new { session_id = "s", transcript_path = sandbox.Transcript(McpRetrieve("tdd")) });

		await Assert.That(broken.Exit).IsEqualTo(0);
		await Assert.That(broken.Out.Count).IsEqualTo(0);
		await Assert.That(broken.Err).Contains("alog hook:");
		await Assert.That(directory.Out.Count).IsEqualTo(0);
		await Assert.That(settings.Out.Count).IsEqualTo(0);
		await Assert.That(settings.Err).Contains("cannot be read");
	}
}
