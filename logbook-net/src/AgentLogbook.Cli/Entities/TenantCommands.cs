using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ProjectIdentity;

namespace AgentLogbook.Cli.Entities;

internal sealed record CurrentTenantOutput(string Command, string DbPath, string TenantId, string WorkspaceRoot);

internal sealed class CurrentTenantCommand : EntityCommand
{
	public override CommandSpec Spec => TenantSpecs.CurrentTenant;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, tenant: Option(invocation, "--tenant"));
		var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
		var root = ProjectIdentityResolver.FindWorkspaceRoot(invocation.Runtime.WorkingDirectory);
		var output = new CurrentTenantOutput("current-tenant", store.BaseUrl.OriginalString, workspace.TenantId, root);
		Print(invocation, output, $"Current tenant: {output.TenantId}\nWorkspace root: {output.WorkspaceRoot}\nDatabase: {output.DbPath}");
		return 0;
	}
}
