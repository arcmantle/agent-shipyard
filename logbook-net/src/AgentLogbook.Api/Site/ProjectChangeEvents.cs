using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Site;

/// <summary>
/// Shared change-event computation for both <c>POST /api/project-mutation</c> and <c>POST /rpc</c> write calls.
/// Captures touched entity and initiative scope before and after a write, then merges both sides into one
/// <c>snapshot-changed</c> payload for <see cref="ChangeEventBroadcaster"/>.
/// </summary>
internal static class ProjectChangeEvents
{
	private static readonly HashSet<string> SiteMutationMethods = new(StringComparer.Ordinal)
	{
		"applyRelations", "archiveEntity", "assignProjectGroup", "createEntity", "createIssueComment", "createPlanEntry", "createProjectGroup", "defineContextTerm", "deleteEntity", "deleteIssueComment",
		"deletePlanEntry", "deleteProjectGroup", "editProjectGroup", "forgetContextTerm", "linkEntities", "linkPlanEntryEntity", "moveEntity", "restoreContextRevision", "restoreContextTermRevision",
		"restoreEntityRevision", "setEntityBody", "unassignProjectGroup", "unlinkEntities", "unlinkPlanEntryEntity", "updateEntity", "updateEntityStatus", "updateIssueComment",
		"updatePlanEntry", "upsertContext",
	};

	private static readonly HashSet<string> EntityEventMethods = new(StringComparer.Ordinal)
	{
		"archiveEntity", "confirmPlan", "createEntity", "deleteEntity", "moveEntity", "restoreEntityRevision", "setEntityBody", "updateEntity", "updateEntityStatus",
	};

	private static readonly HashSet<string> IssueCommentEventMethods = new(StringComparer.Ordinal)
	{
		"createIssueComment", "deleteIssueComment", "updateIssueComment",
	};

	private static readonly HashSet<string> PlanEntryEventMethods = new(StringComparer.Ordinal)
	{
		"createPlanEntry", "deletePlanEntry", "linkPlanEntryEntity", "unlinkPlanEntryEntity", "updatePlanEntry",
	};

	private static readonly HashSet<string> RelationEventMethods = new(StringComparer.Ordinal)
	{
		"linkEntities", "unlinkEntities",
	};

	private static readonly HashSet<string> ContextEventMethods = new(StringComparer.Ordinal)
	{
		"defineContextTerm", "forgetContextTerm", "restoreContextRevision", "restoreContextTermRevision", "upsertContext",
	};

	private static readonly HashSet<string> OrchestrationEventMethods = new(StringComparer.Ordinal)
	{
		OrchestrationRpc.StartRunMethod,
		OrchestrationRpc.UpdateRunMethod,
		OrchestrationRpc.FinishRunMethod,
		OrchestrationRpc.StopRunMethod,
		OrchestrationRpc.StartSubRunMethod,
		OrchestrationRpc.FinishSubRunMethod,
	};

	private static readonly HashSet<string> WorkspaceEventMethods = new(StringComparer.Ordinal)
	{
		WorkspaceRpc.CreateProjectMethod, WorkspaceRpc.InitializeMethod,
	};

	private static readonly HashSet<string> ProjectGroupEventMethods = new(StringComparer.Ordinal)
	{
		ProjectGroupRpc.CreateMethod,
		ProjectGroupRpc.EditMethod,
		ProjectGroupRpc.DeleteMethod,
		ProjectGroupRpc.AssignMethod,
		ProjectGroupRpc.UnassignMethod,
	};

	private static readonly HashSet<string> BulkEventMethods = new(StringComparer.Ordinal)
	{
		"applyRelations", TenantAdminRpc.DeleteMethod, TenantAdminRpc.DeleteProjectMethod, TenantAdminRpc.MoveInitiativesMethod, "copyMigrationBundle", "importCanonicalChains", "importMigrationBundle", TenantAdminRpc.RenameMethod, "restoreProjectBundle", "restoreTenantContent",
	};

	private static readonly HashSet<string> TenantWideMethods = new(StringComparer.Ordinal)
	{
		WorkspaceRpc.CreateProjectMethod, WorkspaceRpc.InitializeMethod,
		ProjectGroupRpc.CreateMethod, ProjectGroupRpc.EditMethod, ProjectGroupRpc.DeleteMethod, ProjectGroupRpc.AssignMethod, ProjectGroupRpc.UnassignMethod,
		TenantAdminRpc.DeleteMethod, TenantAdminRpc.DeleteProjectMethod, TenantAdminRpc.MoveInitiativesMethod, TenantAdminRpc.RenameMethod,
		"copyMigrationBundle", "importCanonicalChains", "importMigrationBundle", "restoreProjectBundle", "restoreTenantContent",
	};

	private static readonly HashSet<string> RpcBroadcastMethods = new(
		EntityEventMethods
			.Concat(IssueCommentEventMethods)
			.Concat(PlanEntryEventMethods)
			.Concat(RelationEventMethods)
			.Concat(ContextEventMethods)
			.Concat(OrchestrationEventMethods)
			.Concat(WorkspaceEventMethods)
			.Concat(ProjectGroupEventMethods)
			.Concat(BulkEventMethods)
			.Append(IssueBreakdownRpc.ApproveMethod),
		StringComparer.Ordinal);

	private static readonly HashSet<string> StructuralRelationTypes = new(StringComparer.Ordinal)
	{
		"contains", "owns", "records", "tracks", "creates", "decomposes",
	};

	private static readonly HashSet<string> ProjectSummaryEntityKinds = new(StringComparer.Ordinal)
	{
		"epic", "initiative", "issue", "project", "userStory",
	};

	public static bool IsSiteMutationMethod(string method) => SiteMutationMethods.Contains(method);

	public static bool IsRpcBroadcastMethod(string method) => RpcBroadcastMethods.Contains(method);

	public static bool IsTenantWideMethod(string method) => TenantWideMethods.Contains(method);

	public static bool CanAuthorize(ApiIdentity identity, string method) =>
		identity.Roles is null || RpcMethodAccess.For(method) <= RpcMethodAccess.Granted(identity.Roles);

	/// <summary>False when a write method returned a no-op outcome that did not change tracker records.</summary>
	public static bool ShouldPublish(string method, JsonNode? result) => method switch
	{
		IssueBreakdownRpc.ApproveMethod => StringOf(result?["status"]) != "stale",
		WorkspaceRpc.InitializeMethod => BoolOf(result?["created"]) == true,
		WorkspaceRpc.CreateProjectMethod => BoolOf(result?["created"]) != false,
		TenantAdminRpc.RenameMethod => BoolOf(result?["renamed"]) != false,
		TenantAdminRpc.DeleteMethod => BoolOf(result?["removed"]) != false,
		TenantAdminRpc.DeleteProjectMethod => BoolOf(result?["removed"]) != false,
		ProjectGroupRpc.DeleteMethod => BoolOf(result?["removed"]) != false,
		ProjectGroupRpc.UnassignMethod => BoolOf(result?["removed"]) != false,
		_ => true,
	};

	/// <summary>Resolves the canonical project UUID for project-scoped RPC writes; returns null for tenant-wide writes.</summary>
	public static async Task<string?> ResolveProjectIdAsync(RpcScope scope, string method)
	{
		if (IsTenantWideMethod(method))
		{
			return null;
		}

		try
		{
			if (await scope.CallAsync(EntityRpc.ListMethod, new JsonObject { ["kind"] = "project" }) is JsonArray projects)
			{
				foreach (var project in projects)
				{
					if (StringOf(project?["kind"]) == "project" && StringOf(project?["id"]) is { Length: > 0 } projectId)
					{
						return projectId;
					}
				}
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !scope.CancellationToken.IsCancellationRequested)
		{
			// Fall back to the request project identity when project lookup is unavailable.
		}

		return string.IsNullOrWhiteSpace(scope.ProjectIdentity) ? null : scope.ProjectIdentity.Trim();
	}

	/// <summary>What one side (before or after) of a write touches.</summary>
	public static async Task<JsonObject> CaptureAsync(
		RpcScope scope,
		string method,
		JsonNode? parameters,
		JsonNode? result,
		string correlationId,
		string? projectId)
	{
		var input = parameters as JsonObject ?? new JsonObject();
		var output = result as JsonObject ?? new JsonObject();
		var entityOutput = output["entity"] as JsonObject ?? output;
		var category = "unknown";
		var affectedEntityIds = new List<string>();
		var affectedEntityKinds = new List<string>();
		string? relationType = null;
		string? directInitiativeId = null;
		var resolveScopes = true;

		if (EntityEventMethods.Contains(method))
		{
			category = "entity";
			affectedEntityIds = StringValues(entityOutput["id"], entityOutput["entityId"], input["entityId"], input["planId"]);
			affectedEntityKinds = StringValues(entityOutput["kind"], input["kind"]);
			if (method == PlanEntryRpc.ConfirmPlanMethod && affectedEntityKinds.Count == 0)
			{
				affectedEntityKinds.Add("plan");
			}
		}
		else if (IssueCommentEventMethods.Contains(method))
		{
			category = "issue-comment";
			affectedEntityIds = StringValues(output["issueId"], input["issueId"]);
		}
		else if (PlanEntryEventMethods.Contains(method))
		{
			category = "plan-entry";
			var planId = StringValues(output["planId"], input["planId"]).FirstOrDefault();
			if (planId is null && StringOf(input["entryId"]) is { } entryId)
			{
				try
				{
					planId = StringOf((await scope.CallAsync(PlanEntryRpc.GetMethod, new JsonObject { ["entryId"] = entryId }))?["planId"]);
				}
				catch (Exception exception) when (exception is not OperationCanceledException || !scope.CancellationToken.IsCancellationRequested)
				{
					// A deleted Plan entry can only use scope captured before the write.
				}
			}

			affectedEntityIds = StringValues(planId is null ? null : JsonValue.Create(planId), output["relation"]?["toId"], input["targetId"]);
		}
		else if (RelationEventMethods.Contains(method))
		{
			category = "relation";
			var relationOutput = output["relation"] as JsonObject;
			affectedEntityIds = StringValues(relationOutput?["fromId"], relationOutput?["toId"], input["fromId"], input["toId"]);
			relationType = StringOf(relationOutput?["type"]) ?? StringOf(input["relationType"]);
		}
		else if (ContextEventMethods.Contains(method))
		{
			category = "context";
			var contextOutput = output["context"] as JsonObject;
			affectedEntityIds = StringValues(contextOutput?["scopeEntityId"], input["scopeRef"]);
		}
		else if (OrchestrationEventMethods.Contains(method))
		{
			category = "orchestration";
			directInitiativeId = StringOf(output["initiativeId"]);
			var initiativeId = directInitiativeId ?? StringOf(input["initiativeId"]);
			if (initiativeId is null && StringValues(output["runId"], input["runId"]).FirstOrDefault() is { } runId)
			{
				try
				{
					directInitiativeId = StringOf((await scope.CallAsync(OrchestrationRpc.GetRunMethod, new JsonObject { ["runId"] = runId }))?["initiativeId"]);
					initiativeId = directInitiativeId;
				}
				catch (Exception exception) when (exception is not OperationCanceledException || !scope.CancellationToken.IsCancellationRequested)
				{
					// Continue with any issue scope if the orchestration run lookup is unavailable.
				}
			}

			affectedEntityIds = StringValues(initiativeId is null ? null : JsonValue.Create(initiativeId), output["issueId"], input["issueId"]);
		}
		else if (method == IssueBreakdownRpc.ApproveMethod)
		{
			category = "entity";
			var createdRefs = (output["createdIssueReferences"] as JsonArray ?? []).ToArray();
			affectedEntityIds = StringValues([output["targetReference"], .. createdRefs]);
			affectedEntityKinds = ["issue"];
		}
		else if (WorkspaceEventMethods.Contains(method))
		{
			category = "entity";
			affectedEntityIds = StringValues(output["project"]?["id"]);
			affectedEntityKinds = ["project"];
			resolveScopes = false;
		}
		else if (ProjectGroupEventMethods.Contains(method))
		{
			category = "entity";
			var groupProjectIds = (output["projectIds"] as JsonArray ?? []).ToArray();
			affectedEntityIds = StringValues([input["projectId"], output["projectId"], .. groupProjectIds]);
			affectedEntityKinds = ["project"];
			resolveScopes = false;
		}
		else if (BulkEventMethods.Contains(method))
		{
			category = "bulk";
			resolveScopes = false;
		}

		var (resolvedRootIds, scopeKinds, initiativeIds) = resolveScopes && affectedEntityIds.Count > 0
			? await ResolveEntityScopesAsync(scope, affectedEntityIds)
			: ([], [], []);
		if (directInitiativeId is { Length: > 0 } && !initiativeIds.Contains(directInitiativeId, StringComparer.Ordinal))
		{
			initiativeIds.Add(directInitiativeId);
		}

		var allEntityIds = resolvedRootIds.Concat(affectedEntityIds).Distinct(StringComparer.Ordinal).ToList();
		var allKinds = affectedEntityKinds.Concat(scopeKinds).Distinct(StringComparer.Ordinal).ToList();
		var affectsProjectSummary = category switch
		{
			"entity" => allKinds.Any(ProjectSummaryEntityKinds.Contains),
			"relation" => relationType is not null && StructuralRelationTypes.Contains(relationType),
			"bulk" => true,
			_ => false,
		};

		var details = new JsonObject
		{
			["affectedEntityIds"] = ToArray(allEntityIds),
			["affectedEntityKinds"] = ToArray(allKinds),
			["affectedInitiativeIds"] = ToArray(initiativeIds),
			["affectsProjectSummary"] = affectsProjectSummary,
			["category"] = category,
		};
		if (projectId is not null)
		{
			details["projectId"] = projectId;
		}

		details["correlationId"] = correlationId;
		return details;
	}

	/// <summary>An empty capture side used when pre-write capture was skipped or failed.</summary>
	public static JsonObject EmptyDetails(string correlationId, string? projectId)
	{
		var details = new JsonObject
		{
			["affectedEntityIds"] = new JsonArray(),
			["affectedEntityKinds"] = new JsonArray(),
			["affectedInitiativeIds"] = new JsonArray(),
			["affectsProjectSummary"] = false,
			["category"] = "unknown",
		};
		if (projectId is not null)
		{
			details["projectId"] = projectId;
		}

		details["correlationId"] = correlationId;
		return details;
	}

	/// <summary>The event of a write: the union of what both sides touch, with the time and the type (<c>mergeProjectChangeEventDetails</c>).</summary>
	public static JsonObject Merge(JsonObject before, JsonObject after)
	{
		List<string> Union(string name) => StringValues([.. (JsonArray)before[name]!, .. (JsonArray)after[name]!]);
		var merged = new JsonObject
		{
			["affectedEntityIds"] = ToArray(Union("affectedEntityIds")),
			["affectedEntityKinds"] = ToArray(Union("affectedEntityKinds")),
			["affectedInitiativeIds"] = ToArray(Union("affectedInitiativeIds")),
			["affectsProjectSummary"] = before["affectsProjectSummary"]!.GetValue<bool>() || after["affectsProjectSummary"]!.GetValue<bool>(),
			["category"] = after["category"]!.GetValue<string>(),
			["correlationId"] = after["correlationId"]!.GetValue<string>(),
		};
		if ((StringOf(after["projectId"]) ?? StringOf(before["projectId"])) is { } projectId)
		{
			merged["projectId"] = projectId;
		}

		merged["at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
		merged["type"] = "snapshot-changed";
		return merged;
	}

	/// <summary>The canonical IDs and kinds of the named entities and the initiatives that own them, found through structural incoming relations.</summary>
	private static async Task<(List<string> ResolvedRootIds, List<string> EntityKinds, List<string> InitiativeIds)> ResolveEntityScopesAsync(
		RpcScope scope,
		List<string> entityIds)
	{
		var roots = entityIds.ToHashSet(StringComparer.Ordinal);
		var resolvedRoots = new List<string>();
		var kinds = new List<string>();
		var initiatives = new List<string>();
		var visited = new HashSet<string>(StringComparer.Ordinal);
		var pending = new Queue<string>(entityIds);
		while (pending.Count > 0)
		{
			var entityId = pending.Dequeue();
			if (!visited.Add(entityId))
			{
				continue;
			}

			JsonNode? details;
			try
			{
				details = await scope.CallAsync(EntityRpc.GetDetailsMethod, new JsonObject { ["entityId"] = entityId });
			}
			catch (Exception exception) when (exception is not OperationCanceledException || !scope.CancellationToken.IsCancellationRequested)
			{
				// Deleted records and external scope references cannot always be resolved.
				continue;
			}

			var entity = details?["entity"];
			var canonicalId = StringOf(entity?["id"]);
			var kind = StringOf(entity?["kind"]);
			if (roots.Contains(entityId))
			{
				if (canonicalId is { Length: > 0 } && !resolvedRoots.Contains(canonicalId))
				{
					resolvedRoots.Add(canonicalId);
				}

				if (kind is not null && !kinds.Contains(kind))
				{
					kinds.Add(kind);
				}
			}

			if (kind == "initiative")
			{
				if (canonicalId is { Length: > 0 } && !initiatives.Contains(canonicalId))
				{
					initiatives.Add(canonicalId);
				}

				continue;
			}

			foreach (var relation in details?["incoming"] as JsonArray ?? [])
			{
				if (StringOf(relation?["relationType"]) is { } relationType
					&& StructuralRelationTypes.Contains(relationType)
					&& StringOf(relation?["entity"]?["id"]) is { } ownerId)
				{
					pending.Enqueue(ownerId);
				}
			}
		}

		return (resolvedRoots, kinds, initiatives);
	}

	/// <summary>True when the merged event touches a project entity, so subscribers outside a single selected project must receive it.</summary>
	public static bool AffectsProjectEntity(JsonObject changeEvent) =>
		changeEvent["affectedEntityKinds"] is JsonArray kinds
		&& kinds.Any(kind => StringOf(kind) == "project");

	internal static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

	private static bool? BoolOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

	/// <summary>The distinct, non-empty strings among the nodes, in order.</summary>
	private static List<string> StringValues(params JsonNode?[] nodes) =>
		nodes.Select(StringOf).OfType<string>().Where(text => text.Length > 0).Distinct(StringComparer.Ordinal).ToList();

	private static JsonArray ToArray(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

	/// <summary>One authenticated RPC execution scope used to run internal scope-lookup reads through the registry.</summary>
	internal sealed record RpcScope(
		ApiIdentity Identity,
		string? ProjectIdentity,
		ILogbookStores Stores,
		RpcMethodRegistry Registry,
		CancellationToken CancellationToken)
	{
		public async Task<JsonNode?> CallAsync(string method, JsonNode? parameters, bool withProject = true)
		{
			var handler = Registry.TryGet(method, out var found) ? found : throw new InvalidOperationException($"The RPC method {method} is not registered.");
			var call = new RpcCall(
				Identity,
				withProject ? ProjectIdentity : null,
				parameters is null ? null : JsonSerializer.SerializeToElement(parameters, RpcWire.JsonOptions),
				Stores,
				CancellationToken);
			return JsonSerializer.SerializeToNode(await handler(call), RpcWire.JsonOptions);
		}
	}
}
