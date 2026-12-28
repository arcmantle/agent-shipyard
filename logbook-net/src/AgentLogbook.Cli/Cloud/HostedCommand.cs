using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Cloud;

/// <summary>
/// The base of the unified tenant, member, and user commands. They work identically on both local and remote logins
/// and never need a project.
/// </summary>
internal abstract class HostedCommand : EntityCommand
{
	/// <summary>What the help of every tenant, member, and user command says about the login.</summary>
	protected const string LoginNote = "Works on both local and remote logins.";

	/// <summary>
	/// Opens the store of a command on the whole instance. It sends no tenant, so a stale project binding cannot stop the command.
	/// </summary>
	protected static Task<HttpStore> OpenForInstanceAsync(CliInvocation invocation, CancellationToken cancellationToken) =>
		OpenAsync(invocation, RpcWire.DefaultTenantName, cancellationToken);

	/// <summary>
	/// Opens the store without a tenant header (routing on the personal tenant) and resolves the target tenant
	/// (<c>--tenant</c>, else the project binding of the current folder, else null for the personal tenant).
	/// Passing the target in the RPC body lets an instance admin manage an active shared tenant without being a member.
	/// </summary>
	protected static async Task<(HttpStore Store, string? TargetTenant)> OpenForMemberManagementAsync(
		CliInvocation invocation, CancellationToken cancellationToken)
	{
		var chosen = Option(invocation, "--tenant");
		// Also with the process override, where the store does not refuse a blank value itself.
		WorkspaceStore.RequireTenantName(chosen);
		var target = ResolveTargetTenant(invocation.Runtime, chosen);
		var store = await OpenForInstanceAsync(invocation, cancellationToken);
		return (store, target);
	}

	private static string? ResolveTargetTenant(CliRuntime runtime, string? chosen)
	{
		if (chosen is not null)
		{
			return WorkspaceStore.HostedTenant(chosen);
		}

		var projectIdentity = string.IsNullOrWhiteSpace(runtime.ProjectIdentity)
			? ProjectIdentityResolver.TryResolve(runtime.WorkingDirectory, runtime.GetEnvironmentVariable)?.Identity
			: runtime.ProjectIdentity;
		if (string.IsNullOrWhiteSpace(projectIdentity))
		{
			return null;
		}

		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var bound = new ProjectMap(folder).TenantOf(projectIdentity);
		return WorkspaceStore.HostedTenant(bound);
	}

	private static Task<HttpStore> OpenAsync(CliInvocation invocation, string? tenant, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		return WorkspaceStore.OpenAsync(
			runtime.WorkingDirectory,
			runtime.GetEnvironmentVariable,
			runtime.ProjectIdentity ?? string.Empty,
			tenant,
			runtime.DevUser,
			cancellationToken);
	}

	/// <summary>True when the active saved login is a remote one.</summary>
	internal static async Task<bool> HasSavedRemoteLoginAsync(CliRuntime runtime, CancellationToken cancellationToken)
	{
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		return await SavedLoginRouting.Default(folder, runtime.GetEnvironmentVariable).Store.LoadActiveRemoteAsync(cancellationToken) is not null;
	}
}
