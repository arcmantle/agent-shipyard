using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.ProjectIdentity;

/// <summary>
/// Decides the project of a command. The order is: the <c>--project</c> option, the environment variables <c>AGENT_SHIPYARD_PROJECT_IDENTITY</c>
/// and <c>AGENT_ISSUES_PROJECT_IDENTITY</c>, then the <see cref="ProjectMap"/> of the user. It never guesses: a folder that is
/// in none of these has no project, and the caller must ask the user.
/// </summary>
public static class ProjectIdentityResolver
{
	public static readonly IReadOnlyList<string> EnvironmentVariables =
		["AGENT_SHIPYARD_PROJECT_IDENTITY", "AGENT_ISSUES_PROJECT_IDENTITY"];

	/// <summary>The project of <paramref name="workingDirectory"/>, or null when nothing names one.</summary>
	public static ProjectIdentityResolution? TryResolve(string workingDirectory, Func<string, string?> getEnvironmentVariable, string? projectOption = null)
	{
		if (!string.IsNullOrWhiteSpace(projectOption))
		{
			return ResolveNamed(projectOption.Trim(), ProjectIdentitySource.Option, getEnvironmentVariable);
		}

		foreach (var name in EnvironmentVariables)
		{
			if (!string.IsNullOrWhiteSpace(getEnvironmentVariable(name)))
			{
				return ResolveNamed(getEnvironmentVariable(name)!.Trim(), ProjectIdentitySource.Environment, getEnvironmentVariable);
			}
		}

		var match = OpenMap(getEnvironmentVariable).Find(workingDirectory);
		return match is null
			? null
			: new(match.Value.Project, ProjectIdentitySource.Map, match.Value.Path, match.Value.Alias, match.Value.Login, match.Value.Tenant);
	}

	private static ProjectIdentityResolution ResolveNamed(string name, ProjectIdentitySource source, Func<string, string?> getEnvironmentVariable)
	{
		var match = OpenMap(getEnvironmentVariable).FindByAlias(name);
		return match is null
			? new(name, source)
			: new(match.Value.Project, source, match.Value.Path, match.Value.Alias, match.Value.Login, match.Value.Tenant);
	}

	/// <summary>Like <see cref="TryResolve"/>, but a folder with no project is an error.</summary>
	/// <exception cref="ProjectNotRegisteredException">No option, variable or folder of the map names a project.</exception>
	/// <exception cref="ProjectBlockedException">The folder is on the block list of the map.</exception>
	public static ProjectIdentityResolution Resolve(string workingDirectory, Func<string, string?> getEnvironmentVariable, string? projectOption = null) =>
		TryResolve(workingDirectory, getEnvironmentVariable, projectOption)
			?? throw (OpenMap(getEnvironmentVariable).IsBlocked(workingDirectory)
				? new ProjectBlockedException(
					$"The folder \"{ProjectMap.Normalize(workingDirectory)}\" is blocked: it is never a project. The host did not give a project folder. " +
					"Open the host in the folder of a project. To use a project for one command only, set --project <project>.")
				: new ProjectNotRegisteredException(ProjectMap.Normalize(FindWorkspaceRoot(workingDirectory))));

	public static ProjectMap OpenMap(Func<string, string?> getEnvironmentVariable) =>
		new(ShipyardLogbookFolder.Resolve(getEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

	/// <summary>The first folder from the working directory upward with a workspace or Git marker, else the first with a package file, else the working directory. It places result files only; it does not decide a project.</summary>
	public static string FindWorkspaceRoot(string workingDirectory)
	{
		var start = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory));

		return FindUpward(start, "pnpm-workspace.yaml", ".git")
			?? FindUpward(start, "package.json")
			?? start;
	}

	private static string? FindUpward(string start, params string[] markers)
	{
		for (var folder = start; folder is not null; folder = Path.GetDirectoryName(folder))
		{
			if (markers.Any(marker => File.Exists(Path.Combine(folder, marker)) || Directory.Exists(Path.Combine(folder, marker))))
			{
				return folder;
			}
		}

		return null;
	}
}
