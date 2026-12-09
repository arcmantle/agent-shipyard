using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Entities;

internal sealed record CurrentTenantOutput(string Command, string DbPath, string TenantId, string WorkspaceRoot);

internal sealed record ListTenantsOutput(string Command, string CurrentTenantId, string DbPath, IReadOnlyList<TenantSummary> Tenants);

internal sealed record DeleteTenantOutput(string Command, string DbPath, int Counters, TenantRecordCounts Counts, string DisplayName, bool Removed, string TenantId);

internal sealed record RenameTenantOutput(
	string Command, string DbPath, int Counters, TenantRecordCounts Counts, string NewDisplayName, string NewTenantId,
	string PreviousDisplayName, string PreviousTenantId, bool Renamed);

/// <summary>
/// The tenant commands. The API host serves one tenant for each login, so <c>current-tenant</c> asks the host for it, and the delete and rename
/// commands act on that tenant only. The <c>dbPath</c> field is the API URL, as it is for <c>init</c>.
/// </summary>
internal abstract class TenantCommand : EntityCommand
{
	protected static string DescribeCounts(TenantRecordCounts counts) =>
		$"entities={counts.Entities} relations={counts.Relations} contexts={counts.Contexts} terms={counts.ContextTerms} history={counts.HistoryEntries}";

	/// <summary>Tenant IDs are sanitized as the TypeScript command does: display-style input resolves to a lower-case slug.</summary>
	protected static string ResolveTenantSlug(string value)
	{
		var slug = PathSegment.Sanitize(value.Trim());
		return slug.Length > 0 ? slug : throw new CommandInputException($"Invalid tenant name: {value.Trim()}");
	}
}

internal sealed class CurrentTenantCommand : TenantCommand
{
	public override CommandSpec Spec => TenantSpecs.CurrentTenant;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
		var root = ProjectIdentityResolver.FindWorkspaceRoot(invocation.Runtime.WorkingDirectory);
		var output = new CurrentTenantOutput("current-tenant", store.BaseUrl.OriginalString, workspace.TenantId, root);
		Print(invocation, output, $"Current tenant: {output.TenantId}\nWorkspace root: {output.WorkspaceRoot}\nDatabase: {output.DbPath}");
		return 0;
	}
}

internal sealed class ListTenantsCommand : TenantCommand
{
	public override CommandSpec Spec => TenantSpecs.ListTenants;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var workspace = await store.InitializeWorkspaceAsync(cancellationToken);
		var tenants = await store.ListTenantsAsync(cancellationToken);
		var output = new ListTenantsOutput("list-tenants", workspace.TenantId, store.BaseUrl.OriginalString, tenants);
		var lines = new List<string> { $"Tenants in {output.DbPath}" };
		lines.AddRange(tenants.Count == 0
			? ["none"]
			: tenants.Select(tenant => $"{(tenant.Id == output.CurrentTenantId ? "*" : "-")} {tenant.Id} ({tenant.DisplayName}) {DescribeCounts(tenant.Counts)}"));
		Print(invocation, output, string.Join('\n', lines));
		return 0;
	}
}

internal sealed class DeleteTenantCommand : TenantCommand
{
	public override CommandSpec Spec => TenantSpecs.DeleteTenant;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		if (!invocation.Parse.GetValue<bool>("--force"))
		{
			throw new CommandInputException("`delete-tenant` requires `--force`.");
		}

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var tenantId = ResolveTenantSlug(RequirePositional(invocation, "delete-tenant <tenantId> --force"));
		var result = await store.DeleteTenantAsync(tenantId, cancellationToken);
		var output = new DeleteTenantOutput("delete-tenant", store.BaseUrl.OriginalString, result.Counters, result.Counts, result.DisplayName, result.Removed, result.TenantId);
		Print(
			invocation,
			output,
			result.Removed
				? $"Deleted tenant {result.TenantId} ({result.DisplayName})\nDatabase: {output.DbPath}\nRemoved rows: {DescribeCounts(result.Counts)} counters={result.Counters}"
				: $"Tenant not found: {result.TenantId}");
		return 0;
	}
}

internal sealed class RenameTenantCommand : TenantCommand
{
	public override CommandSpec Spec => TenantSpecs.RenameTenant;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		if (!invocation.Parse.GetValue<bool>("--force"))
		{
			throw new CommandInputException("`rename-tenant` requires `--force`.");
		}

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		const string usage = "rename-tenant <tenantId> <newTenantId> --force";
		var previousTenantId = ResolveTenantSlug(RequirePositional(invocation, usage));
		var newTenantId = ResolveTenantSlug(RequirePositional(invocation, usage, 1));
		var result = await store.RenameTenantAsync(previousTenantId, newTenantId, cancellationToken);
		var output = new RenameTenantOutput(
			"rename-tenant", store.BaseUrl.OriginalString, result.Counters, result.Counts, result.NewDisplayName, result.NewTenantId,
			result.PreviousDisplayName, result.PreviousTenantId, result.Renamed);
		Print(
			invocation,
			output,
			result.Renamed
				? $"Renamed tenant {result.PreviousTenantId} ({result.PreviousDisplayName}) to {result.NewTenantId} ({result.NewDisplayName})\nDatabase: {output.DbPath}\nMoved rows: {DescribeCounts(result.Counts)} counters={result.Counters}"
				: $"Tenant not found: {result.PreviousTenantId}");
		return 0;
	}
}
