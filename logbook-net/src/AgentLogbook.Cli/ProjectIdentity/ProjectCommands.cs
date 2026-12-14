using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ProjectIdentity;

namespace AgentLogbook.Cli.ProjectIdentity;

internal sealed record ProjectFolderView(string Path, bool Exists);

internal sealed record ProjectView(string Name, IReadOnlyList<ProjectFolderView> Folders);

internal sealed record ProjectListOutput(string Command, IReadOnlyList<ProjectView> Projects, IReadOnlyList<string> Blocked);

internal sealed record ProjectBlockOutput(string Command, string Path, bool Changed);

internal sealed record ProjectAddOutput(string Command, ProjectView Project, bool Created);

internal sealed record ProjectRemoveOutput(string Command, string Project, string? Path);

/// <summary>The help text of the project map commands: project add, project list and project remove.</summary>
internal static class ProjectSpecs
{
	public static CommandSpec Add { get; } = new(
		"project add",
		"Add a folder to a project in the project map. A new name makes a new project entry.",
		["alog project add <project> [folder]"],
		Positionals:
		[
			new PositionalSpec("project", "The project name.", Required: true),
			new PositionalSpec("folder", "The folder to add. Defaults to the current folder.", Required: false),
		],
		Examples: ["alog project add agent-issues", "alog project add agent-issues ~/worktrees/agent-issues-aot"],
		Notes:
		[
			"A project can have many folders, such as clones and Git worktrees. A folder is in a project when it is one of these folders or is below one.",
			"A folder belongs to one project. The command stops when the folder is in another project.",
		],
		Output: new OutputSpec(
			Human: ["The project and all of its folders"],
			Json: ["command", "project"]));

	public static CommandSpec List { get; } = new(
		"project list",
		"List the projects of the project map and their folders.",
		["alog project list"],
		Examples: ["alog project list", "alog project list --json"],
		Notes: ["A folder that no longer exists is marked as missing. It stays in the map until you remove it.", "Blocked folders are listed after the projects."],
		Output: new OutputSpec(
			Human: ["One block for each project, with its folders, then the blocked folders"],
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
}

internal abstract class ProjectMapCommand : EntityCommand
{
	protected static ProjectMap OpenMap(CliInvocation invocation) => ProjectIdentityResolver.OpenMap(invocation.Runtime.GetEnvironmentVariable);

	protected static ProjectView View(ProjectMap map, string project)
	{
		var folders = map.Load()[project];
		return new ProjectView(project, folders.Select(folder => new ProjectFolderView(folder, Directory.Exists(folder))).ToList());
	}

	protected static string Describe(ProjectView project) =>
		$"{project.Name}\n" + string.Join('\n', project.Folders.Select(folder => $"  {folder.Path}{(folder.Exists ? string.Empty : "  (missing)")}"));
}

internal sealed class ProjectAddCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Add;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var project = RequirePositional(invocation, "alog project add <project> [folder]");
		var folder = invocation.Positionals.Count > 1 && invocation.Positionals[1].Length > 0 ? invocation.Positionals[1] : ".";
		var full = Path.GetFullPath(folder, invocation.Runtime.WorkingDirectory);
		if (!Directory.Exists(full))
		{
			throw new CommandInputException($"The folder {full} does not exist.");
		}

		var map = OpenMap(invocation);
		if (map.OwnerOf(full) is { } owner && !string.Equals(owner, project, StringComparison.OrdinalIgnoreCase))
		{
			throw new CommandInputException($"The folder {ProjectMap.Normalize(full)} already belongs to the project \"{owner}\".");
		}

		// The project is made on the server first, so the map never names a project that failed to be made. It is the only command that makes one, besides the prompt.
		bool created;
		using (var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, project))
		{
			created = (await store.CreateProjectAsync(cancellationToken)).Created;
		}

		map.Add(project, full);
		var view = View(map, project);
		PrintInline(invocation, new ProjectAddOutput("project-add", view, created), $"{(created ? "Made the project and added" : "Added")} {ProjectMap.Normalize(full)} {(created ? "to it" : "to the project")}:\n{Describe(view)}");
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
