using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.ExternalTracker;

/// <summary>
/// Best-effort automatic Asana synchronization triggered after local Logbook entity writes when
/// <see cref="AsanaProjectSettings.AutoPush"/> is enabled for the project.
/// Failures never roll back or fail the local Logbook write.
/// </summary>
internal static class ExternalTrackerAutoSync
{
	private const int MaxRelationHops = 8;

	private static readonly HashSet<string> StructuralRelationTypes = new(StringComparer.Ordinal)
	{
		"contains",
		"owns",
		"records",
		"tracks",
		"creates",
		"decomposes",
	};

	public static async Task TryAutoPushOnCreateAsync(
		RpcCall call,
		EntitySummary created,
		Func<IAsanaApiClient> resolveAsanaClient)
	{
		if (!string.Equals(created.Kind, "initiative", StringComparison.Ordinal))
		{
			return;
		}

		try
		{
			var asanaSettings = await GetEnabledAsanaSettingsAsync(call);
			if (asanaSettings is null)
			{
				return;
			}

			var existing = await call.Stores.ExternalTrackerLinks.GetAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				created.Id,
				AsanaTaskIdentifier.ProviderName,
				call.CancellationToken);
			if (existing is not null)
			{
				return;
			}

			await PushNewInitiativeToBoardAsync(call, resolveAsanaClient(), asanaSettings, created.Id);
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !call.CancellationToken.IsCancellationRequested)
		{
			// Best-effort: never fail local entity creation when Asana is unavailable or misconfigured.
		}
	}

	public static async Task TryAutoPushOnStatusChangeAsync(
		RpcCall call,
		EntitySummary updated,
		Func<IAsanaApiClient> resolveAsanaClient)
	{
		if (!string.Equals(updated.Kind, "initiative", StringComparison.Ordinal) &&
			!string.Equals(updated.Kind, "issue", StringComparison.Ordinal))
		{
			return;
		}

		try
		{
			var asanaSettings = await GetEnabledAsanaSettingsAsync(call);
			if (asanaSettings is null)
			{
				return;
			}

			var initiativeIds = string.Equals(updated.Kind, "initiative", StringComparison.Ordinal)
				? [updated.Id]
				: await ResolveOwningInitiativeIdsAsync(call, updated.Id);

			if (initiativeIds.Count == 0)
			{
				return;
			}

			var client = resolveAsanaClient();
			foreach (var initiativeId in initiativeIds)
			{
				var link = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					AsanaTaskIdentifier.ProviderName,
					call.CancellationToken);

				if (link is not null)
				{
					var bundle = await call.Stores.Entities.GetInitiativeBundleAsync(
						call.Identity.TenantId,
						call.ProjectIdentity,
						initiativeId,
						call.CancellationToken);
					await ExternalTrackerLinkRpcHandlers.PushManagedSubtaskAsync(
						call,
						client,
						link,
						bundle,
						initiativeId,
						AsanaTaskIdentifier.ProviderName);
				}
				else if (string.Equals(updated.Kind, "initiative", StringComparison.Ordinal))
				{
					await PushNewInitiativeToBoardAsync(call, client, asanaSettings, initiativeId);
				}
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !call.CancellationToken.IsCancellationRequested)
		{
			// Best-effort: never fail local status updates when Asana is unavailable or misconfigured.
		}
	}

	private static async Task<AsanaProjectSettings?> GetEnabledAsanaSettingsAsync(RpcCall call)
	{
		var projectSettings = await call.Stores.ProjectSettings.GetAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.CancellationToken);
		var asana = projectSettings.Settings.ExternalTrackers.Asana;
		if (asana is null || !asana.AutoPush || string.IsNullOrWhiteSpace(asana.BoardGid))
		{
			return null;
		}

		return asana;
	}

	private static async Task PushNewInitiativeToBoardAsync(
		RpcCall call,
		IAsanaApiClient client,
		AsanaProjectSettings asanaSettings,
		string initiativeId)
	{
		var bundle = await call.Stores.Entities.GetInitiativeBundleAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			initiativeId,
			call.CancellationToken);

		var parentTaskName = !string.IsNullOrWhiteSpace(bundle.Initiative.Title)
			? bundle.Initiative.Title.Trim()
			: bundle.Initiative.Reference;

		var parentTask = await client.CreateParentTaskAsync(
			new AsanaParentTaskCreateRequest(parentTaskName, asanaSettings.BoardGid, asanaSettings.DefaultColumnGid),
			call.CancellationToken);

		var savedLink = await call.Stores.ExternalTrackerLinks.CreateAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			new CreateExternalTrackerLinkRequest
			{
				InitiativeId = initiativeId,
				Provider = AsanaTaskIdentifier.ProviderName,
				ParentExternalId = parentTask.Gid,
			},
			call.CancellationToken);

		await ExternalTrackerLinkRpcHandlers.PushManagedSubtaskAsync(
			call,
			client,
			savedLink,
			bundle,
			initiativeId,
			AsanaTaskIdentifier.ProviderName);
	}

	private static async Task<IReadOnlyList<string>> ResolveOwningInitiativeIdsAsync(RpcCall call, string issueId)
	{
		var initiativeIds = new List<string>();
		var visited = new HashSet<string>(StringComparer.Ordinal) { issueId };
		var frontier = new Queue<(string EntityId, int Depth)>();
		frontier.Enqueue((issueId, 0));

		while (frontier.Count > 0)
		{
			var (currentId, depth) = frontier.Dequeue();
			if (depth >= MaxRelationHops)
			{
				continue;
			}

			var relations = await call.Stores.Entities.QueryRelationsAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				new QueryEntityRelationsRequest
				{
					EntityId = currentId,
					Direction = "incoming",
				},
				call.CancellationToken);

			foreach (var edge in relations.Incoming)
			{
				if (!StructuralRelationTypes.Contains(edge.RelationType))
				{
					continue;
				}

				var parent = edge.Entity;
				if (string.Equals(parent.Kind, "initiative", StringComparison.Ordinal))
				{
					if (!initiativeIds.Contains(parent.Id, StringComparer.Ordinal))
					{
						initiativeIds.Add(parent.Id);
					}
				}
				else if (visited.Add(parent.Id))
				{
					frontier.Enqueue((parent.Id, depth + 1));
				}
			}
		}

		return initiativeIds;
	}
}
