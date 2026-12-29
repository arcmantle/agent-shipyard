using AgentLogbook.Cli.Rendering;
using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Export;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Cli.ProjectIdentity;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Storage;

/// <summary>
/// What every command that reads or writes records shares: it routes to the API host, opens an <see cref="HttpStore"/> for the workspace
/// of the current folder, and reports the failures that a user can fix as one line on stderr with exit code 1.
/// </summary>
internal static class CliStore
{
	/// <summary>Opens the store of the current workspace. <paramref name="projectIdentity"/> or else the <c>--project-identity</c> option replaces the identity of the workspace. <paramref name="tenant"/> selects the tenant; null uses the project's bound tenant or <c>personal</c>. <paramref name="login"/> or else <see cref="CliRuntime.Login"/> overrides the entry login and active saved login. Set <paramref name="resolveAlias"/> to false to pass a non-empty <paramref name="projectIdentity"/> as a literal tracker Project identity without alias lookup. The caller disposes it.</summary>
	public static async Task<HttpStore> OpenAsync(CliRuntime runtime, CancellationToken cancellationToken, string? projectIdentity = null, string? tenant = null, string? login = null, bool resolveAlias = true)
	{
		RejectLegacyDefaultTenant(tenant);
		WorkspaceStore.RequireTenantName(tenant);
		var effectiveLogin = login ?? runtime.Login;
		var project = projectIdentity ?? runtime.ProjectIdentity;
		if (project is null && ProjectIdentityResolver.TryResolve(runtime.WorkingDirectory, runtime.GetEnvironmentVariable) is null && ProjectPrompt.Ask(runtime) is var (name, folder))
		{
			// The user named the project. It is made on the server first, so the map never names a project that failed to be made.
			using (var creating = await WorkspaceStore.OpenAsync(runtime.WorkingDirectory, runtime.GetEnvironmentVariable, name, tenant: tenant, devUser: runtime.DevUser, login: effectiveLogin, cancellationToken: cancellationToken))
			{
				await creating.CreateProjectAsync(cancellationToken);
			}

			ProjectIdentityResolver.OpenMap(runtime.GetEnvironmentVariable).Add(name, folder, login: effectiveLogin);
			runtime.Stderr.WriteLine($"Saved: {folder} is in the project \"{name}\".");
			project = name;
		}

		return await WorkspaceStore.OpenAsync(runtime.WorkingDirectory, runtime.GetEnvironmentVariable, project, tenant: tenant, devUser: runtime.DevUser, login: effectiveLogin, resolveAlias: resolveAlias, cancellationToken: cancellationToken);
	}

	/// <summary>Rejects the legacy <c>--tenant default</c> CLI value with a clear message pointing to <c>--tenant personal</c>.</summary>
	public static void RejectLegacyDefaultTenant(string? tenant, string optionName = "--tenant")
	{
		if (tenant is not null && string.Equals(tenant.Trim(), RpcWire.DefaultTenantName, StringComparison.OrdinalIgnoreCase))
		{
			throw new CommandInputException($"'{optionName} {RpcWire.DefaultTenantName}' is not supported. Use '{optionName} {ProjectMap.PersonalTenantName}' to target your personal tenant.");
		}
	}

	/// <summary>The failures of routing, transport and the API host. Anything else is a defect and is not hidden.</summary>
	public static bool IsReportable(Exception exception) => exception is ShipyardDataFolderException or InvalidBackendRouteException
		or LocalApiUnavailableException or LocalPostgresSettingsException or HttpStoreTransportException or HttpStoreStatusException or HttpStoreProtocolException
		or DirectQueryException or DirectQueryUnavailableException or RpcException or NextWorkException or BackfillKindException or JsonException or UriFormatException
		or ArchiveException or SynchronizeException or SavedLoginException or ProjectNotRegisteredException or ProjectMapException or UserSettingsException or AsanaCredentialException;

	/// <summary>Prints a failure and returns the exit code: <c>{"error":"..."}</c> with <c>--json</c>, else <c>alog &lt;command&gt;: ...</c>.</summary>
	public static int Fail(CliInvocation invocation, string command, string message)
	{
		HumanConsole.Emit(
			invocation.Runtime.Stderr,
			invocation.Json,
			() => CliJson.Serialize(new ErrorOutput(message), pretty: false),
			() => $"{CliApp.CommandName} {command}: {message}");
		return 1;
	}

	internal sealed record ErrorOutput(string Error);
}
