using System.Text.Json;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests.Orchestration;

public class OrchestrationContractTests
{
	private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

	[Test]
	[Arguments(ReferenceKind.OrchestrationRun, "ORUN", "orchestrationRun")]
	[Arguments(ReferenceKind.OrchestrationSubRun, "OSUB", "orchestrationSubRun")]
	public async Task Orchestration_references_encode_and_decode_as_non_entity_kinds(ReferenceKind kind, string prefix, string wireName)
	{
		const string stableId = "2c400689-d23e-4842-b49e-10af331a9af6";

		var encoded = CanonicalReference.Encode(kind, stableId);
		var decoded = CanonicalReference.Decode(encoded);

		await Assert.That(ReferenceKinds.IsEntityKind(kind)).IsFalse();
		await Assert.That(ReferenceKinds.ToPrefix(kind)).IsEqualTo(prefix);
		await Assert.That(ReferenceKinds.ToWireName(kind)).IsEqualTo(wireName);
		await Assert.That(ReferenceKinds.FromWireName(wireName)).IsEqualTo(kind);
		await Assert.That(encoded.StartsWith(prefix + "_", StringComparison.Ordinal)).IsTrue();
		await Assert.That(decoded).IsEqualTo(new DecodedReference(kind, stableId));
	}

	[Test]
	[Arguments(null, 45)]
	[Arguments("", 45)]
	[Arguments("   ", 45)]
	[Arguments("0", 45)]
	[Arguments("-10", 45)]
	[Arguments("abc", 45)]
	[Arguments("15", 15)]
	[Arguments(" 90 ", 90)]
	public async Task Stale_threshold_defaults_to_45_minutes_and_parses_positive_integers(string? raw, int expectedMinutes)
	{
		await Assert.That(OrchestrationRules.ResolveStaleThreshold(raw)).IsEqualTo(TimeSpan.FromMinutes(expectedMinutes));
	}

	[Test]
	public async Task Only_running_runs_past_the_inactivity_threshold_are_stale()
	{
		var threshold = TimeSpan.FromMinutes(45);
		var now = new DateTimeOffset(2026, 12, 16, 16, 0, 0, TimeSpan.Zero);

		await Assert.That(OrchestrationRules.IsStale("running", "2026-12-16T15:15:00.000Z", now, threshold)).IsFalse();
		await Assert.That(OrchestrationRules.IsStale("running", "2026-12-16T15:14:59.000Z", now, threshold)).IsTrue();
		await Assert.That(OrchestrationRules.IsStale("blocked", "2026-12-16T12:00:00.000Z", now, threshold)).IsFalse();
		await Assert.That(OrchestrationRules.IsStale("completed", "2026-12-16T12:00:00.000Z", now, threshold)).IsFalse();
		await Assert.That(OrchestrationRules.IsStale("stopped", "2026-12-16T12:00:00.000Z", now, threshold)).IsFalse();
		await Assert.That(OrchestrationRules.IsStale("cancelled", "2026-12-16T12:00:00.000Z", now, threshold)).IsFalse();
	}

	[Test]
	public async Task Run_and_sub_run_domain_values_match_the_contract()
	{
		foreach (var status in new[] { "running", "blocked", "completed", "stopped", "cancelled" })
		{
			await Assert.That(OrchestrationRules.IsRunStatus(status)).IsTrue();
		}

		await Assert.That(OrchestrationRules.IsRunStatus("active")).IsFalse();
		await Assert.That(OrchestrationRules.IsClosedRunStatus("running")).IsFalse();
		await Assert.That(OrchestrationRules.IsClosedRunStatus("blocked")).IsTrue();

		foreach (var phase in new[] { "planning", "executing", "gap-check", "completeness-check" })
		{
			await Assert.That(OrchestrationRules.IsPhase(phase)).IsTrue();
		}

		await Assert.That(OrchestrationRules.IsPhase("done")).IsFalse();

		foreach (var endedBy in new[] { "orchestrator", "stop-hook", "user", "superseded" })
		{
			await Assert.That(OrchestrationRules.IsEndedBy(endedBy)).IsTrue();
		}

		await Assert.That(OrchestrationRules.IsEndedBy("system")).IsFalse();

		foreach (var role in new[] { "builder", "gap-checker", "completeness-checker" })
		{
			await Assert.That(OrchestrationRules.IsSubRunRole(role)).IsTrue();
		}

		await Assert.That(OrchestrationRules.IsSubRunRole("reviewer")).IsFalse();

		foreach (var subStatus in new[] { "running", "completed", "blocked", "failed", "cancelled" })
		{
			await Assert.That(OrchestrationRules.IsSubRunStatus(subStatus)).IsTrue();
		}

		await Assert.That(OrchestrationRules.IsSubRunStatus("stopped")).IsFalse();
	}

	[Test]
	public async Task Rpc_error_mapper_maps_orchestration_conflict_and_closed_run_errors()
	{
		var conflict = new OrchestrationConflictError(
			"An orchestration run is already active.",
			"2c400689-d23e-4842-b49e-10af331a9af6",
			"ORUN_1C8038KMHY911B97GGNWSHN6QP",
			"alice",
			"2026-12-16T15:00:00.000Z",
			"2026-12-16T15:05:00.000Z");
		var conflictData = JsonSerializer.SerializeToElement(conflict.ErrorData, WebJson);
		var mappedConflict = RpcErrorMapper.Map(new RpcErrorObject(-32000, conflict.Message, conflictData));

		await Assert.That(mappedConflict).IsTypeOf<OrchestrationConflictRpcException>();
		var conflictEx = (OrchestrationConflictRpcException)mappedConflict;
		await Assert.That(conflictEx.ExistingRunReference).IsEqualTo("ORUN_1C8038KMHY911B97GGNWSHN6QP");
		await Assert.That(conflictEx.ExistingStartedBy).IsEqualTo("alice");
		await Assert.That(conflictEx.ExistingStartedAt).IsEqualTo("2026-12-16T15:00:00.000Z");
		await Assert.That(conflictEx.ExistingLastActivityAt).IsEqualTo("2026-12-16T15:05:00.000Z");

		var closed = new OrchestrationRunClosedError(
			"Orchestration run already closed: ORUN_1C8038KMHY911B97GGNWSHN6QP (stopped).",
			"2c400689-d23e-4842-b49e-10af331a9af6",
			"ORUN_1C8038KMHY911B97GGNWSHN6QP",
			"stopped");
		var closedData = JsonSerializer.SerializeToElement(closed.ErrorData, WebJson);
		var mappedClosed = RpcErrorMapper.Map(new RpcErrorObject(-32000, closed.Message, closedData));

		await Assert.That(mappedClosed).IsTypeOf<OrchestrationRunClosedRpcException>();
		var closedEx = (OrchestrationRunClosedRpcException)mappedClosed;
		await Assert.That(closedEx.RunReference).IsEqualTo("ORUN_1C8038KMHY911B97GGNWSHN6QP");
		await Assert.That(closedEx.Status).IsEqualTo("stopped");
	}
}
