using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.ControlDatabase;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The tenant and membership routes of the hosted website under <c>/api/tenants</c>. Each route calls its RPC method, which
/// authorizes the request: a role that is too low is HTTP 403, and a refused operation HTTP 422. The query parameter
/// <c>target</c> and the body property <c>tenant</c> name the tenant to manage; without it, that is the tenant of the request.
/// </summary>
internal static partial class SiteRoutes
{
	private static readonly SiteQueryParameter TargetTenant = new("target", false, "The tenant to manage, by ID or slug. Without it, the tenant of the request.");

	public static void MapTenantManagement(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, ILogbookStores stores, RpcMethodRegistry registry)
	{
		var logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AgentLogbook.Api.Site");

		void Read(string path, string method, string summary, Type result, params SiteQueryParameter[] query) => MapRoute(
			path, method, new SiteOperation(summary, result, [typeof(SiteUnavailable)], query));

		void Write(string path, string method, string summary, Type body, Type result) => MapRoute(
			path, method, new SiteOperation(summary, result, [], [], Body: body, Method: "POST"));

		void MapRoute(string path, string method, SiteOperation operation)
		{
			var isWrite = operation.Method == "POST";
			Func<HttpContext, Task> handler = async context =>
			{
				var identity = await authProvider.AuthenticateAsync(context);
				if (identity is null)
				{
					await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
					return;
				}

				var result = isWrite && !HttpMethods.IsPost(context.Request.Method)
					? Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed")
					: await ExecuteTenantRouteAsync(context, path, method, isWrite, new SiteRequest(identity, null, context.Request.Query, stores, registry, context.RequestAborted), identity, logger);
				context.Response.Headers.CacheControl = "no-store";
				await result.ExecuteAsync(context);
			};

			endpoints.MapMethods(path, [operation.Method], handler)
				.Describe(operation)
				.Produces<SiteError>(StatusCodes.Status403Forbidden)
				.Produces<SiteError>(StatusCodes.Status422UnprocessableEntity);
			if (isWrite)
			{
				endpoints.Map(path, handler);
			}
		}

		Read("/api/tenants", HostedTenantRpc.ListAccessibleMethod,
			"Lists the active tenants of the login with its role in each.", typeof(AccessibleTenantsResult));
		Read("/api/tenants/instance", HostedTenantRpc.ListInstanceMethod,
			"Lists every tenant of the instance for an instance admin.", typeof(IReadOnlyList<HostedTenantRecord>),
			new SiteQueryParameter("status", false, "active or archived. Without it, every tenant."));
		Read("/api/tenants/users", HostedTenantRpc.ListKnownUsersMethod,
			"Lists the users who have signed in, for an admin of the tenant.", typeof(IReadOnlyList<KnownUserRecord>), TargetTenant);
		Read("/api/tenants/members", HostedTenantRpc.ListMembersMethod,
			"Lists the members and pending pre-assignments of a tenant.", typeof(TenantMembersResult), TargetTenant);

		Write("/api/tenants/create", HostedTenantRpc.CreateSharedMethod,
			"Creates a shared tenant.", typeof(CreateSharedTenantRequest), typeof(HostedTenantRecord));
		Write("/api/tenants/register-dedicated", HostedTenantRpc.RegisterDedicatedMethod,
			"Registers a tenant on a database that an operator created.", typeof(RegisterDedicatedTenantRequest), typeof(HostedTenantRecord));
		Write("/api/tenants/archive", HostedTenantRpc.ArchiveMethod,
			"Archives a tenant. Its data stays.", typeof(TenantTargetRequest), typeof(HostedTenantRecord));
		Write("/api/tenants/reenable", HostedTenantRpc.ReenableMethod,
			"Enables an archived tenant again.", typeof(TenantTargetRequest), typeof(HostedTenantRecord));
		Write("/api/tenants/update", HostedTenantRpc.UpdateMethod,
			"Updates the slug or display name of a tenant.", typeof(UpdateTenantRequest), typeof(HostedTenantRecord));
		Write("/api/tenants/members/add", HostedTenantRpc.AddMemberMethod,
			"Adds a known user to a tenant, or pre-assigns a user who has not signed in.", typeof(AddTenantMemberRequest), typeof(AddTenantMemberResult));
		Write("/api/tenants/members/role", HostedTenantRpc.SetMemberRoleMethod,
			"Changes the role of a member.", typeof(SetTenantMemberRoleRequest), typeof(TenantMemberRoleResult));
		Write("/api/tenants/members/remove", HostedTenantRpc.RemoveMemberMethod,
			"Removes a member. The records of the user stay.", typeof(RemoveTenantMemberRequest), typeof(TenantRemovalResult));
		Write("/api/tenants/preassignments/remove", HostedTenantRpc.RemovePreassignmentMethod,
			"Removes a pending pre-assignment.", typeof(RemoveTenantPreassignmentRequest), typeof(TenantRemovalResult));

		Read("/api/access-request", HostedTenantRpc.GetAccessRequestStatusMethod,
			"Reads the current user's access-request approval status and optional note.", typeof(AccessRequestRecord));
		Write("/api/access-request/note", HostedTenantRpc.UpdateAccessRequestNoteMethod,
			"Submits or updates the optional short request note while the user's access request is pending.", typeof(UpdateAccessRequestNoteRequest), typeof(AccessRequestRecord));
		Read("/api/tenants/access-requests", HostedTenantRpc.ListAccessRequestsMethod,
			"Lists pending and denied access requests for an instance admin.", typeof(IReadOnlyList<AccessRequestRecord>),
			new SiteQueryParameter("status", false, "pending or denied. Without it, pending and denied requests."));
		Write("/api/tenants/access-requests/approve", HostedTenantRpc.ApproveUserMethod,
			"Approves a pending or denied user, creating their personal tenant and optional shared-tenant membership.", typeof(ApproveUserRequest), typeof(ApproveUserResult));
		Write("/api/tenants/access-requests/deny", HostedTenantRpc.DenyUserMethod,
			"Denies a pending access request without creating a personal tenant.", typeof(DenyUserRequest), typeof(AccessRequestRecord));
	}

	private static async Task<IResult> ExecuteTenantRouteAsync(
		HttpContext context, string path, string method, bool isWrite, SiteRequest site, ApiIdentity identity, ILogger logger)
	{
		if (IsOtherTenant(Trimmed(site.Query["tenant"]), identity))
		{
			return isWrite ? Text(StatusCodes.Status400BadRequest, "Tenant management tenant is not available.") : Json(Unavailable());
		}

		JsonObject? parameters;
		if (isWrite)
		{
			// A write names its tenant in the body. To ignore the query would change the tenant of the request instead.
			if (site.Query.ContainsKey("target"))
			{
				return Text(StatusCodes.Status400BadRequest, "Name the tenant in the body property tenant, not in the query.");
			}

			var body = await ReadBoundedBodyAsync(context.Request.Body, context.RequestAborted);
			if (body is null)
			{
				return Text(StatusCodes.Status400BadRequest, "Request body is too large.");
			}

			try
			{
				// Without an object the method gets no parameters: it checks the role first and then refuses them.
				parameters = JsonNode.Parse(body) as JsonObject;
				// The parse accepts broken Unicode text, which only the next serialization refuses.
				_ = parameters?.ToJsonString();
			}
			catch (Exception exception) when (exception is JsonException or InvalidOperationException)
			{
				parameters = null;
			}
		}
		else
		{
			parameters = new JsonObject();
			if (Trimmed(site.Query["status"]) is { } status)
			{
				parameters["status"] = status;
			}

			if (Trimmed(site.Query["target"]) is { } target)
			{
				parameters["tenant"] = target;
			}
		}

		try
		{
			return Json(await site.CallAsync(method, parameters));
		}
		catch (Exception exception) when (exception is RpcAccessDeniedException or TenantAccessDeniedException)
		{
			return TenantRouteError(StatusCodes.Status403Forbidden, exception.Message);
		}
		catch (RpcDomainException exception)
		{
			return TenantRouteError(StatusCodes.Status422UnprocessableEntity, exception.Message);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogRouteFailed(logger, exception, path);
			return Text(StatusCodes.Status500InternalServerError, "Tenant management request failed.");
		}
	}

	private static IResult TenantRouteError(int statusCode, string message) =>
		Results.Text($"{new JsonObject { ["error"] = message }.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: statusCode);
}
