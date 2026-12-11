using System.Diagnostics;

namespace AgentLogbook.Cli.Tests;

/// <summary>
/// The <c>agent-logbook</c> program of the process tests (the project <c>AgentLogbook.Cli.FakeHost</c>): every command is the real command,
/// and the <c>serve</c> command, which a command also starts in the background, runs the Local API host on fixed answers and no database.
/// </summary>
internal static class FakeTool
{
	internal static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "agent-logbook");

	/// <summary>The start info of the tool with its arguments. The caller sets the redirects and the environment.</summary>
	internal static ProcessStartInfo StartInfo(params string[] arguments)
	{
		var info = new ProcessStartInfo(Path) { UseShellExecute = false };
		foreach (var argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}

		return info;
	}
}
