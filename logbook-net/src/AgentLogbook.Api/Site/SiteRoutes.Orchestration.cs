using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The orchestration routes of the website under <c>/api/orchestration</c>.
/// Reads serve project-level active and recent runs (default 50), initiative-level runs and sub-runs (default 20), and single run detail.
/// </summary>
internal static partial class SiteRoutes
{
	private const int DefaultProjectRunsLimit = 50;
	private const int DefaultInitiativeRunsLimit = 20;
	private const int MaxOrchestrationRunsLimit = 200;

	private static void MapOrchestrationReads(Action<string, SiteOperation, Func<SiteRequest, Task<IResult>>, Func<SiteRequest, IResult>?> mapRead)
	{
		mapRead("/api/orchestration/runs",
			new SiteOperation(
				"Lists active and recent orchestration runs of the selected project (latest 50 by default).",
				typeof(OrchestrationRunsResponse),
				[typeof(SiteUnavailable)],
				[new("limit", false, "Maximum number of runs to return (1 to 200). Defaults to 50.")]),
			async site =>
			{
				if (!TryParseOrchestrationLimit(site.Query["limit"], DefaultProjectRunsLimit, out var limit))
				{
					return Invalid("Invalid orchestration runs limit.");
				}

				var runs = await site.CallAsync(OrchestrationRpc.ListRunsMethod, new JsonObject { ["limit"] = limit });
				return Json(new JsonObject { ["runs"] = runs });
			},
			null);

		mapRead("/api/orchestration/initiative-runs",
			new SiteOperation(
				"Lists active and recent orchestration runs and sub-runs of one initiative of the selected project (latest 20 by default).",
				typeof(OrchestrationRunsResponse),
				[typeof(SiteUnavailable)],
				[new("initiative", true, "The initiative ID, reference, or short reference."), new("limit", false, "Maximum number of runs to return (1 to 200). Defaults to 20.")]),
			async site =>
			{
				var initiative = Trimmed(site.Query["initiative"]);
				if (initiative is null)
				{
					return Invalid("Invalid initiative orchestration runs request.");
				}

				if (!TryParseOrchestrationLimit(site.Query["limit"], DefaultInitiativeRunsLimit, out var limit))
				{
					return Invalid("Invalid orchestration runs limit.");
				}

				if (!await site.HasSelectedProjectEntityAsync("initiative", initiative))
				{
					return Json(Unavailable());
				}

				var runs = await site.CallAsync(OrchestrationRpc.ListRunsMethod, new JsonObject { ["initiativeId"] = initiative, ["limit"] = limit });
				return Json(new JsonObject { ["runs"] = runs });
			},
			null);

		mapRead("/api/orchestration/run",
			new SiteOperation(
				"Reads one orchestration run and its sub-runs of the selected project.",
				typeof(OrchestrationRunRecord),
				[typeof(SiteUnavailable)],
				[new("run", true, "The orchestration run ID or ORUN reference.")]),
			async site =>
			{
				var run = Trimmed(site.Query["run"]);
				if (run is null)
				{
					return Invalid("Invalid orchestration run request.");
				}

				return Json(await site.CallAsync(OrchestrationRpc.GetRunMethod, new JsonObject { ["runId"] = run }));
			},
			null);
	}

	private static void MapOrchestrationStop(
		IEndpointRouteBuilder endpoints,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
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
				? await StopOrchestrationRunAsync(context, identity, stores, registry, logger, changeEvents, tenantRouter)
				: Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};

		endpoints.MapMethods("/api/orchestration/stop", [HttpMethods.Post], handler).Describe(new SiteOperation(
			"Performs a tracker-only stop on an active orchestration run and broadcasts a snapshot-changed event.",
			typeof(OrchestrationStopResponse),
			[],
			[],
			Body: typeof(StopOrchestrationRunSiteRequest),
			Method: "POST",
			Failure: typeof(SiteOrchestrationError)));
		endpoints.Map("/api/orchestration/stop", handler);
	}

	private static async Task<IResult> StopOrchestrationRunAsync(
		HttpContext context,
		ApiIdentity identity,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		ChangeEventBroadcaster changeEvents,
		LocalTenantRouter? tenantRouter)
	{
		if (DenyWrite(identity, OrchestrationRpc.StopRunMethod) is { } denied)
		{
			return denied;
		}

		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "Orchestration tenant is not available.");
		}

		var body = await ReadBoundedBodyAsync(context.Request.Body, context.RequestAborted);
		if (body is null)
		{
			return Text(StatusCodes.Status400BadRequest, "Request body is too large.");
		}

		JsonNode? parsed;
		try
		{
			parsed = JsonNode.Parse(body);
		}
		catch (JsonException)
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid orchestration stop request.");
		}

		var request = parsed as JsonObject;
		var runId = StringOf(request?["runId"])?.Trim();
		if (string.IsNullOrEmpty(runId))
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid orchestration stop request.");
		}

		var statusNode = request?["status"];
		var status = StringOf(statusNode)?.Trim();
		if (statusNode is not null && (status is null || !OrchestrationRules.IsStopRunStatus(status)))
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid orchestration stop request.");
		}

		var stopReason = StringOf(request?["stopReason"])?.Trim();
		var correlationId = StringOf(request?["correlationId"])?.Trim();
		if (string.IsNullOrEmpty(correlationId))
		{
			correlationId = $"site-stop-{Guid.NewGuid():N}";
		}

		var stopParams = new JsonObject
		{
			["runId"] = runId,
			["status"] = string.IsNullOrEmpty(status) ? "stopped" : status,
			["endedBy"] = "user",
		};
		if (!string.IsNullOrEmpty(stopReason))
		{
			stopParams["stopReason"] = stopReason;
		}

		var project = Trimmed(query["project"]);
		var scope = new ProjectChangeEvents.RpcScope(identity, project, stores, registry, context.RequestAborted);
		try
		{
			var before = await ProjectChangeEvents.CaptureAsync(scope, OrchestrationRpc.StopRunMethod, stopParams, null, correlationId, project);
			var written = await scope.CallAsync(OrchestrationRpc.StopRunMethod, stopParams.DeepClone());
			var after = await ProjectChangeEvents.CaptureAsync(scope, OrchestrationRpc.StopRunMethod, stopParams, written, correlationId, project);
			var changeEvent = ProjectChangeEvents.Merge(before, after);
			changeEvents.Publish(LocalTenantRouter.ScopeKey(tenantRouter, identity), changeEvent.ToJsonString(RpcWire.JsonOptions));
			return Json(new JsonObject { ["event"] = changeEvent, ["result"] = written });
		}
		catch (OrchestrationRunClosedError exception)
		{
			return OrchestrationFailure(StatusCodes.Status409Conflict, exception);
		}
		catch (RpcDomainException exception)
		{
			return OrchestrationFailure(StatusCodes.Status422UnprocessableEntity, exception);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, "/api/orchestration/stop");
			return Text(StatusCodes.Status500InternalServerError, "Orchestration stop failed.");
		}
	}

	private static IResult OrchestrationFailure(int statusCode, RpcDomainException exception)
	{
		var payload = new JsonObject { ["error"] = exception.Message };
		if (exception.ErrorData is not null)
		{
			payload["data"] = JsonSerializer.SerializeToNode(exception.ErrorData, RpcWire.JsonOptions);
		}

		return Results.Text($"{payload.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: statusCode);
	}

	private static bool TryParseOrchestrationLimit(Microsoft.Extensions.Primitives.StringValues values, int defaultLimit, out int limit)
	{
		var raw = Trimmed(values);
		if (raw is null)
		{
			limit = defaultLimit;
			return true;
		}

		return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out limit)
			&& limit is >= 1 and <= MaxOrchestrationRunsLimit;
	}
}
