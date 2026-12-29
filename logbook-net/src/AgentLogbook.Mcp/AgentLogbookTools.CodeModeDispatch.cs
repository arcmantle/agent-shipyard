using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.Orchestration;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Mcp.CodeMode;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>
/// Dispatches <c>logbook.*</c> Code Mode script calls directly onto the existing store and validation logic.
/// Internal calls always return full in-memory JSON without writing per-call <c>.agent-logbook/out/</c> files.
/// </summary>
internal sealed partial class AgentLogbookTools
{
	/// <summary>Per-script execution state: holds the resolved project scope, shares one <see cref="HttpStore"/> safely across concurrent <c>Promise.all</c> calls, and tracks confirmation tokens minted during this run.</summary>
	internal sealed class CodeModeRunContext(Scope scope, AgentLogbookMcpOptions options) : IDisposable
	{
		internal const string SharedOperatingContractFragmentKey = "fragment/agent-logbook-operating-contract";

		private readonly SemaphoreSlim gate = new(1, 1);
		private readonly SemaphoreSlim instructionRetrieveGate = new(1, 1);
		private readonly ConcurrentDictionary<string, byte> mintedConfirmationTokens = new(StringComparer.OrdinalIgnoreCase);
		private readonly HashSet<string> seenInstructionFragments = new(StringComparer.Ordinal);
		private readonly RepositoryGuidanceBatchState guidanceState = new();
		private HttpStore? store;

		public void RecordMintedConfirmationToken(string token) =>
			mintedConfirmationTokens[token.Trim()] = 0;

		public bool WasMintedInCurrentRun(string token) =>
			mintedConfirmationTokens.ContainsKey(token.Trim());

		public Task<Scope> GetScopeAsync(CancellationToken cancellationToken) =>
			Task.FromResult(scope);

		public async Task<RetrievedInstruction> RetrieveInstructionAsync(
			string version,
			string key,
			bool includeSharedContract,
			IReadOnlyList<string>? extraOmitFragments,
			CancellationToken cancellationToken)
		{
			var httpStore = await GetStoreAsync(cancellationToken);
			await instructionRetrieveGate.WaitAsync(cancellationToken);
			try
			{
				var omit = new HashSet<string>(seenInstructionFragments, StringComparer.Ordinal);
				if (!includeSharedContract)
				{
					omit.Add(SharedOperatingContractFragmentKey);
				}

				if (extraOmitFragments is not null)
				{
					foreach (var fragmentKey in extraOmitFragments)
					{
						var trimmed = fragmentKey.Trim();
						if (!string.IsNullOrEmpty(trimmed))
						{
							omit.Add(trimmed);
						}
					}
				}

				var instruction = await httpStore.RetrieveInstructionAsync(
					version,
					key,
					omit.Count > 0 ? [.. omit] : null,
					cancellationToken);
				foreach (var fragment in instruction.Fragments)
				{
					seenInstructionFragments.Add(fragment.Key);
				}

				var body = RepositoryGuidanceLoader.AppendGuidance(
					instruction.Body,
					scope.WorkspaceRoot,
					key,
					guidanceState);
				return instruction with { Body = body };
			}
			finally
			{
				instructionRetrieveGate.Release();
			}
		}

		public async Task<HttpStore> GetStoreAsync(CancellationToken cancellationToken)
		{
			if (store is not null)
			{
				return store;
			}

			await gate.WaitAsync(cancellationToken);
			try
			{
				if (store is not null)
				{
					return store;
				}

				store = await WorkspaceStore.OpenAsync(
					scope.WorkspaceRoot,
					options.GetEnvironmentVariable,
					projectIdentity: scope.Alias ?? scope.ProjectIdentity,
					tenant: scope.Tenant,
					login: scope.Login,
					cancellationToken: cancellationToken);
				return store;
			}
			finally
			{
				gate.Release();
			}
		}

		public void Dispose()
		{
			store?.Dispose();
			instructionRetrieveGate.Dispose();
			gate.Dispose();
		}
	}

	/// <summary>
	/// Validates and dispatches one <c>logbook.*</c> operation for a Code Mode script.
	/// Rejects unknown operations and disallowed writes before resolving scope or touching storage.
	/// </summary>
	internal Task<JsonNode?> DispatchCodeModeOperationAsync(
		CodeModeRunContext context,
		string operation,
		JsonNode? arguments,
		bool allowWrites,
		CancellationToken cancellationToken)
	{
		if (!CodeModeApiCatalog.TryGetOperation(operation, out var spec) || spec is null)
		{
			throw new ToolInputException($"Unknown logbook operation: '{operation}'. Use search_api to discover supported operations.");
		}

		if (spec.Mode != CodeModeApiCatalog.ModeRead && !allowWrites)
		{
			throw new ToolInputException($"Operation '{operation}' is a write operation and is not allowed in run_code_read. Use run_code_write for mutating operations.");
		}

		if (spec.Mode == CodeModeApiCatalog.ModeRead)
		{
			return DispatchCodeModeReadAsync(context, operation, arguments, cancellationToken);
		}

		return DispatchCodeModeWriteAsync(context, operation, arguments, cancellationToken);
	}

	private async Task<JsonNode?> DispatchCodeModeReadAsync(
		CodeModeRunContext context,
		string operation,
		JsonNode? arguments,
		CancellationToken cancellationToken)
	{
		switch (operation)
		{
			// ---- entities (read) ----
			case "entities.show":
			{
				var args = RequireObject(arguments, operation);
				var reference = RequireString(args, "reference", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var details = await store.GetEntityDetailsAsync(reference, cancellationToken);
				return McpJson.Object(("entity", details.Entity.ToSummary()));
			}

			case "entities.body":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var read = await ReadBodyAsync(store, new ResourceBodyReadRequest { Resource = "entity", EntityId = entityId, Revision = revision }, cancellationToken);
				return CombineBodyRead(read);
			}

			case "entities.list":
			{
				var args = RequireObject(arguments, operation);
				var kind = RequireString(args, "kind", operation);
				if (!EntityRules.IsKind(kind))
				{
					throw new ToolInputException($"Unknown entity kind: {kind}");
				}

				var statuses = OptionalStringArray(args, "statuses", operation) ?? [];
				if (statuses.FirstOrDefault(status => !EntityRules.IsValidStatus(kind, status)) is { } invalid)
				{
					throw new ToolInputException($"Invalid {kind} status: {invalid}");
				}

				var parentId = OptionalNonEmptyString(args, "parentId", operation);
				var limit = OptionalPositiveInt(args, "limit", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.QueryEntitiesAsync(
					new QueryEntitiesRequest { Kind = kind, Statuses = statuses, ParentId = parentId, Limit = limit },
					cancellationToken);
				var entities = result.Entities
					.OrderBy(entity => entity.Id, StringComparer.Ordinal)
					.Select(entity => JsonTypes.SerializeToNode(entity, Json)!);
				return new JsonObject
				{
					["entities"] = new JsonArray([.. entities]),
					["total"] = result.Total,
				};
			}

			case "entities.listOrphans":
			{
				var args = OptionalObject(arguments, operation);
				var kind = OptionalNonEmptyString(args, "kind", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var orphans = (await store.ListOrphansAsync(kind, cancellationToken))
					.OrderBy(entity => entity.Id, StringComparer.Ordinal)
					.Select(entity => JsonTypes.SerializeToNode(entity.ToSummary(), Json)!);
				return new JsonObject { ["entities"] = new JsonArray([.. orphans]) };
			}

			case "entities.history":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var revision = RequirePositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var entity = (await store.GetEntityDetailsAsync(entityId, cancellationToken)).Entity;
				var selected = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
				return McpJson.Object(
					("entityId", selected.EntityId),
					("reference", entity.Reference),
					("targetRevision", selected.TargetRevision),
					("headRevision", selected.HeadRevision),
					("title", selected.Title),
					("bodySource", selected.BodySource),
					("category", selected.Category),
					("priority", selected.Priority),
					("type", selected.Type),
					("status", selected.Status),
					("parentId", selected.ParentId),
					("tombstone", selected.Tombstone),
					("author", selected.Author),
					("createdAt", selected.CreatedAt),
					("restoredFromRevision", selected.RestoredFromRevision));
			}

			case "entities.nextWork":
			{
				var args = RequireObject(arguments, operation);
				var scopeId = RequireString(args, "scopeId", operation);
				var limit = OptionalPositiveInt(args, "limit", operation) ?? 5;
				if (limit is < 1 or > 20)
				{
					throw new ToolInputException("Invalid entities.nextWork input: limit must be 1 to 20.");
				}

				var waves = OptionalBool(args, "waves", operation) ?? false;
				var store = await context.GetStoreAsync(cancellationToken);
				var work = await NextWork.ReadAsync(store, scopeId, cancellationToken);
				static IEnumerable<NextWorkItem> Sorted(IEnumerable<NextWorkItem> items) => items
					.OrderByDescending(item => item.Unblocks.Count)
					.ThenBy(item => item.Issue.Id, StringComparer.Ordinal);
				static JsonObject Item(NextWorkItem item) => McpJson.Object(
					("issue", item.Issue.ToSummary()),
					("unfinishedUnblockCount", item.Unblocks.Count),
					("blockers", item.Blockers),
					("unblocks", item.Unblocks));

				var candidates = Sorted(work.Available).Take(limit).ToList();
				var answer = McpJson.Object(
					("initiative", work.Initiative.ToSummary()),
					("available", McpJson.List(candidates.Select(Item))),
					("blocked", McpJson.List(Sorted(work.Blocked).Select(Item))),
					("counts", McpJson.Object(("available", work.Available.Count), ("blocked", work.Blocked.Count))),
					("hasMore", work.Available.Count > candidates.Count));
				if (waves)
				{
					var plan = work.PlanWaves();
					answer["waves"] = McpJson.List(plan.Waves.Select(wave => (JsonNode?)McpJson.List(wave.Select(reference => (JsonNode?)JsonValue.Create(reference)))));
					answer["unplaced"] = McpJson.List(plan.Unplaced.Select(reference => (JsonNode?)JsonValue.Create(reference)));
				}

				return answer;
			}

			case "entities.initiativeBundle":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var bundle = await store.GetInitiativeBundleAsync(initiativeId, cancellationToken);

				static Func<EntityRecord, (string Key, JsonNode Value)> BundleItem(string section) =>
					entity => (JsonTypes.Serialize(new[] { section, entity.Id }, Json), JsonTypes.SerializeToNode(entity.ToSummary(), Json)!);

				static (string Key, JsonNode Value) BundleLink(string section, params (string Field, EntityRecord Entity)[] endpoints) =>
					(JsonTypes.Serialize(new[] { section }.Concat(endpoints.OrderBy(endpoint => endpoint.Field, StringComparer.Ordinal).Select(endpoint => endpoint.Entity.Id)).ToArray(), Json),
						new JsonObject([.. endpoints.Select(endpoint => KeyValuePair.Create<string, JsonNode?>(endpoint.Field, JsonTypes.SerializeToNode(endpoint.Entity.ToSummary(), Json)))]));

				var sections = new (string Name, IEnumerable<(string Key, JsonNode Value)> Items)[]
				{
					("entities", bundle.Entities.Select(BundleItem("entities"))),
					("prds", bundle.Prds.Select(BundleItem("prds"))),
					("userStories", bundle.UserStories.Select(BundleItem("userStories"))),
					("adrs", bundle.Adrs.Select(BundleItem("adrs"))),
					("issues", bundle.Issues.Select(BundleItem("issues"))),
					("fixLinks", bundle.FixLinks.Select(link => BundleLink("fixLinks", ("issue", link.Issue), ("userStory", link.UserStory)))),
					("subIssueLinks", bundle.SubIssueLinks.Select(link => BundleLink("subIssueLinks", ("parent", link.Parent), ("issue", link.Issue)))),
					("blockerLinks", bundle.BlockerLinks.Select(link => BundleLink("blockerLinks", ("source", link.Source), ("target", link.Target)))),
					("constrainsLinks", bundle.ConstrainsLinks.Select(link => BundleLink("constrainsLinks", ("adr", link.Adr), ("issue", link.Issue)))),
					("versionCoverage", bundle.VersionCoverage.Select(coverage => (
						Key: JsonTypes.Serialize(new[] { "versionCoverage", coverage.CalculatedVersionState, coverage.CalculatedVersion }, Json),
						Value: JsonTypes.SerializeToNode(coverage, Json)!))),
				};
				var ordered = sections
					.SelectMany(section => section.Items.Select(item => (Section: section.Name, item.Key, item.Value)))
					.OrderBy(item => item.Key, StringComparer.Ordinal)
					.ToList();

				var result = new JsonObject { ["initiative"] = JsonTypes.SerializeToNode(bundle.Initiative.ToSummary(), Json) };
				foreach (var section in sections)
				{
					result[section.Name] = new JsonArray([.. ordered.Where(item => item.Section == section.Name).Select(item => item.Value.DeepClone())]);
				}

				return result;
			}

			case "entities.listComments":
			{
				var args = RequireObject(arguments, operation);
				var issueId = RequireString(args, "issueId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var issue = (await store.GetEntityDetailsAsync(issueId, cancellationToken)).Entity;
				var page = await store.ListIssueCommentsAsync(new ListIssueCommentsRequest { IssueId = issue.Id, All = true }, cancellationToken);
				var summaries = page.Comments.Select(comment =>
				{
					var node = (JsonObject)JsonTypes.SerializeToNode(comment, Json)!;
					node.Remove("body");
					return (JsonNode)node;
				});
				return new JsonObject
				{
					["comments"] = new JsonArray([.. summaries]),
					["users"] = new JsonArray([.. page.Users.Select(user => JsonTypes.SerializeToNode(user, Json))]),
					["total"] = page.Total,
				};
			}

			case "entities.commentBody":
			{
				var args = RequireObject(arguments, operation);
				var commentId = RequireString(args, "commentId", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var read = await ReadBodyAsync(store, new ResourceBodyReadRequest { Resource = "comment", CommentId = commentId, Revision = revision }, cancellationToken);
				return CombineBodyRead(read);
			}

			case "entities.commentHistory":
			{
				var args = RequireObject(arguments, operation);
				var commentId = RequireString(args, "commentId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var history = await store.ListIssueCommentHistoryAsync(commentId, cancellationToken);
				var items = history.OrderBy(entry => entry.TargetRevision).Select(entry =>
				{
					var node = (JsonObject)JsonTypes.SerializeToNode(entry, Json)!;
					node.Remove("body");
					return (JsonNode)node;
				});
				return new JsonObject { ["history"] = new JsonArray([.. items]) };
			}

			case "entities.projectIdentity":
			{
				var scope = await context.GetScopeAsync(cancellationToken);
				return JsonTypes.SerializeToNode(new ProjectIdentityResult(scope.ProjectIdentity, scope.WorkspaceRoot), Json);
			}

			case "entities.listTenants":
			{
				var store = await context.GetStoreAsync(cancellationToken);
				var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
				var tenants = await store.ListTenantsAsync(cancellationToken);
				return new JsonObject
				{
					["currentTenantId"] = workspace.TenantId,
					["tenants"] = JsonTypes.SerializeToNode(tenants, Json),
				};
			}

			case "entities.deleteInspect":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var impact = await store.GetEntityDetailsAsync(entityId, cancellationToken);
				var confirmation = confirmations.Issue("entity_delete", ("entityId", entityId));
				context.RecordMintedConfirmationToken(confirmation.Token);
				return McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
			}

			case "entities.restoreInspect":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var revision = RequirePositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var impact = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
				var confirmation = confirmations.Issue("entity_restore", ("entityId", entityId), ("revision", revision));
				context.RecordMintedConfirmationToken(confirmation.Token);
				return McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
			}

			case "entities.bodyBackfillInspect":
			{
				var args = OptionalObject(arguments, operation);
				var kinds = OptionalStringArray(args, "kinds", operation);
				var force = OptionalBool(args, "force", operation) ?? false;
				var selected = BodyBackfill.ValidateKinds(kinds);
				var store = await context.GetStoreAsync(cancellationToken);
				var impact = await BodyBackfill.RunAsync(store, selected, dryRun: true, force: force, cancellationToken);
				var confirmation = confirmations.Issue("body_backfill", ("kinds", selected), ("force", force));
				context.RecordMintedConfirmationToken(confirmation.Token);
				return McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
			}

			case "entities.showIssueBreakdown":
			{
				var args = RequireObject(arguments, operation);
				var action = RequireString(args, "action", operation);
				var draftId = OptionalNonEmptyString(args, "draftId", operation);
				var targetId = OptionalNonEmptyString(args, "targetId", operation);
				var isShow = action == "show";
				var isLatest = action == "latest";
				if (!isShow && !isLatest
					|| isShow && (draftId is null || targetId is not null)
					|| isLatest && (targetId is null || draftId is not null))
				{
					throw new ToolInputException("Invalid entities.showIssueBreakdown input: action show requires draftId only, and action latest requires targetId only.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var draft = isShow
					? await store.GetIssueBreakdownDraftAsync(draftId!, cancellationToken)
					: await store.GetLatestIssueBreakdownDraftAsync((await store.GetEntityDetailsAsync(targetId!, cancellationToken)).Entity.Id, cancellationToken);
				var summary = (JsonObject)JsonTypes.SerializeToNode(draft, Json)!;
				summary.Remove("issues");
				return new JsonObject { ["draft"] = summary };
			}

			case "entities.previewIssueBreakdown":
			{
				var args = RequireObject(arguments, operation);
				var draftId = RequireString(args, "draftId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var draft = await store.GetIssueBreakdownDraftAsync(draftId, cancellationToken);
				return new JsonObject { ["draft"] = JsonTypes.SerializeToNode(draft, Json) };
			}

			case "entities.asanaShow":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.GetExternalTrackerLinkAsync(
					new GetExternalTrackerLinkRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(("linked", result.Linked), ("link", result.Link));
			}

			case "entities.asanaPreview":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.PreviewExternalTrackerProgressAsync(
					new PreviewExternalTrackerProgressRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(
					("dryRun", result.DryRun),
					("provider", result.Provider),
					("linked", result.Linked),
					("link", result.Link),
					("summary", result.Summary),
					("htmlNotes", result.HtmlNotes),
					("contentHash", result.ContentHash),
					("lastUpdatedAt", result.LastUpdatedAt));
			}

			case "entities.projectSettingsShow":
			{
				var store = await context.GetStoreAsync(cancellationToken);
				var record = await store.GetProjectSettingsAsync(cancellationToken);
				return JsonTypes.SerializeToNode(record, Json);
			}

			case "entities.asanaCredentialStatus":
			{
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.GetExternalTrackerCredentialStatusAsync(
					new GetExternalTrackerCredentialStatusRequest
					{
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "entities.asanaBoards":
			{
				var args = OptionalObject(arguments, operation);
				var workspaceGid = OptionalNonEmptyString(args, "workspaceGid", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.ListExternalTrackerBoardsAsync(
					new ListExternalTrackerBoardsRequest
					{
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
						WorkspaceGid = workspaceGid,
					},
					cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "entities.asanaColumns":
			{
				var args = RequireObject(arguments, operation);
				var board = RequireString(args, "board", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.ListExternalTrackerSectionsAsync(
					new ListExternalTrackerSectionsRequest
					{
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
						Board = board,
					},
					cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "entities.listProjectGroups":
			{
				var store = await context.GetStoreAsync(cancellationToken);
				return await ListProjectGroupsCoreAsync(store, cancellationToken);
			}

			// ---- plans (read) ----
			case "plans.preview":
			{
				var args = RequireObject(arguments, operation);
				var planId = RequireString(args, "planId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var details = await store.GetEntityDetailsAsync(planId, cancellationToken);
				if (details.Entity.Kind != "plan")
				{
					throw new ToolInputException($"Plan preview requires a Plan: {planId}");
				}

				var proposed = PlanProjection.ProjectProposed(details.Entity, await store.ListPlanEntriesAsync(details.Entity.Id, cancellationToken));
				var plan = new PlanPreview(
					proposed.Reference, proposed.Title, proposed.Goal, proposed.Context, proposed.Current, proposed.HasActiveQuestions, proposed.SnapshotDigest,
					details.Entity.Status, details.Entity.Revision);
				return new JsonObject { ["plan"] = JsonTypes.SerializeToNode(plan, Json) };
			}

			case "plans.listEntries":
			{
				var args = RequireObject(arguments, operation);
				var planId = RequireString(args, "planId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var plan = (await store.GetEntityDetailsAsync(planId, cancellationToken)).Entity;
				var entries = (await store.ListPlanEntriesAsync(plan.Id, cancellationToken))
					.OrderBy(entry => entry.Id, StringComparer.Ordinal)
					.Select(entry => JsonTypes.SerializeToNode(entry.ToSummary(), Json)!);
				return new JsonObject { ["entries"] = new JsonArray([.. entries]) };
			}

			case "plans.showEntry":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var view = OptionalNonEmptyString(args, "view", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var details = view == "details";
				if (view is not (null or "summary" or "details") || !details && revision is not null)
				{
					throw new ToolInputException("Invalid plans.showEntry input: view must be summary or details, and only details accepts revision.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var entry = await store.GetPlanEntryAsync(entryId, cancellationToken);
				if (!details)
				{
					return new JsonObject { ["entry"] = JsonTypes.SerializeToNode(entry.ToSummary(), Json) };
				}

				JsonObject metadata;
				if (revision is { } selectedRevision)
				{
					var target = (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken)).FirstOrDefault(item => item.TargetRevision == selectedRevision)
						?? throw new InvalidOperationException($"Plan-entry revision {selectedRevision} is unavailable.");
					metadata = (JsonObject)JsonTypes.SerializeToNode(target, Json)!;
					metadata.Remove("headRevision");
					metadata["reference"] = entry.Reference;
					metadata["planId"] = entry.PlanId;
					metadata["revision"] = selectedRevision;
				}
				else
				{
					metadata = (JsonObject)JsonTypes.SerializeToNode(entry, Json)!;
				}

				metadata.Remove("body");
				return new JsonObject { ["entry"] = metadata };
			}

			case "plans.entryBody":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var read = await ReadBodyAsync(store, new ResourceBodyReadRequest { Resource = "planEntry", EntryId = entryId, Revision = revision }, cancellationToken);
				return CombineBodyRead(read);
			}

			case "plans.entryHistory":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var entry = await store.GetPlanEntryAsync(entryId, cancellationToken);
				var history = (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken))
					.OrderBy(revision => revision.TargetRevision)
					.Select(revision =>
					{
						var node = (JsonObject)JsonTypes.SerializeToNode(revision, Json)!;
						node.Remove("body");
						return (JsonNode)node;
					});
				return new JsonObject { ["history"] = new JsonArray([.. history]) };
			}

			// ---- context (read) ----
			case "context.show":
			{
				var args = OptionalObject(arguments, operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(scopeRef), cancellationToken);
				var terms = details.Terms.Select(term => JsonTypes.SerializeToNode(
					new ContextTermSummary(term.Id, term.Reference, term.ShortReference, term.CreatedBy, term.UpdatedBy, term.Term, term.Avoid, term.Revision, term.ContentHash, term.CreatedAt, term.UpdatedAt),
					Json)!);
				return new JsonObject
				{
					["context"] = JsonTypes.SerializeToNode(ToContextSummary(details.Context), Json),
					["terms"] = new JsonArray([.. terms]),
				};
			}

			case "context.body":
			{
				var args = OptionalObject(arguments, operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var read = await ReadBodyAsync(store, new ResourceBodyReadRequest { Resource = "context", ScopeRef = scopeRef, Revision = revision }, cancellationToken);
				return CombineBodyRead(read);
			}

			case "context.list":
			{
				var args = OptionalObject(arguments, operation);
				var view = OptionalNonEmptyString(args, "view", operation) ?? "list";
				if (view is not ("list" or "directory"))
				{
					throw new ToolInputException($"Invalid context.list input: view must be list or directory, not {view}.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				if (view == "directory")
				{
					var directory = await store.GetContextDirectoryAsync(cancellationToken);
					return BuildContextDirectoryJson(directory.Shared, directory.Initiatives, directory.Terms, null);
				}

				var contexts = (await store.ListContextsAsync(cancellationToken)).Contexts
					.OrderBy(item => item.Context.Key, StringComparer.Ordinal)
					.Select(item => (JsonNode)new JsonObject
					{
						["context"] = JsonTypes.SerializeToNode(ToContextSummary(item.Context), Json),
						["termCount"] = item.TermCount,
					});
				return new JsonObject { ["contexts"] = new JsonArray([.. contexts]) };
			}

			case "context.search":
			{
				var args = OptionalObject(arguments, operation);
				var query = OptionalNonEmptyString(args, "query", operation);
				var view = OptionalNonEmptyString(args, "view", operation);
				var termsOnly = OptionalBool(args, "termsOnly", operation) ?? false;
				if (view is not (null or "all" or "global" or "initiatives"))
				{
					throw new ToolInputException($"Invalid context.search input: view must be all, global, or initiatives, not {view}.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var trimmed = JavaScriptWhiteSpace.Trim(query ?? string.Empty);
				var selectedView = view ?? "all";
				var directory = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(null, trimmed, selectedView), cancellationToken);
				return BuildContextDirectoryJson(directory.Shared, directory.Initiatives, directory.Terms, directory, termsOnly);
			}

			case "context.conflicts":
			{
				var args = OptionalObject(arguments, operation);
				var query = OptionalNonEmptyString(args, "query", operation);
				var view = OptionalNonEmptyString(args, "view", operation);
				if (view is not (null or "all" or "initiatives"))
				{
					throw new ToolInputException($"Invalid context.conflicts input: view must be all or initiatives, not {view}.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(true, query, view), cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "context.history":
			{
				var args = RequireObject(arguments, operation);
				var revision = RequirePositiveInt(args, "revision", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var contextRecord = (await store.GetContextDetailsAsync(new GetContextDetailsRequest(scopeRef), cancellationToken)).Context;
				var selected = await store.MaterializeContextRevisionAsync(new MaterializeContextRevisionRequest(scopeRef, revision), cancellationToken);
				var metadata = (JsonObject)JsonTypes.SerializeToNode(selected, Json)!;
				metadata.Remove("summary");
				metadata["reference"] = contextRecord.Reference;
				return metadata;
			}

			case "context.showTerm":
			{
				var args = RequireObject(arguments, operation);
				var termName = RequireString(args, "term", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(scopeRef), cancellationToken);
				var term = details.Terms.FirstOrDefault(item => item.Term == termName)
					?? throw new InvalidOperationException("Context term not found.");
				return new JsonObject
				{
					["term"] = JsonTypes.SerializeToNode(
						new ContextTermSummary(term.Id, term.Reference, term.ShortReference, term.CreatedBy, term.UpdatedBy, term.Term, term.Avoid, term.Revision, term.ContentHash, term.CreatedAt, term.UpdatedAt),
						Json),
				};
			}

			case "context.termBody":
			{
				var args = RequireObject(arguments, operation);
				var termName = RequireString(args, "term", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var read = await ReadBodyAsync(store, new ResourceBodyReadRequest { Resource = "contextTerm", Term = termName, ScopeRef = scopeRef, Revision = revision }, cancellationToken);
				return CombineBodyRead(read);
			}

			case "context.termHistory":
			{
				var args = RequireObject(arguments, operation);
				var termName = RequireString(args, "term", operation);
				var revision = RequirePositiveInt(args, "revision", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var selected = await store.MaterializeContextTermRevisionAsync(new MaterializeContextTermRevisionRequest(scopeRef, termName, revision), cancellationToken);
				var serialized = (JsonObject)JsonTypes.SerializeToNode(selected, Json)!;
				var metadata = new JsonObject();
				foreach (var key in new[] { "id", "contextKey", "targetRevision", "headRevision", "term", "avoid", "tombstone", "author", "createdAt", "restoredFromRevision" })
				{
					metadata[key] = serialized[key]?.DeepClone();
				}

				metadata["reference"] = CanonicalReference.Encode(ReferenceKind.ContextTerm, selected.Id);
				return metadata;
			}

			// ---- relations (read) ----
			case "relations.query":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var direction = OptionalNonEmptyString(args, "direction", operation);
				if (direction is not (null or "incoming" or "outgoing" or "both"))
				{
					throw new ToolInputException($"Invalid relations.query input: direction must be incoming, outgoing, or both, not {direction}.");
				}

				var types = OptionalStringArray(args, "types", operation);
				if (types?.Any(string.IsNullOrEmpty) == true)
				{
					throw new ToolInputException("Invalid relations.query input: types must not contain empty strings.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.QueryEntityRelationsAsync(new QueryEntityRelationsRequest { EntityId = entityId, Direction = direction, Types = types }, cancellationToken);
				var relations = result.Incoming.Select(link => (Direction: "incoming", Link: link))
					.Concat(result.Outgoing.Select(link => (Direction: "outgoing", Link: link)))
					.Select(item => (item.Direction, Edge: (object)item.Link, Key: JsonTypes.Serialize(new[] { item.Direction, item.Link.RelationType, item.Link.Entity.Id }, Json)));
				var planEntries = result.PlanEntries.Select(entry => (
					Direction: "planEntries",
					Edge: (object)entry.ToSummary(),
					Key: JsonTypes.Serialize(new[] { "planEntries", "informs", entry.Id }, Json)));
				var ordered = relations.Concat(planEntries)
					.OrderBy(item => item.Key, StringComparer.Ordinal)
					.ToList();
				var entity = McpJson.Object(("id", result.Entity.Id), ("reference", result.Entity.Reference), ("kind", result.Entity.Kind), ("revision", result.Entity.Revision));
				return McpJson.Object(
					("entity", entity),
					("incoming", McpJson.List(ordered.Where(item => item.Direction == "incoming").Select(item => item.Edge))),
					("outgoing", McpJson.List(ordered.Where(item => item.Direction == "outgoing").Select(item => item.Edge))),
					("planEntries", McpJson.List(ordered.Where(item => item.Direction == "planEntries").Select(item => item.Edge))));
			}

			// ---- instructions (read) ----
			case "instructions.retrieve":
			{
				var args = RequireObject(arguments, operation);
				var key = RequireString(args, "key", operation);
				var includeSharedContract = OptionalBool(args, "includeSharedContract", operation) ?? true;
				var omitFragments = OptionalStringArray(args, "omitFragments", operation);
				var instruction = await context.RetrieveInstructionAsync(
					options.ToolVersion,
					key,
					includeSharedContract,
					omitFragments,
					cancellationToken);
				return new JsonObject
				{
					["version"] = instruction.Version,
					["body"] = instruction.Body,
				};
			}

			case "instructions.list":
			{
				var store = await context.GetStoreAsync(cancellationToken);
				var sources = await store.ListInstructionSourcesAsync(options.ToolVersion, cancellationToken);
				return JsonTypes.SerializeToNode(sources, Json);
			}

			case "instructions.body":
			{
				var args = RequireObject(arguments, operation);
				var key = RequireString(args, "key", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var read = await ReadBodyAsync(store, new ResourceBodyReadRequest { Resource = "instructionSource", Key = key, Revision = revision }, cancellationToken);
				return CombineBodyRead(read);
			}

			case "instructions.history":
			{
				var args = RequireObject(arguments, operation);
				var key = RequireString(args, "key", operation);
				var action = RequireString(args, "action", operation);
				var revision = OptionalPositiveInt(args, "revision", operation);
				if (action is not ("list" or "revision") || (action == "revision") != (revision is > 0))
				{
					throw new ToolInputException("Invalid instructions.history input: action list takes key only, and action revision requires a positive revision.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				if (action == "list")
				{
					var history = await store.ListInstructionHistoryAsync(options.ToolVersion, key, cancellationToken);
					var revisions = history.Revisions
						.OrderBy(item => item.Source.Revision)
						.Select(item => (JsonNode)McpJson.Object(
							("key", item.Key),
							("kind", item.Kind),
							("source", item.Source)));
					return new JsonObject
					{
						["version"] = history.Version,
						["key"] = history.Key,
						["revisions"] = new JsonArray([.. revisions]),
					};
				}

				var selected = await store.ReadInstructionRevisionAsync(options.ToolVersion, key, revision!.Value, cancellationToken);
				return McpJson.Object(
					("version", selected.Version),
					("key", selected.Key),
					("kind", selected.Kind),
					("source", selected.Source));
			}

			case "instructions.inspect":
			{
				var args = RequireObject(arguments, operation);
				var action = RequireString(args, "action", operation);
				var key = RequireString(args, "key", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				switch (action)
				{
					case "compare":
					{
						var comparison = await store.CompareInstructionSourceAsync(options.ToolVersion, key, cancellationToken);
						return JsonTypes.SerializeToNode(comparison, Json);
					}

					case "dependencies":
					{
						var inspection = await store.InspectInstructionDependenciesAsync(options.ToolVersion, key, cancellationToken);
						return new JsonObject
						{
							["key"] = inspection.Key,
							["version"] = options.ToolVersion,
							["source"] = JsonTypes.SerializeToNode(inspection.Source, Json),
							["dependencies"] = new JsonArray([.. inspection.Dependencies.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => JsonTypes.SerializeToNode(item, Json))]),
							["affectedInstructions"] = new JsonArray([.. inspection.AffectedInstructions.Order(StringComparer.Ordinal).Select(item => (JsonNode?)JsonValue.Create(item))]),
							["modifiedFragments"] = new JsonArray([.. inspection.ModifiedFragments.Order(StringComparer.Ordinal).Select(item => (JsonNode?)JsonValue.Create(item))]),
						};
					}

					case "preview":
					{
						if (!args.TryGetPropertyValue("changes", out var changesNode) || changesNode is not JsonArray changesArray || changesArray.Count == 0)
						{
							throw new ToolInputException("Invalid instructions.inspect input: preview requires a non-empty changes array.");
						}

						var changes = new List<PreviewInstructionChange>(changesArray.Count);
						foreach (var item in changesArray)
						{
							if (item is not JsonObject obj)
							{
								throw new ToolInputException("Invalid instructions.inspect input: each change must be an object with key and body.");
							}

							var changeKey = RequireString(obj, "key", operation);
							if (!obj.TryGetPropertyValue("body", out var bodyNode) || bodyNode is not JsonValue bodyValue || !bodyValue.TryGetValue<string>(out var changeBody))
							{
								throw new ToolInputException("Invalid instructions.inspect input: each change requires a string body.");
							}

							changes.Add(new PreviewInstructionChange { Key = changeKey, Body = changeBody });
						}

						var preview = await store.PreviewInstructionAsync(options.ToolVersion, key, changes, cancellationToken);
						return JsonTypes.SerializeToNode(preview, Json);
					}

					default:
						throw new ToolInputException($"Invalid instructions.inspect input: action must be compare, dependencies, or preview, not {action}.");
				}
			}

			case "instructions.resetInspect":
			{
				var args = RequireObject(arguments, operation);
				var scope = RequireString(args, "scope", operation);
				var key = OptionalNonEmptyString(args, "key", operation);
				var version = options.ToolVersion;
				var store = await context.GetStoreAsync(cancellationToken);
				if (scope == "one")
				{
					if (key is null)
					{
						throw new ToolInputException("Invalid instructions.resetInspect input: scope one requires key.");
					}

					var tenantId = (await store.InspectInstructionResetAllAsync(version, cancellationToken)).Owner.TenantId;
					var impact = await store.InspectInstructionResetAsync(version, key, cancellationToken);
					var confirmation = confirmations.Issue("instruction_reset", ("tenantId", tenantId), ("key", key), ("expectedRevision", impact.CurrentSource.Source.Revision), ("impact", impact));
					context.RecordMintedConfirmationToken(confirmation.Token);
					return McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
				}

				if (scope == "all")
				{
					if (key is not null)
					{
						throw new ToolInputException("Invalid instructions.resetInspect input: scope all does not accept key.");
					}

					var allImpact = await store.InspectInstructionResetAllAsync(version, cancellationToken);
					var confirmation = confirmations.Issue("instruction_reset_all", ("impact", allImpact));
					context.RecordMintedConfirmationToken(confirmation.Token);
					return McpJson.Object(("impact", allImpact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
				}

				throw new ToolInputException($"Invalid instructions.resetInspect input: scope must be one or all, not {scope}.");
			}

			// ---- orchestration (read) ----
			case "orchestration.read":
			{
				var args = RequireObject(arguments, operation);
				var action = RequireString(args, "action", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				switch (action)
				{
					case "list":
					{
						if (args.ContainsKey("runId") && args["runId"] is not null)
						{
							throw new ToolInputException("Invalid orchestration.read input: list does not accept runId.");
						}

						var initiativeId = OptionalNonEmptyString(args, "initiativeId", operation);
						var statuses = OptionalStringArray(args, "statuses", operation);
						if (statuses is { Length: > 0 } && statuses.Any(status => !OrchestrationRules.IsRunStatus(status)))
						{
							throw new ToolInputException("Invalid orchestration.read input: each status must be running, blocked, completed, stopped, or cancelled.");
						}

						var limit = OptionalPositiveInt(args, "limit", operation);
						var runs = await store.ListOrchestrationRunsAsync(
							new ListOrchestrationRunsRequest
							{
								InitiativeId = initiativeId,
								Statuses = statuses,
								Limit = limit,
							},
							cancellationToken);
						return McpJson.Object(("runs", runs));
					}

					case "show":
					{
						var runId = RequireString(args, "runId", operation);
						var run = await store.GetOrchestrationRunAsync(runId, cancellationToken);
						return McpJson.Object(("run", run));
					}

					default:
						throw new ToolInputException($"Invalid orchestration.read action: {action}. Expected list or show.");
				}
			}

			default:
				throw new InvalidOperationException($"Read operation '{operation}' is not implemented.");
		}
	}

	private async Task<JsonNode?> DispatchCodeModeWriteAsync(
		CodeModeRunContext context,
		string operation,
		JsonNode? arguments,
		CancellationToken cancellationToken)
	{
		switch (operation)
		{
			// ---- entities (write) ----
			case "entities.create":
			{
				var args = RequireObject(arguments, operation);
				var kind = RequireString(args, "kind", operation);
				if (!EntityRules.IsKind(kind))
				{
					throw new ToolInputException($"Unknown entity kind: {kind}");
				}

				var title = RequireString(args, "title", operation);
				var body = OptionalString(args, "body", operation);
				var parentId = OptionalNonEmptyString(args, "parentId", operation);
				var status = OptionalNonEmptyString(args, "status", operation);
				if (status is not null && !EntityRules.IsValidStatus(kind, status))
				{
					throw new ToolInputException($"Invalid {kind} status: {status}");
				}

				var category = OptionalNonEmptyString(args, "category", operation);
				var priority = OptionalNonEmptyString(args, "priority", operation);
				var type = OptionalNonEmptyString(args, "type", operation);
				var links = OptionalEntityLinks(args, "links", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var entity = await store.CreateEntityAsync(
					new CreateEntityRequest
					{
						Kind = kind,
						Title = title,
						Body = body,
						ParentId = parentId,
						Status = status,
						Category = category,
						Priority = priority,
						Type = type,
						Links = links,
					},
					cancellationToken);
				return McpJson.Object(("entity", entity));
			}

			case "entities.edit":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var expectedRevision = RequirePositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = RequireString(args, "expectedContentHash", operation);
				var title = OptionalNonEmptyString(args, "title", operation);
				var body = OptionalString(args, "body", operation);
				var category = OptionalString(args, "category", operation);
				var priority = OptionalString(args, "priority", operation);
				var type = OptionalString(args, "type", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var entity = await store.UpdateEntityAsync(
					new UpdateEntityRequest
					{
						EntityId = entityId,
						Title = title,
						Body = body,
						Category = category,
						Priority = priority,
						Type = type,
						TypeIsSet = type is not null,
						ExpectedRevision = expectedRevision,
						ExpectedContentHash = expectedContentHash,
					},
					cancellationToken);
				return McpJson.Object(("entity", entity));
			}

			case "entities.status":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var status = RequireString(args, "status", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var details = await store.GetEntityDetailsAsync(entityId, cancellationToken);
				if (!EntityRules.IsValidStatus(details.Entity.Kind, status))
				{
					throw new ToolInputException($"Invalid {details.Entity.Kind} status: {status}");
				}

				var updated = await store.UpdateEntityStatusAsync(entityId, status, cancellationToken);
				return JsonTypes.SerializeToNode(updated, Json);
			}

			case "entities.move":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var newParentId = RequireString(args, "newParentId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var moved = await store.MoveEntityAsync(entityId, newParentId, cancellationToken);
				return JsonTypes.SerializeToNode(moved, Json);
			}

			case "entities.archive":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var archived = await store.ArchiveEntityAsync(entityId, cancellationToken);
				return JsonTypes.SerializeToNode(archived, Json);
			}

			case "entities.delete":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var confirmationToken = RequireString(args, "confirmationToken", operation);
				RejectSameRunConfirmationToken(context, confirmationToken, operation);
				confirmations.Consume(confirmationToken, "entity_delete", ("entityId", entityId));
				var store = await context.GetStoreAsync(cancellationToken);
				var deleted = await store.DeleteEntityAsync(entityId, cancellationToken);
				return JsonTypes.SerializeToNode(deleted, Json);
			}

			case "entities.restore":
			{
				var args = RequireObject(arguments, operation);
				var entityId = RequireString(args, "entityId", operation);
				var revision = RequirePositiveInt(args, "revision", operation);
				var confirmationToken = RequireString(args, "confirmationToken", operation);
				if (!IsUuid(confirmationToken))
				{
					throw new ToolInputException("Invalid entities.restore input: confirmationToken must be a valid UUID.");
				}

				RejectSameRunConfirmationToken(context, confirmationToken, operation);
				confirmations.Consume(confirmationToken, "entity_restore", ("entityId", entityId), ("revision", revision));
				var store = await context.GetStoreAsync(cancellationToken);
				var target = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
				var head = await store.MaterializeEntityRevisionAsync(entityId, target.HeadRevision, cancellationToken);
				var restored = await store.RestoreEntityRevisionAsync(
					new RestoreEntityRevisionRequest(entityId, revision, head.HeadRevision, ContentHash.ForEntity(head.Title, head.Body)),
					cancellationToken);
				return JsonTypes.SerializeToNode(restored, Json);
			}

			case "entities.createComment":
			{
				var args = RequireObject(arguments, operation);
				var issueId = RequireString(args, "issueId", operation);
				var body = RequireString(args, "body", operation);
				var referencedIssueIdsInput = OptionalStringArray(args, "referencedIssueIds", operation);
				if (referencedIssueIdsInput?.Any(string.IsNullOrEmpty) == true)
				{
					throw new ToolInputException("Invalid entities.createComment input: referencedIssueIds must not contain empty strings.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var referencedIssueIds = referencedIssueIdsInput is null ? null : await ResolveIssueIdsAsync(store, referencedIssueIdsInput, cancellationToken);
				var comment = await store.CreateIssueCommentAsync(
					new CreateIssueCommentRequest { IssueId = issueId, Body = body, ReferencedIssueIds = referencedIssueIds },
					cancellationToken);
				return McpJson.Object(("comment", comment));
			}

			case "entities.editComment":
			{
				var args = RequireObject(arguments, operation);
				var commentId = RequireString(args, "commentId", operation);
				var body = RequireString(args, "body", operation);
				var expectedRevision = RequirePositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = RequireString(args, "expectedContentHash", operation);
				var referencedIssueIdsInput = OptionalStringArray(args, "referencedIssueIds", operation);
				if (referencedIssueIdsInput?.Any(string.IsNullOrEmpty) == true)
				{
					throw new ToolInputException("Invalid entities.editComment input: referencedIssueIds must not contain empty strings.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var referencedIssueIds = referencedIssueIdsInput is null ? null : await ResolveIssueIdsAsync(store, referencedIssueIdsInput, cancellationToken);
				var comment = await store.UpdateIssueCommentAsync(
					new UpdateIssueCommentRequest
					{
						CommentId = commentId,
						Body = body,
						ReferencedIssueIds = referencedIssueIds,
						ExpectedRevision = expectedRevision,
						ExpectedContentHash = expectedContentHash,
					},
					cancellationToken);
				return McpJson.Object(("comment", comment));
			}

			case "entities.deleteComment":
			{
				var args = RequireObject(arguments, operation);
				var commentId = RequireString(args, "commentId", operation);
				var expectedRevision = RequirePositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = RequireString(args, "expectedContentHash", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var comment = await store.DeleteIssueCommentAsync(
					new DeleteIssueCommentRequest(commentId, expectedRevision, expectedContentHash),
					cancellationToken);
				return McpJson.Object(("comment", comment));
			}

			case "entities.createIssueBreakdown":
			{
				var args = RequireObject(arguments, operation);
				var targetId = RequireString(args, "targetId", operation);
				if (!args.TryGetPropertyValue("issues", out var issuesNode) || issuesNode is not JsonArray issuesArray || issuesArray.Count == 0)
				{
					throw new ToolInputException("Invalid entities.createIssueBreakdown input: issues must be a non-empty array.");
				}

				var normalized = new JsonArray();
				foreach (var issue in issuesArray)
				{
					normalized.Add((JsonNode?)NormalizeBreakdownIssue(issue));
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var target = await store.GetEntityDetailsAsync(targetId, cancellationToken);
				var draft = await store.CreateIssueBreakdownDraftAsync(target.Entity.Id, normalized, cancellationToken);
				return McpJson.Object(("draft", draft));
			}

			case "entities.approveIssueBreakdown":
			{
				var args = RequireObject(arguments, operation);
				var draftId = RequireString(args, "draftId", operation);
				var snapshotDigest = RequireString(args, "snapshotDigest", operation);
				if (!IsDigest(snapshotDigest))
				{
					throw new ToolInputException("Invalid entities.approveIssueBreakdown input: snapshotDigest must be 64 lower-case hexadecimal characters.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.ApproveIssueBreakdownDraftAsync(draftId, snapshotDigest, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "entities.renameTenant":
			{
				var args = RequireObject(arguments, operation);
				var previousTenantId = RequireString(args, "previousTenantId", operation);
				var newTenantId = RequireString(args, "newTenantId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.RenameTenantAsync(previousTenantId, newTenantId, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "entities.bodyBackfill":
			{
				var args = RequireObject(arguments, operation);
				var confirmationToken = RequireString(args, "confirmationToken", operation);
				var kinds = OptionalStringArray(args, "kinds", operation);
				var force = OptionalBool(args, "force", operation) ?? false;
				var selected = BodyBackfill.ValidateKinds(kinds);
				RejectSameRunConfirmationToken(context, confirmationToken, operation);
				confirmations.Consume(confirmationToken, "body_backfill", ("kinds", selected), ("force", force));
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await BodyBackfill.RunAsync(store, selected, dryRun: false, force: force, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "entities.asanaLink":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var target = RequireString(args, "target", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.LinkExternalTrackerAsync(
					new LinkExternalTrackerRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
						Target = target,
					},
					cancellationToken);
				return McpJson.Object(("link", result.Link), ("verifiedTask", result.VerifiedTask));
			}

			case "entities.asanaRelink":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var target = RequireString(args, "target", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.RelinkExternalTrackerAsync(
					new RelinkExternalTrackerRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
						Target = target,
					},
					cancellationToken);
				return McpJson.Object(("link", result.Link), ("verifiedTask", result.VerifiedTask));
			}

			case "entities.asanaUnlink":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.UnlinkExternalTrackerAsync(
					new UnlinkExternalTrackerRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(("unlinked", result.Unlinked), ("initiativeId", result.InitiativeId), ("provider", result.Provider));
			}

			case "entities.asanaPush":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.PushExternalTrackerProgressAsync(
					new PushExternalTrackerProgressRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(
					("provider", result.Provider),
					("link", result.Link),
					("subtask", result.Subtask),
					("created", result.Created),
					("recreated", result.Recreated),
					("completed", result.Completed),
					("summary", result.Summary),
					("htmlNotes", result.HtmlNotes),
					("contentHash", result.ContentHash),
					("lastUpdatedAt", result.LastUpdatedAt));
			}

			case "entities.projectSettingsUpsert":
			{
				var args = RequireObject(arguments, operation);
				if (!args.TryGetPropertyValue("settings", out var settingsNode) || settingsNode is not JsonObject settingsObject)
				{
					throw new ToolInputException("Invalid entities.projectSettingsUpsert input: settings must be an object.");
				}

				ProjectSettingsDocument settings;
				try
				{
					using var doc = JsonDocument.Parse(settingsObject.ToJsonString());
					ProjectSettingsContract.RejectSecrets(doc.RootElement);
					settings = JsonTypes.Deserialize<ProjectSettingsDocument>(doc.RootElement, RpcWire.JsonOptions)
						?? throw new ToolInputException("Invalid entities.projectSettingsUpsert input: settings must be a valid ProjectSettingsDocument.");
				}
				catch (ProjectSettingsException exception)
				{
					throw new ToolInputException(exception.Message);
				}
				catch (JsonException exception)
				{
					throw new ToolInputException($"Invalid entities.projectSettingsUpsert input: {exception.Message}");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var record = await store.UpsertProjectSettingsAsync(
					new UpsertProjectSettingsRequest { Settings = settings },
					cancellationToken);
				return JsonTypes.SerializeToNode(record, Json);
			}

			case "entities.projectSettingsSetAsana":
			{
				var args = RequireObject(arguments, operation);
				var board = RequireString(args, "board", operation);
				var defaultColumn = OptionalNonEmptyString(args, "defaultColumn", operation);
				var autoPush = OptionalBool(args, "autoPush", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var record = await store.SetProjectSettingsAsanaAsync(
					new SetProjectSettingsAsanaRequest
					{
						Board = board,
						DefaultColumn = defaultColumn,
						AutoPush = autoPush,
					},
					cancellationToken);
				return JsonTypes.SerializeToNode(record, Json);
			}

			case "entities.projectSettingsClear":
			{
				var args = RequireObject(arguments, operation);
				var provider = RequireString(args, "provider", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var record = await store.ClearProjectSettingsProviderAsync(
					new ClearProjectSettingsProviderRequest
					{
						Provider = provider,
					},
					cancellationToken);
				return JsonTypes.SerializeToNode(record, Json);
			}

			case "entities.asanaPushToBoard":
			{
				var args = RequireObject(arguments, operation);
				var initiativeId = RequireString(args, "initiativeId", operation);
				var column = OptionalNonEmptyString(args, "column", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.PushExternalTrackerToBoardAsync(
					new PushExternalTrackerToBoardRequest
					{
						InitiativeId = initiativeId,
						Provider = AgentLogbook.Core.Asana.AsanaTaskIdentifier.ProviderName,
						Column = column,
					},
					cancellationToken);
				return McpJson.Object(
					("provider", result.Provider),
					("boardGid", result.BoardGid),
					("boardName", result.BoardName),
					("columnGid", result.ColumnGid),
					("columnName", result.ColumnName),
					("parentTask", result.ParentTask),
					("link", result.Link),
					("subtask", result.Subtask),
					("completed", result.Completed),
					("summary", result.Summary),
					("htmlNotes", result.HtmlNotes),
					("contentHash", result.ContentHash),
					("lastUpdatedAt", result.LastUpdatedAt));
			}

			case "entities.createProjectGroup":
			{
				var args = RequireObject(arguments, operation);
				var name = RequireString(args, "name", operation);
				var description = OptionalString(args, "description", operation);
				var color = OptionalString(args, "color", operation);
				var icon = OptionalString(args, "icon", operation);
				var sortOrder = OptionalInt(args, "sortOrder", operation);
				var parentGroupId = OptionalString(args, "parentGroupId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				return await CreateProjectGroupCoreAsync(store, name, description, color, icon, sortOrder, parentGroupId, cancellationToken);
			}

			case "entities.editProjectGroup":
			{
				var args = RequireObject(arguments, operation);
				var groupId = RequireString(args, "groupId", operation);
				var name = OptionalString(args, "name", operation);
				var description = OptionalString(args, "description", operation);
				var clearDescription = OptionalBool(args, "clearDescription", operation) ?? false;
				var color = OptionalString(args, "color", operation);
				var icon = OptionalString(args, "icon", operation);
				var sortOrder = OptionalInt(args, "sortOrder", operation);
				var parentGroupId = OptionalString(args, "parentGroupId", operation);
				var clearParentGroup = OptionalBool(args, "clearParentGroup", operation) ?? false;
				var store = await context.GetStoreAsync(cancellationToken);
				return await EditProjectGroupCoreAsync(store, groupId, name, description, clearDescription, color, icon, sortOrder, parentGroupId, clearParentGroup, cancellationToken);
			}

			case "entities.deleteProjectGroup":
			{
				var args = RequireObject(arguments, operation);
				var groupId = RequireString(args, "groupId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				return await DeleteProjectGroupCoreAsync(store, groupId, cancellationToken);
			}

			case "entities.assignProjectGroup":
			{
				var args = RequireObject(arguments, operation);
				var groupId = RequireString(args, "groupId", operation);
				var projectId = OptionalNonEmptyString(args, "projectId", operation);
				var scope = await context.GetScopeAsync(cancellationToken);
				var store = await context.GetStoreAsync(cancellationToken);
				return await AssignProjectGroupCoreAsync(store, scope, groupId, projectId, cancellationToken);
			}

			case "entities.unassignProjectGroup":
			{
				var args = OptionalObject(arguments, operation);
				var projectId = OptionalNonEmptyString(args, "projectId", operation);
				var scope = await context.GetScopeAsync(cancellationToken);
				var store = await context.GetStoreAsync(cancellationToken);
				return await UnassignProjectGroupCoreAsync(store, scope, projectId, cancellationToken);
			}

			// ---- plans (write) ----
			case "plans.confirm":
			{
				var args = RequireObject(arguments, operation);
				var planId = RequireString(args, "planId", operation);
				var snapshotDigest = RequireString(args, "snapshotDigest", operation);
				if (!IsDigest(snapshotDigest))
				{
					throw new ToolInputException("Invalid plans.confirm input: snapshotDigest must be 64 lower-case hexadecimal characters.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.ConfirmPlanAsync(planId, snapshotDigest, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "plans.createEntry":
			{
				var args = RequireObject(arguments, operation);
				var planId = RequireString(args, "planId", operation);
				var role = RequireString(args, "role", operation);
				if (!PlanEntryRoles.Contains(role))
				{
					throw new ToolInputException($"Invalid plans.createEntry input: role must be one of {string.Join(", ", PlanEntryRoles)}, not {role}.");
				}

				var body = RequireString(args, "body", operation);
				var scopeDirection = OptionalNonEmptyString(args, "scopeDirection", operation);
				if (scopeDirection is not null && !PlanEntryScopeDirections.Contains(scopeDirection))
				{
					throw new ToolInputException($"Invalid plans.createEntry input: scopeDirection must be included or excluded, not {scopeDirection}.");
				}

				var referencedEntityIdsInput = OptionalStringArray(args, "referencedEntityIds", operation);
				if (referencedEntityIdsInput?.Any(string.IsNullOrEmpty) == true)
				{
					throw new ToolInputException("Invalid plans.createEntry input: referencedEntityIds must not contain empty strings.");
				}

				var supersededEntryIdsInput = OptionalStringArray(args, "supersededEntryIds", operation);
				if (supersededEntryIdsInput?.Any(string.IsNullOrEmpty) == true)
				{
					throw new ToolInputException("Invalid plans.createEntry input: supersededEntryIds must not contain empty strings.");
				}

				var store = await context.GetStoreAsync(cancellationToken);
				var referencedEntityIds = referencedEntityIdsInput is null ? null : await ResolveIssueIdsAsync(store, referencedEntityIdsInput, cancellationToken);
				IReadOnlyList<string>? supersededEntryIds = null;
				if (supersededEntryIdsInput is not null)
				{
					var ids = new List<string>(supersededEntryIdsInput.Length);
					foreach (var reference in supersededEntryIdsInput)
					{
						ids.Add((await store.GetPlanEntryAsync(reference, cancellationToken)).Id);
					}

					supersededEntryIds = ids;
				}

				var entry = await store.CreatePlanEntryAsync(
					new CreatePlanEntryRequest
					{
						PlanId = planId,
						Role = role,
						Body = body,
						ScopeDirection = scopeDirection,
						ReferencedEntityIds = referencedEntityIds,
						SupersededEntryIds = supersededEntryIds,
					},
					cancellationToken);
				return McpJson.Object(("entry", entry));
			}

			case "plans.editEntry":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var body = RequireString(args, "body", operation);
				var expectedRevision = RequirePositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = RequireString(args, "expectedContentHash", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var resolvedId = (await store.GetPlanEntryAsync(entryId, cancellationToken)).Id;
				var entry = await store.UpdatePlanEntryAsync(
					new UpdatePlanEntryRequest(resolvedId, body, expectedRevision, expectedContentHash),
					cancellationToken);
				return McpJson.Object(("entry", entry));
			}

			case "plans.deleteEntry":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var expectedRevision = RequirePositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = RequireString(args, "expectedContentHash", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var resolvedId = (await store.GetPlanEntryAsync(entryId, cancellationToken)).Id;
				var entry = await store.DeletePlanEntryAsync(
					new DeletePlanEntryRequest(resolvedId, expectedRevision, expectedContentHash),
					cancellationToken);
				return McpJson.Object(("entry", entry));
			}

			case "plans.linkEntryEntity":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var targetId = RequireString(args, "targetId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.LinkPlanEntryEntityAsync(entryId, targetId, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "plans.unlinkEntryEntity":
			{
				var args = RequireObject(arguments, operation);
				var entryId = RequireString(args, "entryId", operation);
				var targetId = RequireString(args, "targetId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.UnlinkPlanEntryEntityAsync(entryId, targetId, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			// ---- context (write) ----
			case "context.upsert":
			{
				var args = RequireObject(arguments, operation);
				var title = RequireString(args, "title", operation);
				var summary = RequireString(args, "summary", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var expectedRevision = OptionalPositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = OptionalNonEmptyString(args, "expectedContentHash", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.UpsertContextAsync(
					new UpsertContextRequest(scopeRef, title, summary, null, expectedRevision, expectedContentHash),
					cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "context.defineTerm":
			{
				var args = RequireObject(arguments, operation);
				var term = RequireString(args, "term", operation);
				var definition = RequireString(args, "definition", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var avoid = OptionalStringArray(args, "avoid", operation);
				if (avoid?.Any(string.IsNullOrEmpty) == true)
				{
					throw new ToolInputException("Invalid context.defineTerm input: avoid items must not be empty strings.");
				}

				var expectedRevision = OptionalPositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = OptionalNonEmptyString(args, "expectedContentHash", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.DefineContextTermAsync(
					new DefineContextTermRequest(scopeRef, term, definition, avoid, null, expectedRevision, expectedContentHash),
					cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "context.deleteTerm":
			{
				var args = RequireObject(arguments, operation);
				var term = RequireString(args, "term", operation);
				var scopeRef = OptionalNonEmptyString(args, "scopeRef", operation);
				var expectedRevision = OptionalPositiveInt(args, "expectedRevision", operation);
				var expectedContentHash = OptionalNonEmptyString(args, "expectedContentHash", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.ForgetContextTermAsync(
					new ForgetContextTermRequest(scopeRef, term, null, expectedRevision, expectedContentHash),
					cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			// ---- relations (write) ----
			case "relations.link":
			{
				var args = RequireObject(arguments, operation);
				var fromId = RequireString(args, "fromId", operation);
				var relationType = RequireString(args, "relationType", operation);
				var toId = RequireString(args, "toId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.LinkEntitiesAsync(fromId, toId, relationType, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			case "relations.unlink":
			{
				var args = RequireObject(arguments, operation);
				var fromId = RequireString(args, "fromId", operation);
				var relationType = RequireString(args, "relationType", operation);
				var toId = RequireString(args, "toId", operation);
				var store = await context.GetStoreAsync(cancellationToken);
				var result = await store.UnlinkEntitiesAsync(fromId, toId, relationType, cancellationToken);
				return JsonTypes.SerializeToNode(result, Json);
			}

			// ---- instructions (write) ----
			case "instructions.update":
			{
				var args = RequireObject(arguments, operation);
				var action = RequireString(args, "action", operation);
				var version = options.ToolVersion;
				switch (action)
				{
					case "save":
					{
						var key = RequireString(args, "key", operation);
						var body = RequireStringAllowEmpty(args, "body", operation);
						var expectedRevision = RequirePositiveLong(args, "expectedRevision", operation);
						var store = await context.GetStoreAsync(cancellationToken);
						var result = await store.SaveInstructionSourceAsync(version, key, null, body, expectedRevision, cancellationToken);
						return JsonTypes.SerializeToNode(result, Json);
					}

					case "commit":
					{
						if (!args.TryGetPropertyValue("changes", out var changesNode) || changesNode is not JsonArray changesArray || changesArray.Count == 0)
						{
							throw new ToolInputException("Invalid instructions.update input: commit needs a non-empty changes array.");
						}

						var changes = new List<InstructionChangeRequest>(changesArray.Count);
						foreach (var item in changesArray)
						{
							if (item is not JsonObject obj)
							{
								throw new ToolInputException("Invalid instructions.update input: each change must be an object.");
							}

							var changeOp = RequireString(obj, "operation", operation);
							var changeKey = RequireString(obj, "key", operation);
							var changeExpectedRev = RequirePositiveLong(obj, "expectedRevision", operation);
							var changeBody = OptionalString(obj, "body", operation);
							if (changeOp is not ("save" or "remove")
								|| changeOp == "save" && changeBody is null
								|| changeOp == "remove" && changeBody is not null)
							{
								throw new ToolInputException("Invalid instructions.update input: a save change needs key, body and expectedRevision, and a remove change needs key and expectedRevision.");
							}

							changes.Add(new InstructionChangeRequest { Operation = changeOp, Key = changeKey, Body = changeBody, ExpectedRevision = changeExpectedRev });
						}

						var store = await context.GetStoreAsync(cancellationToken);
						var result = await store.CommitInstructionChangesAsync(version, changes, cancellationToken);
						return JsonTypes.SerializeToNode(result, Json);
					}

					case "restore":
					{
						var key = RequireString(args, "key", operation);
						var revision = RequirePositiveLong(args, "revision", operation);
						var expectedRevision = RequirePositiveLong(args, "expectedRevision", operation);
						var store = await context.GetStoreAsync(cancellationToken);
						var result = await store.RestoreInstructionRevisionAsync(version, key, revision, expectedRevision, cancellationToken);
						return JsonTypes.SerializeToNode(result, Json);
					}

					case "create_fragment":
					{
						var key = RequireString(args, "key", operation);
						var body = RequireStringAllowEmpty(args, "body", operation);
						var store = await context.GetStoreAsync(cancellationToken);
						var result = await store.CreateInstructionFragmentAsync(version, key, null, body, cancellationToken);
						return JsonTypes.SerializeToNode(result, Json);
					}

					case "remove_fragment":
					{
						var key = RequireString(args, "key", operation);
						var expectedRevision = RequirePositiveLong(args, "expectedRevision", operation);
						var store = await context.GetStoreAsync(cancellationToken);
						var result = await store.RemoveInstructionFragmentAsync(version, key, expectedRevision, cancellationToken);
						return JsonTypes.SerializeToNode(result, Json);
					}

					default:
						throw new ToolInputException("Invalid instructions.update input: action must be save, commit, restore, create_fragment or remove_fragment.");
				}
			}

			case "instructions.reset":
			{
				var args = RequireObject(arguments, operation);
				var scope = RequireString(args, "scope", operation);
				var confirmationToken = RequireString(args, "confirmationToken", operation);
				if (!IsUuid(confirmationToken))
				{
					throw new ToolInputException("Invalid instructions.reset input: confirmationToken must be a valid UUID.");
				}

				var version = options.ToolVersion;
				if (scope == "one")
				{
					var key = RequireString(args, "key", operation);
					var expectedRevision = RequirePositiveLong(args, "expectedRevision", operation);
					if (args.TryGetPropertyValue("expectedRevisions", out var extra) && extra is not null)
					{
						throw new ToolInputException("Invalid instructions.reset input: scope one does not accept expectedRevisions.");
					}

					RejectSameRunConfirmationToken(context, confirmationToken, operation);
					var store = await context.GetStoreAsync(cancellationToken);
					var tenantId = (await store.InspectInstructionResetAllAsync(version, cancellationToken)).Owner.TenantId;
					var impact = await store.InspectInstructionResetAsync(version, key, cancellationToken);
					if (impact.CurrentSource.Source.Revision != expectedRevision)
					{
						throw new InvalidOperationException($"Instruction revision conflict: {JsonTypes.Serialize(impact.CurrentSource, Json)}");
					}

					confirmations.Consume(confirmationToken, "instruction_reset", ("tenantId", tenantId), ("key", key), ("expectedRevision", expectedRevision), ("impact", impact));
					var result = await store.ResetInstructionSourceAsync(version, key, expectedRevision, cancellationToken);
					return JsonTypes.SerializeToNode(result, Json);
				}

				if (scope == "all")
				{
					if ((args.TryGetPropertyValue("key", out var extraKey) && extraKey is not null)
						|| (args.TryGetPropertyValue("expectedRevision", out var extraRev) && extraRev is not null))
					{
						throw new ToolInputException("Invalid instructions.reset input: scope all does not accept key or expectedRevision.");
					}

					if (!args.TryGetPropertyValue("expectedRevisions", out var revisionsNode) || revisionsNode is not JsonArray revisionsArray)
					{
						throw new ToolInputException("Invalid instructions.reset input: scope all requires expectedRevisions.");
					}

					var expected = new List<InstructionExpectedRevision>(revisionsArray.Count);
					foreach (var item in revisionsArray)
					{
						if (item is not JsonObject obj)
						{
							throw new ToolInputException("Invalid instructions.reset input: each expected revision must be an object.");
						}

						var itemKey = RequireString(obj, "key", operation);
						var sourceType = RequireString(obj, "sourceType", operation);
						if (sourceType is not ("override" or "personal"))
						{
							throw new ToolInputException("Invalid instructions.reset input: each expected revision sourceType must be override or personal.");
						}

						var itemRev = RequirePositiveLong(obj, "expectedRevision", operation);
						expected.Add(new InstructionExpectedRevision(itemKey, sourceType, itemRev));
					}

					RejectSameRunConfirmationToken(context, confirmationToken, operation);
					var store = await context.GetStoreAsync(cancellationToken);
					var allImpact = await store.InspectInstructionResetAllAsync(version, cancellationToken);
					confirmations.Consume(confirmationToken, "instruction_reset_all", ("impact", allImpact));
					var result = await store.ResetInstructionAllAsync(version, expected, cancellationToken);
					return JsonTypes.SerializeToNode(result, Json);
				}

				throw new ToolInputException($"Invalid instructions.reset input: scope must be one or all, not {scope}.");
			}

			// ---- orchestration (write) ----
			case "orchestration.run":
			{
				var args = RequireObject(arguments, operation);
				var action = RequireString(args, "action", operation);
				var request = new OrchestrationRunRequest
				{
					Action = action,
					InitiativeId = OptionalString(args, "initiativeId", operation),
					RunId = OptionalString(args, "runId", operation),
					SubRunId = OptionalString(args, "subRunId", operation),
					Phase = OptionalString(args, "phase", operation),
					CurrentWave = OptionalPositiveInt(args, "currentWave", operation),
					Status = OptionalString(args, "status", operation),
					Summary = OptionalString(args, "summary", operation),
					StopReason = OptionalString(args, "stopReason", operation),
					EndedBy = OptionalString(args, "endedBy", operation),
					HostLabel = OptionalString(args, "hostLabel", operation),
					WorkspaceLabel = OptionalString(args, "workspaceLabel", operation),
					Force = OptionalBool(args, "force", operation),
					Role = OptionalString(args, "role", operation),
					IssueId = OptionalString(args, "issueId", operation),
					Wave = OptionalPositiveInt(args, "wave", operation),
				};
				var store = await context.GetStoreAsync(cancellationToken);
				var result = action switch
				{
					"start" => await StartOrchestrationRunAsync(store, request, cancellationToken),
					"update" => await UpdateOrchestrationRunAsync(store, request, cancellationToken),
					"finish" => await FinishOrchestrationRunAsync(store, request, cancellationToken),
					"subrun_start" => await StartOrchestrationSubRunAsync(store, request, cancellationToken),
					"subrun_finish" => await FinishOrchestrationSubRunAsync(store, request, cancellationToken),
					_ => throw new ToolInputException($"Invalid orchestration.run action: {action}. Expected start, update, finish, subrun_start, or subrun_finish."),
				};
				return result as JsonNode ?? JsonTypes.SerializeToNode(result, Json);
			}

			default:
				throw new InvalidOperationException($"Write operation '{operation}' is not implemented.");
		}
	}

	private static void RejectSameRunConfirmationToken(CodeModeRunContext context, string confirmationToken, string operation)
	{
		if (context.WasMintedInCurrentRun(confirmationToken))
		{
			throw new ToolInputException(
				$"Confirmation token for '{operation}' was issued during this run_code_write invocation and cannot be redeemed in the same run. Return the inspection impact and redeem the token in a later run_code_write call.");
		}
	}

	private static JsonObject CombineBodyRead(BodyRead read)
	{
		var node = new JsonObject();
		foreach (var (key, value) in read.Metadata)
		{
			node[key] = value?.DeepClone();
		}

		node["body"] = read.Body;
		return node;
	}

	private static JsonObject BuildContextDirectoryJson(
		ContextDetails? shared,
		IReadOnlyList<ContextDetails> initiatives,
		IReadOnlyList<ContextDirectoryTerm> directoryTerms,
		QueryContextDirectoryResult? query,
		bool termsOnly = false)
	{
		var details = (shared is null ? [] : new[] { shared }).Concat(initiatives).ToList();
		var items = details
			.Select(item => (
				Section: item == shared ? "shared" : "initiatives",
				Key: JsonTypes.Serialize(new[] { item == shared ? "shared" : "initiatives", item.Context.Key }, Json),
				Value: (JsonNode)new JsonObject
				{
					["context"] = JsonTypes.SerializeToNode(ToContextSummary(item.Context), Json),
					["termCount"] = item.Terms.Count,
				}))
			.Concat(directoryTerms.Select(term => (
				Section: "terms",
				Key: JsonTypes.Serialize(new[] { "terms", term.Term.ToLowerInvariant(), term.Term }, Json),
				Value: (JsonNode)new JsonObject
				{
					["term"] = term.Term,
					["hasSharedSource"] = term.HasSharedSource,
					["hasDuplicates"] = term.HasDuplicates,
					["hasConflictingDefinitions"] = term.HasConflictingDefinitions,
					["sources"] = new JsonArray([.. term.Sources.Select(source => (JsonNode)new JsonObject
					{
						["contextKey"] = source.ContextKey,
						["contextTitle"] = source.ContextTitle,
						["scopeKind"] = source.ScopeKind,
						["scopeEntityId"] = source.ScopeEntityId,
						["scopeLabel"] = source.ScopeLabel,
						["avoid"] = new JsonArray([.. source.Avoid.Select(item => (JsonNode)item)]),
						["updatedAt"] = source.UpdatedAt,
					})]),
				})))
			.OrderBy(item => item.Key, StringComparer.Ordinal)
			.ToList();

		var termItems = items.Where(item => item.Section == "terms").Select(item => item.Value).ToList();
		var result = new JsonObject();
		if (query is not null)
		{
			result["query"] = query.Query;
			result["view"] = query.View;
			result["conflictsOnly"] = query.ConflictsOnly;
		}

		if (!termsOnly)
		{
			result["shared"] = items.FirstOrDefault(item => item.Section == "shared").Value?.DeepClone();
			result["initiatives"] = new JsonArray([.. items.Where(item => item.Section == "initiatives").Select(item => item.Value.DeepClone())]);
		}

		result["terms"] = new JsonArray([.. termItems.Select(item => item.DeepClone())]);
		result["duplicateTerms"] = new JsonArray([.. termItems.Where(item => item["hasDuplicates"]!.GetValue<bool>()).Select(item => (JsonNode)item["term"]!.GetValue<string>())]);
		return result;
	}

	// ---- AOT-safe JSON argument helpers ----

	private static JsonObject RequireObject(JsonNode? arguments, string operation) =>
		arguments as JsonObject ?? throw new ToolInputException($"Invalid {operation} input: expected an arguments object.");

	private static JsonObject? OptionalObject(JsonNode? arguments, string operation) =>
		arguments switch
		{
			null => null,
			JsonObject obj => obj,
			_ => throw new ToolInputException($"Invalid {operation} input: expected an arguments object or null."),
		};

	private static string RequireString(JsonObject args, string name, string operation)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a non-empty string.");
		}

		return text;
	}

	private static string? OptionalNonEmptyString(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a non-empty string when provided.");
		}

		return text;
	}

	private static int RequirePositiveInt(JsonObject args, string name, string operation)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is not JsonValue value || !value.TryGetValue<int>(out var number) || number <= 0)
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a positive integer.");
		}

		return number;
	}

	private static int? OptionalPositiveInt(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonValue value || !value.TryGetValue<int>(out var number) || number <= 0)
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a positive integer when provided.");
		}

		return number;
	}

	private static int? OptionalInt(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonValue value || !value.TryGetValue<int>(out var number))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be an integer when provided.");
		}

		return number;
	}

	private static bool? OptionalBool(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonValue value || !value.TryGetValue<bool>(out var flag))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a boolean when provided.");
		}

		return flag;
	}

	private static string[]? OptionalStringArray(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonArray array)
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be an array of strings when provided.");
		}

		var result = new string[array.Count];
		for (var i = 0; i < array.Count; i++)
		{
			if (array[i] is not JsonValue value || !value.TryGetValue<string>(out var text))
			{
				throw new ToolInputException($"Invalid {operation} input: every item in {name} must be a string.");
			}

			result[i] = text;
		}

		return result;
	}

	private static string RequireStringAllowEmpty(JsonObject args, string name, string operation)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is not JsonValue value || !value.TryGetValue<string>(out var text))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a string.");
		}

		return text;
	}

	private static string? OptionalString(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a string when provided.");
		}

		return text;
	}

	private static long RequirePositiveLong(JsonObject args, string name, string operation)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is not JsonValue value || !value.TryGetValue<long>(out var number) || number is not (> 0 and <= (long)McpSchemas.MaxSafeInteger))
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be a positive integer.");
		}

		return number;
	}

	private static List<EntityLinkRequest>? OptionalEntityLinks(JsonObject? args, string name, string operation)
	{
		if (args is null || !args.TryGetPropertyValue(name, out var node) || node is null)
		{
			return null;
		}

		if (node is not JsonArray array)
		{
			throw new ToolInputException($"Invalid {operation} input: {name} must be an array of link objects when provided.");
		}

		var result = new List<EntityLinkRequest>(array.Count);
		foreach (var item in array)
		{
			if (item is not JsonObject obj)
			{
				throw new ToolInputException($"Invalid {operation} input: each item in {name} must be an object with relationType and targetId.");
			}

			var relationType = RequireString(obj, "relationType", operation);
			var targetId = RequireString(obj, "targetId", operation);
			result.Add(new EntityLinkRequest(relationType, targetId));
		}

		return result;
	}
}
