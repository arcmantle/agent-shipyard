using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Cli;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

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

		public (int Exit, JsonObject Out, string Err) Stop(object? @event, string? raw = null, Func<string, string?>? environment = null)
		{
			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var input = raw ?? JsonSerializer.Serialize(@event);
			var env = environment ?? (name => name == "AGENT_SHIPYARD_HOME" ? Home : null);
			var exit = CliApp.RunAsync(["hook", "agent-stop"], stdout, stderr, CancellationToken.None, Home, env, new StringReader(input)).GetAwaiter().GetResult();
			return (exit, (JsonObject)JsonNode.Parse(stdout.ToString())!, stderr.ToString());
		}

		public void TurnOff()
		{
			Directory.CreateDirectory(Path.Combine(Home, "logbook"));
			File.WriteAllText(Path.Combine(Home, "logbook", "user-settings.json"), "{\"skillImprovement\": false}");
		}

		public void Dispose()
		{
			if (Directory.Exists(Home))
			{
				Directory.Delete(Home, recursive: true);
			}
		}
	}

	private static string ToolUse(string name, object input, string? id = null) =>
		id is null
			? JsonSerializer.Serialize(new { type = "assistant", message = new { content = new object[] { new { type = "tool_use", name, input } } } })
			: JsonSerializer.Serialize(new { type = "assistant", message = new { content = new object[] { new { type = "tool_use", id, name, input } } } });

	private static string ToolResult(string toolUseId, object content, bool isError = false) =>
		JsonSerializer.Serialize(new { type = "user", message = new { content = new object[] { new { type = "tool_result", tool_use_id = toolUseId, content, is_error = isError } } } });

	private static string McpOrchestrationStart(string callId, string initiativeId = "INIT_0001") =>
		ToolUse("mcp__com.arcmantle.shipyard/agent-logbook__orchestration_run", new { request = new { action = "start", initiativeId } }, callId);

	private static string McpOrchestrationFinish(string callId, string runId, string status = "completed") =>
		ToolUse("mcp__com.arcmantle.shipyard/agent-logbook__orchestration_run", new { request = new { action = "finish", runId, status } }, callId);

	private static string OrchestrationStartResult(string callId, string reference, string id = "run-1") =>
		ToolResult(callId, JsonSerializer.Serialize(new { run = new { id, reference, status = "running" } }));

	private static OrchestrationRunRecord SampleRun(string reference = "ORUN_0001", string status = "stopped", string? endedBy = "stop-hook") => new(
		"run-1",
		reference,
		"init-1",
		"INIT_0001",
		status,
		false,
		"executing",
		1,
		"Wave 1",
		"Agent session stopped before closing orchestration run.",
		null,
		null,
		"roen",
		"2026-12-16T16:00:00.000Z",
		"2026-12-16T16:02:00.000Z",
		status == "running" ? null : "2026-12-16T16:05:00.000Z",
		endedBy,
		status == "running" ? null : "roen",
		[new OrchestrationSubRunRecord("sub-1", "OSUB_0001", "run-1", "builder", "iss-1", "ISS_0001", 1, "cancelled", "Working", "2026-12-16T16:00:00.000Z", "2026-12-16T16:05:00.000Z")]);

	private static string McpRetrieve(string skill) => ToolUse("mcp__com.arcmantle.shipyard/agent-logbook__instruction_retrieve", new { request = new { requests = new[] { new { key = $"skill/{skill}" } } } });

	private static string CodeModeRetrieve(string skill) => ToolUse("mcp__com.arcmantle.shipyard/agent-logbook__run_code_read", new { code = $"return await logbook.instructions.retrieve({{ key: \"skill/{skill}\" }});" });

	private static string ShellRetrieve(string command) => ToolUse("Bash", new { command });

	[Test]
	public async Task Blocks_once_for_a_skill_retrieved_through_code_mode_run_code_read()
	{
		using var sandbox = new Sandbox();
		var transcript = sandbox.Transcript(CodeModeRetrieve("start-work"));

		var first = sandbox.Stop(new { transcript_path = transcript });
		var second = sandbox.Stop(new { transcript_path = transcript });

		await Assert.That(first.Exit).IsEqualTo(0);
		await Assert.That(first.Out["decision"]?.GetValue<string>()).IsEqualTo("block");
		await Assert.That(first.Out["reason"]?.GetValue<string>()).Contains("skill/start-work");
		await Assert.That(second.Exit).IsEqualTo(0);
		await Assert.That(second.Out.Count).IsEqualTo(0);
	}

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

	[Test]
	public async Task Unclosed_mcp_orchestration_run_is_stopped_even_when_skill_improvement_is_off()
	{
		using var sandbox = new Sandbox();
		sandbox.TurnOff();
		var stores = new ScriptedStores();
		stores.OrchestrationScript.Returns(nameof(IOrchestrationStore.StopRunAsync), SampleRun("ORUN_OPEN1"));
		await using var host = await FakeLocalHost.StartAsync(stores, shipyardHome: sandbox.Home);

		var transcript = sandbox.Transcript(
			McpOrchestrationStart("call-start-1"),
			OrchestrationStartResult("call-start-1", "ORUN_OPEN1"));

		var result = sandbox.Stop(new { session_id = "s1", transcript_path = transcript }, environment: host.Environment);

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(result.Out.Count).IsEqualTo(0);
		await Assert.That(result.Err).IsEmpty();

		var calls = stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StopRunAsync));
		await Assert.That(calls.Count).IsEqualTo(1);
		var stopRequest = (StopOrchestrationRunRequest)calls[0][3]!;
		await Assert.That(stopRequest.RunId).IsEqualTo("ORUN_OPEN1");
		await Assert.That(stopRequest.Status).IsEqualTo("stopped");
		await Assert.That(stopRequest.EndedBy).IsEqualTo("stop-hook");
		await Assert.That(stopRequest.Idempotent).IsTrue();
	}

	[Test]
	public async Task Already_closed_and_quoted_runs_are_ignored_while_unclosed_shell_runs_are_stopped()
	{
		using var sandbox = new Sandbox();
		var stores = new ScriptedStores();
		stores.OrchestrationScript.Returns(nameof(IOrchestrationStore.StopRunAsync), SampleRun("ORUN_SHELL_OPEN"));
		await using var host = await FakeLocalHost.StartAsync(stores, shipyardHome: sandbox.Home);

		var closedTranscript = sandbox.Transcript(
			McpOrchestrationStart("call-mcp-1"),
			OrchestrationStartResult("call-mcp-1", "ORUN_MCP_CLOSED", "run-mcp-1"),
			McpOrchestrationFinish("call-mcp-2", "ORUN_MCP_CLOSED", "completed"),
			ToolUse("Bash", new { command = """alog tool orchestration_run '{"request":{"action":"start","initiativeId":"INIT_1"}}'""" }, "call-sh-1"),
			OrchestrationStartResult("call-sh-1", "ORUN_SHELL_CLOSED", "run-sh-1"),
			ToolUse("Bash", new { command = "alog orchestration stop ORUN_SHELL_CLOSED --reason done" }, "call-sh-2"),
			JsonSerializer.Serialize(new { type = "user", message = new { content = "Mentioning ORUN_QUOTED1 and orchestration_run start" } }),
			ToolUse("Bash", new { command = "echo 'alog tool orchestration_run {\"request\":{\"action\":\"start\"}}'" }, "call-echo"),
			OrchestrationStartResult("call-echo", "ORUN_ECHO_FAKE"));

		var closedResult = sandbox.Stop(new { session_id = "s-closed", transcript_path = closedTranscript }, environment: host.Environment);

		await Assert.That(closedResult.Exit).IsEqualTo(0);
		await Assert.That(closedResult.Out.Count).IsEqualTo(0);
		await Assert.That(closedResult.Err).IsEmpty();
		await Assert.That(stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StopRunAsync)).Count).IsEqualTo(0);

		var openShellTranscript = sandbox.Transcript(
			ToolUse("Bash", new { command = """alog tool orchestration_run '{"request":{"action":"start","initiativeId":"INIT_2"}}'""" }, "call-sh-open"),
			OrchestrationStartResult("call-sh-open", "ORUN_SHELL_OPEN", "run-sh-open"),
			McpOrchestrationFinish("call-finish-fail", "ORUN_SHELL_OPEN", "completed"),
			ToolResult("call-finish-fail", "Temporary error", isError: true));

		var openResult = sandbox.Stop(new { session_id = "s-open", transcript_path = openShellTranscript }, environment: host.Environment);

		await Assert.That(openResult.Exit).IsEqualTo(0);
		await Assert.That(openResult.Out.Count).IsEqualTo(0);
		await Assert.That(openResult.Err).IsEmpty();
		var calls = stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StopRunAsync));
		await Assert.That(calls.Count).IsEqualTo(1);
		await Assert.That(((StopOrchestrationRunRequest)calls[0][3]!).RunId).IsEqualTo("ORUN_SHELL_OPEN");
	}

	[Test]
	public async Task Offline_or_failing_api_logs_to_stderr_never_blocks_and_preserves_skill_improvement()
	{
		using var sandbox = new Sandbox();
		var transcript = sandbox.Transcript(
			McpRetrieve("tdd"),
			McpOrchestrationStart("call-offline-1"),
			OrchestrationStartResult("call-offline-1", "ORUN_OFFLINE"));

		// No API host is running in sandbox.Home: cleanup fails silently to stderr, while skillImprovement still runs.
		var offline = sandbox.Stop(new { session_id = "s-offline", transcript_path = transcript });

		await Assert.That(offline.Exit).IsEqualTo(0);
		await Assert.That(offline.Err).Contains("alog hook: orchestration cleanup failed:");
		await Assert.That(offline.Out["decision"]!.GetValue<string>()).IsEqualTo("block");
		await Assert.That(offline.Out["reason"]!.GetValue<string>()).Contains("skill/tdd");

		// An API error with skillImprovement off logs to stderr and returns {} without blocking the agent.
		sandbox.TurnOff();
		var stores = new ScriptedStores();
		stores.OrchestrationScript.On(nameof(IOrchestrationStore.StopRunAsync), _ => throw new OrchestrationException("Backend unavailable"));
		await using var host = await FakeLocalHost.StartAsync(stores, shipyardHome: sandbox.Home);

		var failing = sandbox.Stop(new { session_id = "s-err", transcript_path = transcript }, environment: host.Environment);

		await Assert.That(failing.Exit).IsEqualTo(0);
		await Assert.That(failing.Out.Count).IsEqualTo(0);
		await Assert.That(failing.Err).Contains("alog hook: orchestration cleanup failed for ORUN_OFFLINE:");
	}

	[Test]
	public async Task Slow_api_respects_three_second_timeout_and_never_blocks_the_agent()
	{
		using var sandbox = new Sandbox();
		sandbox.TurnOff();
		using var delayCts = new CancellationTokenSource();
		var stores = new ScriptedStores();
		stores.OrchestrationScript.OnAsync(nameof(IOrchestrationStore.StopRunAsync), async _ =>
		{
			await Task.Delay(TimeSpan.FromSeconds(10), delayCts.Token);
			return SampleRun("ORUN_SLOW");
		});
		await using var host = await FakeLocalHost.StartAsync(stores, shipyardHome: sandbox.Home);

		var transcript = sandbox.Transcript(
			McpOrchestrationStart("call-slow-1"),
			OrchestrationStartResult("call-slow-1", "ORUN_SLOW"));

		var watch = Stopwatch.StartNew();
		var result = sandbox.Stop(new { session_id = "s-slow", transcript_path = transcript }, environment: host.Environment);
		watch.Stop();
		delayCts.Cancel();

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(result.Out.Count).IsEqualTo(0);
		await Assert.That(result.Err).Contains("alog hook: orchestration cleanup failed:");
		await Assert.That(watch.Elapsed).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(2.5));
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(6));
	}

	[Test]
	public async Task Stop_hook_sends_idempotent_stop_and_never_overwrites_already_finished_runs()
	{
		using var sandbox = new Sandbox();
		sandbox.TurnOff();
		var currentRun = SampleRun("ORUN_DONE", status: "completed", endedBy: "orchestrator");
		var stores = new ScriptedStores();
		stores.OrchestrationScript.On(nameof(IOrchestrationStore.StopRunAsync), arguments =>
		{
			var request = (StopOrchestrationRunRequest)arguments[3]!;
			if (!string.Equals(currentRun.Status, "running", StringComparison.Ordinal))
			{
				if (request.Idempotent)
				{
					return currentRun;
				}

				throw new OrchestrationRunClosedError("Run already closed", currentRun.Id, currentRun.Reference, currentRun.Status);
			}

			currentRun = currentRun with { Status = request.Status ?? "stopped", EndedBy = request.EndedBy };
			return currentRun;
		});
		await using var host = await FakeLocalHost.StartAsync(stores, shipyardHome: sandbox.Home);

		var transcript = sandbox.Transcript(
			McpOrchestrationStart("call-done-1"),
			OrchestrationStartResult("call-done-1", "ORUN_DONE"));

		var result = sandbox.Stop(new { session_id = "s-done", transcript_path = transcript }, environment: host.Environment);

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(result.Out.Count).IsEqualTo(0);
		await Assert.That(result.Err).IsEmpty();
		await Assert.That(currentRun.Status).IsEqualTo("completed");
		await Assert.That(currentRun.EndedBy).IsEqualTo("orchestrator");

		var calls = stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StopRunAsync));
		await Assert.That(calls.Count).IsEqualTo(1);
		await Assert.That(((StopOrchestrationRunRequest)calls[0][3]!).Idempotent).IsTrue();
	}
}
