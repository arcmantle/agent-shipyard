using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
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
	/// <paramref name="tenant"/> selects the local tenant; null uses the project's tenant binding in the project map, then <see cref="LocalTenantRegistry.DefaultTenantName"/> for local routes.
	/// It never starts a host. Without a running host the route fails and says to run <c>alog start</c>.
	/// The caller disposes the store.
	/// </summary>
	public static Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity = null,
		string? tenant = null,
		CancellationToken cancellationToken = default) =>
		OpenAsync(workspaceRoot, getEnvironmentVariable, projectIdentity, tenant, savedLogins: null, cancellationToken);

	/// <summary>As the public method, with the saved logins to route by. Null takes those of the Shipyard data folder. A test replaces them.</summary>
	internal static async Task<HttpStore> OpenAsync(
		string workspaceRoot,
		Func<string, string?> getEnvironmentVariable,
		string? projectIdentity,
		string? tenant,
		SavedLoginRouting? savedLogins,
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
			// Only a remote service needs the token from here. The Local API host reads the same credential itself.
			AsanaCredentials = route.Source == BackendRouteSource.SavedLogin
				? new LocalAsanaCredentialProvider(folder, getEnvironmentVariable)
				: null,
		});
	}

	private static string? ResolveTenant(ShipyardLogbookFolder folder, BackendRoute route, string? projectIdentity)
	{
		if (!string.IsNullOrWhiteSpace(route.Tenant))
		{
			return route.Tenant.Trim();
		}

		if (route.Source == BackendRouteSource.SavedLogin)
		{
			return null;
		}

		if (!string.IsNullOrWhiteSpace(projectIdentity))
		{
			var bound = new ProjectMap(folder).TenantOf(projectIdentity);
			if (!string.IsNullOrWhiteSpace(bound))
			{
				return bound;
			}
		}

		return LocalTenantRegistry.DefaultTenantName;
	}
}
