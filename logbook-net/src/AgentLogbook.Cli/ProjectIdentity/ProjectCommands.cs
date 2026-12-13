using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ProjectIdentity;

namespace AgentLogbook.Cli.ProjectIdentity;

internal sealed record ProjectFolderView(string Path, bool Exists);

internal sealed record ProjectView(string Name, IReadOnlyList<ProjectFolderView> Folders);

internal sealed record ProjectListOutput(string Command, IReadOnlyList<ProjectView> Projects);

internal sealed record ProjectAddOutput(string Command, ProjectView Project, bool Created);

internal sealed record ProjectRemoveOutput(string Command, string Project, string? Path);

/// <summary>The help text of the project map commands: project add, project list and project remove.</summary>
internal static class ProjectSpecs
{
	public static CommandSpec Add { get; } = new(
		"project add",
		"Add a folder to a project in the project map. A new name makes a new project entry.",
		["agent-logbook project add <project> [folder]"],
		Positionals:
		[
			new PositionalSpec("project", "The project name.", Required: true),
			new PositionalSpec("folder", "The folder to add. Defaults to the current folder.", Required: false),
		],
		Examples: ["agent-logbook project add agent-issues", "agent-logbook project add agent-issues ~/worktrees/agent-issues-aot"],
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
		["agent-logbook project list"],
		Examples: ["agent-logbook project list", "agent-logbook project list --json"],
		Notes: ["A folder that no longer exists is marked as missing. It stays in the map until you remove it."],
		Output: new OutputSpec(
			Human: ["One block for each project, with its folders"],
			Json: ["command", "projects"]));

	public static CommandSpec Remove { get; } = new(
		"project remove",
		"Remove a folder from a project, or a whole project, from the project map.",
		["agent-logbook project remove <project> [folder]"],
		Positionals:
		[
			new PositionalSpec("project", "The project name.", Required: true),
			new PositionalSpec("folder", "The folder to remove. Omit it to remove the whole project from the map.", Required: false),
		],
		Examples: ["agent-logbook project remove agent-issues ~/worktrees/agent-issues-aot", "agent-logbook project remove agent-issues"],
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
		var project = RequirePositional(invocation, "agent-logbook project add <project> [folder]");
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
		PrintInline(invocation, new ProjectListOutput("project-list", views), views.Count == 0 ? "The project map is empty. Add a folder with: agent-logbook project add <project> [folder]" : string.Join("\n\n", views.Select(Describe)));
		return Task.FromResult(0);
	}
}

internal sealed class ProjectRemoveCommand : ProjectMapCommand
{
	public override CommandSpec Spec => ProjectSpecs.Remove;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var project = RequirePositional(invocation, "agent-logbook project remove <project> [folder]");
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
