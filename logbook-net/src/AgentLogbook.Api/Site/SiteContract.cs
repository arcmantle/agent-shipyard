using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;

namespace AgentLogbook.Api.Site;

/// <summary>
/// A query parameter of a site route. <paramref name="Required"/> true means that the route answers HTTP 400 without it.
/// </summary>
internal sealed record SiteQueryParameter(string Name, bool Required, string? Description = null);

/// <summary>
/// The contract of one site route. The OpenAPI document of the API reads it: the route has no other typed description,
/// because it writes its body itself. <paramref name="Result"/> is the body of HTTP 200 and <paramref name="Alternatives"/>
/// are the other bodies that HTTP 200 can have. Every site route also answers the error contracts of <see cref="SiteError"/>
/// and of the plain-text answers.
/// </summary>
internal sealed record SiteOperation(
	string Summary,
	Type Result,
	IReadOnlyList<Type> Alternatives,
	IReadOnlyList<SiteQueryParameter> Query,
	Type? Body = null,
	string Method = "GET",
	Type? Failure = null,
	string ContentType = "application/json",
	bool IncludeCommonQuery = true,
	string RequestContentType = "application/json");

/// <summary>Adds the contract of a site route to its endpoint, where the OpenAPI document of the API reads it.</summary>
internal static class SiteOperationExtensions
{
	public static TBuilder Describe<TBuilder>(this TBuilder route, SiteOperation operation)
		where TBuilder : IEndpointConventionBuilder
	{
		route.WithMetadata(
			operation,
			new Response(StatusCodes.Status200OK, operation.Result, operation.ContentType),
			new Response(StatusCodes.Status401Unauthorized, typeof(SiteError), "application/json"),
			new Response(StatusCodes.Status400BadRequest, typeof(string), "text/plain"),
			new Response(StatusCodes.Status500InternalServerError, typeof(string), "text/plain"));
		if (operation.Failure is { } failure)
		{
			route.WithMetadata(
				new Response(StatusCodes.Status409Conflict, failure, "application/json"),
				new Response(StatusCodes.Status422UnprocessableEntity, failure, "application/json"));
		}

		if (operation.Body is { } body)
		{
			route.WithMetadata(new Body(body, operation.RequestContentType));
		}

		return route;
	}

	private sealed class Response(int statusCode, Type type, string contentType) : IProducesResponseTypeMetadata
	{
		public Type? Type { get; } = type;

		public int StatusCode { get; } = statusCode;

		public IEnumerable<string> ContentTypes { get; } = [contentType];
	}

	private sealed class Body(Type type, string contentType) : IAcceptsMetadata
	{
		public IReadOnlyList<string> ContentTypes { get; } = [contentType];

		public Type? RequestType { get; } = type;

		public bool IsOptional => false;
	}
}

/// <summary>The body of HTTP 401: the request has no valid login.</summary>
internal sealed record SiteError(string Error);

/// <summary>The body of HTTP 200 when the record is outside the selected project or does not exist.</summary>
internal sealed record SiteUnavailable(string Kind);

/// <summary>The body of HTTP 200 of a search route when the tenant of the request is not the tenant of the login.</summary>
internal sealed record SiteUnsupported(string State);

/// <summary>The ADRs of one initiative.</summary>
internal sealed record InitiativeAdrs(EntityRecord Initiative, IReadOnlyList<EntityRecord> Adrs);

/// <summary>The body of <c>GET /api/project-adrs</c>.</summary>
internal sealed record ProjectAdrsResponse(IReadOnlyList<InitiativeAdrs> InitiativeAdrs, IReadOnlyList<EntityRecord> ProjectAdrs);

/// <summary>The body of <c>GET /api/project-debt</c>. <paramref name="Relations"/> is always empty.</summary>
internal sealed record ProjectDebtResponse(IReadOnlyList<EntitySummary> Records, IReadOnlyList<RelationRecord> Relations);

/// <summary>The body of <c>GET /api/project-graph</c>: every record of the project, and the relations between them.</summary>
internal sealed record ProjectGraphResponse(IReadOnlyList<EntityRecord> Records, IReadOnlyList<RelationRecord> Relations);

/// <summary>The body of <c>POST /api/project-mutation</c>. <paramref name="Params"/> are the parameters of the RPC method.</summary>
internal sealed record ProjectMutationRequest(string CorrelationId, string Method, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Params);

/// <summary>What one write changed. The website uses it to refresh the data that the write touched.</summary>
internal sealed record ProjectChangeEvent(
	IReadOnlyList<string> AffectedEntityIds,
	IReadOnlyList<string> AffectedEntityKinds,
	IReadOnlyList<string> AffectedInitiativeIds,
	bool AffectsProjectSummary,
	string Category,
	string CorrelationId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProjectId,
	string At,
	string Type);

/// <summary>The body of HTTP 200 of <c>POST /api/project-mutation</c>. <paramref name="Result"/> is the result of the RPC method.</summary>
internal sealed record ProjectMutationResponse(ProjectChangeEvent Event, JsonElement? Result);

/// <summary>The body of <c>GET /site-config.json</c>. <paramref name="DbPath"/> is empty: this host has no database file, and the website does not use the value.</summary>
internal sealed record SiteConfig(IReadOnlyList<AgentLogbook.Core.Rpc.TenantSummary> AvailableTenants, string CurrentTenant, string DbPath, bool LocalEditor);

/// <summary>An event of <c>GET /events</c> that says an external editor saved a canvas script. The website then loads the script again.</summary>
internal sealed record CanvasScriptChangedEvent(string Type, string Category, string ScriptId, string UpdatedAt, string At);

/// <summary>The body of <c>POST /api/themes/scripts/{id}/open-editor</c>: <paramref name="Editor"/> is <c>zed</c> or <c>vscode</c>.</summary>
internal sealed record OpenCanvasEditorRequest(string Editor);

/// <summary>The answer of <c>POST /api/themes/scripts/{id}/open-editor</c>.</summary>
internal sealed record OpenCanvasEditorResponse(string Folder, string File);

/// <summary>The first event of <c>GET /events</c>. The data of every later event is a <see cref="ProjectChangeEvent"/>.</summary>
internal sealed record SiteConnectedEvent(string Type, string At);

/// <summary>The body of <c>GET /api/orchestration/runs</c> and <c>GET /api/orchestration/initiative-runs</c>.</summary>
internal sealed record OrchestrationRunsResponse(IReadOnlyList<OrchestrationRunRecord> Runs);

/// <summary>The body of <c>POST /api/orchestration/stop</c> for a tracker-only manual stop.</summary>
internal sealed record StopOrchestrationRunSiteRequest(
	string RunId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StopReason = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CorrelationId = null);

/// <summary>The body of HTTP 200 of <c>POST /api/orchestration/stop</c>.</summary>
internal sealed record OrchestrationStopResponse(ProjectChangeEvent Event, OrchestrationRunRecord Result);

/// <summary>The body of HTTP 409 or 422 of <c>POST /api/orchestration/stop</c>.</summary>
internal sealed record SiteOrchestrationError(
	string Error,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Data = null);

/// <summary>The body of <c>POST /api/external-tracker/link</c> and <c>POST /api/external-tracker/relink</c>.</summary>
internal sealed record ExternalTrackerLinkSiteRequest(
	string InitiativeId,
	string Target,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Provider = null);

/// <summary>The body of <c>POST /api/external-tracker/unlink</c> and <c>POST /api/external-tracker/push</c>.</summary>
internal sealed record ExternalTrackerInitiativeSiteRequest(
	string InitiativeId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Provider = null);

/// <summary>The body of <c>POST /api/external-tracker/push-to-board</c>.</summary>
internal sealed record ExternalTrackerPushToBoardSiteRequest(
	string InitiativeId,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Column = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Provider = null);

/// <summary>The body of <c>POST /api/project-settings/asana</c>.</summary>
internal sealed record SetProjectSettingsAsanaSiteRequest(
	string Board,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefaultColumn = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? AutoPush = null);

/// <summary>The body of <c>POST /api/project-settings/clear</c>.</summary>
internal sealed record ClearProjectSettingsProviderSiteRequest(string Provider);

/// <summary>The body of HTTP 409 or 422 for External-tracker sync routes.</summary>
internal sealed record SiteExternalTrackerError(
	string Error,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Data = null);

/// <summary>The body of <c>GET /api/project-groups</c>.</summary>
internal sealed record ProjectGroupsResponse(IReadOnlyList<AgentLogbook.Core.ProjectGroups.ProjectGroupRecord> Groups);

/// <summary>The body of HTTP 200 for project group create, edit, and assign routes.</summary>
internal sealed record ProjectGroupMutationResponse(ProjectChangeEvent Event, AgentLogbook.Core.ProjectGroups.ProjectGroupRecord Result);

/// <summary>The body of HTTP 200 for <c>POST /api/project-groups/delete</c>.</summary>
internal sealed record DeleteProjectGroupMutationResponse(ProjectChangeEvent Event, DeleteProjectGroupResult Result);

/// <summary>The body of HTTP 200 for <c>POST /api/project-groups/unassign</c>.</summary>
internal sealed record UnassignProjectGroupMutationResponse(ProjectChangeEvent Event, UnassignProjectGroupResult Result);

/// <summary>The body of HTTP 422 for project group routes.</summary>
internal sealed record SiteProjectGroupError(
	string Error,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Data = null);
