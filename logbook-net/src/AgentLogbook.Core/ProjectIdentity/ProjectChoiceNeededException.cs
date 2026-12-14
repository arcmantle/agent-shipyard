namespace AgentLogbook.Core.ProjectIdentity;

/// <summary>A folder of a session that no project holds. <paramref name="Blocked"/> is true when the folder is on the block list.</summary>
public readonly record struct SessionFolder(string Folder, bool Blocked);

/// <summary>
/// A host session has several folders and none of them is in a project. The message lists all of them, so an agent can ask the user
/// which folder belongs to which project. The server never picks one folder for the user.
/// </summary>
public sealed class ProjectChoiceNeededException(IReadOnlyList<SessionFolder> folders) : ProjectMapException(Describe(folders))
{
	public IReadOnlyList<SessionFolder> Folders { get; } = folders;

	private static string Describe(IReadOnlyList<SessionFolder> folders) =>
		"No folder of this session is in a project. The folders of the session are:\n"
		+ string.Join('\n', folders.Select(entry => $"- {Printable(entry.Folder)}{(entry.Blocked ? " (blocked: it is never a project)" : string.Empty)}"))
		+ "\nAsk the user which of these folders belongs to which project. Do not choose a folder or a project yourself. "
		+ "When the user has answered, run for each folder: alog project add <project> \"<folder>\". "
		+ "Do not use the alog command line to find the project of this task. To use a project for one command only, set --project <project>.";

	/// <summary>A folder name is text of a stranger: control characters and quotes would break the sentence, so they are removed.</summary>
	private static string Printable(string folder) => new(folder.Where(character => !char.IsControl(character) && character != '"').ToArray());
}
