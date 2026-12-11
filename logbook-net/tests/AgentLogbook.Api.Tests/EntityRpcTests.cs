using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Testing;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The JSON-RPC wire of the entity methods, through real HTTP requests against a real API host on fake stores. The tests check the parameters
/// that the host reads, the tenant and project that it passes, the shape of the answer and the mapping of errors. What the database does
/// with a request is checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class EntityRpcTests
{
	private static readonly string[] DraftOrActive = ["draft", "active"];

	private static readonly int[] ArrayParameters = [1, 2];

	/// <summary>The snapshot writer escapes angle brackets. The placeholders of the fixed values read better without the escape.</summary>
	private static string Unescaped(string json) => json.Replace("\\u003C", "<", StringComparison.Ordinal).Replace("\\u003E", ">", StringComparison.Ordinal);

	private const string CreatedInitiative = """
		{"id":"<guid-1>","reference":"<reference-1>","shortReference":"<short-reference-1>","createdBy":"<guid-2>","updatedBy":"<guid-2>","kind":"initiative","title":"Wire initiative","status":"draft",
		"category":null,"priority":null,"type":null,"revision":1,"contentHash":"<hash-1>","createdAt":"<timestamp-1>","updatedAt":"<timestamp-1>"}
		""";

	private const string IssueDetails = """
		{"entity":{"id":"<guid-1>","reference":"<reference-1>","shortReference":"<short-reference-1>","createdBy":"<guid-2>","updatedBy":"<guid-2>","kind":"issue","title":"Issue","status":"todo","body":"","bodySource":"authored",
		"category":null,"priority":null,"type":null,"revision":1,"contentHash":"<hash-1>","createdAt":"<timestamp-1>","updatedAt":"<timestamp-1>"},
		"incoming":[{"relationType":"tracks","entity":{"id":"<guid-3>","reference":"<reference-2>","shortReference":"<short-reference-2>","createdBy":"<guid-2>","updatedBy":"<guid-2>","kind":"initiative","title":"Initiative","status":"draft",
		"category":null,"priority":null,"type":null,"revision":1,"contentHash":"<hash-2>","createdAt":"<timestamp-2>","updatedAt":"<timestamp-2>"}}],
		"outgoing":[],"planEntries":[],"completionObservations":[],"currentCompletionObservation":null,"versionCoverage":[],
		"comments":{"comments":[],"users":[],"total":0,"nextBefore":null}}
		""";

	private const string InitiativeDetails = """
		{"entity":{"id":"<guid-1>","reference":"<reference-1>","shortReference":"<short-reference-1>","createdBy":"<guid-2>","updatedBy":"<guid-2>","kind":"initiative","title":"Initiative","status":"draft","body":"","bodySource":"authored",
		"category":null,"priority":null,"type":null,"revision":1,"contentHash":"<hash-1>","createdAt":"<timestamp-1>","updatedAt":"<timestamp-1>"},
		"incoming":[{"relationType":"contains","entity":{"id":"<guid-3>","reference":"<reference-2>","shortReference":"<short-reference-2>","createdBy":"system","updatedBy":"system","kind":"epic","title":"Default Epic","status":"active",
		"category":null,"priority":null,"type":null,"revision":1,"contentHash":"<hash-2>","createdAt":"<timestamp-2>","updatedAt":"<timestamp-2>"}}],
		"outgoing":[{"relationType":"tracks","entity":{"id":"<guid-4>","reference":"<reference-3>","shortReference":"<short-reference-3>","createdBy":"<guid-2>","updatedBy":"<guid-2>","kind":"issue","title":"Issue","status":"todo",
		"category":null,"priority":null,"type":null,"revision":1,"contentHash":"<hash-3>","createdAt":"<timestamp-3>","updatedAt":"<timestamp-3>"}}],
		"planEntries":[],"completionObservations":[],"currentCompletionObservation":null,"versionCoverage":[]}
		""";

	[Test]
	public async Task A_created_entity_has_the_summary_fields_with_json_nulls_and_no_body()
	{
		var stores = new FakeStores();
		stores.Entity.Returns("CreateAsync", Wire.Read<EntitySummary>(CreatedInitiative));
		await using var host = await TestApi.StartAsync(stores, "wire-user-1");

		var created = await TestApi.ResultAsync(host, EntityRpc.CreateMethod, new { kind = "initiative", title = "Wire initiative" });

		Snapshot.Json(created.GetRawText(), scrub: Unescaped);
		var request = (CreateEntityRequest)stores.Entity.Single("CreateAsync").Arguments[3]!;
		await Assert.That(request.Kind).IsEqualTo("initiative");
		await Assert.That(request.Title).IsEqualTo("Wire initiative");
	}

	[Test]
	public async Task Details_carry_comments_for_an_issue_only_and_keep_the_nulls_of_the_focus()
	{
		var stores = new FakeStores();
		stores.Entity.On("GetDetailsAsync", arguments => Wire.Read<EntityDetails>((string)arguments[2]! == "issue-ref" ? IssueDetails : InitiativeDetails));
		await using var host = await TestApi.StartAsync(stores, "wire-user-2");

		var issueDetails = await TestApi.ResultAsync(host, EntityRpc.GetDetailsMethod, new { entityId = "issue-ref" });
		var initiativeDetails = await TestApi.ResultAsync(host, EntityRpc.GetDetailsMethod, new { entityId = "initiative-ref" });

		Snapshot.Json(issueDetails.GetRawText(), name: "issue", scrub: Unescaped);
		Snapshot.Json(initiativeDetails.GetRawText(), name: "initiative", scrub: Unescaped);
	}

	[Test]
	public async Task A_query_passes_its_parameters_and_keeps_the_open_blockers_of_the_result_and_a_list_is_a_plain_array()
	{
		var stores = new FakeStores();
		stores.Entity
			.Returns("QueryAsync", Wire.Read<QueryEntitiesResult>("""{"entities":[{"id":"i1","kind":"issue"}],"total":1,"openBlockers":{"ref-1":["ref-2"]}}"""))
			.Returns("ListAsync", new[] { Wire.Read<EntitySummary>("""{"id":"i1","kind":"issue"}""") });
		await using var host = await TestApi.StartAsync(stores, "wire-user-3");

		var issues = await TestApi.ResultAsync(host, EntityRpc.QueryMethod, new { kind = "issue" });
		await TestApi.ResultAsync(host, EntityRpc.QueryMethod, new { kind = "initiative", statuses = DraftOrActive });
		var list = await TestApi.ResultAsync(host, EntityRpc.ListMethod, new { kind = "issue" });

		await Assert.That(issues.GetProperty("total").GetInt32()).IsEqualTo(1);
		await Assert.That(issues.GetProperty("openBlockers").GetProperty("ref-1")[0].GetString()).IsEqualTo("ref-2");
		await Assert.That(list.ValueKind).IsEqualTo(JsonValueKind.Array);
		await Assert.That(list.GetArrayLength()).IsEqualTo(1);
		var queries = stores.Entity.CallsTo("QueryAsync").Select(call => (QueryEntitiesRequest)call.Arguments[2]!).ToList();
		await Assert.That(queries[0].Kind).IsEqualTo("issue");
		await Assert.That(queries[0].Statuses).IsNull();
		await Assert.That(queries[1].Statuses).IsEquivalentTo(DraftOrActive);
		await Assert.That(stores.Entity.Single("ListAsync").Arguments[2]).IsEqualTo("issue");
	}

	[Test]
	public async Task A_workflow_failure_is_a_server_error_with_its_message_and_a_bad_params_value_is_refused()
	{
		var stores = new FakeStores();
		stores.Entity
			.On("CreateAsync", _ => throw new EntityException("Unknown entity kind: bogus"))
			.On("GetDetailsAsync", arguments => throw new EntityException($"Entity not found: {arguments[2]}"))
			.On("ListAsync", arguments => throw new EntityException($"Unknown entity kind: {arguments[2] ?? "undefined"}"));
		await using var host = await TestApi.StartAsync(stores, "wire-user-4");

		var unknownKind = await TestApi.CallAsync(host, EntityRpc.CreateMethod, new { kind = "bogus", title = "x" });
		var missing = await TestApi.CallAsync(host, EntityRpc.GetDetailsMethod, new { entityId = "missing" });
		var noParams = await TestApi.CallAsync(host, EntityRpc.ListMethod);
		var storeCallsBeforeBadParameters = stores.Entity.Calls.Count;
		var arrayParams = await TestApi.CallAsync(host, EntityRpc.CreateMethod, ArrayParameters);
		var wrongType = await TestApi.CallAsync(host, EntityRpc.CreateMethod, new { kind = 5, title = "x" });
		var nullCategory = await TestApi.CallAsync(host, EntityRpc.CreateMethod, new { kind = "issue", title = "x", category = (string?)null });

		await Assert.That(unknownKind.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(unknownKind.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Unknown entity kind: bogus");
		await Assert.That(missing.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Entity not found: missing");
		await Assert.That(noParams.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Unknown entity kind: undefined");
		await Assert.That(arrayParams.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid parameters for createEntity.");
		await Assert.That(wrongType.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid parameters for createEntity.");
		await Assert.That(nullCategory.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid entity category: null");
		await Assert.That(stores.Entity.Calls.Count).IsEqualTo(storeCallsBeforeBadParameters);
	}

	[Test]
	public async Task The_tenant_comes_from_the_login_and_the_project_from_the_header()
	{
		var stores = new FakeStores();
		stores.Entity
			.Returns("CreateAsync", Wire.Read<EntitySummary>("""{"id":"i1","kind":"initiative"}"""))
			.Returns("ListAsync", Array.Empty<EntitySummary>());
		await using var hostA = await TestApi.StartAsync(stores, "wire-tenant-a");
		await using var hostB = await TestApi.StartAsync(stores, "wire-tenant-b");

		await TestApi.ResultAsync(hostA, EntityRpc.CreateMethod, new { kind = "initiative", title = "A initiative", tenantId = "other" }, projectIdentity: "repo-one");
		await TestApi.ResultAsync(hostA, EntityRpc.ListMethod, new { kind = "initiative" }, projectIdentity: "repo-two");
		await TestApi.ResultAsync(hostB, EntityRpc.ListMethod, new { kind = "initiative" }, projectIdentity: "repo-one");

		var create = stores.Entity.Single("CreateAsync").Arguments;
		await Assert.That(create[0]).IsEqualTo("local-wire-tenant-a");
		await Assert.That(create[1]).IsEqualTo("repo-one");
		await Assert.That(create[2]).IsEqualTo("wire-tenant-a");
		var lists = stores.Entity.CallsTo("ListAsync");
		await Assert.That(lists[0].Arguments.Take(2).Select(argument => (string)argument!)).IsEquivalentTo(["local-wire-tenant-a", "repo-two"]);
		await Assert.That(lists[1].Arguments.Take(2).Select(argument => (string)argument!)).IsEquivalentTo(["local-wire-tenant-b", "repo-one"]);
	}

	[Test]
	public async Task Confirming_a_plan_over_the_wire_passes_the_digest_and_answers_the_result_or_the_stale_error_of_the_store()
	{
		var stores = new FakeStores();
		stores.Entity.On("ConfirmPlanAsync", arguments => ((ConfirmPlanRequest)arguments[3]!).SnapshotDigest switch
		{
			"stale" => throw new EntityException("Plan snapshot is stale."),
			"again" => Wire.Read<PlanConfirmationResult>("""{"entity":{"id":"plan-1","kind":"plan","status":"ready"},"previousStatus":"ready","confirmed":false}"""),
			_ => Wire.Read<PlanConfirmationResult>("""{"entity":{"id":"plan-1","kind":"plan","status":"ready"},"previousStatus":"in-progress","confirmed":true}"""),
		});
		await using var host = await TestApi.StartAsync(stores, "wire-user-confirm");

		var stale = await TestApi.CallAsync(host, PlanEntryRpc.ConfirmPlanMethod, new { planId = "plan-1", snapshotDigest = "stale" });
		var confirmed = await TestApi.ResultAsync(host, PlanEntryRpc.ConfirmPlanMethod, new { planId = "plan-1", snapshotDigest = "fresh" });
		var repeated = await TestApi.ResultAsync(host, PlanEntryRpc.ConfirmPlanMethod, new { planId = "plan-1", snapshotDigest = "again" });

		await Assert.That(stale.GetProperty("error").ToString()).Contains("Plan snapshot is stale");
		await Assert.That(confirmed.GetProperty("confirmed").GetBoolean()).IsTrue();
		await Assert.That(confirmed.GetProperty("previousStatus").GetString()).IsEqualTo("in-progress");
		await Assert.That(confirmed.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("ready");
		await Assert.That(repeated.GetProperty("confirmed").GetBoolean()).IsFalse();
		await Assert.That(repeated.GetProperty("previousStatus").GetString()).IsEqualTo("ready");
		var digests = stores.Entity.CallsTo("ConfirmPlanAsync").Select(call => ((ConfirmPlanRequest)call.Arguments[3]!).SnapshotDigest!);
		await Assert.That(digests).IsEquivalentTo(["stale", "fresh", "again"]);
	}
}
