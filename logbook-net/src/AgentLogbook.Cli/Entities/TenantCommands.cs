using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Entities;

internal sealed record TenantStatusView(string Name, string Database, string State, string? Reason);

internal sealed record TenantAddOutput(string Command, TenantStatusView Tenant);

internal sealed record TenantListOutput(string Command, IReadOnlyList<TenantStatusView> Tenants);

internal sealed record TenantRemoveOutput(string Command, string Name, string Database, bool Dropped);

internal sealed record CurrentTenantOutput(string Command, string DbPath, string TenantId, string WorkspaceRoot);

internal sealed class TenantAddCommand : EntityCommand
{
	public override CommandSpec Spec => TenantSpecs.TenantAdd;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, "alog tenant add <name>");
		if (!LocalTenantRegistry.TryValidateTenantName(name, out var error))
		{
			throw new CommandInputException(error);
		}

		try
		{
			var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			var status = await LocalApiHostControl.AddTenantAsync(folder, name, cancellationToken: cancellationToken);
			var view = ToView(status);
			PrintInline(
				invocation,
				new TenantAddOutput("tenant-add", view),
				$"Added tenant {view.Name} (database: {view.Database}, state: {view.State}).");
			return 0;
		}
		catch (Exception exception) when (exception is LocalApiHostControlException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Spec.Name, exception.Message);
		}
	}

	internal static TenantStatusView ToView(LocalTenantStatus status) => new(
		status.Name,
		status.Database,
		status.State switch
		{
			LocalTenantState.Open => "open",
			LocalTenantState.Failed => "failed",
			_ => "unopened",
		},
		status.Reason);
}

internal sealed class TenantListCommand : EntityCommand
{
	public override CommandSpec Spec => TenantSpecs.TenantList;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			var statuses = await LocalApiHostControl.ListTenantsAsync(folder, cancellationToken: cancellationToken);
			var views = statuses.Select(TenantAddCommand.ToView).ToList();
			var lines = views.Select(view => view.Reason is { Length: > 0 }
				? $"{view.Name}  {view.Database}  {view.State} ({view.Reason})"
				: $"{view.Name}  {view.Database}  {view.State}");
			PrintInline(
				invocation,
				new TenantListOutput("tenant-list", views),
				string.Join('\n', lines));
			return 0;
		}
		catch (Exception exception) when (exception is LocalApiHostControlException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Spec.Name, exception.Message);
		}
	}
}

internal sealed class TenantRemoveCommand : EntityCommand
{
	public override CommandSpec Spec => TenantSpecs.TenantRemove;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, "alog tenant remove <name> [--drop --yes]");
		if (name == LocalTenantRegistry.DefaultTenantName)
		{
			throw new CommandInputException($"The '{LocalTenantRegistry.DefaultTenantName}' tenant cannot be removed.");
		}

		var drop = invocation.Parse.GetValue<bool>("--drop");
		var confirmed = invocation.Parse.GetValue<bool>("--yes");
		if (drop && !confirmed)
		{
			throw new CommandInputException(
				$"Dropping the database for tenant '{name}' is irreversible. Run again with '--drop --yes' to confirm.");
		}

		try
		{
			var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			var removed = await LocalApiHostControl.RemoveTenantAsync(folder, name, drop, cancellationToken: cancellationToken);
			var human = removed.Dropped
				? $"Removed tenant {removed.Name} and dropped database {removed.Database}."
				: $"Removed tenant {removed.Name} (database {removed.Database} kept).";
			PrintInline(
				invocation,
				new TenantRemoveOutput("tenant-remove", removed.Name, removed.Database, removed.Dropped),
				human);
			return 0;
		}
		catch (Exception exception) when (exception is LocalApiHostControlException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Spec.Name, exception.Message);
		}
	}
}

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
