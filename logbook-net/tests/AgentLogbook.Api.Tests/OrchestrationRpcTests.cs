using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The JSON-RPC wire of orchestration runs and sub-runs, through real HTTP requests against a real API host on fake stores.
/// </summary>
public class OrchestrationRpcTests
{
	private static readonly string[] RunningStatusFilter = ["running"];

	private static readonly int[] ArrayParameters = [1, 2];

	private static readonly OrchestrationSubRunRecord SampleSubRun = new(
		"sub-1",
		"OSUB_1",
		"run-1",
		"builder",
		"iss-1",
		"ISS_1",
		1,
		"running",
		"Implementing slice",
		"2026-12-16T15:00:00.000Z",
		null);

	private static readonly OrchestrationRunRecord SampleRun = new(
		"run-1",
		"ORUN_1",
		"init-1",
		"INIT_1",
		"running",
		false,
		"executing",
		1,
		"Wave 1 active",
		null,
		"dev-laptop",
		"agent-issues",
		"orch-user",
		"2026-12-16T15:00:00.000Z",
		"2026-12-16T15:05:00.000Z",
		null,
		null,
		null,
		[SampleSubRun]);

	[Test]
	public async Task All_orchestration_rpc_methods_pass_identity_project_and_request_and_return_records()
	{
		var stores = new FakeStores();
		stores.Orchestration
			.Returns("StartRunAsync", SampleRun)
			.Returns("UpdateRunAsync", SampleRun)
			.Returns("FinishRunAsync", SampleRun with { Status = "completed", EndedAt = "2026-12-16T15:10:00.000Z", EndedBy = "orchestrator" })
			.Returns("StopRunAsync", SampleRun with { Status = "stopped", StopReason = "Manual stop", EndedAt = "2026-12-16T15:10:00.000Z", EndedBy = "user", StoppedBy = "orch-user" })
			.Returns("StartSubRunAsync", SampleSubRun)
			.Returns("FinishSubRunAsync", SampleSubRun with { Status = "completed", EndedAt = "2026-12-16T15:09:00.000Z" })
			.Returns("GetRunAsync", SampleRun)
			.Returns("ListRunsAsync", new[] { SampleRun });
		await using var host = await TestApi.StartAsync(stores, "orch-user");

		var started = await TestApi.ResultAsync(
			host,
			OrchestrationRpc.StartRunMethod,
			new { initiativeId = "INIT_1", phase = "planning", currentWave = 1, summary = "Starting", hostLabel = "dev-laptop", workspaceLabel = "agent-issues", force = true },
			projectIdentity: "proj-orch");
		var updated = await TestApi.ResultAsync(host, OrchestrationRpc.UpdateRunMethod, new { runId = "ORUN_1", phase = "gap-check", currentWave = 2, summary = "Checking" }, projectIdentity: "proj-orch");
		var finished = await TestApi.ResultAsync(host, OrchestrationRpc.FinishRunMethod, new { runId = "ORUN_1", status = "completed", summary = "All done", stopReason = (string?)null, endedBy = "orchestrator" }, projectIdentity: "proj-orch");
		var stopped = await TestApi.ResultAsync(host, OrchestrationRpc.StopRunMethod, new { runId = "ORUN_1", status = "stopped", stopReason = "Manual stop", endedBy = "user", idempotent = true }, projectIdentity: "proj-orch");
		var startedSub = await TestApi.ResultAsync(host, OrchestrationRpc.StartSubRunMethod, new { runId = "ORUN_1", role = "builder", issueId = "ISS_1", wave = 1, summary = "Building" }, projectIdentity: "proj-orch");
		var finishedSub = await TestApi.ResultAsync(host, OrchestrationRpc.FinishSubRunMethod, new { runId = "ORUN_1", subRunId = "OSUB_1", status = "completed", summary = "Built" }, projectIdentity: "proj-orch");
		var shown = await TestApi.ResultAsync(host, OrchestrationRpc.GetRunMethod, new { runId = "ORUN_1" }, projectIdentity: "proj-orch");
		var listedFiltered = await TestApi.ResultAsync(host, OrchestrationRpc.ListRunsMethod, new { initiativeId = "INIT_1", statuses = RunningStatusFilter, limit = 10 }, projectIdentity: "proj-orch");
		var listedDefault = await TestApi.ResultAsync(host, OrchestrationRpc.ListRunsMethod, projectIdentity: "proj-orch");

		await Assert.That(started.GetProperty("reference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(started.GetProperty("subRuns")[0].GetProperty("reference").GetString()).IsEqualTo("OSUB_1");
		await Assert.That(updated.GetProperty("reference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(finished.GetProperty("status").GetString()).IsEqualTo("completed");
		await Assert.That(stopped.GetProperty("stoppedBy").GetString()).IsEqualTo("orch-user");
		await Assert.That(startedSub.GetProperty("reference").GetString()).IsEqualTo("OSUB_1");
		await Assert.That(finishedSub.GetProperty("status").GetString()).IsEqualTo("completed");
		await Assert.That(shown.GetProperty("reference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(listedFiltered.GetArrayLength()).IsEqualTo(1);
		await Assert.That(listedDefault.GetArrayLength()).IsEqualTo(1);

		var startCall = stores.Orchestration.Single("StartRunAsync");
		await Assert.That(startCall.Arguments[0]).IsEqualTo("local-orch-user");
		await Assert.That(startCall.Arguments[1]).IsEqualTo("proj-orch");
		await Assert.That(startCall.Arguments[2]).IsEqualTo("orch-user");
		var startReq = (StartOrchestrationRunRequest)startCall.Arguments[3]!;
		await Assert.That(startReq.InitiativeId).IsEqualTo("INIT_1");
		await Assert.That(startReq.Phase).IsEqualTo("planning");
		await Assert.That(startReq.CurrentWave).IsEqualTo(1);
		await Assert.That(startReq.Summary).IsEqualTo("Starting");
		await Assert.That(startReq.HostLabel).IsEqualTo("dev-laptop");
		await Assert.That(startReq.WorkspaceLabel).IsEqualTo("agent-issues");
		await Assert.That(startReq.Force).IsTrue();

		var updateReq = (UpdateOrchestrationRunRequest)stores.Orchestration.Single("UpdateRunAsync").Arguments[3]!;
		await Assert.That(updateReq.RunId).IsEqualTo("ORUN_1");
		await Assert.That(updateReq.Phase).IsEqualTo("gap-check");
		await Assert.That(updateReq.CurrentWave).IsEqualTo(2);

		var finishReq = (FinishOrchestrationRunRequest)stores.Orchestration.Single("FinishRunAsync").Arguments[3]!;
		await Assert.That(finishReq.Status).IsEqualTo("completed");
		await Assert.That(finishReq.EndedBy).IsEqualTo("orchestrator");

		var stopReq = (StopOrchestrationRunRequest)stores.Orchestration.Single("StopRunAsync").Arguments[3]!;
		await Assert.That(stopReq.Idempotent).IsTrue();
		await Assert.That(stopReq.StopReason).IsEqualTo("Manual stop");

		var startSubReq = (StartOrchestrationSubRunRequest)stores.Orchestration.Single("StartSubRunAsync").Arguments[3]!;
		await Assert.That(startSubReq.Role).IsEqualTo("builder");
		await Assert.That(startSubReq.IssueId).IsEqualTo("ISS_1");

		var finishSubReq = (FinishOrchestrationSubRunRequest)stores.Orchestration.Single("FinishSubRunAsync").Arguments[3]!;
		await Assert.That(finishSubReq.SubRunId).IsEqualTo("OSUB_1");
		await Assert.That(finishSubReq.Status).IsEqualTo("completed");

		var getCall = stores.Orchestration.Single("GetRunAsync");
		await Assert.That(getCall.Arguments[0]).IsEqualTo("local-orch-user");
		await Assert.That(getCall.Arguments[1]).IsEqualTo("proj-orch");
		await Assert.That(getCall.Arguments[2]).IsEqualTo("ORUN_1");

		var listCalls = stores.Orchestration.CallsTo("ListRunsAsync");
		await Assert.That(listCalls.Count).IsEqualTo(2);
		var firstListReq = (ListOrchestrationRunsRequest)listCalls[0].Arguments[2]!;
		await Assert.That(firstListReq.InitiativeId).IsEqualTo("INIT_1");
		await Assert.That(firstListReq.Statuses).IsEquivalentTo(["running"]);
		await Assert.That(firstListReq.Limit).IsEqualTo(10);
		var secondListReq = (ListOrchestrationRunsRequest)listCalls[1].Arguments[2]!;
		await Assert.That(secondListReq.InitiativeId).IsNull();
		await Assert.That(secondListReq.Statuses).IsNull();
		await Assert.That(secondListReq.Limit).IsNull();
	}

	[Test]
	public async Task Domain_errors_and_bad_params_return_expected_json_rpc_error_payloads()
	{
		var stores = new FakeStores();
		stores.Orchestration
			.On("StartRunAsync", _ => throw new OrchestrationConflictError(
				"Initiative already has a running orchestration run.",
				"run-existing",
				"ORUN_EXISTING",
				"other-user",
				"2026-12-16T14:00:00.000Z",
				"2026-12-16T14:30:00.000Z"))
			.On("UpdateRunAsync", _ => throw new OrchestrationRunClosedError(
				"Orchestration run is already closed.",
				"run-1",
				"ORUN_1",
				"stopped"))
			.On("GetRunAsync", arguments => throw new OrchestrationException($"Orchestration run not found: {arguments[2]}"));
		await using var host = await TestApi.StartAsync(stores, "orch-user");

		var conflict = await TestApi.CallAsync(host, OrchestrationRpc.StartRunMethod, new { initiativeId = "INIT_1" });
		var closed = await TestApi.CallAsync(host, OrchestrationRpc.UpdateRunMethod, new { runId = "ORUN_1", summary = "late" });
		var notFound = await TestApi.CallAsync(host, OrchestrationRpc.GetRunMethod, new { runId = "ORUN_MISSING" });
		var storeCallsBeforeBadParams = stores.Orchestration.Calls.Count;
		var badParams = await TestApi.CallAsync(host, OrchestrationRpc.StartRunMethod, ArrayParameters);

		var conflictError = conflict.GetProperty("error");
		await Assert.That(conflictError.GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(conflictError.GetProperty("data").GetProperty("orchestrationConflict").GetBoolean()).IsTrue();
		await Assert.That(conflictError.GetProperty("data").GetProperty("existingRunId").GetString()).IsEqualTo("run-existing");
		await Assert.That(conflictError.GetProperty("data").GetProperty("existingRunReference").GetString()).IsEqualTo("ORUN_EXISTING");
		await Assert.That(conflictError.GetProperty("data").GetProperty("existingStartedBy").GetString()).IsEqualTo("other-user");

		var closedError = closed.GetProperty("error");
		await Assert.That(closedError.GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(closedError.GetProperty("data").GetProperty("orchestrationRunClosed").GetBoolean()).IsTrue();
		await Assert.That(closedError.GetProperty("data").GetProperty("runReference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(closedError.GetProperty("data").GetProperty("status").GetString()).IsEqualTo("stopped");

		var notFoundError = notFound.GetProperty("error");
		await Assert.That(notFoundError.GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(notFoundError.GetProperty("message").GetString()).IsEqualTo("Orchestration run not found: ORUN_MISSING");

		await Assert.That(badParams.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(badParams.GetProperty("error").GetProperty("message").GetString()).Contains("Invalid parameters");
		await Assert.That(stores.Orchestration.Calls.Count).IsEqualTo(storeCallsBeforeBadParams);
	}

	[Test]
	public async Task Reader_role_can_read_orchestration_runs_and_is_denied_writes()
	{
		var stores = new FakeStores();
		stores.Orchestration
			.Returns("GetRunAsync", SampleRun)
			.Returns("ListRunsAsync", new[] { SampleRun });
		var readerAuth = new FixedAuth(new ApiIdentity("tenant-1", "reader-user", Roles: [RpcMethodAccess.ReaderRole]));
		await using var host = await TestApi.StartAsync(stores, auth: readerAuth);

		var shown = await TestApi.ResultAsync(host, OrchestrationRpc.GetRunMethod, new { runId = "ORUN_1" });
		var listed = await TestApi.ResultAsync(host, OrchestrationRpc.ListRunsMethod);
		var startDenied = await TestApi.CallAsync(host, OrchestrationRpc.StartRunMethod, new { initiativeId = "INIT_1" });
		var stopDenied = await TestApi.CallAsync(host, OrchestrationRpc.StopRunMethod, new { runId = "ORUN_1" });

		await Assert.That(shown.GetProperty("reference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(listed.GetArrayLength()).IsEqualTo(1);
		await Assert.That(startDenied.GetProperty("error").GetProperty("message").GetString()).Contains(RpcMethodAccess.WriterRole);
		await Assert.That(stopDenied.GetProperty("error").GetProperty("message").GetString()).Contains(RpcMethodAccess.WriterRole);
	}

	private sealed class FixedAuth(ApiIdentity identity) : IAuthProvider
	{
		public object Metadata { get; } = new { provider = "test" };

		public bool RequiresLoopback => true;

		public ValueTask<ApiIdentity?> AuthenticateAsync(Microsoft.AspNetCore.Http.HttpContext context) => ValueTask.FromResult<ApiIdentity?>(identity);
	}
}
