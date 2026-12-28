using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The Project settings routes of the website under <c>/api/project-settings</c>.
/// Reads return the typed Project settings document; POST routes resolve and save Asana defaults or clear a provider section.
/// All routes delegate to the registered Project settings RPC methods so site and RPC behavior stay aligned.
/// </summary>
internal static partial class SiteRoutes
{
	private static void MapProjectSettingsReads(Action<string, SiteOperation, Func<SiteRequest, Task<IResult>>, Func<SiteRequest, IResult>?> mapRead)
	{
		mapRead("/api/project-settings",
			new SiteOperation(
				"Reads the non-secret Project settings for the selected project.",
				typeof(ProjectSettingsRecord),
				[typeof(SiteUnavailable)],
				[],
				Failure: typeof(SiteExternalTrackerError)),
			async site =>
			{
				if (site.Project is null)
				{
					return Json(Unavailable());
				}

				try
				{
					return Json(await site.CallAsync(ProjectSettingsRpc.GetMethod, null));
				}
				catch (RpcDomainException exception) when (!exception.Message.StartsWith("Entity not found", StringComparison.Ordinal))
				{
					return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
				}
			},
			null);
	}

	private static void MapProjectSettingsWrites(
		IEndpointRouteBuilder endpoints,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		MapProjectSettingsPost(
			endpoints,
			"/api/project-settings/asana",
			new SiteOperation(
				"Validates an Asana board and optional default column and saves cached Project settings defaults.",
				typeof(ProjectSettingsRecord),
				[],
				[],
				Body: typeof(SetProjectSettingsAsanaSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExecuteSetProjectSettingsAsanaPostAsync,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);

		MapProjectSettingsPost(
			endpoints,
			"/api/project-settings/clear",
			new SiteOperation(
				"Clears one external-tracker provider section from Project settings.",
				typeof(ProjectSettingsRecord),
				[],
				[],
				Body: typeof(ClearProjectSettingsProviderSiteRequest),
				Method: "POST",
				Failure: typeof(SiteExternalTrackerError)),
			ExecuteClearProjectSettingsProviderPostAsync,
			authProvider,
			stores,
			registry,
			logger,
			tenantRouter);
	}

	private static void MapProjectSettingsPost(
		IEndpointRouteBuilder endpoints,
		string path,
		SiteOperation operation,
		Func<HttpContext, string, ApiIdentity, ILogbookStores, RpcMethodRegistry, ILogger, LocalTenantRouter?, Task<IResult>> execute,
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
				? await execute(context, path, identity, stores, registry, logger, tenantRouter)
				: Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};

		endpoints.MapMethods(path, [HttpMethods.Post], handler).Describe(operation);
		endpoints.Map(path, handler);
	}

	private static async Task<IResult> ExecuteSetProjectSettingsAsanaPostAsync(
		HttpContext context,
		string path,
		ApiIdentity identity,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		if (DenyWrite(identity, ProjectSettingsRpc.SetAsanaMethod) is { } denied)
		{
			return denied;
		}

		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "Project settings tenant is not available.");
		}

		var project = Trimmed(query["project"]);
		if (project is null)
		{
			return Text(StatusCodes.Status400BadRequest, "Project is required.");
		}

		var body = await ReadBoundedBodyAsync(context.Request.Body, context.RequestAborted);
		if (body is null)
		{
			return Text(StatusCodes.Status400BadRequest, "Request body is too large.");
		}

		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(body);
		}
		catch (JsonException)
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid Project settings request.");
		}

		using (document)
		{
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				return Text(StatusCodes.Status400BadRequest, "Invalid Project settings request.");
			}

			try
			{
				ProjectSettingsContract.RejectSecrets(document.RootElement);
			}
			catch (ProjectSettingsException exception)
			{
				return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
			}

			var request = JsonNode.Parse(body) as JsonObject;
			var board = StringOf(request?["board"])?.Trim();
			if (string.IsNullOrEmpty(board))
			{
				return Text(StatusCodes.Status400BadRequest, "Asana board URL or GID is required.");
			}

			var parameters = new JsonObject { ["board"] = board };
			var defaultColumn = StringOf(request?["defaultColumn"])?.Trim();
			if (!string.IsNullOrEmpty(defaultColumn))
			{
				parameters["defaultColumn"] = defaultColumn;
			}

			if (document.RootElement.TryGetProperty("autoPush", out var autoPushElement) && autoPushElement.ValueKind != JsonValueKind.Null)
			{
				if (autoPushElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
				{
					return Text(StatusCodes.Status400BadRequest, "autoPush must be a boolean.");
				}

				parameters["autoPush"] = autoPushElement.GetBoolean();
			}

			var site = new SiteRequest(identity, project, query, stores, registry, context.RequestAborted);
			try
			{
				return Json(await site.CallAsync(ProjectSettingsRpc.SetAsanaMethod, parameters));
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
				return Text(StatusCodes.Status500InternalServerError, "Saving Project settings failed.");
			}
		}
	}

	private static async Task<IResult> ExecuteClearProjectSettingsProviderPostAsync(
		HttpContext context,
		string path,
		ApiIdentity identity,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ILogger logger,
		LocalTenantRouter? tenantRouter)
	{
		if (DenyWrite(identity, ProjectSettingsRpc.ClearProviderMethod) is { } denied)
		{
			return denied;
		}

		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			return Text(StatusCodes.Status400BadRequest, "Project settings tenant is not available.");
		}

		var project = Trimmed(query["project"]);
		if (project is null)
		{
			return Text(StatusCodes.Status400BadRequest, "Project is required.");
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
			return Text(StatusCodes.Status400BadRequest, "Invalid Project settings request.");
		}

		var request = parsed as JsonObject;
		var provider = StringOf(request?["provider"])?.Trim();
		if (string.IsNullOrEmpty(provider))
		{
			return Text(StatusCodes.Status400BadRequest, "Provider is required.");
		}

		var site = new SiteRequest(identity, project, query, stores, registry, context.RequestAborted);
		try
		{
			return Json(await site.CallAsync(ProjectSettingsRpc.ClearProviderMethod, new JsonObject { ["provider"] = provider }));
		}
		catch (RpcDomainException exception)
		{
			return ExternalTrackerFailure(StatusCodes.Status422UnprocessableEntity, exception.Message, exception.ErrorData);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, path);
			return Text(StatusCodes.Status500InternalServerError, "Clearing Project settings failed.");
		}
	}
}
