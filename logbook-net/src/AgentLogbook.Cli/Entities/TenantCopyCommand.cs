using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Client;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Entities;

internal sealed record TenantCopyOutput(
	string Command,
	bool DryRun,
	string SourceTenant,
	string TargetTenant,
	string Scope,
	string? Project,
	bool IncludeInstructions,
	bool Bind,
	IReadOnlyList<string> BoundProjects,
	MigrationRecordCounts Source,
	MigrationRecordCounts? Target,
	IReadOnlyList<string> Mismatched,
	IReadOnlyList<string> Conflicts);

/// <summary>
/// <c>alog tenant copy</c>: copies one project, or a whole tenant, from one local tenant to another using the migration bundle.
/// Never modifies the source tenant.
/// </summary>
internal sealed class TenantCopyCommand : EntityCommand
{
	public override CommandSpec Spec => TenantSpecs.TenantCopy;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var fromTenant = Option(invocation, "--from")?.Trim();
		if (string.IsNullOrEmpty(fromTenant))
		{
			throw new CommandInputException("Missing required option --from <tenant>. Usage: alog tenant copy <project|--all> --from <tenant> --to <tenant>");
		}

		var toTenant = Option(invocation, "--to")?.Trim();
		if (string.IsNullOrEmpty(toTenant))
		{
			throw new CommandInputException("Missing required option --to <tenant>. Usage: alog tenant copy <project|--all> --from <tenant> --to <tenant>");
		}

		if (string.Equals(fromTenant, toTenant, StringComparison.OrdinalIgnoreCase))
		{
			throw new CommandInputException("The source and target tenants must be different.");
		}

		var copyAll = invocation.Parse.GetValue<bool>("--all");
		var projectArg = invocation.Positionals.Count > 0 && invocation.Positionals[0].Length > 0 ? invocation.Positionals[0] : null;
		if (copyAll && projectArg is not null)
		{
			throw new CommandInputException("Specify either a project or --all, not both.");
		}

		if (!copyAll && projectArg is null)
		{
			throw new CommandInputException("Specify a project or --all. Usage: alog tenant copy <project|--all> --from <tenant> --to <tenant>");
		}

		var dryRun = invocation.Parse.GetValue<bool>("--dry-run");
		var includeInstructions = invocation.Parse.GetValue<bool>("--include-instructions");
		var bind = invocation.Parse.GetValue<bool>("--bind");

		var runtime = invocation.Runtime;
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var sourceRoute = await BackendRouter.ResolveAsync(runtime.GetEnvironmentVariable, folder, tenant: fromTenant, cancellationToken: cancellationToken);
		var targetRoute = await BackendRouter.ResolveAsync(runtime.GetEnvironmentVariable, folder, tenant: toTenant, cancellationToken: cancellationToken);
		if (!sourceRoute.BaseUrl.IsLoopback || !targetRoute.BaseUrl.IsLoopback)
		{
			throw new InvalidBackendRouteException("alog tenant copy is a loopback-only local command and cannot run against a remote host.");
		}

		var devUser = WorkspaceStore.ResolveDevUser(sourceRoute, runtime.DevUser);

		using var source = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = sourceRoute.BaseUrl,
			BearerToken = sourceRoute.BearerToken,
			WorkspaceRoot = runtime.WorkingDirectory,
			Tenant = WorkspaceStore.HostedTenant(sourceRoute.Tenant),
			DevUser = devUser,
		});
		using var target = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = targetRoute.BaseUrl,
			BearerToken = targetRoute.BearerToken,
			WorkspaceRoot = runtime.WorkingDirectory,
			Tenant = WorkspaceStore.HostedTenant(targetRoute.Tenant),
			DevUser = devUser,
		});

		var sourceBundle = await source.ExportMigrationBundleAsync(cancellationToken);
		var targetBundle = await target.ExportMigrationBundleAsync(cancellationToken);

		MigrationBundle bundleToCopy;
		string? projectTitle = null;
		List<string> copiedProjectNames;
		if (copyAll)
		{
			bundleToCopy = includeInstructions ? sourceBundle : sourceBundle with { Instructions = MigrationInstructions.Empty };
			copiedProjectNames = bundleToCopy.Chains.Entities
				.Select(chain => chain.Head)
				.Where(head => head.Kind == "project" && !head.Tombstone && !LocalTenantCopy.IsUntouchedBootstrapProject(bundleToCopy, head.Id))
				.Select(head => head.Title)
				.ToList();
		}
		else
		{
			var matchedProject = LocalTenantCopy.FindProject(sourceBundle, projectArg!);
			projectTitle = matchedProject.Title;
			bundleToCopy = ProjectBundle.Select(sourceBundle, matchedProject.Id, includeInstructions);
			copiedProjectNames = [matchedProject.Title];
		}

		var conflicts = LocalTenantCopy.FindConflicts(bundleToCopy, targetBundle);
		var effectiveBundle = LocalTenantCopy.StripRedundantBootstrap(bundleToCopy, targetBundle);
		var sourceCounts = MigrationRecordCounts.Of(effectiveBundle);
		var scope = copyAll ? "tenant" : "project";

		if (dryRun)
		{
			var preview = new TenantCopyOutput(
				"tenant copy", true, fromTenant, toTenant, scope, projectTitle, includeInstructions, bind, [], sourceCounts, null, [], conflicts);
			PrintInline(invocation, preview, Render(preview));
			return conflicts.Count == 0 ? 0 : 1;
		}

		if (conflicts.Count > 0)
		{
			throw new SynchronizeException(string.Join(" ", conflicts));
		}

		var projectsToBind = bind ? ResolveProjectsToBind(folder, fromTenant, toTenant, copyAll, projectArg, copiedProjectNames) : [];

		var targetCounts = await target.CopyMigrationBundleAsync(effectiveBundle, cancellationToken);
		var mismatched = MigrationRecordCounts.Differences(sourceCounts, targetCounts);

		var boundProjects = new List<string>();
		if (bind && mismatched.Count == 0 && projectsToBind.Count > 0)
		{
			var map = new ProjectMap(folder);
			foreach (var projectKey in projectsToBind)
			{
				map.SetTenant(projectKey, toTenant);
				boundProjects.Add(projectKey);
			}
		}

		var result = new TenantCopyOutput(
			"tenant copy", false, fromTenant, toTenant, scope, projectTitle, includeInstructions, bind, boundProjects, sourceCounts, targetCounts, mismatched, []);
		PrintInline(invocation, result, Render(result));
		return mismatched.Count == 0 ? 0 : 1;
	}

	private static List<string> ResolveProjectsToBind(
		ShipyardLogbookFolder folder,
		string fromTenant,
		string toTenant,
		bool copyAll,
		string? projectArg,
		List<string> copiedProjectNames)
	{
		var map = new ProjectMap(folder);
		ProjectMap.EnsureTenantRegistered(toTenant);
		var entries = map.LoadEntries();

		if (!copyAll)
		{
			var match = entries.Keys.FirstOrDefault(key =>
				copiedProjectNames.Any(name => string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
				|| (projectArg is not null && string.Equals(key, projectArg.Trim(), StringComparison.OrdinalIgnoreCase)));
			if (match is null)
			{
				throw new ProjectMapException($"The project \"{copiedProjectNames[0]}\" is not in the project map.");
			}

			return [match];
		}

		var normalizedFrom = WorkspaceStore.HostedTenant(fromTenant);
		var result = new List<string>();
		foreach (var (key, entry) in entries)
		{
			var effectiveTenant = WorkspaceStore.HostedTenant(entry.Tenant ?? ProjectMap.PersonalTenantName);
			if (string.Equals(effectiveTenant, normalizedFrom, StringComparison.OrdinalIgnoreCase)
				&& copiedProjectNames.Any(name => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)))
			{
				result.Add(key);
			}
		}

		return result;
	}

	private static string Render(TenantCopyOutput result)
	{
		using var source = JsonDocument.Parse(CliJson.Serialize(result.Source, pretty: false));
		using var target = result.Target is null ? null : JsonDocument.Parse(CliJson.Serialize(result.Target, pretty: false));
		var rows = source.RootElement.EnumerateObject().Select(feature =>
			$"  {feature.Name}: {feature.Value.GetInt32()} source{(target is null ? "" : $", {target.RootElement.GetProperty(feature.Name).GetInt32()} target")}");
		var label = result.Scope == "tenant" ? $"tenant '{result.SourceTenant}'" : $"project \"{result.Project}\"";
		var lines = new List<string>();
		if (result.DryRun)
		{
			lines.Add($"Dry run: would copy {label} from '{result.SourceTenant}' to '{result.TargetTenant}'.");
			lines.AddRange(rows);
			if (result.Conflicts.Count == 0)
			{
				lines.Add("No conflicts.");
			}
			else
			{
				lines.Add("Conflicts:");
				lines.AddRange(result.Conflicts.Select(conflict => $"  - {conflict}"));
			}

			return string.Join('\n', lines);
		}

		lines.Add($"Copied {label} from '{result.SourceTenant}' to '{result.TargetTenant}'.");
		lines.AddRange(rows);
		lines.Add(result.Mismatched.Count == 0 ? "All counts agree." : $"Counts differ for: {string.Join(", ", result.Mismatched)}.");
		if (result.BoundProjects.Count > 0)
		{
			lines.Add($"Bound to '{result.TargetTenant}': {string.Join(", ", result.BoundProjects)}.");
		}

		return string.Join('\n', lines);
	}
}
