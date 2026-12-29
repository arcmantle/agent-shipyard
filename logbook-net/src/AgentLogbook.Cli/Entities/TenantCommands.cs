using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Entities;

internal sealed record CurrentTenantOutput(
	string Command,
	string DbPath,
	string TenantId,
	string WorkspaceRoot,
	string? Alias,
	string? Project,
	string Login,
	string Tenant,
	IReadOnlyList<string> Folders);

internal sealed class CurrentTenantCommand : EntityCommand
{
	public override CommandSpec Spec => TenantSpecs.CurrentTenant;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		var tenantOption = TenantOption(invocation);
		using var store = await CliStore.OpenAsync(runtime, cancellationToken, tenant: tenantOption);
		var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
		var root = ProjectIdentityResolver.FindWorkspaceRoot(runtime.WorkingDirectory);
		var resolution = ProjectIdentityResolver.TryResolve(runtime.WorkingDirectory, runtime.GetEnvironmentVariable, runtime.ProjectIdentity);

		IReadOnlyList<string> folders = [];
		if (resolution?.Alias is { } alias && ProjectIdentityResolver.OpenMap(runtime.GetEnvironmentVariable).LoadEntries().TryGetValue(alias, out var entry))
		{
			folders = entry.Paths;
		}

		var login = await ResolveEffectiveLoginAsync(runtime, resolution, cancellationToken);
		var tenant = tenantOption?.Trim() ?? resolution?.Tenant ?? ProjectMap.PersonalTenantName;
		var output = new CurrentTenantOutput(
			"current-tenant",
			store.BaseUrl.OriginalString,
			workspace.TenantId,
			root,
			resolution?.Alias,
			resolution?.Identity,
			login,
			tenant,
			folders);
		Print(invocation, output, Render(output));
		return 0;
	}

	private static async Task<string> ResolveEffectiveLoginAsync(
		CliRuntime runtime,
		ProjectIdentityResolution? resolution,
		CancellationToken cancellationToken)
	{
		if (!string.IsNullOrWhiteSpace(runtime.Login))
		{
			return runtime.Login.Trim();
		}

		if (resolution is { Login.Length: > 0 } matched && !string.IsNullOrWhiteSpace(matched.Login))
		{
			return matched.Login;
		}

		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		return (await SavedLoginRouting.Default(folder, runtime.GetEnvironmentVariable).Store.GetActiveAsync(cancellationToken)).Name;
	}

	private static string Render(CurrentTenantOutput output)
	{
		var lines = new List<string>
		{
			$"Current tenant: {output.TenantId}",
		};
		if (output.Alias is not null)
		{
			lines.Add($"Alias: {output.Alias}");
			if (output.Project is not null && !string.Equals(output.Project, output.Alias, StringComparison.OrdinalIgnoreCase))
			{
				lines.Add($"Project: {output.Project}");
			}
		}
		else if (output.Project is not null)
		{
			lines.Add($"Project: {output.Project}");
		}

		lines.Add($"Login: {output.Login}");
		lines.Add($"Tenant: {output.Tenant}");
		if (output.Alias is not null)
		{
			if (output.Folders.Count == 0)
			{
				lines.Add("Folders: (none)");
			}
			else
			{
				lines.Add("Folders:");
				lines.AddRange(output.Folders.Select(folder => $"  {folder}"));
			}
		}

		lines.Add($"Workspace root: {output.WorkspaceRoot}");
		lines.Add($"Database: {output.DbPath}");
		return string.Join('\n', lines);
	}
}
