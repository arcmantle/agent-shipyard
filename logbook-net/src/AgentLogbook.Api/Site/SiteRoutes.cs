using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The read routes of the website under <c>/api</c>. Each route reads through the RPC methods
/// that the host already has, so a route and its method cannot drift apart. The query parameter <c>project</c> is the project identity of the
/// request, as the project identity header is for <c>/rpc</c>; <c>tenant</c> may name only the tenant of the request.
/// A record outside the selected project, or one that does not exist, is answered as <c>{ "kind": "unavailable" }</c>.
/// </summary>
internal static partial class SiteRoutes
{
	private const string JsonContentType = "application/json; charset=utf-8";

	public static void Map(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, ILogbookStores stores, RpcMethodRegistry registry, string toolVersion, LocalTenantRouter? tenantRouter = null)
	{
		var logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AgentLogbook.Api.Site");
		void MapRead(string path, SiteOperation operation, Func<SiteRequest, Task<IResult>> read, Func<SiteRequest, IResult>? otherTenant = null)
		{
			// A Func, not a RequestDelegate: only then does the endpoint carry the method info that the API description needs.
			Func<HttpContext, Task> handler = async context =>
			{
				var identity = await authProvider.AuthenticateAsync(context);
				if (identity is null)
				{
					await Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
					return;
				}

				var query = context.Request.Query;
				var tenant = Trimmed(query["tenant"]);
				var site = new SiteRequest(identity, Trimmed(query["project"]), query, stores, registry, context.RequestAborted);
				IResult result;
				try
				{
					result = IsOtherTenant(tenant, identity, tenantRouter) ? otherTenant?.Invoke(new SiteRequest(identity, Trimmed(query["project"]), query, stores, registry, context.RequestAborted)) ?? Json(Unavailable()) : await read(site);
				}
				catch (RpcDomainException exception) when (
					exception.Message.StartsWith("Entity not found", StringComparison.Ordinal)
					|| exception.Message.StartsWith("Orchestration run not found", StringComparison.Ordinal))
				{
					result = Json(Unavailable());
				}
				catch (Exception exception) when (exception is not OperationCanceledException)
				{
					LogRouteFailed(logger, exception, path);
					result = Results.Text("Internal Server Error", "text/plain; charset=utf-8", statusCode: StatusCodes.Status500InternalServerError);
				}

				context.Response.Headers.CacheControl = "no-store";
				await result.ExecuteAsync(context);
			};
			endpoints.MapGet(path, handler).Describe(operation);
		}

		MapRead("/api/project-summary",
			new SiteOperation("Reads the summary of the selected project.", typeof(ProjectSummary), [typeof(SiteUnavailable)], []),
			async site =>
			site.Project is null
				? Json(Unavailable())
				: Json(await site.CallAsync(ProjectReadRpc.GetProjectSummaryMethod, new JsonObject { ["projectId"] = site.Project }, withProject: false)));

		MapRead("/api/project-context",
			new SiteOperation("Reads the context directory of the selected project.", typeof(ContextDirectory), [typeof(SiteUnavailable)], []),
			async site =>
			Json(await site.CallAsync(ContextRpc.GetDirectoryMethod, null)));

		MapRead("/api/issue-comments",
			new SiteOperation("Lists a page of the comments of an issue.", typeof(IssueCommentPage), [typeof(SiteUnavailable)], [new("issue", true), new("before", false), new("all", false, "Only the value true reads every comment.")]),
			async site =>
		{
			var issue = Trimmed(site.Query["issue"]);
			if (issue is null)
			{
				return Invalid("Invalid issue comments request.");
			}

			var parameters = new JsonObject { ["issueId"] = issue };
			if (Trimmed(site.Query["before"]) is { } before)
			{
				parameters["before"] = before;
			}

			if (site.Query["all"].FirstOrDefault() == "true")
			{
				parameters["all"] = true;
			}

			return Json(await site.CallAsync(IssueCommentRpc.ListMethod, parameters));
		});

		MapRead("/api/plan-entries",
			new SiteOperation("Lists a page of the entries of a Plan.", typeof(PlanEntryPage), [typeof(SiteUnavailable)], [new("plan", true), new("before", false), new("all", false, "Only the value true reads every entry.")]),
			async site =>
		{
			var plan = Trimmed(site.Query["plan"]);
			if (plan is null)
			{
				return Invalid("Invalid Plan entries request.");
			}

			var parameters = new JsonObject { ["planId"] = plan };
			if (Trimmed(site.Query["before"]) is { } before)
			{
				parameters["before"] = before;
			}

			if (site.Query["all"].FirstOrDefault() == "true")
			{
				parameters["all"] = true;
			}

			return Json(await site.CallAsync(PlanEntryRpc.ListPageMethod, parameters));
		});

		MapRead("/api/entity-relations",
			new SiteOperation("Reads the relations of an entity of the selected project.", typeof(EntityRelations), [typeof(SiteUnavailable)], [new("entity", true)]),
			async site =>
		{
			var entity = Trimmed(site.Query["entity"]);
			if (entity is null)
			{
				return Invalid("Invalid entity relations request.");
			}

			var relations = (await site.CallAsync(RelationRpc.QueryMethod, new JsonObject { ["entityId"] = entity }))!;
			return await site.HasSelectedProjectEntityAsync(relations["entity"]!["kind"]!.GetValue<string>(), relations["entity"]!["id"]!.GetValue<string>())
				? Json(relations)
				: Json(Unavailable());
		});

		MapRead("/api/project-adrs",
			new SiteOperation("Lists the ADRs of the project and of each initiative.", typeof(ProjectAdrsResponse), [typeof(SiteUnavailable)], []),
			async site =>
		{
			var projectAdrs = await site.CallAsync(ProjectReadRpc.ListProjectAdrsMethod, null);
			var initiatives = (JsonArray)(await site.CallAsync(EntityRpc.ListMethod, new JsonObject { ["kind"] = "initiative" }))!;
			var initiativeAdrs = new JsonArray();
			foreach (var initiative in initiatives)
			{
				var tab = await site.CallAsync(ProjectReadRpc.GetInitiativeTabMethod, new JsonObject { ["initiativeId"] = initiative!["id"]!.GetValue<string>(), ["tab"] = "adrs" });
				initiativeAdrs.Add(new JsonObject { ["adrs"] = tab!["records"]!.DeepClone(), ["initiative"] = initiative.DeepClone() });
			}

			return Json(new JsonObject { ["initiativeAdrs"] = initiativeAdrs, ["projectAdrs"] = projectAdrs });
		});

		MapRead("/api/initiative-tab",
			new SiteOperation("Reads one tab of an initiative of the selected project.", typeof(InitiativeTabData), [typeof(SiteUnavailable)], [new("initiative", true), new("tab", true)]),
			async site =>
		{
			var initiative = Trimmed(site.Query["initiative"]);
			var tab = site.Query["tab"].FirstOrDefault();
			if (initiative is null || tab is null || !ProjectReadRpc.InitiativeTabs.Contains(tab))
			{
				return Invalid("Invalid initiative tab request.");
			}

			return await site.HasSelectedProjectEntityAsync("initiative", initiative)
				? Json(await site.CallAsync(ProjectReadRpc.GetInitiativeTabMethod, new JsonObject { ["initiativeId"] = initiative, ["tab"] = tab }))
				: Json(Unavailable());
		});

		MapRead("/api/initiative-detail",
			new SiteOperation("Reads the detail of an initiative of the selected project.", typeof(InitiativeDetail), [typeof(SiteUnavailable)], [new("initiative", true)]),
			async site =>
		{
			var initiative = Trimmed(site.Query["initiative"]);
			if (initiative is null)
			{
				return Invalid("Invalid initiative detail request.");
			}

			return await site.HasSelectedProjectEntityAsync("initiative", initiative)
				? Json(await site.CallAsync(ProjectReadRpc.GetInitiativeDetailMethod, new JsonObject { ["initiativeId"] = initiative }))
				: Json(Unavailable());
		});

		MapRead("/api/entity-detail",
			new SiteOperation("Reads the detail of an entity of the selected project.", typeof(EntityDetails), [typeof(SiteUnavailable)], [new("entity", true)]),
			async site =>
		{
			var entity = Trimmed(site.Query["entity"]);
			if (entity is null)
			{
				return Invalid("Invalid entity detail request.");
			}

			var details = (await site.CallAsync(EntityRpc.GetDetailsMethod, new JsonObject { ["entityId"] = entity }))!;
			return await site.HasSelectedProjectEntityAsync(details["entity"]!["kind"]!.GetValue<string>(), details["entity"]!["id"]!.GetValue<string>())
				? Json(details)
				: Json(Unavailable());
		});

		MapProjectMutation(endpoints, authProvider, stores, registry, logger, tenantRouter);
		MapInstructionRoutes(endpoints, authProvider, stores, registry, logger, toolVersion, tenantRouter);
		MapOrchestrationStop(endpoints, authProvider, stores, registry, logger, tenantRouter);
		MapExternalTrackerWrites(endpoints, authProvider, stores, registry, logger, tenantRouter);
		MapProjectSettingsWrites(endpoints, authProvider, stores, registry, logger, tenantRouter);
		MapProjectGroupWrites(endpoints, authProvider, stores, registry, logger, tenantRouter);

		MapSearchReads(MapRead);
		MapProjectReads(MapRead);
		MapProjectGroupReads(MapRead);
		MapOrchestrationReads(MapRead);
		MapExternalTrackerReads(MapRead);
		MapProjectSettingsReads(MapRead);
	}

	[LoggerMessage(Level = LogLevel.Error, Message = "Site route {Path} failed.")]
	private static partial void LogRouteFailed(ILogger logger, Exception exception, string path);

	/// <summary>The first value of a query parameter, trimmed; a blank value is absent. A repeated parameter counts by its first value, as <c>searchParams.get</c> does.</summary>
	private static string? Trimmed(Microsoft.Extensions.Primitives.StringValues values) => values.FirstOrDefault() is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

	/// <summary>True when a query <c>tenant</c> parameter names a tenant other than the tenant of the request.</summary>
	private static bool IsOtherTenant(string? requestedTenant, ApiIdentity identity, LocalTenantRouter? tenantRouter) =>
		requestedTenant is not null
		&& requestedTenant != identity.TenantId
		// A hosted request may name its tenant by slug.
		&& requestedTenant != identity.Tenant?.Slug
		&& (tenantRouter is null || requestedTenant != TenantRouteContext.Current);

	/// <summary>
	/// Every site route that writes asks this before it does anything else. A tenant role that does not allow the write then
	/// answers HTTP 403, whatever the request holds, and not the status that the route gives for a refused write.
	/// </summary>
	private static IResult? DenyWrite(ApiIdentity identity, string method) =>
		RpcMethodAccess.Denial(identity, method) is { } denial
			? Results.Text($"{new JsonObject { ["error"] = denial }.ToJsonString(RpcWire.JsonOptions)}\n", JsonContentType, statusCode: StatusCodes.Status403Forbidden)
			: null;

	private static JsonObject Unavailable() => new JsonObject { ["kind"] = "unavailable" };

	private static IResult Invalid(string message) => Results.Text(message, "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);

	/// <summary>The body is the JSON of the result and one line feed.</summary>
	private static IResult Json(JsonNode? value) => Results.Text($"{(value is null ? "null" : value.ToJsonString(RpcWire.JsonOptions))}\n", JsonContentType);

	/// <summary>One request of a site route: the login, the query, and the RPC methods that it reads through.</summary>
	private sealed class SiteRequest(ApiIdentity identity, string? project, IQueryCollection query, ILogbookStores stores, RpcMethodRegistry registry, CancellationToken cancellationToken)
	{
		public string? Project { get; } = project;

		public IQueryCollection Query { get; } = query;

		/// <summary>Calls an RPC method of the registry as the login. <paramref name="withProject"/> false reads without the project identity.</summary>
		public async Task<JsonNode?> CallAsync(string method, JsonNode? parameters, bool withProject = true)
		{
			var handler = registry.TryGet(method, out var found) ? found : throw new InvalidOperationException($"The RPC method {method} is not registered.");
			var call = new RpcCall(
				identity,
				withProject ? Project : null,
				parameters is null ? null : JsonSerializer.SerializeToElement(parameters, RpcWire.JsonOptions),
				stores,
				cancellationToken);
			return JsonSerializer.SerializeToNode(await handler(call), RpcWire.JsonOptions);
		}

		/// <summary>True when the selected project has an entity of the kind with this ID, reference or short reference.</summary>
		public async Task<bool> HasSelectedProjectEntityAsync(string kind, string entityIdentity)
		{
			var entities = (JsonArray)(await CallAsync(EntityRpc.ListMethod, new JsonObject { ["kind"] = kind }))!;
			return entities.Any(entity =>
				entity!["id"]!.GetValue<string>() == entityIdentity
				|| entity["reference"]!.GetValue<string>() == entityIdentity
				|| entity["shortReference"]!.GetValue<string>() == entityIdentity);
		}
	}
}
