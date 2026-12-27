using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The project group routes of the website under <c>/api/project-groups</c>.
/// All routes delegate to the registered project group RPC methods and broadcast tenant-wide
/// <c>snapshot-changed</c> events on mutations so connected site clients refresh project discovery.
/// </summary>
internal static partial class SiteRoutes
{
	private static void MapProjectGroupReads(Action<string, SiteOperation, Func<SiteRequest, Task<IResult>>, Func<SiteRequest, IResult>?> mapRead)
	{
		mapRead("/api/project-groups",
			new SiteOperation(
				"Lists all tenant-scoped project groups ordered by sort order and name.",
				typeof(ProjectGroupsResponse),
				[typeof(SiteUnavailable)],
				[]),
			async site =>
			{
				var groups = await site.CallAsync(ProjectGroupRpc.ListMethod, null, withProject: false);
				return Json(new JsonObject { ["groups"] = groups });
			},
			null);
	}

	private static void MapProjectGroupWrites(
		IEndpointRouteBuilder endpoints,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		var changeEvents = ChangeEventBroadcaster.From(endpoints);

		MapProjectGroupPost(
			endpoints,
			"/api/project-groups/create",
			ProjectGroupRpc.CreateMethod,
			new SiteOperation(
				"Creates a tenant-scoped project group and broadcasts a snapshot-changed event.",
				typeof(ProjectGroupMutationResponse),
				[],
				[],
				Body: typeof(CreateProjectGroupRpcRequest),
				Method: "POST",
				Failure: typeof(SiteProjectGroupError)),
			authProvider,
			stores,
			registry,
			logger,
			changeEvents,
			tenantRouter);

		MapProjectGroupPost(
			endpoints,
			"/api/project-groups/edit",
			ProjectGroupRpc.EditMethod,
			new SiteOperation(
				"Edits a tenant-scoped project group and broadcasts a snapshot-changed event.",
				typeof(ProjectGroupMutationResponse),
				[],
				[],
				Body: typeof(EditProjectGroupRpcRequest),
				Method: "POST",
				Failure: typeof(SiteProjectGroupError)),
			authProvider,
			stores,
			registry,
			logger,
			changeEvents,
			tenantRouter);

		MapProjectGroupPost(
			endpoints,
			"/api/project-groups/delete",
			ProjectGroupRpc.DeleteMethod,
			new SiteOperation(
				"Deletes a tenant-scoped project group, re-parents direct child groups, and unassigns its member projects.",
				typeof(DeleteProjectGroupMutationResponse),
				[],
				[],
				Body: typeof(DeleteProjectGroupRpcRequest),
				Method: "POST",
				Failure: typeof(SiteProjectGroupError)),
			authProvider,
			stores,
			registry,
			logger,
			changeEvents,
			tenantRouter);

		MapProjectGroupPost(
			endpoints,
			"/api/project-groups/assign",
			ProjectGroupRpc.AssignMethod,
			new SiteOperation(
				"Assigns a project to a project group, moving it from any previous group.",
				typeof(ProjectGroupMutationResponse),
				[],
				[],
				Body: typeof(AssignProjectGroupRpcRequest),
				Method: "POST",
				Failure: typeof(SiteProjectGroupError)),
			authProvider,
			stores,
			registry,
			logger,
			changeEvents,
			tenantRouter);

		MapProjectGroupPost(
			endpoints,
			"/api/project-groups/unassign",
			ProjectGroupRpc.UnassignMethod,
			new SiteOperation(
				"Unassigns a project from its current project group.",
				typeof(UnassignProjectGroupMutationResponse),
				[],
				[],
				Body: typeof(UnassignProjectGroupRpcRequest),
				Method: "POST",
				Failure: typeof(SiteProjectGroupError)),
			authProvider,
			stores,
			registry,
			logger,
			changeEvents,
			tenantRouter);

		MapProjectGroupIconRoutes(
			endpoints,
			authProvider,
			stores,
			logger,
			changeEvents,
			tenantRouter);
	}

	private static void MapProjectGroupIconRoutes(
		IEndpointRouteBuilder endpoints,
		IAuthProvider authProvider,
		ILogbookStores stores,
		ILogger logger,
		ChangeEventBroadcaster changeEvents,
		LocalTenantRouter? tenantRouter)
	{
		const string iconPath = "/api/project-groups/{id:guid}/icon";

		endpoints.MapGet(iconPath, async (Guid id, HttpContext context) =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				context.Response.Headers.CacheControl = "no-store";
				await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
				return;
			}

			var tenant = Trimmed(context.Request.Query["tenant"]);
			if (IsOtherTenant(tenant, identity, tenantRouter))
			{
				context.Response.Headers.CacheControl = "no-store";
				await Results.NotFound().ExecuteAsync(context);
				return;
			}

			try
			{
				var icon = await stores.ProjectGroups.GetCustomIconAsync(identity.TenantId, id.ToString("D"), context.RequestAborted);
				if (icon is null || icon.Bytes.Length == 0)
				{
					context.Response.Headers.CacheControl = "no-store";
					await Results.NotFound().ExecuteAsync(context);
					return;
				}

				context.Response.Headers.XContentTypeOptions = "nosniff";
				var version = Trimmed(context.Request.Query["v"]);
				context.Response.Headers.CacheControl = string.Equals(version, icon.Hash, StringComparison.Ordinal)
					? "private, max-age=31536000, immutable"
					: "no-store";
				context.Response.StatusCode = StatusCodes.Status200OK;
				context.Response.ContentType = icon.ContentType;
				context.Response.ContentLength = icon.Bytes.Length;
				await context.Response.Body.WriteAsync(icon.Bytes, context.RequestAborted);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				LogRouteFailed(logger, exception, iconPath);
				context.Response.Headers.CacheControl = "no-store";
				await Text(StatusCodes.Status500InternalServerError, "Project group icon request failed.").ExecuteAsync(context);
			}
		})
			.Describe(new SiteOperation(
				"Streams the uploaded custom icon image of a project group.",
				typeof(byte[]),
				[],
				[new("v", false, "Optional customIconHash cache-buster token.")],
				Method: "GET",
				ContentType: "application/octet-stream"))
			.Produces(StatusCodes.Status404NotFound);

		endpoints.MapPost(iconPath, async (Guid id, HttpContext context) =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				context.Response.Headers.CacheControl = "no-store";
				await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
				return;
			}

			var result = DenyProjectGroupIconWrite(identity)
				?? await ExecuteProjectGroupIconUploadAsync(context, id, iconPath, identity, stores, logger, changeEvents, tenantRouter);
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		})
			.DisableAntiforgery()
			.Describe(new SiteOperation(
				"Uploads a custom icon image (max 1 MB) for a project group and broadcasts a snapshot-changed event.",
				typeof(ProjectGroupMutationResponse),
				[],
				[],
				Body: typeof(IFormFile),
				Method: "POST",
				Failure: typeof(SiteProjectGroupError),
				RequestContentType: "multipart/form-data"))
			.Produces<SiteProjectGroupError>(StatusCodes.Status403Forbidden)
			.Produces<SiteProjectGroupError>(StatusCodes.Status404NotFound)
			.Produces<SiteProjectGroupError>(StatusCodes.Status413PayloadTooLarge);

		endpoints.MapDelete(iconPath, async (Guid id, HttpContext context) =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				context.Response.Headers.CacheControl = "no-store";
				await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
				return;
			}

			var result = DenyProjectGroupIconWrite(identity)
				?? await ExecuteProjectGroupIconDeleteAsync(context, id, iconPath, identity, stores, logger, changeEvents, tenantRouter);
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		})
			.Describe(new SiteOperation(
				"Removes the custom icon image of a project group and broadcasts a snapshot-changed event when removed.",
				typeof(ProjectGroupMutationResponse),
				[],
				[],
				Method: "DELETE",
				Failure: typeof(SiteProjectGroupError)))
			.Produces<SiteProjectGroupError>(StatusCodes.Status403Forbidden)
			.Produces<SiteProjectGroupError>(StatusCodes.Status404NotFound);
	}

	// The icon routes write to the store without an RPC method, so they apply the role of a project group edit here.
	private static IResult? DenyProjectGroupIconWrite(ApiIdentity identity)
	{
		try
		{
			RpcMethodAccess.Require(identity, ProjectGroupRpc.EditMethod);
			return null;
		}
		catch (RpcAccessDeniedException exception)
		{
			return ProjectGroupFailure(StatusCodes.Status403Forbidden, exception);
		}
	}

	private static async Task<IResult> ExecuteProjectGroupIconUploadAsync(
		HttpContext context,
		Guid id,
		string path,
		ApiIdentity identity,
		ILogbookStores stores,
		ILogger logger,
		ChangeEventBroadcaster changeEvents,
		LocalTenantRouter? tenantRouter)
	{
		var tenant = Trimmed(context.Request.Query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "Project group tenant is not available.");
		}

		if (!context.Request.HasFormContentType)
		{
			return ProjectGroupError(StatusCodes.Status400BadRequest, "Expected multipart/form-data upload with an image file.");
		}

		IFormCollection form;
		try
		{
			form = await context.Request.ReadFormAsync(context.RequestAborted);
		}
		catch (InvalidDataException ex) when (ex.Message.Contains("length limit", StringComparison.OrdinalIgnoreCase))
		{
			return ProjectGroupError(StatusCodes.Status413PayloadTooLarge, "Custom icon exceeds maximum allowed size (1 MB).");
		}
		catch (InvalidDataException)
		{
			return ProjectGroupError(StatusCodes.Status400BadRequest, "Invalid multipart form upload.");
		}

		var file = form.Files.Count > 0 ? form.Files[0] : null;
		if (file is null || file.Length == 0)
		{
			return ProjectGroupError(StatusCodes.Status422UnprocessableEntity, "Custom icon image data is required.");
		}

		if (file.Length > ProjectGroupContract.MaxCustomIconBytes)
		{
			return ProjectGroupError(StatusCodes.Status413PayloadTooLarge, "Custom icon exceeds maximum allowed size (1 MB).");
		}

		await using var uploadStream = file.OpenReadStream();
		var (payloadBytes, tooLarge) = await ReadBoundedBytesAsync(uploadStream, ProjectGroupContract.MaxCustomIconBytes, context.RequestAborted);
		if (tooLarge)
		{
			return ProjectGroupError(StatusCodes.Status413PayloadTooLarge, "Custom icon exceeds maximum allowed size (1 MB).");
		}

		if (payloadBytes is null || payloadBytes.Length == 0)
		{
			return ProjectGroupError(StatusCodes.Status422UnprocessableEntity, "Custom icon image data is required.");
		}

		var correlationId = Trimmed(form["correlationId"]) ?? $"site-group-icon-{Guid.NewGuid():N}";
		try
		{
			var validated = ProjectGroupContract.ValidateCustomIcon(file.ContentType, payloadBytes);
			var updated = await stores.ProjectGroups.SetCustomIconAsync(
				identity.TenantId,
				id.ToString("D"),
				validated.ContentType,
				validated.Bytes,
				context.RequestAborted);

			var changeEvent = BuildProjectGroupChangeEvent(updated, correlationId);
			changeEvents.Publish(LocalTenantRouter.ScopeKey(tenantRouter, identity), changeEvent.ToJsonString(RpcWire.JsonOptions));

			return Json(new JsonObject
			{
				["event"] = changeEvent,
				["result"] = JsonSerializer.SerializeToNode(updated, RpcWire.JsonOptions),
			});
		}
		catch (ProjectGroupException exception) when (IsProjectGroupNotFound(exception))
		{
			return ProjectGroupFailure(StatusCodes.Status404NotFound, exception);
		}
		catch (RpcDomainException exception)
		{
			return ProjectGroupFailure(StatusCodes.Status422UnprocessableEntity, exception);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, path);
			return Text(StatusCodes.Status500InternalServerError, "Project group icon upload failed.");
		}
	}

	private static async Task<IResult> ExecuteProjectGroupIconDeleteAsync(
		HttpContext context,
		Guid id,
		string path,
		ApiIdentity identity,
		ILogbookStores stores,
		ILogger logger,
		ChangeEventBroadcaster changeEvents,
		LocalTenantRouter? tenantRouter)
	{
		var tenant = Trimmed(context.Request.Query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "Project group tenant is not available.");
		}

		var correlationId = Trimmed(context.Request.Query["correlationId"]) ?? $"site-group-icon-{Guid.NewGuid():N}";
		try
		{
			var deleted = await stores.ProjectGroups.DeleteCustomIconAsync(
				identity.TenantId,
				id.ToString("D"),
				context.RequestAborted);

			var changeEvent = BuildProjectGroupChangeEvent(deleted.Group, correlationId);
			if (deleted.Removed)
			{
				changeEvents.Publish(LocalTenantRouter.ScopeKey(tenantRouter, identity), changeEvent.ToJsonString(RpcWire.JsonOptions));
			}

			return Json(new JsonObject
			{
				["event"] = changeEvent,
				["result"] = JsonSerializer.SerializeToNode(deleted.Group, RpcWire.JsonOptions),
			});
		}
		catch (ProjectGroupException exception) when (IsProjectGroupNotFound(exception))
		{
			return ProjectGroupFailure(StatusCodes.Status404NotFound, exception);
		}
		catch (RpcDomainException exception)
		{
			return ProjectGroupFailure(StatusCodes.Status422UnprocessableEntity, exception);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, path);
			return Text(StatusCodes.Status500InternalServerError, "Project group icon delete failed.");
		}
	}

	private static bool IsProjectGroupNotFound(ProjectGroupException exception) =>
		exception.Message.EndsWith("was not found.", StringComparison.Ordinal);

	private static JsonObject BuildProjectGroupChangeEvent(ProjectGroupRecord group, string correlationId)
	{
		var affectedEntityIds = new JsonArray();
		foreach (var projectId in group.ProjectIds)
		{
			affectedEntityIds.Add((JsonNode?)JsonValue.Create(projectId));
		}

		return new JsonObject
		{
			["affectedEntityIds"] = affectedEntityIds,
			["affectedEntityKinds"] = new JsonArray { "project" },
			["affectedInitiativeIds"] = new JsonArray(),
			["affectsProjectSummary"] = true,
			["category"] = "entity",
			["correlationId"] = correlationId,
			["at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
			["type"] = "snapshot-changed",
		};
	}

	private static IResult ProjectGroupError(int statusCode, string message)
	{
		var payload = new JsonObject { ["error"] = message };
		return Results.Text($"{payload.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: statusCode);
	}

	private static async Task<(byte[]? Bytes, bool TooLarge)> ReadBoundedBytesAsync(
		Stream stream,
		int maxBytes,
		CancellationToken cancellationToken)
	{
		using var memory = new MemoryStream();
		var buffer = new byte[16 * 1024];
		var total = 0;
		while (true)
		{
			var read = await stream.ReadAsync(buffer, cancellationToken);
			if (read == 0)
			{
				return (memory.ToArray(), false);
			}

			total += read;
			if (total > maxBytes)
			{
				return (null, true);
			}

			memory.Write(buffer, 0, read);
		}
	}

	private static void MapProjectGroupPost(
		IEndpointRouteBuilder endpoints,
		string path,
		string rpcMethod,
		SiteOperation operation,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		ChangeEventBroadcaster changeEvents,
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
				? await ExecuteProjectGroupPostAsync(context, path, rpcMethod, identity, stores, registry, logger, changeEvents, tenantRouter)
				: Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};

		endpoints.MapMethods(path, [HttpMethods.Post], handler).Describe(operation);
		endpoints.Map(path, handler);
	}

	private static async Task<IResult> ExecuteProjectGroupPostAsync(
		HttpContext context,
		string path,
		string rpcMethod,
		ApiIdentity identity,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		ChangeEventBroadcaster changeEvents,
		LocalTenantRouter? tenantRouter)
	{
		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "Project group tenant is not available.");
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
			return Text(StatusCodes.Status400BadRequest, "Invalid project group request.");
		}

		if (parsed is not JsonObject parameters)
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid project group request.");
		}

		var correlationId = StringOf(parameters["correlationId"])?.Trim();
		if (string.IsNullOrEmpty(correlationId))
		{
			correlationId = $"site-group-{Guid.NewGuid():N}";
		}

		var project = Trimmed(query["project"]);
		var scope = new ProjectChangeEvents.RpcScope(identity, project, stores, registry, context.RequestAborted);
		try
		{
			var before = await ProjectChangeEvents.CaptureAsync(scope, rpcMethod, parameters, null, correlationId, projectId: null);
			var written = await scope.CallAsync(rpcMethod, parameters.DeepClone());
			var after = await ProjectChangeEvents.CaptureAsync(scope, rpcMethod, parameters, written, correlationId, projectId: null);
			var changeEvent = ProjectChangeEvents.Merge(before, after);
			if (ProjectChangeEvents.ShouldPublish(rpcMethod, written))
			{
				changeEvents.Publish(LocalTenantRouter.ScopeKey(tenantRouter, identity), changeEvent.ToJsonString(RpcWire.JsonOptions));
			}

			return Json(new JsonObject { ["event"] = changeEvent, ["result"] = written });
		}
		catch (RpcDomainException exception)
		{
			return ProjectGroupFailure(StatusCodes.Status422UnprocessableEntity, exception);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, path);
			return Text(StatusCodes.Status500InternalServerError, "Project group request failed.");
		}
	}

	private static IResult ProjectGroupFailure(int statusCode, RpcDomainException exception)
	{
		var payload = new JsonObject { ["error"] = exception.Message };
		if (exception.ErrorData is not null)
		{
			payload["data"] = JsonSerializer.SerializeToNode(exception.ErrorData, RpcWire.JsonOptions);
		}

		return Results.Text($"{payload.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: statusCode);
	}
}
