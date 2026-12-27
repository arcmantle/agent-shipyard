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
		Func<IAsanaApiClient> resolveAsanaClient,
		Func<IAsanaCredentialProvider> resolveCredentialProvider)
	{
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

				var verified = await resolveAsanaClient().GetTaskAsync(canonicalGid, call.CancellationToken);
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

				var verified = await resolveAsanaClient().GetTaskAsync(canonicalGid, call.CancellationToken);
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

				return await PushManagedSubtaskAsync(call, resolveAsanaClient(), link, bundle, initiativeId, provider);
			})
			.Add(ExternalTrackerLinkRpc.PushToBoardMethod, async call =>
			{
				var request = Read<PushExternalTrackerToBoardRequest>(call, ExternalTrackerLinkRpc.PushToBoardMethod);
				var initiativeId = RequireInitiativeId(request.InitiativeId);
				var provider = ResolveSupportedProvider(request.Provider);

				var existing = await call.Stores.ExternalTrackerLinks.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					provider,
					call.CancellationToken);
				if (existing is not null)
				{
					throw new ExternalTrackerLinkConflictError(
						$"Initiative {existing.InitiativeReference} already has a '{provider}' External-tracker link (parent {existing.ParentExternalId}). Use Push to update the linked initiative or unlink first.",
						existing.InitiativeId,
						existing.InitiativeReference,
						provider,
						existing.Id,
						existing.ParentExternalId);
				}

				var projectSettings = await call.Stores.ProjectSettings.GetAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					call.CancellationToken);
				var asanaSettings = projectSettings.Settings.ExternalTrackers.Asana;
				if (asanaSettings is null || string.IsNullOrWhiteSpace(asanaSettings.BoardGid))
				{
					throw new ExternalTrackerLinkException(
						"No Asana board is configured in Project settings. Configure an Asana board in Project settings first.");
				}

				var bundle = await call.Stores.Entities.GetInitiativeBundleAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					initiativeId,
					call.CancellationToken);

				var client = resolveAsanaClient();
				var boardGid = asanaSettings.BoardGid;
				var boardName = asanaSettings.BoardName;
				string? columnGid = null;
				string? columnName = null;

				if (!string.IsNullOrWhiteSpace(request.Column))
				{
					var selector = request.Column.Trim();
					var sections = await client.ListSectionsAsync(boardGid, call.CancellationToken);
					var resolvedSection = ResolveColumnOverride(sections, selector, boardGid, boardName);
					columnGid = resolvedSection.Gid;
					columnName = resolvedSection.Name;
				}
				else if (!string.IsNullOrWhiteSpace(asanaSettings.DefaultColumnGid))
				{
					columnGid = asanaSettings.DefaultColumnGid;
					columnName = asanaSettings.DefaultColumnName;
				}

				var parentTaskName = !string.IsNullOrWhiteSpace(bundle.Initiative.Title)
					? bundle.Initiative.Title.Trim()
					: bundle.Initiative.Reference;

				// Step 1: Create empty-note parent task named after the initiative title.
				var parentTask = await client.CreateParentTaskAsync(
					new AsanaParentTaskCreateRequest(parentTaskName, boardGid, columnGid),
					call.CancellationToken);

				// Step 2: Immediately persist the External-tracker link before creating the Managed tracker subtask.
				var savedLink = await call.Stores.ExternalTrackerLinks.CreateAsync(
					call.Identity.TenantId,
					call.ProjectIdentity,
					new CreateExternalTrackerLinkRequest
					{
						InitiativeId = initiativeId,
						Provider = provider,
						ParentExternalId = parentTask.Gid,
					},
					call.CancellationToken);

				// Step 3: Create and push the Managed tracker subtask; keep the saved link on failure.
				ExternalTrackerProgressPushResult pushResult;
				try
				{
					pushResult = await PushManagedSubtaskAsync(call, client, savedLink, bundle, initiativeId, provider);
				}
				catch (Exception exception) when (exception is not OperationCanceledException)
				{
					var urlPart = string.IsNullOrWhiteSpace(parentTask.PermalinkUrl)
						? string.Empty
						: $" ({parentTask.PermalinkUrl})";
					throw new ExternalTrackerPushToBoardPartialFailureError(
						$"Created Asana parent task {parentTask.Gid}{urlPart} and saved the External-tracker link for initiative {savedLink.InitiativeReference}, but pushing the Managed tracker subtask failed: {exception.Message} The External-tracker link was kept and the parent task was not deleted; retry normal Push to create the subtask.",
						savedLink.InitiativeId,
						savedLink.InitiativeReference,
						provider,
						savedLink.Id,
						parentTask.Gid,
						parentTask.PermalinkUrl,
						parentTask.Name);
				}

				return new ExternalTrackerPushToBoardResult(
					Provider: provider,
					BoardGid: boardGid,
					BoardName: boardName,
					ColumnGid: columnGid,
					ColumnName: columnName,
					ParentTask: new ExternalTrackerVerifiedTask(parentTask.Gid, parentTask.Name, parentTask.Completed, parentTask.PermalinkUrl),
					Link: pushResult.Link,
					Subtask: pushResult.Subtask,
					Completed: pushResult.Completed,
					Summary: pushResult.Summary,
					HtmlNotes: pushResult.HtmlNotes,
					ContentHash: pushResult.ContentHash,
					LastUpdatedAt: pushResult.LastUpdatedAt);
			})
			.Add(ExternalTrackerLinkRpc.GetCredentialStatusMethod, async call =>
			{
				var request = Read<GetExternalTrackerCredentialStatusRequest>(call, ExternalTrackerLinkRpc.GetCredentialStatusMethod);
				var provider = ResolveSupportedProvider(request.Provider);

				AsanaCredentialStatus status;
				try
				{
					status = await resolveCredentialProvider().GetStatusAsync(call.CancellationToken);
				}
				catch (AsanaCredentialException exception)
				{
					throw new AsanaApiException(exception.Message, inner: exception);
				}

				return new ExternalTrackerCredentialStatusResult(
					Provider: provider,
					Configured: status.Configured,
					Source: FormatCredentialSource(status.Source),
					EnvironmentConfigured: status.EnvironmentConfigured,
					LocalFileConfigured: status.LocalFileConfigured,
					// A request-header credential has no file, so a hosted answer has no server path.
					LocalFilePath: string.IsNullOrEmpty(status.LocalFilePath) ? null : status.LocalFilePath);
			})
			.Add(ExternalTrackerLinkRpc.ListBoardsMethod, async call =>
			{
				var request = Read<ListExternalTrackerBoardsRequest>(call, ExternalTrackerLinkRpc.ListBoardsMethod);
				var provider = ResolveSupportedProvider(request.Provider);
				var workspaceGid = string.IsNullOrWhiteSpace(request.WorkspaceGid) ? null : request.WorkspaceGid.Trim();

				var boards = await resolveAsanaClient().ListBoardsAsync(workspaceGid, call.CancellationToken);
				return new ExternalTrackerBoardsResult(provider, boards);
			})
			.Add(ExternalTrackerLinkRpc.ListSectionsMethod, async call =>
			{
				var request = Read<ListExternalTrackerSectionsRequest>(call, ExternalTrackerLinkRpc.ListSectionsMethod);
				var provider = ResolveSupportedProvider(request.Provider);
				var canonicalBoardGid = AsanaBoardIdentifier.ParseBoardGid(request.Board);

				var client = resolveAsanaClient();
				var board = await client.GetBoardAsync(canonicalBoardGid, call.CancellationToken);
				var sections = await client.ListSectionsAsync(board.Gid, call.CancellationToken);
				return new ExternalTrackerSectionsResult(provider, board, sections);
			});
	}

	/// <summary>The credential of the user of this machine. Only a host without a login uses it.</summary>
	internal static IAsanaCredentialProvider CreateLocalCredentialProvider()
	{
		var folder = ShipyardLogbookFolder.Resolve(
			Environment.GetEnvironmentVariable,
			Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		return new LocalAsanaCredentialProvider(folder, Environment.GetEnvironmentVariable);
	}

	internal static async Task<ExternalTrackerProgressPushResult> PushManagedSubtaskAsync(
		RpcCall call,
		IAsanaApiClient client,
		ExternalTrackerLinkRecord link,
		InitiativeBundle bundle,
		string initiativeId,
		string provider)
	{
		var rendered = AsanaProgressSummaryRenderer.Render(bundle, DateTimeOffset.UtcNow);
		var shouldComplete = rendered.Summary.ShouldCompleteSubtask;
		var initiativeDisplayRef = !string.IsNullOrWhiteSpace(rendered.Summary.InitiativeShortReference)
			? rendered.Summary.InitiativeShortReference
			: rendered.Summary.InitiativeReference;
		var subtaskName = $"Logbook Progress: {rendered.Summary.InitiativeTitle} ({initiativeDisplayRef})";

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
	}

	private static AsanaSectionInfo ResolveColumnOverride(
		IReadOnlyList<AsanaSectionInfo> sections,
		string selector,
		string boardGid,
		string? boardName)
	{
		var byGid = sections.FirstOrDefault(section => string.Equals(section.Gid, selector, StringComparison.Ordinal));
		if (byGid is not null)
		{
			return byGid;
		}

		var byName = sections
			.Where(section => string.Equals(section.Name.Trim(), selector, StringComparison.OrdinalIgnoreCase))
			.ToArray();
		if (byName.Length == 1)
		{
			return byName[0];
		}

		var boardLabel = string.IsNullOrWhiteSpace(boardName) ? boardGid : $"'{boardName}' ({boardGid})";
		if (byName.Length > 1)
		{
			var matchingGids = string.Join(", ", byName.Select(section => section.Gid));
			throw new ExternalTrackerLinkException(
				$"Multiple Asana columns named '{selector}' exist on board {boardLabel}. Specify the section GID instead ({matchingGids}).");
		}

		var available = sections.Count == 0
			? "no sections found"
			: string.Join(", ", sections.Select(section => $"{section.Name} ({section.Gid})"));
		throw new ExternalTrackerLinkException(
			$"Asana column '{selector}' was not found on board {boardLabel}. Available columns: {available}.");
	}

	private static string FormatCredentialSource(AsanaCredentialSource source) => source switch
	{
		AsanaCredentialSource.Environment => "environment",
		AsanaCredentialSource.LocalFile => "localFile",
		AsanaCredentialSource.RequestHeader => "requestHeader",
		_ => "none",
	};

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
