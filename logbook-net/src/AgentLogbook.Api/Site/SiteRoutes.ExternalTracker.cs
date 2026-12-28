using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The External-tracker sync routes of the website under <c>/api/external-tracker</c>.
/// Reads return link status and dry-run Progress summary previews; POST routes link, relink, unlink, and push manually.
/// All routes delegate to the registered External-tracker RPC methods so site and RPC behavior stay aligned.
/// </summary>
internal static partial class SiteRoutes
{
	private static void MapExternalTrackerReads(Action<string, SiteOperation, Func<SiteRequest, Task<IResult>>, Func<SiteRequest, IResult>?> mapRead)
	{
		mapRead("/api/external-tracker/link",
			new SiteOperation(
				"Reads the External-tracker link status for one initiative of the selected project.",
				typeof(ExternalTrackerLinkShowResult),
				[typeof(SiteUnavailable)],
				[new("initiative", true, "The initiative ID, reference, or short reference."), new("provider", false, "The external tracker provider. Defaults to asana.")],
				Failure: typeof(SiteExternalTrackerError)),
			async site =>
			{
				var initiative = Trimmed(site.Query["initiative"]);
				if (initiative is null)
				{
					return Invalid("Invalid external-tracker link request.");
				}

				if (!await site.HasSelectedProjectEntityAsync("initiative", initiative))
				{
					return Json(Unavailable());
				}

				var parameters = new JsonObject { ["initiativeId"] = initiative };
				if (Trimmed(site.Query["provider"]) is { } provider)
				{
					parameters["provider"] = provider;
				}

				try
				{
					return Json(await site.CallAsync(ExternalTrackerLinkRpc.GetMethod, parameters));
				}
				catch (RpcDomainException exception) when (!exception.Message.StartsWith("Entity not found", StringComparison.Ordinal))
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
				}
			},
			null);

		mapRead("/api/external-tracker/preview",
			new SiteOperation(
				"Previews the projected Progress summary for one initiative in dry-run mode without writing to the external tracker.",
				typeof(ExternalTrackerProgressPreviewResult),
				[typeof(SiteUnavailable)],
				[new("initiative", true, "The initiative ID, reference, or short reference."), new("provider", false, "The external tracker provider. Defaults to asana.")],
				Failure: typeof(SiteExternalTrackerError)),
			async site =>
			{
				var initiative = Trimmed(site.Query["initiative"]);
				if (initiative is null)
				{
					return Invalid("Invalid external-tracker preview request.");
				}

				if (!await site.HasSelectedProjectEntityAsync("initiative", initiative))
				{
					return Json(Unavailable());
				}

				var parameters = new JsonObject { ["initiativeId"] = initiative };
				if (Trimmed(site.Query["provider"]) is { } provider)
				{
					parameters["provider"] = provider;
				}

				try
				{
					return Json(await site.CallAsync(ExternalTrackerLinkRpc.PreviewMethod, parameters));
				}
				catch (RpcDomainException exception) when (!exception.Message.StartsWith("Entity not found", StringComparison.Ordinal))
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
				}
			},
			null);

		mapRead("/api/external-tracker/credential-status",
			new SiteOperation(
				"Reads non-secret credential configuration status for an external tracker provider without exposing any token value.",
				typeof(ExternalTrackerCredentialStatusResult),
				[typeof(SiteUnavailable)],
				[new("provider", false, "The external tracker provider. Defaults to asana.")],
				Failure: typeof(SiteExternalTrackerError)),
			async site =>
			{
				var parameters = new JsonObject();
				if (Trimmed(site.Query["provider"]) is { } provider)
				{
					parameters["provider"] = provider;
				}

				try
				{
					return Json(await site.CallAsync(ExternalTrackerLinkRpc.GetCredentialStatusMethod, parameters, withProject: false));
				}
				catch (RpcDomainException exception) when (!exception.Message.StartsWith("Entity not found", StringComparison.Ordinal))
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
				}
				catch (AsanaCredentialException exception)
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message);
				}
			},
			null);

		mapRead("/api/external-tracker/boards",
			new SiteOperation(
				"Lists live boards accessible to the configured external tracker credential.",
				typeof(ExternalTrackerBoardsResult),
				[typeof(SiteUnavailable)],
				[new("provider", false, "The external tracker provider. Defaults to asana."), new("workspaceGid", false, "Optional Asana workspace GID filter.")],
				Failure: typeof(SiteExternalTrackerError)),
			async site =>
			{
				var parameters = new JsonObject();
				if (Trimmed(site.Query["provider"]) is { } provider)
				{
					parameters["provider"] = provider;
				}

				if (Trimmed(site.Query["workspaceGid"]) is { } workspaceGid)
				{
					parameters["workspaceGid"] = workspaceGid;
				}

				try
				{
					return Json(await site.CallAsync(ExternalTrackerLinkRpc.ListBoardsMethod, parameters, withProject: false));
				}
				catch (RpcDomainException exception) when (!exception.Message.StartsWith("Entity not found", StringComparison.Ordinal))
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
				}
				catch (AsanaCredentialException exception)
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message);
				}
			},
			null);

		mapRead("/api/external-tracker/sections",
			new SiteOperation(
				"Resolves an external tracker board URL or GID and lists its live sections (columns).",
				typeof(ExternalTrackerSectionsResult),
				[typeof(SiteUnavailable)],
				[new("board", true, "The Asana board URL or numeric GID."), new("provider", false, "The external tracker provider. Defaults to asana.")],
				Failure: typeof(SiteExternalTrackerError)),
			async site =>
			{
				var board = Trimmed(site.Query["board"]);
				if (board is null)
				{
					return Invalid("Asana board URL or GID is required.");
				}

				var parameters = new JsonObject { ["board"] = board };
				if (Trimmed(site.Query["provider"]) is { } provider)
				{
					parameters["provider"] = provider;
				}

				try
				{
					return Json(await site.CallAsync(ExternalTrackerLinkRpc.ListSectionsMethod, parameters, withProject: false));
				}
				catch (RpcDomainException exception) when (!exception.Message.StartsWith("Entity not found", StringComparison.Ordinal))
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
				}
				catch (AsanaCredentialException exception)
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message);
				}
			},
			null);
	}

	private static void MapExternalTrackerWrites(
		IEndpointRouteBuilder endpoints,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		MapExternalTrackerPost(
			endpoints,
			"/api/external-tracker/link",
			new SiteOperation(
				"Links an initiative to a verified external parent task.",
				typeof(ExternalTrackerLinkResult),
				[],
				[],
				Body: typeof(ExternalTrackerLinkSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExternalTrackerLinkRpc.LinkMethod,
			requireTarget: true,
			allowColumn: false,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);

		MapExternalTrackerPost(
			endpoints,
			"/api/external-tracker/relink",
			new SiteOperation(
				"Relinks an already linked initiative to a new verified external parent task.",
				typeof(ExternalTrackerLinkResult),
				[],
				[],
				Body: typeof(ExternalTrackerLinkSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExternalTrackerLinkRpc.RelinkMethod,
			requireTarget: true,
			allowColumn: false,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);

		MapExternalTrackerPost(
			endpoints,
			"/api/external-tracker/unlink",
			new SiteOperation(
				"Unlinks an initiative from an external tracker without modifying the external tracker.",
				typeof(ExternalTrackerUnlinkResult),
				[],
				[],
				Body: typeof(ExternalTrackerInitiativeSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExternalTrackerLinkRpc.UnlinkMethod,
			requireTarget: false,
			allowColumn: false,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);

		MapExternalTrackerPost(
			endpoints,
			"/api/external-tracker/push",
			new SiteOperation(
				"Pushes the initiative Progress summary to its Managed tracker subtask in the external tracker.",
				typeof(ExternalTrackerProgressPushResult),
				[],
				[],
				Body: typeof(ExternalTrackerInitiativeSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExternalTrackerLinkRpc.PushMethod,
			requireTarget: false,
			allowColumn: false,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);

		MapExternalTrackerPost(
			endpoints,
			"/api/external-tracker/push-to-board",
			new SiteOperation(
				"Creates a parent task in the configured external tracker board, saves the External-tracker link, and pushes the Managed tracker subtask in one action.",
				typeof(ExternalTrackerPushToBoardResult),
				[],
				[],
				Body: typeof(ExternalTrackerPushToBoardSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExternalTrackerLinkRpc.PushToBoardMethod,
			requireTarget: false,
			allowColumn: true,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);
	}

	private static void MapExternalTrackerPost(
		IEndpointRouteBuilder endpoints,
		string path,
		SiteOperation operation,
		string rpcMethod,
		bool requireTarget,
		bool allowColumn,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		Func<HttpContext, Task> handler = async context =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
				return;
			}

			var result = HttpMethods.IsPost(context.Request.Method)
				? await ExecuteExternalTrackerPostAsync(context, path, rpcMethod, requireTarget, allowColumn, identity, stores, registry, logger, tenantRouter)
				: Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};

		endpoints.MapMethods(path, [HttpMethods.Post], handler).Describe(operation);
		endpoints.Map(path, handler);
	}

	private static async Task<IResult> ExecuteExternalTrackerPostAsync(
		HttpContext context,
		string path,
		string rpcMethod,
		bool requireTarget,
		bool allowColumn,
		ApiIdentity identity,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		if (DenyWrite(identity, rpcMethod) is { } denied)
		{
			return denied;
		}

		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "External-tracker tenant is not available.");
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
			return Text(StatusCodes.Status400BadRequest, "Invalid external-tracker request.");
		}

		var request = parsed as JsonObject;
		var initiativeId = StringOf(request?["initiativeId"])?.Trim();
		if (string.IsNullOrEmpty(initiativeId))
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid external-tracker request.");
		}

		var parameters = new JsonObject { ["initiativeId"] = initiativeId };
		if (requireTarget)
		{
			var target = StringOf(request?["target"])?.Trim();
			if (string.IsNullOrEmpty(target))
			{
				return Text(StatusCodes.Status400BadRequest, "Invalid external-tracker request.");
			}

			parameters["target"] = target;
		}

		if (allowColumn)
		{
			var column = StringOf(request?["column"])?.Trim();
			if (!string.IsNullOrEmpty(column))
			{
				parameters["column"] = column;
			}
		}

		var provider = StringOf(request?["provider"])?.Trim();
		if (!string.IsNullOrEmpty(provider))
		{
			parameters["provider"] = provider;
		}

		var site = new SiteRequest(identity, Trimmed(query["project"]), query, stores, registry, context.RequestAborted);
		try
		{
			if (!await site.HasSelectedProjectEntityAsync("initiative", initiativeId))
			{
				return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, "Initiative not found in the selected project.");
			}

			var written = await site.CallAsync(rpcMethod, parameters);
			return Json(written);
		}
		catch (ExternalTrackerLinkConflictError exception)
		{
			return ExternalTrackerFailure(StatusCodes.Status409Conflict, exception.Message, exception.ErrorData);
		}
		catch (RpcDomainException exception)
		{
			return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
		}
		catch (AsanaCredentialException exception)
		{
			return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, path);
			return Text(StatusCodes.Status500InternalServerError, "External-tracker sync failed.");
		}
	}

	private static IResult ExternalTrackerFailure(int statusCode, string message, object? errorData = null)
	{
		var payload = new JsonObject { ["error"] = message };
		if (errorData is not null)
		{
			payload["data"] = JsonSerializer.SerializeToNode(errorData, RpcWire.JsonOptions);
		}

		return Results.Text($"{payload.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: statusCode);
	}
}
