namespace AgentLogbook.Mcp;

/// <summary>The arguments after the first-argument <c>--mcp</c>.</summary>
public static class McpLaunch
{
	public const string Flag = "--mcp";

	public const string ProjectIdentityFlag = "--project-identity";
	public const string ProjectFlag = "--project";
	public const string CodeModeFlag = "--code-mode";
	public const string NoCodeModeFlag = "--no-code-mode";

	public const string Usage = $"Usage: {Flag} [{ProjectFlag} <project>] [{CodeModeFlag}|{NoCodeModeFlag}]";

	/// <summary>Parses the arguments that follow <c>--mcp</c>. Returns false with the usage text when they are not valid.</summary>
	public static bool TryParse(IReadOnlyList<string> arguments, out string? projectIdentity, out bool codeMode, out string? error)
	{
		projectIdentity = null;
		codeMode = true;
		error = null;
		bool? codeModeChoice = null;

		for (var index = 0; index < arguments.Count; index++)
		{
			switch (arguments[index])
			{
				case CodeModeFlag when codeModeChoice is null:
					codeModeChoice = true;
					codeMode = true;
					break;

				case NoCodeModeFlag when codeModeChoice is null:
					codeModeChoice = false;
					codeMode = false;
					break;

				case ProjectIdentityFlag or ProjectFlag when projectIdentity is null && index + 1 < arguments.Count && arguments[index + 1].Length > 0:
					projectIdentity = arguments[++index];
					break;

				default:
					projectIdentity = null;
					codeMode = false;
					error = Usage;
					return false;
			}
		}

		return true;
	}
}
