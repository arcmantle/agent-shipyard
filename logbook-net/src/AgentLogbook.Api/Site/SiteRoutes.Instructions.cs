using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
/// The instruction routes of the website under <c>/api/instructions</c>. Every route works on the
/// instructions of the login (not of a project) and reads or writes through the instruction RPC methods, so the include rules, the revision rules and
/// the split of an instruction into <c>frontmatter</c> and <c>body</c> stay in the backend; the routes add no second parser.
/// A request that the RPC method refuses answers HTTP 422 (HTTP 409 for a Reset All with stale revisions) with the JSON <c>{ "error": message, "data": error data }</c>, where <c>data</c> is the
/// structured error data of the method. A request that is not valid answers HTTP 400 with a text.
/// </summary>
internal static partial class SiteRoutes
{
	private const long MaximumSafeInteger = 9007199254740991;

	private const string ResetAllConfirmation = "instruction_reset_all";

	private static void MapInstructionRoutes(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, ILogbookStores stores, RpcMethodRegistry registry, ILogger logger, string toolVersion, LocalTenantRouter? tenantRouter)
	{
		var tokens = new SiteConfirmationTokens(() => DateTimeOffset.UtcNow);

		void MapInstruction(string path, params (string Method, SiteOperation Operation, Func<InstructionRequest, Task<IResult>> Run)[] operations)
		{
			Func<HttpContext, Task> handler = async context =>
			{
				var identity = await authProvider.AuthenticateAsync(context);
				if (identity is null)
				{
					await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
					return;
				}

				var operation = operations.FirstOrDefault(candidate => candidate.Method == context.Request.Method);
				IResult result;
				if (operation.Run is null)
				{
					result = Text(StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
				}
				else
				{
					var query = context.Request.Query;
					var request = new InstructionRequest(identity, LocalTenantRouter.ScopeKey(tenantRouter, identity), new SiteRequest(identity, null, query, stores, registry, context.RequestAborted), context, toolVersion, tokens);
					try
					{
						result = IsOtherTenant(Trimmed(query["tenant"]), identity, tenantRouter)
							? Text(StatusCodes.Status400BadRequest, "Instruction tenant is not available.")
							: await operation.Run(request);
					}
					catch (RpcDomainException exception)
					{
						result = InstructionFailure(exception);
					}
					catch (InvalidInstructionRequestException exception)
					{
						result = Text(StatusCodes.Status400BadRequest, exception.Message);
					}
					catch (Exception exception) when (exception is not OperationCanceledException)
					{
						LogRouteFailed(logger, exception, path);
						result = Text(StatusCodes.Status500InternalServerError, "Internal Server Error");
					}
				}

				context.Response.Headers.CacheControl = "no-store";
				await result.ExecuteAsync(context);
			};

			foreach (var operation in operations)
			{
				endpoints.MapMethods(path, [operation.Method], handler).Describe(operation.Operation);
			}

			// The route without a method answers every other method as text.
			endpoints.Map(path, handler);
		}

		static SiteOperation Read(string summary, Type result, params SiteQueryParameter[] query) =>
			new(summary, result, [], query, Failure: typeof(SiteInstructionError));

		static SiteOperation Write(string summary, Type result, Type body) =>
			new(summary, result, [], [], body, "POST", typeof(SiteInstructionError));

		var keyQuery = new SiteQueryParameter("key", true, "The key of the instruction.");

		MapInstruction("/api/instructions/catalog", (HttpMethods.Get, Read("Lists the instructions of the login.", typeof(SiteInstructionCatalog)), async request =>
		{
			var catalog = (await request.CallAsync(InstructionRpc.ListSourcesMethod, request.Parameters()))!;
			catalog["owner"] = JsonSerializer.SerializeToNode(new InstructionOwner("cloud", request.Identity.TenantId, request.Identity.UserName), RpcWire.JsonOptions);
			return Json(catalog);
		}));

		MapInstruction("/api/instructions/source",
			(HttpMethods.Get, Read("Reads the source of one instruction, split in frontmatter and body.", typeof(InstructionSourceDocument), keyQuery), request =>
				request.ReadKeyedAsync(InstructionRpc.ReadSourceMethod)),
			(HttpMethods.Post, Write("Saves the body of one instruction. The frontmatter is the stored frontmatter.", typeof(InstructionSourceDocument), typeof(SiteInstructionSaveBody)), async request =>
			{
				if (DenyWrite(request.Identity, InstructionRpc.SaveSourceMethod) is { } denied)
				{
					return denied;
				}

				var body = await request.ReadBodyAsync("Invalid instruction save request.");
				var key = InstructionRequest.RequiredKey(body, "Invalid instruction save request.");
				var text = InstructionRequest.RequiredString(body, "body", "Invalid instruction save request.");
				var frontmatter = InstructionRequest.RequiredString(body, "frontmatter", "Invalid instruction save request.");
				var revision = InstructionRequest.RequiredRevision(body, "expectedRevision", "Invalid instruction save request.");
				await request.RequireStoredFrontmatterAsync(key, frontmatter);
				return Json(await request.CallAsync(InstructionRpc.SaveSourceMethod, request.Parameters(("key", key), ("frontmatter", frontmatter), ("body", text), ("expectedRevision", revision))));
			}));

		MapInstruction("/api/instructions/compare", (HttpMethods.Get, Read("Compares the source of an instruction with its default of the release.", typeof(InstructionComparison), keyQuery), request =>
			request.ReadKeyedAsync(InstructionRpc.CompareSourceMethod)));

		MapInstruction("/api/instructions/dependencies", (HttpMethods.Get, Read("Lists the include targets of an instruction.", typeof(InstructionDependencyInspection), keyQuery), request =>
			request.ReadKeyedAsync(InstructionRpc.InspectDependenciesMethod)));

		MapInstruction("/api/instructions/history", (HttpMethods.Get, Read("Lists the stored revisions of an instruction, newest first.", typeof(InstructionHistory), keyQuery), request =>
			request.ReadKeyedAsync(InstructionRpc.ListHistoryMethod)));

		MapInstruction("/api/instructions/revision", (HttpMethods.Get, Read("Reads one stored revision of an instruction.", typeof(InstructionSourceDocument), keyQuery, new("revision", true, "A positive whole number.")), async request =>
		{
			var key = request.QueryKey();
			var revision = long.TryParse(Trimmed(request.Site.Query["revision"]), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
			if (revision is < 1 or > MaximumSafeInteger)
			{
				return Text(StatusCodes.Status400BadRequest, "A positive instruction revision is required.");
			}

			return Json(await request.CallAsync(InstructionRpc.ReadRevisionMethod, request.Parameters(("key", key), ("revision", revision))));
		}));

		MapInstruction("/api/instructions/restore", (HttpMethods.Post, Write("Restores a stored revision of an instruction as a new revision.", typeof(InstructionSourceDocument), typeof(SiteInstructionRestoreBody)), async request =>
		{
			if (DenyWrite(request.Identity, InstructionRpc.RestoreRevisionMethod) is { } denied)
			{
				return denied;
			}

			var body = await request.ReadBodyAsync("Invalid instruction restore request.");
			var key = InstructionRequest.RequiredKey(body, "Invalid instruction restore request.");
			var revision = InstructionRequest.RequiredRevision(body, "revision", "Invalid instruction restore request.");
			var expected = InstructionRequest.RequiredRevision(body, "expectedRevision", "Invalid instruction restore request.");
			return Json(await request.CallAsync(InstructionRpc.RestoreRevisionMethod, request.Parameters(("key", key), ("revision", revision), ("expectedRevision", expected))));
		}));

		MapInstruction("/api/instructions/preview", (HttpMethods.Post, Write("Previews an instruction with pending changes, with its includes expanded.", typeof(InstructionPreview), typeof(SiteInstructionPreviewBody)), async request =>
		{
			const string invalid = "Invalid instruction preview request.";
			var body = await request.ReadBodyAsync(invalid);
			var key = InstructionRequest.RequiredKey(body, invalid);
			if (body["changes"] is not JsonArray { Count: > 0 } changes)
			{
				throw new InvalidInstructionRequestException(invalid);
			}

			var pending = new JsonArray();
			foreach (var change in changes)
			{
				var changeObject = change as JsonObject ?? throw new InvalidInstructionRequestException(invalid);
				var entry = new JsonObject
				{
					["key"] = InstructionRequest.RequiredString(changeObject, "key", invalid),
					["body"] = InstructionRequest.RequiredString(changeObject, "body", invalid),
				};
				if (changeObject["frontmatter"] is not null)
				{
					entry["frontmatter"] = InstructionRequest.RequiredString(changeObject, "frontmatter", invalid);
				}

				pending.Add(entry);
			}

			return Json(await request.CallAsync(InstructionRpc.PreviewMethod, request.Parameters(("key", key), ("changes", pending))));
		}));

		MapInstruction("/api/instructions/changes", (HttpMethods.Post, Write("Saves and removes several instructions in one commit.", typeof(InstructionChangesResult), typeof(SiteInstructionChangesBody)), async request =>
		{
			if (DenyWrite(request.Identity, InstructionRpc.CommitChangesMethod) is { } denied)
			{
				return denied;
			}

			const string invalid = "Invalid instruction changes request.";
			var body = await request.ReadBodyAsync(invalid);
			if (body["changes"] is not JsonArray { Count: > 0 } changes)
			{
				throw new InvalidInstructionRequestException(invalid);
			}

			var commit = new JsonArray();
			foreach (var change in changes)
			{
				var changeObject = change as JsonObject ?? throw new InvalidInstructionRequestException(invalid);
				var operation = InstructionRequest.RequiredString(changeObject, "operation", invalid);
				var entry = new JsonObject
				{
					["operation"] = operation is "save" or "remove" ? operation : throw new InvalidInstructionRequestException(invalid),
					["key"] = InstructionRequest.RequiredKey(changeObject, invalid),
					["expectedRevision"] = InstructionRequest.RequiredRevision(changeObject, "expectedRevision", invalid),
				};
				if (operation == "save")
				{
					entry["frontmatter"] = InstructionRequest.RequiredString(changeObject, "frontmatter", invalid);
					entry["body"] = InstructionRequest.RequiredString(changeObject, "body", invalid);
				}

				commit.Add(entry);
			}

			foreach (var entry in commit.Where(entry => entry!["operation"]!.GetValue<string>() == "save"))
			{
				await request.RequireStoredFrontmatterAsync(entry!["key"]!.GetValue<string>(), entry["frontmatter"]!.GetValue<string>());
			}

			return Json(await request.CallAsync(InstructionRpc.CommitChangesMethod, request.Parameters(("changes", commit))));
		}));

		MapInstruction("/api/instructions/fragments/create", (HttpMethods.Post, Write("Creates a personal fragment.", typeof(InstructionSourceDocument), typeof(SiteInstructionFragmentCreateBody)), async request =>
		{
			if (DenyWrite(request.Identity, InstructionRpc.CreateFragmentMethod) is { } denied)
			{
				return denied;
			}

			const string invalid = "Invalid fragment request.";
			var body = await request.ReadBodyAsync(invalid);
			var key = InstructionRequest.RequiredFragmentKey(body, invalid);
			var parameters = request.Parameters(("key", key), ("body", InstructionRequest.RequiredString(body, "body", invalid)));
			if (body["frontmatter"] is not null)
			{
				parameters["frontmatter"] = InstructionRequest.RequiredString(body, "frontmatter", invalid);
			}

			return Json(await request.CallAsync(InstructionRpc.CreateFragmentMethod, parameters));
		}));

		MapInstruction("/api/instructions/fragments/remove", (HttpMethods.Post, Write("Removes a personal fragment.", typeof(InstructionSourceDocument), typeof(SiteInstructionFragmentRemoveBody)), async request =>
		{
			if (DenyWrite(request.Identity, InstructionRpc.RemoveFragmentMethod) is { } denied)
			{
				return denied;
			}

			const string invalid = "Invalid fragment request.";
			var body = await request.ReadBodyAsync(invalid);
			var key = InstructionRequest.RequiredFragmentKey(body, invalid);
			var revision = InstructionRequest.RequiredRevision(body, "expectedRevision", invalid);
			return Json(await request.CallAsync(InstructionRpc.RemoveFragmentMethod, request.Parameters(("key", key), ("expectedRevision", revision))));
		}));

		MapInstruction("/api/instructions/reset/inspect", (HttpMethods.Get, Read("Reads what a reset of one instruction would write.", typeof(InstructionResetInspection), new SiteQueryParameter("key", true, "The key of the instruction.")), request =>
			request.ReadKeyedAsync(InstructionRpc.InspectResetMethod)));

		MapInstruction("/api/instructions/reset", (HttpMethods.Post, Write("Resets one instruction to its default of the release.", typeof(InstructionSourceDocument), typeof(SiteInstructionResetBody)), async request =>
		{
			if (DenyWrite(request.Identity, InstructionRpc.ResetSourceMethod) is { } denied)
			{
				return denied;
			}

			var body = await request.ReadBodyAsync("Invalid instruction reset revision.");
			var revision = InstructionRequest.RequiredRevision(body, "expectedRevision", "Invalid instruction reset revision.");
			var key = InstructionRequest.RequiredKey(body, "An instruction key is required.");
			return Json(await request.CallAsync(InstructionRpc.ResetSourceMethod, request.Parameters(("key", key), ("expectedRevision", revision))));
		}));

		MapInstruction("/api/instructions/reset-all/inspect", (HttpMethods.Get, Read("Reads what Reset All would write and issues the confirmation token for it.", typeof(SiteInstructionResetAllInspection)), async request =>
		{
			var impact = (await request.CallAsync(InstructionRpc.InspectResetAllMethod, request.Parameters()))!;
			var (token, expiresAt) = request.Tokens.Issue(ResetAllConfirmation, request.ConfirmationInput(impact));
			impact["confirmationToken"] = token;
			impact["expiresAt"] = expiresAt;
			return Json(impact);
		}));

		MapInstruction("/api/instructions/reset-all", (HttpMethods.Post, Write("Resets every override and removes every personal fragment, after the confirmation of an inspection.", typeof(InstructionResetAllInspection), typeof(SiteInstructionResetAllBody)), async request =>
		{
			if (DenyWrite(request.Identity, InstructionRpc.ResetAllMethod) is { } denied)
			{
				return denied;
			}

			const string invalid = "Reset All requires inspected revisions and a confirmation token.";
			var body = await request.ReadBodyAsync(invalid);
			var token = InstructionRequest.RequiredString(body, "confirmationToken", invalid);
			if (body["expectedRevisions"] is not JsonArray revisions)
			{
				throw new InvalidInstructionRequestException(invalid);
			}

			var impact = (await request.CallAsync(InstructionRpc.InspectResetAllMethod, request.Parameters()))!;
			try
			{
				request.Tokens.Consume(token, ResetAllConfirmation, request.ConfirmationInput(impact));
			}
			catch (InvalidInstructionRequestException exception)
			{
				return Text(StatusCodes.Status400BadRequest, exception.Message);
			}

			return Json(await request.CallAsync(InstructionRpc.ResetAllMethod, request.Parameters(("expectedRevisions", revisions))));
		}));
	}

	/// <summary>The answer for a request that the RPC method refuses: HTTP 422, or 409 for a Reset All whose revisions are stale.</summary>
	private static IResult InstructionFailure(RpcDomainException exception)
	{
		var failure = new JsonObject { ["error"] = exception.Message };
		if (exception.ErrorData is { } data)
		{
			failure["data"] = JsonSerializer.SerializeToNode(data, RpcWire.JsonOptions);
		}

		var conflict = failure["data"] is JsonObject details && details["instructionResetAllError"] is not null && details["reason"]?.GetValue<string>() == "revision-conflict";
		return Results.Text($"{failure.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: conflict ? StatusCodes.Status409Conflict : StatusCodes.Status422UnprocessableEntity);
	}

	/// <summary>A request that is not valid. The message is the text of HTTP 400.</summary>
	private sealed class InvalidInstructionRequestException(string message) : Exception(message);

	/// <summary>One request of an instruction route.</summary>
	private sealed class InstructionRequest(ApiIdentity identity, string tenantKey, SiteRequest site, HttpContext context, string toolVersion, SiteConfirmationTokens tokens)
	{
		public ApiIdentity Identity { get; } = identity;

		public SiteRequest Site { get; } = site;

		public SiteConfirmationTokens Tokens { get; } = tokens;

		/// <summary>The parameters of an RPC call: the release of the instruction defaults and the named values.</summary>
		public JsonObject Parameters(params (string Name, object Value)[] values)
		{
			var parameters = new JsonObject { ["version"] = toolVersion };
			foreach (var (name, value) in values)
			{
				parameters[name] = value is JsonNode node ? node.DeepClone() : JsonSerializer.SerializeToNode(value, RpcWire.JsonOptions);
			}

			return parameters;
		}

		/// <summary>The input that a confirmation token is bound to: the tenant, the login, and the inspected impact.</summary>
		public string ConfirmationInput(JsonNode impact) => $"{tenantKey}/{Identity.TenantId}/{Identity.UserName}\n{impact.ToJsonString(RpcWire.JsonOptions)}";

		public Task<JsonNode?> CallAsync(string method, JsonNode parameters) => Site.CallAsync(method, parameters, withProject: false);

		/// <summary>The instruction key of the query. A blank key is refused.</summary>
		public string QueryKey() => Trimmed(Site.Query["key"]) ?? throw new InvalidInstructionRequestException("Instruction key is required.");

		/// <summary>A read of one instruction by the key of the query.</summary>
		public async Task<IResult> ReadKeyedAsync(string method) =>
			Json(await CallAsync(method, Parameters(("key", QueryKey()))));

		public async Task<JsonObject> ReadBodyAsync(string invalid)
		{
			var bytes = await ReadBoundedBodyAsync(context.Request.Body, context.RequestAborted) ?? throw new InvalidInstructionRequestException("Request body is too large.");
			try
			{
				return JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidInstructionRequestException(invalid);
			}
			catch (JsonException)
			{
				throw new InvalidInstructionRequestException(invalid);
			}
		}

		public static string RequiredString(JsonObject body, string name, string invalid) => StringOf(body[name]) ?? throw new InvalidInstructionRequestException(invalid);

		public static string RequiredKey(JsonObject body, string invalid) => StringOf(body["key"]) is { } key && !string.IsNullOrWhiteSpace(key) ? key : throw new InvalidInstructionRequestException(invalid);

		public static string RequiredFragmentKey(JsonObject body, string invalid) => StringOf(body["key"]) is { } key && key.StartsWith("fragment/", StringComparison.Ordinal) ? key : throw new InvalidInstructionRequestException(invalid);

		/// <summary>A revision that is a whole number from 1 up to the largest safe integer of JSON.</summary>
		public static long RequiredRevision(JsonObject body, string name, string invalid)
		{
			if (body[name] is JsonValue value && value.TryGetValue<double>(out var number) && Math.Floor(number) == number && number >= 1 && number <= MaximumSafeInteger)
			{
				return (long)number;
			}

			throw new InvalidInstructionRequestException(invalid);
		}

		/// <summary>The frontmatter of an instruction is read-only on the website: a save must send the stored frontmatter.</summary>
		public async Task RequireStoredFrontmatterAsync(string key, string frontmatter)
		{
			var current = await CallAsync(InstructionRpc.ReadSourceMethod, Parameters(("key", key)));
			if (StringOf(current?["frontmatter"]) != frontmatter)
			{
				throw new InvalidInstructionRequestException("Plugin frontmatter is read-only.");
			}
		}
	}

	/// <summary>The one-time confirmation tokens of Reset All. A token works once, for five minutes, for the same tool and the same input.</summary>
	private sealed class SiteConfirmationTokens(Func<DateTimeOffset> now)
	{
		private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

		private readonly ConcurrentDictionary<string, (string ToolName, string InputHash, DateTimeOffset ExpiresAt)> tokens = new(StringComparer.Ordinal);

		public (string Token, string ExpiresAt) Issue(string toolName, string input)
		{
			var token = Guid.NewGuid().ToString("D");
			var expiresAt = now() + Lifetime;
			foreach (var expired in tokens.Where(pair => pair.Value.ExpiresAt <= now()).Select(pair => pair.Key))
			{
				tokens.TryRemove(expired, out _);
			}

			tokens[token] = (toolName, Hash(input), expiresAt);
			return (token, expiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
		}

		/// <exception cref="InvalidInstructionRequestException">The token is unknown, expired, or issued for another tool or input.</exception>
		public void Consume(string token, string toolName, string input)
		{
			// A token is gone after any attempt, so a wrong guess does not keep a valid token alive.
			if (!tokens.TryRemove(token, out var confirmation))
			{
				throw new InvalidInstructionRequestException("Invalid confirmation token.");
			}

			if (confirmation.ExpiresAt <= now())
			{
				throw new InvalidInstructionRequestException("Confirmation token has expired.");
			}

			if (confirmation.ToolName != toolName || confirmation.InputHash != Hash(input))
			{
				throw new InvalidInstructionRequestException("Confirmation token does not authorize this request.");
			}
		}

		private static string Hash(string input) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
	}
}

/// <summary>The body of HTTP 422 (or 409) of an instruction route that the RPC method refused. <paramref name="Data"/> is the structured error data of the method.</summary>
internal sealed record SiteInstructionError(string Error, JsonElement? Data);

/// <summary>The body of <c>GET /api/instructions/catalog</c>.</summary>
internal sealed record SiteInstructionCatalog(string Version, IReadOnlyList<InstructionManagedItem> Items, InstructionOwner Owner);

/// <summary>The body of <c>POST /api/instructions/source</c>. <paramref name="Frontmatter"/> must be the stored frontmatter.</summary>
internal sealed record SiteInstructionSaveBody(string Key, string Frontmatter, string Body, long ExpectedRevision);

/// <summary>The body of <c>POST /api/instructions/restore</c>.</summary>
internal sealed record SiteInstructionRestoreBody(string Key, long Revision, long ExpectedRevision);

/// <summary>One pending change of a preview. Without <paramref name="Frontmatter"/>, <paramref name="Body"/> is the complete text.</summary>
internal sealed record SiteInstructionPreviewChange(string Key, string? Frontmatter, string Body);

/// <summary>The body of <c>POST /api/instructions/preview</c>.</summary>
internal sealed record SiteInstructionPreviewBody(string Key, IReadOnlyList<SiteInstructionPreviewChange> Changes);

/// <summary>One change of a commit. A <c>save</c> has <paramref name="Frontmatter"/> and <paramref name="Body"/>; a <c>remove</c> has neither.</summary>
internal sealed record SiteInstructionChange(string Operation, string Key, string? Frontmatter, string? Body, long ExpectedRevision);

/// <summary>The body of <c>POST /api/instructions/changes</c>.</summary>
internal sealed record SiteInstructionChangesBody(IReadOnlyList<SiteInstructionChange> Changes);

/// <summary>The body of <c>POST /api/instructions/fragments/create</c>. The key starts with <c>fragment/</c>.</summary>
internal sealed record SiteInstructionFragmentCreateBody(string Key, string? Frontmatter, string Body);

/// <summary>The body of <c>POST /api/instructions/fragments/remove</c>. The key starts with <c>fragment/</c>.</summary>
internal sealed record SiteInstructionFragmentRemoveBody(string Key, long ExpectedRevision);

/// <summary>The body of <c>POST /api/instructions/reset</c>.</summary>
internal sealed record SiteInstructionResetBody(string Key, long ExpectedRevision);

/// <summary>The body of <c>GET /api/instructions/reset-all/inspect</c>: the inspection and the confirmation token that <c>reset-all</c> needs.</summary>
internal sealed record SiteInstructionResetAllInspection(
	string Version,
	InstructionOwner Owner,
	IReadOnlyList<InstructionResetAllOverride> Overrides,
	IReadOnlyList<InstructionSourceDocument> PersonalFragments,
	IReadOnlyList<string> AffectedInstructions,
	IReadOnlyList<InstructionExpectedRevision> ExpectedRevisions,
	string ConfirmationToken,
	string ExpiresAt);

/// <summary>The body of <c>POST /api/instructions/reset-all</c>: the revisions of the inspection and its confirmation token.</summary>
internal sealed record SiteInstructionResetAllBody(IReadOnlyList<InstructionExpectedRevision> ExpectedRevisions, string ConfirmationToken);
