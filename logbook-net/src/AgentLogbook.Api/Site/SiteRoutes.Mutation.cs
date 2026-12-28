using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Site;

/// <summary>
/// <c>POST /api/project-mutation</c>: one write RPC method of the website, answered as <c>{ "event": ..., "result": ... }</c>. The event names what the
/// write changed: once before and once after the write, then merged.
/// The route accepts only the methods of <see cref="ProjectChangeEvents.IsSiteMutationMethod"/> that this release registers. A method that the tenant role
/// does not allow answers HTTP 403, and a failed method answers HTTP 500, each with its message as text.
/// </summary>
internal static partial class SiteRoutes
{
	private const int MaximumMutationBodyBytes = 5 * 1024 * 1024;

	private static void MapProjectMutation(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, ILogbookStores stores, RpcMethodRegistry registry, ILogger logger, LocalTenantRouter? tenantRouter)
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
				? await MutateAsync(context, identity, stores, registry, logger, changeEvents, tenantRouter)
				: Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};

		// The POST route carries the contract. The route without a method answers every other method as text.
		endpoints.MapMethods("/api/project-mutation", [HttpMethods.Post], handler).Describe(new SiteOperation(
			"Runs one write method of the website and returns the change event of the write.",
			typeof(ProjectMutationResponse),
			[],
			[],
			Body: typeof(ProjectMutationRequest),
			Method: "POST"));
		endpoints.Map("/api/project-mutation", handler);
	}

	private static async Task<IResult> MutateAsync(HttpContext context, ApiIdentity identity, ILogbookStores stores, RpcMethodRegistry registry, ILogger logger, ChangeEventBroadcaster changeEvents, LocalTenantRouter? tenantRouter)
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
		if (string.IsNullOrEmpty(correlationId) || method is null || !ProjectChangeEvents.IsSiteMutationMethod(method) || !registry.TryGet(method, out _))
		{
			return Text(StatusCodes.Status400BadRequest, "Invalid project mutation request.");
		}

		// The text body is the error format of this route.
		if (RpcMethodAccess.Denial(identity, method) is { } denial)
		{
			return Text(StatusCodes.Status403Forbidden, denial);
		}

		var query = context.Request.Query;
		var tenant = Trimmed(query["tenant"]);
		if (IsOtherTenant(tenant, identity, tenantRouter))
		{
			// This host has one tenant for each login: a write cannot name another.
			return Text(StatusCodes.Status500InternalServerError, "Project mutation failed.");
		}

		var project = Trimmed(query["project"]);
		var eventProject = ProjectChangeEvents.IsTenantWideMethod(method) ? null : project;
		var scope = new ProjectChangeEvents.RpcScope(identity, project, stores, registry, context.RequestAborted);
		var parameters = request!["params"];
		try
		{
			var before = await ProjectChangeEvents.CaptureAsync(scope, method, parameters, null, correlationId, eventProject);
			var written = await scope.CallAsync(method, parameters?.DeepClone());
			var after = await ProjectChangeEvents.CaptureAsync(scope, method, parameters, written, correlationId, eventProject);
			var changeEvent = ProjectChangeEvents.Merge(before, after);
			if (ProjectChangeEvents.ShouldPublish(method, written))
			{
				changeEvents.Publish(LocalTenantRouter.ScopeKey(tenantRouter, identity), changeEvent.ToJsonString(RpcWire.JsonOptions));
			}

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

	private static string? StringOf(JsonNode? node) => ProjectChangeEvents.StringOf(node);
}
