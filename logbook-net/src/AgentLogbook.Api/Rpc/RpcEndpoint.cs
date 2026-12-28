using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Site;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Rpc;

/// <summary>
/// <c>POST /rpc</c>: one JSON-RPC 2.0 call per request. The wire rules are: a request without a login is
/// HTTP 401, a body that is not a JSON-RPC request is HTTP 400, and every other answer is HTTP 200 with <c>result</c> or
/// <c>error</c>. The tenant comes from the login, never from the body.
/// </summary>
internal static partial class RpcEndpoint
{
	public const int MaxBodyBytes = 50 * 1024 * 1024;

	private const string MalformedRequest = "Malformed JSON-RPC request: expected { jsonrpc: \"2.0\", method, id }.";

	private static readonly TimeSpan PostWriteEventTimeout = TimeSpan.FromSeconds(5);

	public static async Task<IResult> HandleAsync(
		HttpContext context,
		IAuthProvider authProvider,
		ILogbookStores stores,
		RpcMethodRegistry registry,
		ChangeEventBroadcaster changeEvents,
		ILogger logger,
		LocalTenantRouter? tenantRouter = null)
	{
		var identity = await authProvider.AuthenticateAsync(context);
		if (identity is null)
		{
			return Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized);
		}

		JsonDocument document;
		try
		{
			document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
		}
		catch (JsonException)
		{
			return Malformed();
		}

		using (document)
		{
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object
				|| !root.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() != RpcWire.Version
				|| !root.TryGetProperty("method", out var methodElement) || methodElement.ValueKind != JsonValueKind.String)
			{
				return Malformed();
			}

			JsonElement? id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : null;
			var method = methodElement.GetString()!;
			if (!registry.TryGet(method, out var handler))
			{
				return Error(id, RpcWire.MethodNotFoundCode, $"Method not found: {method}");
			}

			var projectIdentity = context.Request.Headers[RpcWire.ProjectIdentityHeader].FirstOrDefault();
			JsonElement? rawParams = root.TryGetProperty("params", out var parameters) ? parameters.Clone() : null;
			var call = new RpcCall(
				identity,
				projectIdentity,
				rawParams,
				stores,
				context.RequestAborted);
			try
			{
				if (tenantRouter is not null)
				{
					await tenantRouter.EnsureReadyAsync(TenantRouteContext.Current, context.RequestAborted);
				}

				var eventKey = LocalTenantRouter.ScopeKey(tenantRouter, identity);

				if (!string.IsNullOrWhiteSpace(identity.DisplayName) && !string.IsNullOrEmpty(identity.TenantId))
				{
					await stores.Entities.UpsertUserAsync(identity.TenantId, null, identity.UserName, identity.DisplayName, context.RequestAborted);
				}

				var shouldBroadcast = ProjectChangeEvents.IsRpcBroadcastMethod(method)
					&& ProjectChangeEvents.CanAuthorize(identity, method)
					&& changeEvents.HasSubscribers(eventKey);
				ProjectChangeEvents.RpcScope? scope = null;
				JsonNode? parametersNode = null;
				string? correlationId = null;
				JsonObject? before = null;
				if (shouldBroadcast)
				{
					scope = new ProjectChangeEvents.RpcScope(identity, projectIdentity, stores, registry, context.RequestAborted);
					parametersNode = rawParams is { ValueKind: JsonValueKind.Object } provided ? JsonObject.Create(provided) : null;
					correlationId = $"rpc-{Guid.NewGuid():N}";
					before = await TryCaptureBeforeAsync(scope, method, parametersNode, correlationId, logger);
				}

				var result = await handler(call);

				if (shouldBroadcast && scope is not null && correlationId is not null)
				{
					var stopping = context.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
					await TryPublishAfterAsync(scope, changeEvents, eventKey, method, parametersNode, result, correlationId, before, logger, stopping);
				}

				return Result(id, result);
			}
			catch (RpcDomainException exception)
			{
				return Error(id, RpcWire.ServerErrorCode, exception.Message, exception.ErrorData);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				// The message of a database or program failure can name hosts and tables. The caller gets a fixed text.
				LogMethodFailed(logger, exception, method);
				return Error(id, RpcWire.ServerErrorCode, "Internal error.");
			}
		}
	}

	private static async Task<JsonObject?> TryCaptureBeforeAsync(
		ProjectChangeEvents.RpcScope scope,
		string method,
		JsonNode? parametersNode,
		string correlationId,
		ILogger logger)
	{
		try
		{
			return await ProjectChangeEvents.CaptureAsync(scope, method, parametersNode, null, correlationId, null);
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !scope.CancellationToken.IsCancellationRequested)
		{
			LogChangeEventFailed(logger, exception, method);
			return null;
		}
	}

	private static async Task TryPublishAfterAsync(
		ProjectChangeEvents.RpcScope requestScope,
		ChangeEventBroadcaster changeEvents,
		string tenantId,
		string method,
		JsonNode? parametersNode,
		object? handlerResult,
		string correlationId,
		JsonObject? before,
		ILogger logger,
		CancellationToken applicationStopping)
	{
		try
		{
			var written = JsonSerializer.SerializeToNode(handlerResult, RpcWire.JsonOptions);
			if (!ProjectChangeEvents.ShouldPublish(method, written))
			{
				return;
			}

			// Do not tie post-write SSE publication to context.RequestAborted: once handler(call) committed,
			// subscribers still need the event even if the RPC client disconnects immediately.
			using var postWriteTimeout = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping);
			postWriteTimeout.CancelAfter(PostWriteEventTimeout);
			var postWriteScope = requestScope with { CancellationToken = postWriteTimeout.Token };

			var projectId = await ProjectChangeEvents.ResolveProjectIdAsync(postWriteScope, method);
			var after = await ProjectChangeEvents.CaptureAsync(postWriteScope, method, parametersNode, written, correlationId, projectId);
			var changeEvent = ProjectChangeEvents.Merge(before ?? ProjectChangeEvents.EmptyDetails(correlationId, projectId), after);
			if (ProjectChangeEvents.AffectsProjectEntity(changeEvent))
			{
				changeEvent.Remove("projectId");
			}

			changeEvents.Publish(tenantId, changeEvent.ToJsonString(RpcWire.JsonOptions));
		}
		catch (Exception exception)
		{
			LogChangeEventFailed(logger, exception, method);
		}
	}

	[LoggerMessage(Level = LogLevel.Error, Message = "RPC method {Method} failed.")]
	private static partial void LogMethodFailed(ILogger logger, Exception exception, string method);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Change event computation for RPC method {Method} failed.")]
	private static partial void LogChangeEventFailed(ILogger logger, Exception exception, string method);

	private static IResult Malformed() => Results.Json(new { error = MalformedRequest }, statusCode: StatusCodes.Status400BadRequest);

	private static RpcJsonResult Result(JsonElement? id, object? result) => Json(new RpcSuccess(id, result));

	private static RpcJsonResult Error(JsonElement? id, int code, string message, object? data = null) =>
		Json(new RpcFailure(id, new RpcErrorObject(code, message, data is null ? null : JsonSerializer.SerializeToElement(data, RpcWire.JsonOptions))));

	private static RpcJsonResult Json(RpcResponse response) => new(response);

	/// <summary>
	/// Writes the answer to the response as the serializer produces it. A string or a byte array of the whole answer would be a copy of it in memory:
	/// for the export of a whole tenant that is several times the size of the data, and the garbage collector that works on it stops every other request of the host.
	/// The converter of <see cref="RpcResponse"/> cannot stream, because the serializer holds all output of a custom converter until it returns. So a success writes
	/// the same bytes as that converter does (<c>jsonrpc</c>, <c>id</c>, <c>result</c>) in three parts, and the result goes through the stream writer of the serializer.
	/// If the serializer fails after the first bytes went out, the status cannot change any more, so the connection ends and the client sees a transport failure, not a cut answer with status 200.
	/// </summary>
	private sealed class RpcJsonResult(RpcResponse response) : IResult
	{
		private static readonly byte[] Open = "{\"jsonrpc\":\"2.0\""u8.ToArray();

		public async Task ExecuteAsync(HttpContext httpContext)
		{
			httpContext.Response.ContentType = "application/json; charset=utf-8";
			var body = httpContext.Response.Body;
			var cancellationToken = httpContext.RequestAborted;
			try
			{
				if (response is RpcSuccess { Result: not null and not JsonElement } success)
				{
					await body.WriteAsync(Open, cancellationToken);
					if (success.Id is { } id)
					{
						using var idBuffer = new MemoryStream();
						await using (var writer = new Utf8JsonWriter(idBuffer))
						{
							writer.WriteStartObject();
							writer.WritePropertyName("id");
							id.WriteTo(writer);
							writer.WriteEndObject();
						}

						// The object is {"id":<value>}: the comma, then the member without the braces.
						await body.WriteAsync(","u8.ToArray(), cancellationToken);
						await body.WriteAsync(idBuffer.GetBuffer().AsMemory(1, (int)idBuffer.Length - 2), cancellationToken);
					}

					await body.WriteAsync(",\"result\":"u8.ToArray(), cancellationToken);
					await JsonSerializer.SerializeAsync(body, success.Result, RpcWire.JsonOptions.GetTypeInfo(success.Result.GetType()), cancellationToken);
					await body.WriteAsync("}"u8.ToArray(), cancellationToken);
					return;
				}

				await JsonSerializer.SerializeAsync(body, response, RpcWire.JsonOptions, cancellationToken);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				httpContext.Abort();
				throw;
			}
		}
	}
}
