using System.Text.Json;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class ProjectSettingsRpcHandlers
{
	public static RpcMethodRegistry AddProjectSettingsMethods(
		this RpcMethodRegistry registry,
		Func<IAsanaApiClient> resolveAsanaClient) => registry
		.Add(ProjectSettingsRpc.GetMethod, async call =>
			await call.Stores.ProjectSettings.GetAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				call.CancellationToken))
		.Add(ProjectSettingsRpc.UpsertMethod, async call =>
		{
			if (call.Params is not { ValueKind: JsonValueKind.Object } parameters)
			{
				throw new ProjectSettingsException($"Invalid parameters for {ProjectSettingsRpc.UpsertMethod}.");
			}

			ProjectSettingsContract.RejectSecrets(parameters);
			var request = Read<UpsertProjectSettingsRequest>(parameters, ProjectSettingsRpc.UpsertMethod);
			if (request.Settings is null)
			{
				throw new ProjectSettingsException("Settings is required.");
			}

			var normalized = ProjectSettingsContract.Normalize(request.Settings);
			return await call.Stores.ProjectSettings.UpsertAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				normalized,
				call.CancellationToken);
		})
		.Add(ProjectSettingsRpc.SetAsanaMethod, async call =>
		{
			if (call.Params is not { ValueKind: JsonValueKind.Object } parameters)
			{
				throw new ProjectSettingsException($"Invalid parameters for {ProjectSettingsRpc.SetAsanaMethod}.");
			}

			ProjectSettingsContract.RejectSecrets(parameters);
			var request = Read<SetProjectSettingsAsanaRequest>(parameters, ProjectSettingsRpc.SetAsanaMethod);
			var canonicalBoardGid = AsanaBoardIdentifier.ParseBoardGid(request.Board);

			var asanaClient = resolveAsanaClient();
			var board = await asanaClient.GetBoardAsync(canonicalBoardGid, call.CancellationToken);

			string? defaultColumnGid = null;
			string? defaultColumnName = null;
			if (!string.IsNullOrWhiteSpace(request.DefaultColumn))
			{
				var sections = await asanaClient.ListSectionsAsync(board.Gid, call.CancellationToken);
				var resolvedSection = ResolveSection(sections, request.DefaultColumn.Trim(), board);
				defaultColumnGid = resolvedSection.Gid;
				defaultColumnName = resolvedSection.Name;
			}

			var current = await call.Stores.ProjectSettings.GetAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				call.CancellationToken);

			var updatedDocument = ProjectSettingsContract.Normalize(current.Settings with
			{
				ExternalTrackers = current.Settings.ExternalTrackers with
				{
					Asana = new AsanaProjectSettings
					{
						WorkspaceGid = board.WorkspaceGid,
						WorkspaceName = board.WorkspaceName,
						BoardGid = board.Gid,
						BoardName = board.Name,
						DefaultColumnGid = defaultColumnGid,
						DefaultColumnName = defaultColumnName,
						AutoPush = request.AutoPush ?? current.Settings.ExternalTrackers.Asana?.AutoPush ?? false,
					},
				},
			});

			return await call.Stores.ProjectSettings.UpsertAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				updatedDocument,
				call.CancellationToken);
		})
		.Add(ProjectSettingsRpc.ClearProviderMethod, async call =>
		{
			if (call.Params is not { ValueKind: JsonValueKind.Object } parameters)
			{
				throw new ProjectSettingsException($"Invalid parameters for {ProjectSettingsRpc.ClearProviderMethod}.");
			}

			var request = Read<ClearProjectSettingsProviderRequest>(parameters, ProjectSettingsRpc.ClearProviderMethod);
			var provider = ProjectSettingsContract.NormalizeProvider(request.Provider);
			return await call.Stores.ProjectSettings.ClearProviderAsync(
				call.Identity.TenantId,
				call.ProjectIdentity,
				provider,
				call.CancellationToken);
		});

	internal static AsanaSectionInfo ResolveSection(
		IReadOnlyList<AsanaSectionInfo> sections,
		string selector,
		AsanaBoardInfo board)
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

		if (byName.Length > 1)
		{
			var matchingGids = string.Join(", ", byName.Select(section => section.Gid));
			throw new ProjectSettingsException(
				$"Multiple Asana columns named '{selector}' exist on board '{board.Name}' ({board.Gid}). Specify the section GID instead ({matchingGids}).");
		}

		var available = sections.Count == 0
			? "no sections found"
			: string.Join(", ", sections.Select(section => $"{section.Name} ({section.Gid})"));
		throw new ProjectSettingsException(
			$"Asana column '{selector}' was not found on board '{board.Name}' ({board.Gid}). Available columns: {available}.");
	}

	private static T Read<T>(JsonElement parameters, string method)
	{
		try
		{
			return JsonTypes.Deserialize<T>(parameters, RpcWire.JsonOptions)
				?? throw new ProjectSettingsException($"Invalid parameters for {method}.");
		}
		catch (JsonException)
		{
			throw new ProjectSettingsException($"Invalid parameters for {method}.");
		}
	}
}
