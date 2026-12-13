using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.Entities;

namespace AgentLogbook.Cli.Entities;

internal sealed record BackfillBodiesOutput(
	string Command, string DbPath, bool DryRun, bool Force, IReadOnlyList<string> Kinds, string Scope, IReadOnlyList<BackfillBodiesResult> Tenants);

/// <summary>
/// The <c>backfill-bodies</c> command. The API host serves one tenant for each login, so <c>--all-tenants</c> covers that tenant, and the
/// <c>dbPath</c> field is the API URL, as it is for <c>init</c>.
/// </summary>
internal sealed class BackfillBodiesCommand : EntityCommand
{
	public override CommandSpec Spec => BackfillSpecs.BackfillBodies;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var dryRun = invocation.Parse.GetValue<bool>("--dry-run");
		var force = invocation.Parse.GetValue<bool>("--force");
		var allTenants = invocation.Parse.GetValue<bool>("--all-tenants");
		var kinds = BodyBackfill.ParseKinds(ParseCsv(Option(invocation, "--kinds")));

		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var tenant = await BodyBackfill.RunAsync(store, kinds, dryRun, force, cancellationToken);
		var output = new BackfillBodiesOutput(
			"backfill-bodies", store.BaseUrl.OriginalString, dryRun, force, kinds, allTenants ? "all-tenants" : "current-tenant", [tenant]);
		PrintInline(invocation, output, Render(output));
		return 0;
	}

	private static string[] ParseCsv(string? value) =>
		string.IsNullOrEmpty(value) ? [] : [.. value.Split(',').Select(item => JavaScriptWhiteSpace.Trim(item)).Where(item => item.Length > 0)];

	private static string Render(BackfillBodiesOutput output)
	{
		var lines = new List<string>
		{
			$"{(output.DryRun ? "Previewed" : "Backfilled")} bodies in {(output.Scope == "all-tenants" ? "all tenants" : "the current tenant")}",
			$"Database: {output.DbPath}",
			$"Kinds: {string.Join(", ", output.Kinds)}",
			$"Dry run: {(output.DryRun ? "yes" : "no")}",
			$"Force overwrite: {(output.Force ? "yes" : "no")}",
		};
		foreach (var tenant in output.Tenants)
		{
			lines.Add("");
			lines.Add($"Tenant {tenant.TenantId}");
			lines.Add($"  considered={tenant.Considered} updated={tenant.Updated} skipped={tenant.Skipped}");
			lines.AddRange(tenant.ByKind.Select(kind => $"  {kind.Kind}: considered={kind.Considered} updated={kind.Updated} skipped={kind.Skipped}"));
		}

		return string.Join('\n', lines);
	}
}
