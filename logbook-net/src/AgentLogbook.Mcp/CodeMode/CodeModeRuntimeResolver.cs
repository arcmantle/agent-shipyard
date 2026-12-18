namespace AgentLogbook.Mcp.CodeMode;

/// <summary>The external JavaScript runtime used to execute Code Mode scripts.</summary>
public enum CodeModeRuntimeKind
{
	Bun,
	Node,
}

/// <summary>A resolved JavaScript runtime executable on <c>PATH</c>.</summary>
public sealed record CodeModeRuntime(CodeModeRuntimeKind Kind, string ExecutablePath);

/// <summary>Thrown when neither <c>bun</c> nor <c>node</c> can be found on <c>PATH</c>.</summary>
public sealed class CodeModeRuntimeNotFoundException : InvalidOperationException
{
	public const string DefaultMessage =
		"No JavaScript runtime was found on PATH. Install Bun (preferred) or Node.js and add 'bun' or 'node' to PATH to use Code Mode.";

	public CodeModeRuntimeNotFoundException()
		: base(DefaultMessage)
	{
	}
}

/// <summary>Resolves the external JavaScript runtime for Code Mode: <c>bun</c> first, then <c>node</c>.</summary>
public static class CodeModeRuntimeResolver
{
	private static readonly string[] UnixBunCandidates = ["bun"];
	private static readonly string[] UnixNodeCandidates = ["node"];
	private static readonly string[] WindowsBunCandidates = ["bun.exe", "bun.cmd", "bun.bat"];
	private static readonly string[] WindowsNodeCandidates = ["node.exe", "node.cmd", "node.bat"];

	/// <summary>Resolves <c>bun</c> or <c>node</c> from <c>PATH</c>, or throws <see cref="CodeModeRuntimeNotFoundException"/>.</summary>
	public static CodeModeRuntime Resolve(Func<string, string?>? getEnvironmentVariable = null)
	{
		if (TryResolve(getEnvironmentVariable, out var runtime))
		{
			return runtime;
		}

		throw new CodeModeRuntimeNotFoundException();
	}

	/// <summary>Attempts to resolve <c>bun</c> first, then <c>node</c>, from <c>PATH</c>.</summary>
	public static bool TryResolve(Func<string, string?>? getEnvironmentVariable, out CodeModeRuntime runtime)
	{
		var readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
		var pathValue = readEnv("PATH") ?? readEnv("Path");
		var isWindows = OperatingSystem.IsWindows();
		return TryResolveFromPath(pathValue, isWindows, Path.PathSeparator, File.Exists, out runtime);
	}

	internal static bool TryResolveFromPath(
		string? pathValue,
		bool isWindows,
		char pathSeparator,
		Func<string, bool> fileExists,
		out CodeModeRuntime runtime)
	{
		if (string.IsNullOrWhiteSpace(pathValue))
		{
			runtime = null!;
			return false;
		}

		var directories = ParsePathDirectories(pathValue, pathSeparator);
		var bunCandidates = isWindows ? WindowsBunCandidates : UnixBunCandidates;
		if (TryFindInDirectories(directories, bunCandidates, fileExists, out var bunPath))
		{
			runtime = new CodeModeRuntime(CodeModeRuntimeKind.Bun, bunPath);
			return true;
		}

		var nodeCandidates = isWindows ? WindowsNodeCandidates : UnixNodeCandidates;
		if (TryFindInDirectories(directories, nodeCandidates, fileExists, out var nodePath))
		{
			runtime = new CodeModeRuntime(CodeModeRuntimeKind.Node, nodePath);
			return true;
		}

		runtime = null!;
		return false;
	}

	internal static bool IsWindowsBatchFile(string executablePath) =>
		executablePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
		|| executablePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

	private static List<string> ParsePathDirectories(string pathValue, char pathSeparator)
	{
		var directories = new List<string>();
		foreach (var segment in pathValue.Split(pathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var trimmed = segment.Trim().Trim('"').Trim();
			if (trimmed.Length > 0)
			{
				directories.Add(trimmed);
			}
		}

		return directories;
	}

	private static bool TryFindInDirectories(
		List<string> directories,
		string[] candidateNames,
		Func<string, bool> fileExists,
		out string resolvedPath)
	{
		foreach (var directory in directories)
		{
			foreach (var candidate in candidateNames)
			{
				var fullPath = Path.Combine(directory, candidate);
				if (fileExists(fullPath))
				{
					resolvedPath = fullPath;
					return true;
				}
			}
		}

		resolvedPath = string.Empty;
		return false;
	}
}
