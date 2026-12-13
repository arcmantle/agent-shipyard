namespace AgentLogbook.Core.ProjectIdentity;

/// <summary>No project is known for a folder. The message says what the user does next, so an agent can pass it on.</summary>
public sealed class ProjectNotRegisteredException(string folder) : Exception(
	$"The folder \"{Printable(folder)}\" is not in a project. Ask the user which project this folder belongs to, then run: agent-logbook project add <project> \"{Printable(folder)}\". " +
	"To use a project for one command only, set --project <project>.")
{
	public string Folder { get; } = folder;

	/// <summary>A folder name is text of a stranger: control characters and quotes would break the command line or the sentence, so they are removed.</summary>
	private static string Printable(string folder) => new(folder.Where(character => !char.IsControl(character) && character != '"').ToArray());
}
