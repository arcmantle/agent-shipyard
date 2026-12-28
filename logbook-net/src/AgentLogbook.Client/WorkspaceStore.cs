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
	/// Opens the store of <paramref name="workspaceRoot"/>. <paramref name="projectIdentity"/> replaces the resolved identity when it is set.
	/// <paramref name="tenant"/> selects the tenant; null uses the project's tenant binding in the project map, then the personal tenant.
	/// Both local and remote hosts use the control database, where null or <see cref="RpcWire.DefaultTenantName"/> selects the personal tenant.
	/// It never starts a host. Without a running host the route fails and says to run <c>alog start</c>.
	/// The caller disposes the store.
	/// </summary>
	public static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity = null,
		string? tenant = null,
		string? devUser = null,
		CancellationToken cancellationToken = default) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins: null, devUser: devUser, cancellationToken: cancellationToken);

	/// <summary>As the public method, with the saved logins to route by. Null takes those of the Shipyard data folder. A test replaces them.</summary>
	internal static async Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
		CancellationToken cancellationToken) =>
		await OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins, devUser: null, cancellationToken);

	/// <summary>As the public method, with the saved logins and optional local Dev user persona. A test replaces saved logins.</summary>
	internal static async Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
		string? devUser,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(workspaceRoot);
		ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

		var folder = ShipyardLogbookFolder.Resolve(getEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var route = await BackendRouter.ResolveAsync(
			getEnvironmentVariable,
			folder,
			savedLogins: savedLogins ?? SavedLoginRouting.Default(folder, getEnvironmentVariable),
			tenant: tenant,
			cancellationToken: cancellationToken);
		var resolvedDevUser = ResolveDevUser(route, devUser);
		var resolvedProject = projectIdentity ?? ProjectIdentityResolver.Resolve(workspaceRoot, getEnvironmentVariable).Identity;
		var tenantProject = string.IsNullOrWhiteSpace(resolvedProject)
			? ProjectIdentityResolver.TryResolve(workspaceRoot, getEnvironmentVariable)?.Identity
			: resolvedProject;
		var resolvedTenant = ResolveTenant(folder, route, tenantProject);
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
	/// and for the reserved name <see cref="RpcWire.DefaultTenantName"/>, the host uses the personal tenant of the user.
	/// </summary>
	/// <exception cref="InvalidBackendRouteException">The choice is blank or starts with a hyphen.</exception>
	public static string? HostedTenant(string? chosen)
	{
		RequireTenantName(chosen);
		return chosen is null || chosen.Trim() == RpcWire.DefaultTenantName ? null : chosen.Trim();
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
	/// <see cref="RpcWire.DefaultTenantName"/> sends no tenant header and routes to the user's personal tenant.
	/// </summary>
	private static string? ResolveTenant(ShipyardLogbookFolder folder, BackendRoute route, string? projectIdentity)
	{
		var chosen = !string.IsNullOrWhiteSpace(route.Tenant) ? route.Tenant.Trim()
			: !string.IsNullOrWhiteSpace(projectIdentity) ? new ProjectMap(folder).TenantOf(projectIdentity)
			: null;
		// A blank choice of the caller stays blank here, so it is refused and not replaced by the binding.
		return HostedTenant(route.Tenant ?? chosen);
	}
}
