using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client.Tests;

public class OrchestrationHttpStoreTests
{
	private static readonly string[] RunningAndBlocked = ["running", "blocked"];

	private const string RunJson = """
		{"id":"run-1","reference":"ORUN_1","initiativeId":"init-1","initiativeReference":"INIT_1","status":"running","stale":false,"phase":"executing","currentWave":1,"summary":"Wave 1","stopReason":null,"hostLabel":"laptop","workspaceLabel":"repo","startedBy":"user-1","startedAt":"2026-12-16T15:00:00.000Z","lastActivityAt":"2026-12-16T15:05:00.000Z","endedAt":null,"endedBy":null,"stoppedBy":null,"subRuns":[{"id":"sub-1","reference":"OSUB_1","runId":"run-1","role":"builder","issueId":"iss-1","issueReference":"ISS_1","wave":1,"status":"running","summary":"Working","startedAt":"2026-12-16T15:01:00.000Z","endedAt":null}]}
		""";

	private const string SubRunJson = """
		{"id":"sub-1","reference":"OSUB_1","runId":"run-1","role":"builder","issueId":"iss-1","issueReference":"ISS_1","wave":1,"status":"completed","summary":"Done","startedAt":"2026-12-16T15:01:00.000Z","endedAt":"2026-12-16T15:04:00.000Z"}
		""";

	[Test]
	public async Task All_orchestration_methods_call_post_rpc_with_typed_params_and_deserialize_results()
	{
		await using var server = await RpcTestServer.StartAsync();
		server.Answer = request =>
		{
			using var doc = JsonDocument.Parse(request.Body);
			var method = doc.RootElement.GetProperty("method").GetString();
			var resultJson = method switch
			{
				OrchestrationRpc.StartSubRunMethod or OrchestrationRpc.FinishSubRunMethod => SubRunJson,
				OrchestrationRpc.ListRunsMethod => $"[{RunJson}]",
				_ => RunJson,
			};
			return (200, $$$"""{"jsonrpc":"2.0","id":"x","result":{{{resultJson}}}}""");
		};

		// Cloud-mode options (bearer token + project identity) and local-mode options (no bearer token) both use POST /rpc.
		using var cloudStore = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			BearerToken = "cloud-token",
			ProjectIdentity = "proj-cloud",
		});
		using var localStore = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = server.Url,
			ProjectIdentity = "proj-local",
		});

		var started = await cloudStore.StartOrchestrationRunAsync(new StartOrchestrationRunRequest
		{
			InitiativeId = "INIT_1",
			Phase = "planning",
			CurrentWave = 1,
			Summary = "Start",
			HostLabel = "laptop",
			WorkspaceLabel = "repo",
			Force = true,
		});
		var updated = await cloudStore.UpdateOrchestrationRunAsync(new UpdateOrchestrationRunRequest
		{
			RunId = "ORUN_1",
			Phase = "executing",
			CurrentWave = 2,
			Summary = "Wave 2",
		});
		var finished = await cloudStore.FinishOrchestrationRunAsync(new FinishOrchestrationRunRequest
		{
			RunId = "ORUN_1",
			Status = "completed",
			Summary = "Done",
			EndedBy = "orchestrator",
		});
		var stopped = await localStore.StopOrchestrationRunAsync(new StopOrchestrationRunRequest
		{
			RunId = "ORUN_1",
			Status = "stopped",
			StopReason = "User stop",
			EndedBy = "user",
			Idempotent = true,
		});
		var subStarted = await cloudStore.StartOrchestrationSubRunAsync(new StartOrchestrationSubRunRequest
		{
			RunId = "ORUN_1",
			Role = "builder",
			IssueId = "ISS_1",
			Wave = 1,
			Summary = "Working",
		});
		var subFinished = await cloudStore.FinishOrchestrationSubRunAsync(new FinishOrchestrationSubRunRequest
		{
			RunId = "ORUN_1",
			SubRunId = "OSUB_1",
			Status = "completed",
			Summary = "Done",
		});
		var shown = await localStore.GetOrchestrationRunAsync("ORUN_1");
		var listedFiltered = await cloudStore.ListOrchestrationRunsAsync(new ListOrchestrationRunsRequest
		{
			InitiativeId = "INIT_1",
			Statuses = RunningAndBlocked,
			Limit = 20,
		});
		var listedDefault = await localStore.ListOrchestrationRunsAsync();

		await Assert.That(started.Reference).IsEqualTo("ORUN_1");
		await Assert.That(started.SubRuns.Count).IsEqualTo(1);
		await Assert.That(updated.Reference).IsEqualTo("ORUN_1");
		await Assert.That(finished.Reference).IsEqualTo("ORUN_1");
		await Assert.That(stopped.Reference).IsEqualTo("ORUN_1");
		await Assert.That(subStarted.Reference).IsEqualTo("OSUB_1");
		await Assert.That(subFinished.Status).IsEqualTo("completed");
		await Assert.That(shown.Reference).IsEqualTo("ORUN_1");
		await Assert.That(listedFiltered.Count).IsEqualTo(1);
		await Assert.That(listedDefault.Count).IsEqualTo(1);

		await Assert.That(server.Requests.Count).IsEqualTo(9);
		await Assert.That(server.Requests[0].Headers["authorization"]).IsEqualTo("Bearer cloud-token");
		await Assert.That(server.Requests[0].Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("proj-cloud");
		await Assert.That(server.Requests[3].Headers.ContainsKey("authorization")).IsFalse();
		await Assert.That(server.Requests[3].Headers[RpcWire.ProjectIdentityHeader]).IsEqualTo("proj-local");

		var methods = server.Requests.Select(request => JsonElement.Parse(request.Body).GetProperty("method").GetString()!).ToList();
		await Assert.That(methods).IsEquivalentTo([
			OrchestrationRpc.StartRunMethod,
			OrchestrationRpc.UpdateRunMethod,
			OrchestrationRpc.FinishRunMethod,
			OrchestrationRpc.StopRunMethod,
			OrchestrationRpc.StartSubRunMethod,
			OrchestrationRpc.FinishSubRunMethod,
			OrchestrationRpc.GetRunMethod,
			OrchestrationRpc.ListRunsMethod,
			OrchestrationRpc.ListRunsMethod,
		]);

		using var getBody = JsonDocument.Parse(server.Requests[6].Body);
		await Assert.That(getBody.RootElement.GetProperty("params").GetProperty("runId").GetString()).IsEqualTo("ORUN_1");
		using var listFilteredBody = JsonDocument.Parse(server.Requests[7].Body);
		await Assert.That(listFilteredBody.RootElement.GetProperty("params").GetProperty("initiativeId").GetString()).IsEqualTo("INIT_1");
		await Assert.That(listFilteredBody.RootElement.GetProperty("params").GetProperty("limit").GetInt32()).IsEqualTo(20);
		using var listDefaultBody = JsonDocument.Parse(server.Requests[8].Body);
		await Assert.That(listDefaultBody.RootElement.TryGetProperty("params", out _)).IsFalse();
	}

	[Test]
	public async Task Orchestration_conflict_closed_run_and_not_found_errors_map_to_expected_exceptions()
	{
		await using var server = await RpcTestServer.StartAsync();
		using var store = new HttpStore(new HttpStoreOptions { BaseUrl = server.Url });

		server.Answer = _ => (200, """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Active run exists","data":{"orchestrationConflict":true,"existingRunId":"run-9","existingRunReference":"ORUN_9","existingStartedBy":"alice","existingStartedAt":"2026-12-16T14:00:00.000Z","existingLastActivityAt":"2026-12-16T14:30:00.000Z"}}}""");
		var conflict = await Assert.That(async () => await store.StartOrchestrationRunAsync(new StartOrchestrationRunRequest { InitiativeId = "INIT_1" }))
			.Throws<OrchestrationConflictRpcException>();
		await Assert.That(conflict!.ExistingRunId).IsEqualTo("run-9");
		await Assert.That(conflict.ExistingRunReference).IsEqualTo("ORUN_9");
		await Assert.That(conflict.ExistingStartedBy).IsEqualTo("alice");
		await Assert.That(conflict.ExistingStartedAt).IsEqualTo("2026-12-16T14:00:00.000Z");
		await Assert.That(conflict.ExistingLastActivityAt).IsEqualTo("2026-12-16T14:30:00.000Z");

		server.Answer = _ => (200, """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Run already closed","data":{"orchestrationRunClosed":true,"runId":"run-1","runReference":"ORUN_1","status":"stopped"}}}""");
		var closed = await Assert.That(async () => await store.UpdateOrchestrationRunAsync(new UpdateOrchestrationRunRequest { RunId = "ORUN_1", Summary = "late" }))
			.Throws<OrchestrationRunClosedRpcException>();
		await Assert.That(closed!.RunId).IsEqualTo("run-1");
		await Assert.That(closed.RunReference).IsEqualTo("ORUN_1");
		await Assert.That(closed.Status).IsEqualTo("stopped");

		server.Answer = _ => (200, """{"jsonrpc":"2.0","id":"x","error":{"code":-32000,"message":"Orchestration run not found: ORUN_404"}}""");
		var notFound = await Assert.That(async () => await store.GetOrchestrationRunAsync("ORUN_404"))
			.Throws<RpcServerException>();
		await Assert.That(notFound!.Code).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(notFound.Message).IsEqualTo("Orchestration run not found: ORUN_404");
	}
}
