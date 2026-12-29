using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Client;

/// <summary>
/// How the CLI and the MCP server open the store of one workspace: route to the API host, resolve the project identity, and
/// build an <see cref="HttpStore"/>. Both use this one path, so they agree on the backend and the identity.
/// </summary>
public static class WorkspaceStore
{
	/// <summary>
	/// Opens the store of <paramref name="workspaceRoot"/>. <paramref name="projectIdentity"/> replaces the resolved identity (or names a project map alias when <paramref name="resolveAlias"/> is true) when it is set.
	/// <paramref name="tenant"/> selects the tenant; null uses the matched project map entry's tenant, then the personal tenant.
	/// <paramref name="login"/> overrides the matched project map entry's login and the global active saved login when set.
	/// Set <paramref name="resolveAlias"/> to false to pass a non-empty <paramref name="projectIdentity"/> as a literal tracker Project identity without looking it up as a project map alias.
	/// Both local and remote hosts use the control database, where null or <see cref="ProjectMap.PersonalTenantName"/> selects the personal tenant.
	/// It never starts a host. Without a running host the route fails and says to run <c>alog start</c>.
	/// The caller disposes the store.
	/// </summary>
	public static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity = null,
		string? tenant = null,
		string? devUser = null,
		string? login = null,
		bool resolveAlias = true,
		CancellationToken cancellationToken = default) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins: null, devUser: devUser, login: login, resolveAlias: resolveAlias, cancellationToken: cancellationToken);

	/// <summary>Opens the store of <paramref name="workspaceRoot"/> with alias resolution enabled.</summary>
	public static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		string? devUser,
		string? login,
		CancellationToken cancellationToken) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins: null, devUser: devUser, login: login, resolveAlias: true, cancellationToken: cancellationToken);

	/// <summary>Opens the store of <paramref name="workspaceRoot"/> without an explicit login override.</summary>
	public static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		string? devUser,
		CancellationToken cancellationToken) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins: null, devUser: devUser, login: null, cancellationToken: cancellationToken);

	/// <summary>As the public method, with the saved logins to route by. Null takes those of the Shipyard data folder. A test replaces them.</summary>
	internal static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
		CancellationToken cancellationToken) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins, devUser: null, login: null, cancellationToken);

	/// <summary>As the public method, with the saved logins and optional local Dev user persona. A test replaces saved logins.</summary>
	internal static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
		string? devUser,
		CancellationToken cancellationToken) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins, devUser, login: null, cancellationToken);

	/// <summary>As the public method, with the saved logins, optional local Dev user persona, and optional login override. A test replaces saved logins.</summary>
	internal static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
		string? devUser,
		string? login,
		CancellationToken cancellationToken) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins, devUser, login, resolveAlias: true, cancellationToken: cancellationToken);

	/// <summary>As the public method, with the saved logins, optional local Dev user persona, optional login override, and alias resolution control. A test replaces saved logins.</summary>
	internal static async Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
		string? devUser,
		string? login,
		bool resolveAlias,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(workspaceRoot);
		ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

		var folder = ShipyardLogbookFolder.Resolve(getEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var (resolvedProject, entryLogin, entryTenant) = ResolveProjectCoordinates(workspaceRoot, getEnvironmentVariable, projectIdentity, resolveAlias);
		var route = await BackendRouter.ResolveAsync(
			getEnvironmentVariable,
			folder,
			savedLogins: savedLogins ?? SavedLoginRouting.Default(folder, getEnvironmentVariable),
			tenant: tenant,
			loginOverride: login,
			entryLogin: entryLogin,
			cancellationToken: cancellationToken);
		var resolvedDevUser = ResolveDevUser(route, devUser);
		var resolvedTenant = ResolveTenant(route, entryTenant);
		return new HttpStore(new HttpStoreOptions
		{
			BaseUrl = route.BaseUrl,
			BearerToken = route.BearerToken,
			ProjectIdentity = resolvedProject,
			WorkspaceRoot = workspaceRoot,
			Tenant = resolvedTenant,
			DevUser = resolvedDevUser,
			// Only a remote service needs the token from here. The Local API host reads the same credential itself.
			AsanaCredentials = route.Source == BackendRouteSource.SavedLogin
				? new LocalAsanaCredentialProvider(folder, getEnvironmentVariable)
				: null,
		});
	}

	private static (string ProjectIdentity, string? EntryLogin, string? EntryTenant) ResolveProjectCoordinates(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		bool resolveAlias)
	{
		if (projectIdentity is null)
		{
			var resolution = ProjectIdentityResolver.Resolve(workspaceRoot, getEnvironmentVariable);
			return (resolution.Identity, resolution.Login, resolution.Tenant);
		}

		if (!string.IsNullOrWhiteSpace(projectIdentity))
		{
			if (!resolveAlias)
			{
				return (projectIdentity.Trim(), null, null);
			}

			var resolution = ProjectIdentityResolver.Resolve(workspaceRoot, getEnvironmentVariable, projectOption: projectIdentity);
			return (resolution.Identity, resolution.Login, resolution.Tenant);
		}

		var workspaceMatch = ProjectIdentityResolver.TryResolve(workspaceRoot, getEnvironmentVariable);
		return (projectIdentity, null, workspaceMatch?.Tenant);
	}

	/// <summary>
	/// Validates <paramref name="devUser"/> and refuses it on remote Entra logins or non-loopback endpoints.
	/// </summary>
	/// <exception cref="InvalidBackendRouteException">The value is blank/invalid or the route is not a local loopback login.</exception>
	public static string? ResolveDevUser(BackendRoute route, string? devUser)
	{
		if (devUser is null)
		{
			return null;
		}

		if (string.IsNullOrWhiteSpace(devUser) || devUser.TrimStart().StartsWith('-'))
		{
			throw new InvalidBackendRouteException("Dev user name must not be empty or start with '-'. Give --as-user a value, or leave it out.");
		}

		if (route.Source == BackendRouteSource.SavedLogin || !route.BaseUrl.IsLoopback)
		{
			throw new InvalidBackendRouteException("--as-user is only supported on local loopback logins and cannot be used with a remote Entra login.");
		}

		return devUser.Trim();
	}

	/// <summary>
	/// The tenant header for a control-database host (local or remote): a tenant slug or ID, or null to send none. Without a choice,
	/// and for <see cref="ProjectMap.PersonalTenantName"/> (or legacy <see cref="RpcWire.DefaultTenantName"/>), the host uses the personal tenant of the user.
	/// </summary>
	/// <exception cref="InvalidBackendRouteException">The choice is blank or starts with a hyphen.</exception>
	public static string? HostedTenant(string? chosen)
	{
		RequireTenantName(chosen);
		if (chosen is null)
		{
			return null;
		}

		var trimmed = chosen.Trim();
		return string.Equals(trimmed, ProjectMap.PersonalTenantName, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, RpcWire.DefaultTenantName, StringComparison.OrdinalIgnoreCase)
			? null
			: trimmed;
	}

	/// <summary>
	/// Refuses a value that names no tenant; null means that the user made no choice. A script with an
	/// unset variable gives a blank value, and that must not select another tenant than the one that the user means. In the form
	/// <c>--tenant=</c> the parser takes the next option as the value, so a value with a leading hyphen is refused too: no tenant
	/// slug or ID starts with one.
	/// </summary>
	/// <exception cref="InvalidBackendRouteException">The value is blank or starts with a hyphen.</exception>
	public static void RequireTenantName(string? value)
	{
		if (value is not null && (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith('-')))
		{
			throw new InvalidBackendRouteException("Tenant name must not be empty or start with '-'. Give --tenant a value, or leave it out.");
		}
	}

	/// <summary>
	/// The tenant header of the store. Both local and remote hosts use the control database, so unset or
	/// <see cref="ProjectMap.PersonalTenantName"/> sends no tenant header and routes to the user's personal tenant.
	/// </summary>
	private static string? ResolveTenant(BackendRoute route, string? entryTenant)
	{
		// A blank choice of the caller stays blank here, so it is refused and not replaced by the binding.
		return HostedTenant(route.Tenant ?? entryTenant);
	}
}
