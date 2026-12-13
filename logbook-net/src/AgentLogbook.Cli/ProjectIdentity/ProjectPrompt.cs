using AgentLogbook.Cli.Commands;
using AgentLogbook.Core.ProjectIdentity;

namespace AgentLogbook.Cli.ProjectIdentity;

/// <summary>Asks the user which project a folder belongs to. It asks only in a terminal. The caller makes the project on the server and saves the answer in the project map.</summary>
internal static class ProjectPrompt
{
	/// <summary>The project that the user names and the folder to add, or null when there is no terminal or the user gives no name. The prompt goes to standard error, so JSON output stays clean.</summary>
	public static (string Project, string Folder)? Ask(CliRuntime runtime)
	{
		if (Console.IsInputRedirected || Console.IsOutputRedirected)
		{
			return null;
		}

		var folder = ProjectIdentityResolver.FindWorkspaceRoot(runtime.WorkingDirectory);
		var known = ProjectIdentityResolver.OpenMap(runtime.GetEnvironmentVariable).Load().Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();

		runtime.Stderr.WriteLine($"The folder {folder} is not in a project yet.");
		if (known.Count > 0)
		{
			runtime.Stderr.WriteLine($"Known projects: {string.Join(", ", known)}");
		}

		runtime.Stderr.Write("Which project is this folder in? Type a name, or press Enter to stop: ");
		runtime.Stderr.Flush();
		var answer = (Console.In.ReadLine() ?? string.Empty).Trim();
		if (answer.Length == 0)
		{
			return null;
		}

		return (answer, folder);
	}
}
