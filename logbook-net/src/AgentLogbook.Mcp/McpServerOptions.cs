namespace AgentLogbook.Mcp;

/// <summary>What one MCP server run needs from its host process.</summary>
/// <param name="WorkspaceRoot">The workspace when the MCP client offers no file root.</param>
/// <param name="GetEnvironmentVariable">The environment of the process.</param>
/// <param name="ProjectIdentity">An identity from <c>--project-identity</c>. It replaces the identity of the workspace.</param>
/// <param name="PersistConfirmations">Keep the confirmation tokens in files in the workspace: each call is a process of its own (the <c>tool</c> command), and the inspect call and the write call share them.</param>
/// <param name="ReadHostFolder">Read the session folder that a host names in its environment (<c>CLAUDE_PROJECT_DIR</c>). The <c>tool</c> command turns it off: a person runs it, and the working folder decides.</param>
/// <param name="ToolVersion">The version that the server reports in its server info.</param>
/// <param name="CodeMode">Expose only the Code Mode tool surface instead of the individual tracker tools.</param>
/// <param name="IncludeCodeModeTools">Expose the Code Mode tools alongside the classic tools (used by <c>alog tool</c> for data-command parity).</param>
public sealed record AgentLogbookMcpOptions(
	string WorkspaceRoot,
	Func<string, string?> GetEnvironmentVariable,
	string ToolVersion,
	string? ProjectIdentity = null,
	bool PersistConfirmations = false,
	bool ReadHostFolder = true,
	bool CodeMode = true,
	bool IncludeCodeModeTools = false);
