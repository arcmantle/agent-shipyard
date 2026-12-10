using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AgentLogbook.Api.Site;

/// <summary>
/// <c>POST /api/project-mutation</c>: one write RPC method of the website, answered as <c>{ "event": ..., "result": ... }</c>. The event names what the
/// write changed, as <c>change-events.ts</c> of the TypeScript release computes it: once before and once after the write, then merged.
/// The route accepts only the methods of <see cref="MutationMethods"/> that this release registers. A failed method answers HTTP 500 with its message as text.
/// </summary>
internal static partial class SiteRoutes
{
	private const int MaximumMutationBodyBytes = 5 * 1024 * 1024;

	private static readonly HashSet<string> MutationMethods = new(StringComparer.Ordinal)
	{
		"applyRelations", "archiveEntity", "createEntity", "createIssueComment", "createPlanEntry", "defineContextTerm", "deleteEntity", "deleteIssueComment",
		"deletePlanEntry", "forgetContextTerm", "linkEntities", "linkPlanEntryEntity", "moveEntity", "restoreContextRevision", "restoreContextTermRevision",
		"restoreEntityRevision", "setEntityBody", "unlinkEntities", "unlinkPlanEntryEntity", "updateEntity", "updateEntityStatus", "updateIssueComment",
		"updatePlanEntry", "upsertContext",
	};

	private static readonly HashSet<string> EntityEventMethods = new(StringComparer.Ordinal)
	{
		"archiveEntity", "createEntity", "deleteEntity", "moveEntity", "restoreEntityRevision", "setEntityBody", "updateEntity", "updateEntityStatus",
	};

	private static readonly HashSet<string> IssueCommentEventMethods = new(StringComparer.Ordinal) { "createIssueComment", "deleteIssueComment", "updateIssueComment" };

	private static readonly HashSet<string> PlanEntryEventMethods = new(StringComparer.Ordinal)
	{
		"createPlanEntry", "deletePlanEntry", "linkPlanEntryEntity", "unlinkPlanEntryEntity", "updatePlanEntry",
	};

	private static readonly HashSet<string> ContextEventMethods = new(StringComparer.Ordinal)
	{
		"defineContextTerm", "forgetContextTerm", "restoreContextRevision", "restoreContextTermRevision", "upsertContext",
	};

	private static readonly HashSet<string> StructuralRelationTypes = new(StringComparer.Ordinal) { "contains", "owns", "records", "tracks", "creates", "decomposes" };

	private static readonly HashSet<string> ProjectSummaryEntityKinds = new(StringComparer.Ordinal) { "epic", "initiative", "issue", "project", "userStory" };

	private static void MapProjectMutation(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, NpgsqlDataSource dataSource, RpcMethodRegistry registry, ILogger logger)
	{
		var changeEvents = ChangeEventBroadcaster.From(endpoints);
		Func<HttpContext, Task> handler = async context =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
				return;
			}

			var result = HttpMethods.IsPost(context.Request.Method)
				? await MutateAsync(context, identity, dataSource, registry, logger, changeEvents)
				: Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};

		// The POST route carries the contract. The route without a method answers every other method as text, as the TypeScript host does.
		endpoints.MapMethods("/api/project-mutation", [HttpMethods.Post], handler).Describe(new SiteOperation(
			"Runs one write method of the website and returns the change event of the write.",
			typeof(ProjectMutationResponse),
			[],
			[],
			Body: typeof(ProjectMutationRequest),
			Method: "POST"));
		endpoints.Map("/api/project-mutation", handler);
	}

	private static async Task<IResult> MutateAsync(HttpContext context, ApiIdentity identity, NpgsqlDataSource dataSource, RpcMethodRegistry registry, ILogger logger, ChangeEventBroadcaster changeEvents)
	{
		var body = await ReadBoundedBodyAsync(context.Request.Body, context.RequestAborted);
		if (body is null)
		{
			return Text(StatusCodes.Status400BadRequest, "Request body is too large.");
		}

		JsonNode? mutation;
		try
		{
			mutation = JsonNode.Parse(body);
		}
		catch (JsonException)
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid project mutation request.");
		}

		var request = mutation as JsonObject;
		var correlationId = StringOf(request?["correlationId"]);
		var method = StringOf(request?["method"]);
		if (string.IsNullOrEmpty(correlationId) || method is null || !MutationMethods.Contains(method) || !registry.TryGet(method, out _))
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid project mutation request.");
		}

		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (tenant is not null && tenant != identity.TenantId)
		{
			// This host has one tenant for each login: a write cannot name another.
			return Text(StatusCodes.Status500InternalServerError, "Project mutation failed.");
		}

		var site = new SiteRequest(identity, Trimmed(query["project"]), query, dataSource, registry, context.RequestAborted);
		var parameters = request!["params"];
		try
		{
			var before = await ChangeEventDetailsAsync(site, method, parameters, null, correlationId);
			var written = await site.CallAsync(method, parameters?.DeepClone());
			var after = await ChangeEventDetailsAsync(site, method, parameters, written, correlationId);
			var changeEvent = MergeChangeEvent(before, after);
			changeEvents.Publish(identity.TenantId, changeEvent.ToJsonString(RpcWire.JsonOptions));
			return Json(new JsonObject { ["event"] = changeEvent, ["result"] = written });
		}
		catch (RpcDomainException exception)
		{
			return Text(StatusCodes.Status500InternalServerError, exception.Message);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, "/api/project-mutation");
			return Text(StatusCodes.Status500InternalServerError, "Project mutation failed.");
		}
	}

	/// <summary>The body, or null when it is larger than the limit.</summary>
	private static async Task<byte[]?> ReadBoundedBodyAsync(Stream stream, CancellationToken cancellationToken)
	{
		using var buffer = new MemoryStream();
		var chunk = new byte[16 * 1024];
		int read;
		while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
		{
			if (buffer.Length + read > MaximumMutationBodyBytes)
			{
				return null;
			}

			buffer.Write(chunk, 0, read);
		}

		return buffer.ToArray();
	}

	private static IResult Text(int statusCode, string body) => Results.Text(body, "text/plain; charset=utf-8", statusCode: statusCode);

	private static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

	/// <summary>The distinct, non-empty strings among the nodes, in order.</summary>
	private static List<string> StringValues(params JsonNode?[] nodes) =>
		nodes.Select(StringOf).OfType<string>().Where(text => text.Length > 0).Distinct(StringComparer.Ordinal).ToList();

	private static JsonArray ToArray(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

	/// <summary>What one side of a write touches (<c>projectChangeEventForWrite</c> of the TypeScript release).</summary>
	private static async Task<JsonObject> ChangeEventDetailsAsync(SiteRequest site, string method, JsonNode? parameters, JsonNode? result, string correlationId)
	{
		var input = parameters as JsonObject ?? new JsonObject();
		var output = result as JsonObject ?? new JsonObject();
		var entityOutput = output["entity"] as JsonObject ?? output;
		var category = "unknown";
		var affectedEntityIds = new List<string>();
		var affectedEntityKinds = new List<string>();

		if (EntityEventMethods.Contains(method))
		{
			category = "entity";
			affectedEntityIds = StringValues(entityOutput["id"], input["entityId"]);
			affectedEntityKinds = StringValues(entityOutput["kind"], input["kind"]);
		}
		else if (IssueCommentEventMethods.Contains(method))
		{
			category = "issue-comment";
			affectedEntityIds = StringValues(output["issueId"], input["issueId"]);
		}
		else if (PlanEntryEventMethods.Contains(method))
		{
			category = "plan-entry";
			var planId = StringValues(output["planId"], input["planId"]).FirstOrDefault();
			if (planId is null && StringOf(input["entryId"]) is { } entryId)
			{
				try
				{
					planId = StringOf((await site.CallAsync(PlanEntryRpc.GetMethod, new JsonObject { ["entryId"] = entryId }))?["planId"]);
				}
				catch (Exception exception) when (exception is not OperationCanceledException)
				{
					// A deleted Plan entry can only use scope captured before the write.
				}
			}

			affectedEntityIds = StringValues(planId is null ? null : JsonValue.Create(planId), input["targetId"]);
		}
		else if (method is "linkEntities" or "unlinkEntities")
		{
			category = "relation";
			affectedEntityIds = StringValues(input["fromId"], input["toId"]);
		}
		else if (ContextEventMethods.Contains(method))
		{
			category = "context";
			affectedEntityIds = StringValues(input["scopeRef"]);
		}
		else if (method == "applyRelations")
		{
			category = "bulk";
		}

		var (scopeKinds, initiativeIds) = await ResolveEntityScopesAsync(site, affectedEntityIds);
		var allKinds = affectedEntityKinds.Concat(scopeKinds).Distinct(StringComparer.Ordinal).ToList();
		var affectsProjectSummary = category == "entity"
			? allKinds.Any(ProjectSummaryEntityKinds.Contains)
			: category == "relation" && StringOf(input["relationType"]) is { } relationType && StructuralRelationTypes.Contains(relationType);
		var details = new JsonObject
		{
			["affectedEntityIds"] = ToArray(affectedEntityIds),
			["affectedEntityKinds"] = ToArray(allKinds),
			["affectedInitiativeIds"] = ToArray(initiativeIds),
			["affectsProjectSummary"] = affectsProjectSummary,
			["category"] = category,
		};
		if (site.Project is not null)
		{
			details["projectId"] = site.Project;
		}

		details["correlationId"] = correlationId;
		return details;
	}

	/// <summary>The kinds of the named entities and the initiatives that own them, found through the structural incoming relations.</summary>
	private static async Task<(List<string> EntityKinds, List<string> InitiativeIds)> ResolveEntityScopesAsync(SiteRequest site, List<string> entityIds)
	{
		var roots = entityIds.ToHashSet(StringComparer.Ordinal);
		var kinds = new List<string>();
		var initiatives = new List<string>();
		var visited = new HashSet<string>(StringComparer.Ordinal);
		var pending = new Queue<string>(entityIds);
		while (pending.Count > 0)
		{
			var entityId = pending.Dequeue();
			if (!visited.Add(entityId))
			{
				continue;
			}

			JsonNode? details;
			try
			{
				details = await site.CallAsync(EntityRpc.GetDetailsMethod, new JsonObject { ["entityId"] = entityId });
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				// Deleted records and external scope references cannot always be resolved.
				continue;
			}

			var entity = details?["entity"];
			var kind = StringOf(entity?["kind"]);
			if (kind is not null && roots.Contains(entityId) && !kinds.Contains(kind))
			{
				kinds.Add(kind);
			}

			if (kind == "initiative")
			{
				if (StringOf(entity?["id"]) is { } initiativeId && !initiatives.Contains(initiativeId))
				{
					initiatives.Add(initiativeId);
				}

				continue;
			}

			foreach (var relation in details?["incoming"] as JsonArray ?? [])
			{
				if (StringOf(relation?["relationType"]) is { } relationType && StructuralRelationTypes.Contains(relationType) && StringOf(relation?["entity"]?["id"]) is { } ownerId)
				{
					pending.Enqueue(ownerId);
				}
			}
		}

		return (kinds, initiatives);
	}

	/// <summary>The event of a write: the union of what both sides touch, with the time and the type (<c>mergeProjectChangeEventDetails</c>).</summary>
	private static JsonObject MergeChangeEvent(JsonObject before, JsonObject after)
	{
		List<string> Union(string name) => StringValues([.. (JsonArray)before[name]!, .. (JsonArray)after[name]!]);
		var merged = new JsonObject
		{
			["affectedEntityIds"] = ToArray(Union("affectedEntityIds")),
			["affectedEntityKinds"] = ToArray(Union("affectedEntityKinds")),
			["affectedInitiativeIds"] = ToArray(Union("affectedInitiativeIds")),
			["affectsProjectSummary"] = before["affectsProjectSummary"]!.GetValue<bool>() || after["affectsProjectSummary"]!.GetValue<bool>(),
			["category"] = after["category"]!.GetValue<string>(),
			["correlationId"] = after["correlationId"]!.GetValue<string>(),
		};
		if ((StringOf(after["projectId"]) ?? StringOf(before["projectId"])) is { } projectId)
		{
			merged["projectId"] = projectId;
		}

		merged["at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
		merged["type"] = "snapshot-changed";
		return merged;
	}
}
