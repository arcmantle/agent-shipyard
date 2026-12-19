using System.Net;
using System.Text.Json;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Api.ExternalTracker;

internal static class ExternalTrackerLinkRpcHandlers
{
	public static RpcMethodRegistry AddExternalTrackerLinkMethods(
		this RpcMethodRegistry registry,
		IAsanaApiClient? asanaClient = null)
	{
		var defaultClient = new Lazy<IAsanaApiClient>(CreateDefaultAsanaClient);
		IAsanaApiClient ResolveAsanaClient() => asanaClient ?? defaultClient.Value;

		return registry
			.Add(ExternalTrackerLinkRpc.LinkMethod, async call =>
			{
				var request = Read<LinkExternalTrackerRequest>(call, ExternalTrackerLinkRpc.LinkMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);
				var canonicalGid = AsanaTaskIdentifier.ParseTaskGid(request.Target);

				var existing = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);
				if (existing is not null)
				{
					throw new ExternalTrackerLinkConflictError(
						$"Initiative {existing.InitiativeReference} already has a '{provider}' External-tracker link (parent {existing.ParentExternalId}). Use explicit relink or unlink first.",
						existing.InitiativeId,
						existing.InitiativeReference,
						provider,
						existing.Id,
						existing.ParentExternalId);
				}

				var verified = await ResolveAsanaClient().GetTaskAsync(canonicalGid, call.CancellationToken);
				var created = await call.Stores.ExternalTrackerLinks.CreateAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					new CreateExternalTrackerLinkRequest
					{
						InitiativeId = initiativeId,
						Provider = provider,
						ParentExternalId = verified.Gid,
					},
					call.CancellationToken);

				return new ExternalTrackerLinkResult(
					created,
					new ExternalTrackerVerifiedTask(verified.Gid, verified.Name, verified.Completed, verified.PermalinkUrl));
			})
			.Add(ExternalTrackerLinkRpc.RelinkMethod, async call =>
			{
				var request = Read<RelinkExternalTrackerRequest>(call, ExternalTrackerLinkRpc.RelinkMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);
				var canonicalGid = AsanaTaskIdentifier.ParseTaskGid(request.Target);

				var existing = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);
				if (existing is null)
				{
					throw new ExternalTrackerLinkException(
						$"No '{provider}' External-tracker link exists for initiative {initiativeId}. Link the initiative first.");
				}

				var verified = await ResolveAsanaClient().GetTaskAsync(canonicalGid, call.CancellationToken);
				var relinked = await call.Stores.ExternalTrackerLinks.RelinkAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					new RelinkExternalTrackerLinkRequest
					{
						InitiativeId = initiativeId,
						Provider = provider,
						ParentExternalId = verified.Gid,
					},
					call.CancellationToken);

				return new ExternalTrackerLinkResult(
					relinked,
					new ExternalTrackerVerifiedTask(verified.Gid, verified.Name, verified.Completed, verified.PermalinkUrl));
			})
			.Add(ExternalTrackerLinkRpc.GetMethod, async call =>
			{
				var request = Read<GetExternalTrackerLinkRequest>(call, ExternalTrackerLinkRpc.GetMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);

				var link = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);

				return new ExternalTrackerLinkShowResult(link is not null, link);
			})
			.Add(ExternalTrackerLinkRpc.UnlinkMethod, async call =>
			{
				var request = Read<UnlinkExternalTrackerRequest>(call, ExternalTrackerLinkRpc.UnlinkMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);

				var unlinked = await call.Stores.ExternalTrackerLinks.DeleteAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);

				return new ExternalTrackerUnlinkResult(unlinked, initiativeId, provider);
			})
			.Add(ExternalTrackerLinkRpc.PreviewMethod, async call =>
			{
				var request = Read<PreviewExternalTrackerProgressRequest>(call, ExternalTrackerLinkRpc.PreviewMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);

				var bundle = await call.Stores.Entities.GetInitiativeBundleAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					call.CancellationToken);
				var link = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);

				var rendered = AsanaProgressSummaryRenderer.Render(bundle, DateTimeOffset.UtcNow);
				return new ExternalTrackerProgressPreviewResult(
					DryRun: true,
					Provider: provider,
					Linked: link is not null,
					Link: link,
					Summary: rendered.Summary,
					HtmlNotes: rendered.HtmlNotes,
					ContentHash: rendered.ContentHash,
					LastUpdatedAt: rendered.LastUpdatedAt);
			})
			.Add(ExternalTrackerLinkRpc.PushMethod, async call =>
			{
				var request = Read<PushExternalTrackerProgressRequest>(call, ExternalTrackerLinkRpc.PushMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);

				var link = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);
				if (link is null)
				{
					throw new ExternalTrackerLinkException(
						$"No '{provider}' External-tracker link exists for initiative {initiativeId}. Link the initiative first.");
				}

				var bundle = await call.Stores.Entities.GetInitiativeBundleAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					call.CancellationToken);
				var rendered = AsanaProgressSummaryRenderer.Render(bundle, DateTimeOffset.UtcNow);
				var shouldComplete = rendered.Summary.ShouldCompleteSubtask;
				var initiativeDisplayRef = !string.IsNullOrWhiteSpace(rendered.Summary.InitiativeShortReference)
					? rendered.Summary.InitiativeShortReference
					: rendered.Summary.InitiativeReference;
				var subtaskName = $"Logbook Progress: {rendered.Summary.InitiativeTitle} ({initiativeDisplayRef})";

				var client = ResolveAsanaClient();
				AsanaTaskInfo subtask;
				var created = false;
				var recreated = false;

				if (string.IsNullOrWhiteSpace(link.ManagedSubtaskId))
				{
					subtask = await client.CreateSubtaskAsync(
						link.ParentExternalId,
						new AsanaSubtaskCreateRequest(subtaskName, rendered.HtmlNotes, shouldComplete),
						call.CancellationToken);
					created = true;
				}
				else
				{
					try
					{
						subtask = await client.UpdateTaskAsync(
							link.ManagedSubtaskId,
							new AsanaTaskUpdateRequest(rendered.HtmlNotes, shouldComplete),
							call.CancellationToken);
					}
					catch (AsanaApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
					{
						subtask = await client.CreateSubtaskAsync(
							link.ParentExternalId,
							new AsanaSubtaskCreateRequest(subtaskName, rendered.HtmlNotes, shouldComplete),
							call.CancellationToken);
						recreated = true;
					}
				}

				var updatedLink = await call.Stores.ExternalTrackerLinks.UpdatePushMetadataAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					new UpdateExternalTrackerLinkPushRequest
					{
						InitiativeId = initiativeId,
						Provider = provider,
						ManagedSubtaskId = subtask.Gid,
						LastPushAt = rendered.LastUpdatedAt,
						LastPushHash = rendered.ContentHash,
					},
					call.CancellationToken);

				return new ExternalTrackerProgressPushResult(
					Provider: provider,
					Link: updatedLink,
					Subtask: new ExternalTrackerVerifiedTask(subtask.Gid, subtask.Name, subtask.Completed, subtask.PermalinkUrl),
					Created: created,
					Recreated: recreated,
					Completed: shouldComplete,
					Summary: rendered.Summary,
					HtmlNotes: rendered.HtmlNotes,
					ContentHash: rendered.ContentHash,
					LastUpdatedAt: rendered.LastUpdatedAt);
			});
	}

	internal static IAsanaApiClient CreateDefaultAsanaClient()
	{
		var folder = ShipyardLogbookFolder.Resolve(
			Environment.GetEnvironmentVariable,
			Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var credentialProvider = new LocalAsanaCredentialProvider(folder, Environment.GetEnvironmentVariable);
		return new AsanaApiClient(credentialProvider);
	}

	private static string RequireInitiativeId(string? initiativeId)
	{
		if (string.IsNullOrWhiteSpace(initiativeId))
		{
			throw new ExternalTrackerLinkException("InitiativeId is required.");
		}

		return initiativeId.Trim();
	}

	private static string ResolveSupportedProvider(string? provider)
	{
		var normalized = string.IsNullOrWhiteSpace(provider)
			? AsanaTaskIdentifier.ProviderName
			: provider.Trim().ToLowerInvariant();

		if (!string.Equals(normalized, AsanaTaskIdentifier.ProviderName, StringComparison.Ordinal))
		{
			throw new ExternalTrackerLinkException(
				$"Unsupported external tracker provider '{normalized}'. Supported providers: {AsanaTaskIdentifier.ProviderName}.");
		}

		return normalized;
	}

	private static T Read<T>(RpcCall call, string method)
	{
		try
		{
			return (call.Params is { ValueKind: not JsonValueKind.Null } parameters
				? parameters.Deserialize<T>(RpcWire.JsonOptions)
				: JsonSerializer.Deserialize<T>("{}", RpcWire.JsonOptions))
				?? throw new ExternalTrackerLinkException($"Invalid parameters for {method}.");
		}
		catch (JsonException)
		{
			throw new ExternalTrackerLinkException($"Invalid parameters for {method}.");
		}
	}
}
