using AgentLogbook.Cli.Cloud;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.ProjectIdentity;

internal sealed record ProjectFolderView(string Path, bool Exists);

internal sealed record ProjectView(
	string Alias,
	string Project,
	string Login,
	string Tenant,
	IReadOnlyList<ProjectFolderView> Folders);

internal sealed record ProjectListOutput(string Command, IReadOnlyList<ProjectView> Projects, IReadOnlyList<string> Blocked);

internal sealed record ProjectBlockOutput(string Command, string Path, bool Changed);

internal sealed record ProjectAddOutput(string Command, ProjectView Project, bool Created);

internal sealed record ProjectBindOutput(string Command, ProjectView Project);

internal sealed record ProjectRemoveOutput(string Command, string Project, string? Path);

internal sealed record ProjectDeleteInspectOutput(
	string Command,
	bool Applied,
	string Tenant,
	string ProjectId,
	string ProjectReference,
	string ProjectTitle,
	ProjectDeleteCounts Counts,
	string ConfirmationToken,
	string ExpiresAt);

internal sealed record ProjectDeleteApplyOutput(
	string Command,
	bool Applied,
	string Tenant,
	string ProjectId,
	string ProjectReference,
	string ProjectTitle,
	ProjectDeleteCounts Counts,
	bool Removed);

internal sealed record ProjectMoveInitiativeInspectOutput(
	string Command,
	bool Applied,
	string Tenant,
	string? TargetProjectId,
	string? TargetProjectReference,
	string TargetProjectTitle,
	string? TargetEpicId,
	bool TargetProjectExists,
	bool WillCreateProject,
	IReadOnlyList<InitiativeMoveItem> Items,
	int TotalEntitiesToMove,
	int TotalContextsToMove,
	int TotalOrchestrationRunsToMove,
	int TotalRevisionEntriesToMove);

internal sealed record ProjectMoveInitiativeApplyOutput(
	string Command,
	bool Applied,
	string Tenant,
	string TargetProjectId,
	string TargetProjectReference,
	string TargetProjectTitle,
	string TargetEpicId,
	bool CreatedProject,
	IReadOnlyList<InitiativeMoveItem> Items,
	int MovedInitiativeCount,
	int MovedEntityCount,
	int MovedOrchestrationRunCount,
	int MovedRevisionEntryCount);

/// <summary>The help text of the project map commands: project add, project bind, project list and project remove.</summary>
internal static class ProjectSpecs
{
	public static CommandSpec Add { get; } = new(
		"project add",
		"Add a project map alias entry with optional folder, login, tenant, and target project identity.",
		["alog project add <alias> [folder] [--login <login>] [--tenant <slug|personal>] [--project-name <name>]"],
		Positionals:
		[
			new PositionalSpec("alias", "The unique project map alias.", Required: true),
			new PositionalSpec("folder", "Optional folder to add. Omit to create a folderless alias entry.", Required: false),
		],
		Options:
		[
			new OptionSpec("--login <login>", "Bind the alias to this login: 'local' or an existing saved login. Defaults to the active saved login."),
			new OptionSpec("--tenant <slug|personal>", "Bind the alias to this tenant: 'personal' for your personal tenant, or a tenant slug or ID on the target login. Defaults to 'personal'."),
			new OptionSpec("--project-name <name>", "Target tracker Project identity. Defaults to the alias."),
		],
		Examples:
		[
			"alog project add agent-issues .",
			"alog project add agent-issues ~/worktrees/agent-issues-aot",
			"alog project add agent-issues-cloud --login cloud --tenant team --project-name agent-issues",
		],
		Notes:
		[
			"Omit [folder] to create a folderless alias selectable via --project <alias> or MCP project: '<alias>'.",
			"A folder belongs to one alias. The command stops when the folder is in another entry.",
			"Defaults for a new entry: --project-name = <alias>, --login = active saved login, --tenant = 'personal'. Use 'alog project bind' to change bindings later.",
		],
		Output: new OutputSpec(
			Human: ["The alias, target project identity (when different), login, tenant, and folders"],
			Json: ["command", "project", "created"]));

	public static CommandSpec Bind { get; } = new(
		"project bind",
		"Update login, tenant, or target project identity on an existing project map alias.",
		["alog project bind <alias> [--login <login>] [--tenant <slug|personal>] [--project-name <name>]"],
		Positionals:
		[
			new PositionalSpec("alias", "The existing project map alias.", Required: true),
		],
		Options:
		[
			new OptionSpec("--login <login>", "Update the login: 'local' or an existing saved login."),
			new OptionSpec("--tenant <slug|personal>", "Update the tenant: 'personal' for your personal tenant, or a tenant slug or ID on the target login."),
			new OptionSpec("--project-name <name>", "Update the target tracker Project identity."),
		],
		Examples:
		[
			"alog project bind agent-issues --tenant work",
			"alog project bind agent-issues --login cloud --tenant personal",
			"alog project bind agent-issues-cloud --project-name agent-issues",
		],
		Notes:
		[
			"Provide at least one of --login, --tenant, or --project-name. Unspecified fields stay unchanged.",
			"Non-'personal' tenant slugs are verified against the target login's host before saving.",
			"Only the project map changes. The records of the project in any tenant database stay where they are.",
		],
		Output: new OutputSpec(
			Human: ["The alias, target project identity (when different), login, tenant, and folders"],
			Json: ["command", "project"]));

	public static CommandSpec List { get; } = new(
		"project list",
		"List the project map aliases, their coordinates, and their folders.",
		["alog project list"],
		Examples: ["alog project list", "alog project list --json"],
		Notes: ["A folder that no longer exists is marked as missing. It stays in the map until you remove it.", "Blocked folders are listed after the projects."],
		Output: new OutputSpec(
			Human: ["One block for each alias with its target project identity (when different), login, tenant, and folders, then the blocked folders"],
			Json: ["command", "projects", "blocked"]));

	public static CommandSpec Block { get; } = new(
		"project block",
		"Block a folder: it is never a project. Use it for a folder that holds projects, such as your home folder.",
		["alog project block [folder]"],
		Positionals: [new PositionalSpec("folder", "The folder to block. Defaults to the current folder.", Required: false)],
		Examples: ["alog project block ~"],
		Notes:
		[
			"Only the folder itself is blocked. The folders below it can still be in a project.",
			"A blocked folder cannot be added to a project. A command that runs in a blocked folder has no project, unless --project names one.",
			"The command stops when the folder is in a project.",
		],
		Output: new OutputSpec(
			Human: ["What was blocked"],
			Json: ["command", "path", "changed"]));

	public static CommandSpec Unblock { get; } = new(
		"project unblock",
		"Remove a folder from the block list.",
		["alog project unblock [folder]"],
		Positionals: [new PositionalSpec("folder", "The folder to unblock. Defaults to the current folder.", Required: false)],
		Examples: ["alog project unblock ~"],
		Output: new OutputSpec(
			Human: ["What was unblocked"],
			Json: ["command", "path", "changed"]));

	public static CommandSpec Remove { get; } = new(
		"project remove",
		"Remove a folder from a project, or a whole project, from the project map.",
		["alog project remove <project> [folder]"],
		Positionals:
		[
			new PositionalSpec("project", "The project name.", Required: true),
			new PositionalSpec("folder", "The folder to remove. Omit it to remove the whole project from the map.", Required: false),
		],
		Examples: ["alog project remove agent-issues ~/worktrees/agent-issues-aot", "alog project remove agent-issues"],
		Notes: ["Only the map changes. The records of the project in the tracker stay."],
		Output: new OutputSpec(
			Human: ["What was removed"],
			Json: ["command", "project", "path"]));

	public static CommandSpec Delete { get; } = new(
		"project delete",
		"Delete all records of one project from one local tenant database in two steps.",
		[
			"alog project delete <project> --tenant <name>",
			"alog project delete <project> --tenant <name> --confirm <token>",
		],
		Positionals:
		[
			new PositionalSpec("project", "The project name, reference, or ID to delete from the tenant database.", Required: true),
		],
		Options:
		[
			new OptionSpec("--tenant <name>", "The registered local tenant database to delete the project from."),
			new OptionSpec("--confirm <token>", "The one-time confirmation token returned by the inspect step."),
		],
		Examples:
		[
			"alog project delete agent-issues --tenant personal",
			"alog project delete agent-issues --tenant personal --confirm 00000000-0000-0000-0000-000000000000",
		],
		Notes:
		[
			"Without --confirm, inspects the tenant database, prints the record counts, and returns a one-time confirmation token without changing any data.",
			"With --confirm <token>, deletes all records of that project from that tenant database only.",
			"Refuses while the project is still bound to that tenant in the project map. Rebind with 'alog project bind' or remove from the map with 'alog project remove' first.",
		],
		Output: new OutputSpec(
			Human: ["Record counts and confirmation token on inspect, or deleted record counts on apply"],
			Json: ["command", "applied", "tenant", "projectId", "projectReference", "projectTitle", "counts", "confirmationToken", "expiresAt", "removed"]));

	public static CommandSpec MoveInitiative { get; } = new(
		"project move-initiative",
		"Move one or more initiatives and their full subtrees to another project.",
		[
			"alog project move-initiative <initiative...> --to <project> [--tenant <name>] [--create-project]",
			"alog project move-initiative <initiative...> --to <project> [--tenant <name>] [--create-project] --apply",
		],
		Positionals:
		[
			new PositionalSpec("initiative", "One or more initiative IDs, references, or short references to move.", Required: true),
		],
		Options:
		[
			new OptionSpec("--to <project>", "Target project name, reference, short reference, or ID."),
			new OptionSpec("--tenant <name>", "The registered local tenant database. Defaults to 'personal'."),
			new OptionSpec("--create-project", "Create the target project and its default epic if it does not exist yet."),
			new OptionSpec("--apply", "Apply the move. Without --apply, prints a dry-run preview without changing any data."),
		],
		Examples:
		[
			"alog project move-initiative INIT_QBY0DD INIT_QJ89QF --to clientflex",
			"alog project move-initiative INIT_QBY0DD INIT_QJ89QF --to clientflex --apply",
			"alog project move-initiative INIT_700Q5V INIT_S230G5 INIT_T3BS47 --to beelink --create-project --apply",
		],
		Notes:
		[
			"Without --apply, inspects the initiatives and reports every entity, handoff, context, orchestration run, and revision entry that would move.",
			"With --apply, reparents each initiative under the target project's default epic and updates project_id across entities, handoffs, orchestration runs, and revision entries in one transaction.",
		],
		Output: new OutputSpec(
			Human: ["Move preview table without --apply, or applied move summary with --apply"],
			Json: ["command", "applied", "tenant", "targetProjectId", "targetProjectReference", "targetProjectTitle", "targetEpicId", "items"]));
}

internal abstract class ProjectMapCommand : EntityCommand
{
	protected static ProjectMap OpenMap(CliInvocation invocation) => ProjectIdentityResolver.OpenMap(invocation.Runtime.GetEnvironmentVariable);

	/// <summary>
	/// Resolves and validates the target login: <c>local</c> or an existing saved login.
	/// When <paramref name="explicitLogin"/> is omitted, uses <paramref name="existingLogin"/> if updating an entry,
	/// or the active saved login from <c>alog auth switch</c>.
	/// </summary>
	protected static async Task<string> ResolveTargetLoginAsync(
		CliInvocation invocation,
		string? explicitLogin,
		string? existingLogin,
		CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var routing = SavedLoginRouting.Default(folder, runtime.GetEnvironmentVariable);

		if (explicitLogin is not null)
		{
			var normalized = ProjectMap.EnsureLoginValid(explicitLogin);
			if (string.Equals(normalized, ProjectMap.LocalLoginName, StringComparison.OrdinalIgnoreCase))
			{
				return ProjectMap.LocalLoginName;
			}

			var logins = await routing.Store.ListAsync(cancellationToken);
			var match = logins.FirstOrDefault(item => string.Equals(item.Name, normalized, StringComparison.Ordinal));
			if (match is null)
			{
				throw new SavedLoginException(
					$"Saved login \"{normalized}\" was not found. Run \"alog auth login --name {normalized} --url <service-url>\" to sign in.");
			}

			return match.Name;
		}

		if (existingLogin is not null)
		{
			return existingLogin;
		}

		return (await routing.Store.GetActiveAsync(cancellationToken)).Name;
	}

	/// <summary>
	/// The tenant that a project can be bound to: <see cref="ProjectMap.PersonalTenantName"/> (personal tenant, skipping host lookup),
	/// or an active tenant accessible on the target login's host, named by slug or ID.
	/// </summary>
	protected static async Task<string> RequireBindableTenantAsync(
		CliInvocation invocation,
		string tenant,
		string targetLogin,
		CancellationToken cancellationToken)
	{
		CliStore.RejectLegacyDefaultTenant(tenant);
		var name = ProjectMap.EnsureTenantRegistered(tenant);
		if (string.Equals(name, ProjectMap.PersonalTenantName, StringComparison.OrdinalIgnoreCase))
		{
			return ProjectMap.PersonalTenantName;
		}

		var runtime = invocation.Runtime;
		var isLocal = string.Equals(targetLogin, ProjectMap.LocalLoginName, StringComparison.OrdinalIgnoreCase);
		try
		{
			using var store = await WorkspaceStore.OpenAsync(
				runtime.WorkingDirectory,
				runtime.GetEnvironmentVariable,
				string.Empty,
				ProjectMap.PersonalTenantName,
				runtime.DevUser,
				targetLogin,
				cancellationToken);
			var accessible = await store.ListAccessibleTenantsAsync(cancellationToken);
			return accessible.Tenants.Any(candidate => candidate.Slug == name || string.Equals(candidate.Id, name, StringComparison.OrdinalIgnoreCase))
				? name
				: throw new ProjectMapException(isLocal
					? $"Tenant '{name}' is not registered."
					: $"Tenant '{name}' is not registered on login '{targetLogin}'. Your hosted login has no tenant with this slug or ID either.");
		}
		catch (RpcException exception) when (isLocal && exception.Code == RpcWire.MethodNotFoundCode)
		{
			// Fake or non-control-database test hosts without HostedTenantRpc.
			return name;
		}
	}

	protected static string ValidateProjectName(string projectName)
	{
		var trimmed = projectName.Trim();
		if (trimmed.Length == 0 || trimmed.StartsWith('-'))
		{
			throw new CommandInputException("Project name must not be empty or start with '-'.");
		}

		return trimmed;
	}

	protected static ProjectView View(ProjectMap map, string alias)
	{
		var entries = map.LoadEntries();
		var pair = entries.First(item => string.Equals(item.Key, alias, StringComparison.OrdinalIgnoreCase));
		return new ProjectView(
			pair.Key,
			pair.Value.Project,
			pair.Value.Login,
			pair.Value.Tenant,
			pair.Value.Paths.Select(folder => new ProjectFolderView(folder, Directory.Exists(folder))).ToList());
	}

	protected static string Describe(ProjectView project)
	{
		var identity = string.Equals(project.Alias, project.Project, StringComparison.OrdinalIgnoreCase)
			? project.Alias
			: $"{project.Alias} -> {project.Project}";
		var header = $"{identity} (login: {project.Login}, tenant: {project.Tenant})";
		var folders = project.Folders.Count == 0
			? "  (no folders)"
			: string.Join('\n', project.Folders.Select(folder => $"  {folder.Path}{(folder.Exists ? string.Empty : "  (missing)")}"));
		return $"{header}\n{folders}";
	}
}

internal sealed class ProjectAddCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Add;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var alias = RequirePositional(invocation, "alog project add <alias> [folder] [--login <login>] [--tenant <slug|personal>] [--project-name <name>]");
		var full = invocation.Positionals.Count > 1 && invocation.Positionals[1].Length > 0
			? Path.GetFullPath(invocation.Positionals[1], invocation.Runtime.WorkingDirectory)
			: null;

		var map = OpenMap(invocation);
		if (full is not null)
		{
			if (!Directory.Exists(full))
			{
				throw new CommandInputException($"The folder {full} does not exist.");
			}

			if (map.IsBlocked(full))
			{
				var normalized = ProjectMap.Normalize(full);
				throw new ProjectMapException($"The folder {normalized} is blocked: it is never a project. Run: alog project unblock \"{normalized}\"");
			}

			if (map.OwnerOf(full) is { } owner && !string.Equals(owner, alias, StringComparison.OrdinalIgnoreCase))
			{
				throw new CommandInputException($"The folder {ProjectMap.Normalize(full)} already belongs to the project \"{owner}\".");
			}
		}

		var loginOption = Option(invocation, "--login");
		var tenantOption = TenantOption(invocation);
		var projectNameOption = Option(invocation, "--project-name");

		var existing = map.FindByAlias(alias);
		var targetProject = projectNameOption is null ? existing?.Project ?? alias : ValidateProjectName(projectNameOption);
		var targetLogin = await ResolveTargetLoginAsync(invocation, loginOption, existing?.Login, cancellationToken);
		var targetTenant = tenantOption is not null
			? await RequireBindableTenantAsync(invocation, tenantOption, targetLogin, cancellationToken)
			: existing?.Tenant ?? ProjectMap.PersonalTenantName;

		if (tenantOption is null && loginOption is not null && !string.Equals(targetTenant, ProjectMap.PersonalTenantName, StringComparison.OrdinalIgnoreCase))
		{
			targetTenant = await RequireBindableTenantAsync(invocation, targetTenant, targetLogin, cancellationToken);
		}

		// The project is made on the server first, so the map never names a project that failed to be made. It is the only command that makes one, besides the prompt.
		bool created;
		using (var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, projectIdentity: targetProject, tenant: targetTenant, login: targetLogin, resolveAlias: false))
		{
			created = (await store.CreateProjectAsync(cancellationToken)).Created;
		}

		map.Add(alias, full, targetTenant, tenantChecked: true, project: targetProject, login: targetLogin);
		var view = View(map, alias);
		var message = full is not null
			? $"{(created ? "Made the project and added" : "Added")} {ProjectMap.Normalize(full)} {(created ? "to it" : "to the project")}:\n{Describe(view)}"
			: $"{(created ? "Made the project and added folderless alias" : "Added folderless alias")} \"{view.Alias}\":\n{Describe(view)}";
		PrintInline(invocation, new ProjectAddOutput("project-add", view, created), message);
		return 0;
	}
}

internal sealed class ProjectBindCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Bind;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var alias = RequirePositional(invocation, "alog project bind <alias> [--login <login>] [--tenant <slug|personal>] [--project-name <name>]");
		var loginOption = Option(invocation, "--login");
		var tenantOption = TenantOption(invocation);
		var projectNameOption = Option(invocation, "--project-name");

		if (loginOption is null && tenantOption is null && projectNameOption is null)
		{
			throw new CommandInputException(
				"Provide at least one of --login, --tenant, or --project-name. Usage: alog project bind <alias> [--login <login>] [--tenant <slug|personal>] [--project-name <name>]");
		}

		var validatedProject = projectNameOption is null ? null : ValidateProjectName(projectNameOption);
		var map = OpenMap(invocation);
		var existing = map.FindByAlias(alias) ?? throw new ProjectMapException($"The project \"{alias}\" is not in the project map.");

		var targetLogin = loginOption is not null
			? await ResolveTargetLoginAsync(invocation, loginOption, existing.Login, cancellationToken)
			: existing.Login;

		string? validatedTenant = null;
		if (tenantOption is not null)
		{
			validatedTenant = await RequireBindableTenantAsync(invocation, tenantOption, targetLogin, cancellationToken);
		}
		else if (loginOption is not null && !string.Equals(existing.Tenant, ProjectMap.PersonalTenantName, StringComparison.OrdinalIgnoreCase))
		{
			await RequireBindableTenantAsync(invocation, existing.Tenant, targetLogin, cancellationToken);
		}

		map.Bind(
			alias,
			project: validatedProject,
			login: loginOption is not null ? targetLogin : null,
			tenant: validatedTenant,
			tenantChecked: true);
		var view = View(map, alias);
		PrintInline(
			invocation,
			new ProjectBindOutput("project-bind", view),
			$"Updated project map alias \"{view.Alias}\":\n{Describe(view)}");
		return 0;
	}
}

internal sealed class ProjectListCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.List;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var map = OpenMap(invocation);
		var views = map.Load().Keys.Order(StringComparer.OrdinalIgnoreCase).Select(name => View(map, name)).ToList();
		var blocked = map.LoadBlocked();
		var text = views.Count == 0 ? "The project map is empty. Add a folder with: alog project add <project> [folder]" : string.Join("\n\n", views.Select(Describe));
		if (blocked.Count > 0)
		{
			text += "\n\nBlocked (never a project):\n" + string.Join('\n', blocked.Select(path => $"  {path}"));
		}

		PrintInline(invocation, new ProjectListOutput("project-list", views, blocked), text);
		return Task.FromResult(0);
	}
}

internal sealed class ProjectRemoveCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Remove;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var project = RequirePositional(invocation, "alog project remove <project> [folder]");
		string? folder = invocation.Positionals.Count > 1 && invocation.Positionals[1].Length > 0
			? Path.GetFullPath(invocation.Positionals[1], invocation.Runtime.WorkingDirectory)
			: null;
		if (!OpenMap(invocation).Remove(project, folder))
		{
			throw new CommandInputException(folder is null ? $"The project \"{project}\" is not in the project map." : $"The folder {folder} is not in the project \"{project}\".");
		}

		PrintInline(invocation, new ProjectRemoveOutput("project-remove", project, folder), folder is null ? $"Removed the project \"{project}\" from the project map." : $"Removed {folder} from the project \"{project}\".");
		return Task.FromResult(0);
	}
}

internal sealed class ProjectBlockCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Block;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var full = Path.GetFullPath(invocation.Positionals.Count > 0 && invocation.Positionals[0].Length > 0 ? invocation.Positionals[0] : ".", invocation.Runtime.WorkingDirectory);
		if (!Directory.Exists(full))
		{
			throw new CommandInputException($"The folder {full} does not exist.");
		}

		var map = OpenMap(invocation);
		var changed = !map.IsBlocked(full);
		map.Block(full);
		var normalized = ProjectMap.Normalize(full);
		PrintInline(invocation, new ProjectBlockOutput("project-block", normalized, changed), changed ? $"Blocked {normalized}. It is never a project." : $"{normalized} was already blocked.");
		return Task.FromResult(0);
	}
}

internal sealed class ProjectUnblockCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Unblock;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var full = Path.GetFullPath(invocation.Positionals.Count > 0 && invocation.Positionals[0].Length > 0 ? invocation.Positionals[0] : ".", invocation.Runtime.WorkingDirectory);
		var changed = OpenMap(invocation).Unblock(full);
		var normalized = ProjectMap.Normalize(full);
		PrintInline(invocation, new ProjectBlockOutput("project-unblock", normalized, changed), changed ? $"Unblocked {normalized}." : $"{normalized} was not blocked.");
		return Task.FromResult(0);
	}
}

internal sealed class ProjectDeleteCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Delete;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var project = RequirePositional(invocation, "alog project delete <project> --tenant <name> [--confirm <token>]");
		var tenant = TenantOption(invocation);
		if (tenant is null)
		{
			throw new CommandInputException("Missing required option --tenant <name>. Usage: alog project delete <project> --tenant <name> [--confirm <token>]");
		}

		var map = OpenMap(invocation);
		tenant = ProjectMap.EnsureTenantRegistered(tenant);
		EnsureNotBoundToTenant(map, project, tenant);

		var hasConfirmOption = invocation.Parse.Tokens.Any(token =>
			string.Equals(token.Value, "--confirm", StringComparison.Ordinal)
			|| token.Value.StartsWith("--confirm=", StringComparison.Ordinal));
		var confirmToken = Option(invocation, "--confirm");
		if (hasConfirmOption && string.IsNullOrEmpty(confirmToken))
		{
			throw new CommandInputException("Missing confirmation token. Run 'alog project delete <project> --tenant <name>' first to inspect and obtain a token.");
		}

		var runtime = invocation.Runtime;
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var route = await BackendRouter.ResolveAsync(
			runtime.GetEnvironmentVariable,
			folder,
			savedLogins: runtime.Login is not null ? SavedLoginRouting.Default(folder, runtime.GetEnvironmentVariable) : null,
			tenant: tenant,
			loginOverride: runtime.Login,
			cancellationToken: cancellationToken);
		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = route.BaseUrl,
			BearerToken = route.BearerToken,
			WorkspaceRoot = runtime.WorkingDirectory,
			Tenant = WorkspaceStore.HostedTenant(route.Tenant),
			DevUser = WorkspaceStore.ResolveDevUser(route, runtime.DevUser),
		});

		if (!hasConfirmOption)
		{
			var inspected = await store.InspectProjectDeleteAsync(project, cancellationToken);
			EnsureNotBoundToTenant(map, inspected.ProjectTitle, tenant);
			var output = new ProjectDeleteInspectOutput(
				"project-delete",
				Applied: false,
				tenant,
				inspected.ProjectId,
				inspected.ProjectReference,
				inspected.ProjectTitle,
				inspected.Counts,
				inspected.ConfirmationToken,
				inspected.ExpiresAt);
			PrintInline(invocation, output, RenderInspect(output));
			return 0;
		}

		var preview = await store.InspectProjectDeleteAsync(project, cancellationToken);
		EnsureNotBoundToTenant(map, preview.ProjectTitle, tenant);

		var deleted = await store.DeleteProjectAsync(project, confirmToken!, cancellationToken);
		var result = new ProjectDeleteApplyOutput(
			"project-delete",
			Applied: true,
			tenant,
			deleted.ProjectId,
			deleted.ProjectReference,
			deleted.ProjectTitle,
			deleted.Counts,
			deleted.Removed);
		PrintInline(invocation, result, RenderApply(result));
		return 0;
	}

	private static void EnsureNotBoundToTenant(ProjectMap map, string projectName, string tenant)
	{
		var trimmed = projectName.Trim();
		foreach (var (key, entry) in map.LoadEntries())
		{
			if (!string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(entry.Project, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			var effectiveTenant = entry.Tenant ?? ProjectMap.PersonalTenantName;
			if (string.Equals(effectiveTenant, tenant, StringComparison.OrdinalIgnoreCase))
			{
				throw new CommandInputException(
					$"Project \"{key}\" is bound to tenant \"{tenant}\". Rebind it with 'alog project bind \"{key}\" --tenant <other>' or remove it from the project map with 'alog project remove \"{key}\"' first.");
			}
		}
	}

	private static string RenderInspect(ProjectDeleteInspectOutput output) =>
		string.Join(
			'\n',
			[
				$"Inspect: project \"{output.ProjectTitle}\" ({output.ProjectReference}) in tenant '{output.Tenant}'. No records were changed.",
				.. CountLines(output.Counts),
				$"Confirmation token: {output.ConfirmationToken} (expires {output.ExpiresAt})",
				$"Run to delete: alog project delete \"{output.ProjectTitle}\" --tenant {output.Tenant} --confirm {output.ConfirmationToken}",
			]);

	private static string RenderApply(ProjectDeleteApplyOutput output) =>
		string.Join(
			'\n',
			[
				$"Deleted project \"{output.ProjectTitle}\" ({output.ProjectReference}) from tenant '{output.Tenant}'.",
				.. CountLines(output.Counts),
			]);

	private static IEnumerable<string> CountLines(ProjectDeleteCounts counts) =>
	[
		$"  entities: {counts.Entities}",
		$"  relations: {counts.Relations}",
		$"  contexts: {counts.Contexts}",
		$"  contextTerms: {counts.ContextTerms}",
		$"  issueComments: {counts.IssueComments}",
		$"  planEntries: {counts.PlanEntries}",
		$"  completionObservations: {counts.CompletionObservations}",
		$"  revisionEntries: {counts.RevisionEntries}",
		$"  issueBreakdownDrafts: {counts.IssueBreakdownDrafts}",
		$"  projectSettings: {counts.ProjectSettings}",
		$"  orchestrationRuns: {counts.OrchestrationRuns}",
	];
}

internal sealed class ProjectMoveInitiativeCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.MoveInitiative;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var initiatives = invocation.Positionals.Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
		if (initiatives.Count == 0)
		{
			throw new CommandInputException("Missing required initiative reference(s). Usage: alog project move-initiative <initiative...> --to <project> [--tenant <name>] [--create-project] [--apply]");
		}

		var targetProject = Option(invocation, "--to");
		if (string.IsNullOrWhiteSpace(targetProject))
		{
			throw new CommandInputException("Missing required option --to <project>. Usage: alog project move-initiative <initiative...> --to <project> [--tenant <name>] [--create-project] [--apply]");
		}

		var map = OpenMap(invocation);
		var tenantOption = TenantOption(invocation);
		var tenant = tenantOption is null
			? ProjectMap.PersonalTenantName
			: ProjectMap.EnsureTenantRegistered(tenantOption);

		var createProject = invocation.Parse.GetValue<bool>("--create-project");
		var apply = invocation.Parse.GetValue<bool>("--apply");

		var runtime = invocation.Runtime;
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var route = await BackendRouter.ResolveAsync(
			runtime.GetEnvironmentVariable,
			folder,
			savedLogins: runtime.Login is not null ? SavedLoginRouting.Default(folder, runtime.GetEnvironmentVariable) : null,
			tenant: tenant,
			loginOverride: runtime.Login,
			cancellationToken: cancellationToken);
		using var store = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = route.BaseUrl,
			BearerToken = route.BearerToken,
			WorkspaceRoot = runtime.WorkingDirectory,
			Tenant = WorkspaceStore.HostedTenant(route.Tenant),
			DevUser = WorkspaceStore.ResolveDevUser(route, runtime.DevUser),
		});

		if (!apply)
		{
			var preview = await store.InspectInitiativeMoveAsync(new InspectInitiativeMoveRequest(initiatives, targetProject, createProject), cancellationToken);
			var output = new ProjectMoveInitiativeInspectOutput(
				"project-move-initiative",
				Applied: false,
				tenant,
				preview.TargetProjectId,
				preview.TargetProjectReference,
				preview.TargetProjectTitle,
				preview.TargetEpicId,
				preview.TargetProjectExists,
				preview.WillCreateProject,
				preview.Items,
				preview.TotalEntitiesToMove,
				preview.TotalContextsToMove,
				preview.TotalOrchestrationRunsToMove,
				preview.TotalRevisionEntriesToMove);
			PrintInline(invocation, output, RenderPreview(output));
			return 0;
		}

		var moved = await store.MoveInitiativesAsync(new MoveInitiativesRequest(initiatives, targetProject, createProject), cancellationToken);
		var applied = new ProjectMoveInitiativeApplyOutput(
			"project-move-initiative",
			Applied: true,
			tenant,
			moved.TargetProjectId,
			moved.TargetProjectReference,
			moved.TargetProjectTitle,
			moved.TargetEpicId,
			moved.CreatedProject,
			moved.Items,
			moved.MovedInitiativeCount,
			moved.MovedEntityCount,
			moved.MovedOrchestrationRunCount,
			moved.MovedRevisionEntryCount);
		PrintInline(invocation, applied, RenderApplied(applied));
		return 0;
	}

	private static string RenderPreview(ProjectMoveInitiativeInspectOutput output)
	{
		var targetLabel = output.TargetProjectExists
			? $"\"{output.TargetProjectTitle}\" ({output.TargetProjectReference})"
			: $"\"{output.TargetProjectTitle}\" (will be created)";
		var lines = new List<string>
		{
			$"Preview: move {output.Items.Count} initiative(s) to project {targetLabel} in tenant '{output.Tenant}'. No records were changed.",
		};
		lines.AddRange(output.Items.Select(FormatItemLine));
		lines.Add($"Totals to move: {output.TotalEntitiesToMove} entities, {output.TotalContextsToMove} contexts, {output.TotalOrchestrationRunsToMove} orchestration runs, {output.TotalRevisionEntriesToMove} revision entries.");
		lines.Add("Pass --apply to execute this move.");
		return string.Join('\n', lines);
	}

	private static string RenderApplied(ProjectMoveInitiativeApplyOutput output)
	{
		var lines = new List<string>
		{
			$"Moved {output.MovedInitiativeCount} initiative(s) to project \"{output.TargetProjectTitle}\" ({output.TargetProjectReference}) in tenant '{output.Tenant}'{(output.CreatedProject ? " (created project)" : string.Empty)}.",
		};
		lines.AddRange(output.Items.Select(FormatItemLine));
		lines.Add($"Updated: {output.MovedEntityCount} entities, {output.MovedOrchestrationRunCount} orchestration runs, {output.MovedRevisionEntryCount} revision entries.");
		return string.Join('\n', lines);
	}

	private static string FormatItemLine(InitiativeMoveItem item)
	{
		var reference = item.InitiativeShortReference ?? item.InitiativeReference;
		var state = item.AlreadyInTarget ? " [already in target]" : string.Empty;
		var cross = item.CrossProjectRelationCount > 0 ? $", {item.CrossProjectRelationCount} cross-links" : string.Empty;
		return $"  {reference} \"{item.InitiativeTitle}\" ({item.SourceProjectTitle} -> target): {item.DescendantCount} descendants, {item.HandoffCount} handoffs, {item.ContextCount} contexts{cross}{state}";
	}
}
