namespace AgentLogbook.Client;

/// <summary>
/// The command that runs the Local API host in the foreground: the file to start and all its arguments, including <c>start --foreground</c>.
/// The owner of the entry point builds it, because only the entry point knows how the tool was started.
/// </summary>
public sealed record LocalApiLaunch(string FileName, IReadOnlyList<string> Arguments);
