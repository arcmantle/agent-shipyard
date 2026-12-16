using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>Human orchestration CLI commands (<c>alog orchestration list</c> and <c>alog orchestration stop</c>) over the shared API host.</summary>
public class OrchestrationCommandTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-orch-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, Func<string, string?> environment, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static OrchestrationRunRecord SampleRun(
		string reference = "ORUN_0001",
		string initiativeRef = "INIT_0001",
		string status = "running",
		bool stale = false,
		string phase = "executing",
		int? currentWave = 1,
		string summary = "Running wave 1",
		string? stopReason = null,
		string? endedBy = null,
		string? stoppedBy = null,
		IReadOnlyList<OrchestrationSubRunRecord>? subRuns = null) => new(
		"run-1",
		reference,
		"init-1",
		initiativeRef,
		status,
		stale,
		phase,
		currentWave,
		summary,
		stopReason,
		"host-a",
		"workspace-a",
		"roen",
		"2026-12-16T16:00:00.000Z",
		"2026-12-16T16:02:00.000Z",
		status == "running" ? null : "2026-12-16T16:10:00.000Z",
		endedBy,
		stoppedBy,
		subRuns ?? []);

	[Test]
	public async Task Orchestration_list_prints_active_stale_and_recent_runs_and_forwards_filters()
	{
		var runningSub = new OrchestrationSubRunRecord("sub-1", "OSUB_0001", "run-1", "builder", "iss-1", "ISS_0001", 1, "running", "Building", "2026-12-16T16:00:00.000Z", null);
		var active = SampleRun(reference: "ORUN_ACTIVE", initiativeRef: "INIT_A", status: "running", stale: true, phase: "executing", currentWave: 2, summary: "Waiting on builder", subRuns: [runningSub]);
		var recent = SampleRun(reference: "ORUN_DONE", initiativeRef: "INIT_B", status: "completed", phase: "completeness-check", currentWave: 3, summary: "Finished", endedBy: "orchestrator");

		var stores = new ScriptedStores();
		stores.OrchestrationScript.On(nameof(IOrchestrationStore.ListRunsAsync), arguments =>
		{
			var request = (ListOrchestrationRunsRequest)arguments[2]!;
			return (IReadOnlyList<OrchestrationRunRecord>)(request.InitiativeId == "INIT_B" ? [recent] : [active, recent]);
		});
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("orch-list");

		var human = Run(workspace, host.Environment, "orchestration", "list");
		var filtered = Run(workspace, host.Environment, "orchestration", "list", "--initiative", "INIT_B", "--status", "completed", "--limit", "10", "--json");

		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Err).IsEmpty();
		await Assert.That(human.Out).Contains("ORUN_ACTIVE").And.Contains("INIT_A").And.Contains("running (stale)").And.Contains("wave 2").And.Contains("1 active / 1 sub-runs");
		await Assert.That(human.Out).Contains("ORUN_DONE").And.Contains("completed");

		await Assert.That(filtered.Exit).IsEqualTo(0);
		var json = JsonElement.Parse(filtered.Out);
		await Assert.That(json.GetProperty("command").GetString()).IsEqualTo("orchestration list");
		await Assert.That(json.GetProperty("runs").GetArrayLength()).IsEqualTo(1);
		await Assert.That(json.GetProperty("runs")[0].GetProperty("reference").GetString()).IsEqualTo("ORUN_DONE");

		var call = (ListOrchestrationRunsRequest)stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.ListRunsAsync))[1][2]!;
		await Assert.That(call.InitiativeId).IsEqualTo("INIT_B");
		await Assert.That(call.Statuses).IsEquivalentTo(["completed"]);
		await Assert.That(call.Limit).IsEqualTo(10);
	}

	[Test]
	public async Task Orchestration_stop_executes_a_tracker_only_stop_with_user_endedBy_in_human_and_json_modes()
	{
		var stopped = SampleRun(
			reference: "ORUN_STOP1",
			status: "cancelled",
			stopReason: "Manual cancel",
			endedBy: "user",
			stoppedBy: "roen");
		var stores = new ScriptedStores();
		stores.OrchestrationScript.Returns(nameof(IOrchestrationStore.StopRunAsync), stopped);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("orch-stop");

		var human = Run(workspace, host.Environment, "orchestration", "stop", "ORUN_STOP1", "--status", "cancelled", "--reason", "Manual cancel");
		var jsonRun = Run(workspace, host.Environment, "orchestration", "stop", "ORUN_STOP1", "--json");

		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Err).IsEmpty();
		await Assert.That(human.Out).Contains("ORUN_STOP1").And.Contains("cancelled").And.Contains("does not kill");

		var firstCall = (StopOrchestrationRunRequest)stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StopRunAsync))[0][3]!;
		await Assert.That(firstCall.RunId).IsEqualTo("ORUN_STOP1");
		await Assert.That(firstCall.Status).IsEqualTo("cancelled");
		await Assert.That(firstCall.StopReason).IsEqualTo("Manual cancel");
		await Assert.That(firstCall.EndedBy).IsEqualTo("user");
		await Assert.That(firstCall.Idempotent).IsFalse();

		var secondCall = (StopOrchestrationRunRequest)stores.OrchestrationScript.CallsOf(nameof(IOrchestrationStore.StopRunAsync))[1][3]!;
		await Assert.That(secondCall.Status).IsEqualTo("stopped");
		await Assert.That(secondCall.EndedBy).IsEqualTo("user");

		await Assert.That(jsonRun.Exit).IsEqualTo(0);
		var parsed = JsonElement.Parse(jsonRun.Out);
		await Assert.That(parsed.GetProperty("command").GetString()).IsEqualTo("orchestration stop");
		await Assert.That(parsed.GetProperty("trackerOnly").GetBoolean()).IsTrue();
		await Assert.That(parsed.GetProperty("run").GetProperty("reference").GetString()).IsEqualTo("ORUN_STOP1");
	}

	[Test]
	public async Task Orchestration_commands_reject_invalid_inputs_and_report_store_errors()
	{
		var stores = new ScriptedStores();
		stores.OrchestrationScript.On(
			nameof(IOrchestrationStore.StopRunAsync),
			_ => throw new OrchestrationRunClosedError("Orchestration run ORUN_CLOSED is already closed.", "run-closed", "ORUN_CLOSED", "completed"));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("orch-errors");

		var missingRef = Run(workspace, host.Environment, "orchestration", "stop");
		var badStopStatus = Run(workspace, host.Environment, "orchestration", "stop", "ORUN_1", "--status", "completed");
		var badListStatus = Run(workspace, host.Environment, "orchestration", "list", "--status", "bogus");
		var badLimit = Run(workspace, host.Environment, "orchestration", "list", "--limit", "0");
		var closed = Run(workspace, host.Environment, "orchestration", "stop", "ORUN_CLOSED", "--json");

		await Assert.That(missingRef.Exit).IsEqualTo(1);
		await Assert.That(missingRef.Err).Contains("Missing argument");
		await Assert.That(badStopStatus.Exit).IsEqualTo(1);
		await Assert.That(badStopStatus.Err).Contains("stopped").And.Contains("cancelled");
		await Assert.That(badListStatus.Exit).IsEqualTo(1);
		await Assert.That(badListStatus.Err).Contains("Invalid status");
		await Assert.That(badLimit.Exit).IsEqualTo(1);
		await Assert.That(badLimit.Err).Contains("positive integer");
		await Assert.That(closed.Exit).IsEqualTo(1);
		await Assert.That(JsonElement.Parse(closed.Err).GetProperty("error").GetString()).Contains("already closed");
	}
}
