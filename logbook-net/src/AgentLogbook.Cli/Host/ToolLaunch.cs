using System.Reflection;
using AgentLogbook.Client;

namespace AgentLogbook.Cli.Host;

/// <summary>
/// How this process starts a server in the background. A program that runs the servers itself starts itself again. The native client has no servers:
/// it starts the host program, which ships next to it, through <c>dotnet</c>. A caller adds its own words.
/// </summary>
internal static class ToolLaunch
{
	/// <summary>The path of the host program below the folder of the native client.</summary>
	public static readonly string HostProgram = Path.Combine("host", "AgentLogbook.LocalHost.dll");

	public static LocalApiLaunch Current()
	{
		var processPath = Environment.ProcessPath;
		var runsServers = StartCommand.StartHost is not null;
		if (!runsServers)
		{
			// The native client: the host program starts through the .NET host.
			var hostProgram = Path.Combine(AppContext.BaseDirectory, HostProgram);
			if (!File.Exists(hostProgram))
			{
				throw new LocalApiUnavailableException($"The host program {HostProgram} is missing below the folder of {processPath ?? "this program"}. Reinstall the tool.");
			}

			return new LocalApiLaunch(DotnetPath(processPath), [hostProgram]);
		}

		if (processPath is not null && Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
		{
			// Started through the .NET host (dotnet AgentLogbook.LocalHost.dll): start the same program the same way.
			var entry = Assembly.GetEntryAssembly()?.GetName().Name ?? throw new LocalApiUnavailableException("This program has no entry assembly.");
			return new LocalApiLaunch(processPath, [Path.Combine(AppContext.BaseDirectory, entry + ".dll")]);
		}

		// The installed command, or a test program that has the command name.
		return new LocalApiLaunch(processPath ?? throw new LocalApiUnavailableException("This program has no process path."), []);
	}

	private static string DotnetPath(string? processPath)
	{
		if (processPath is not null && Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
		{
			return processPath;
		}

		if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } fromHost)
		{
			return fromHost;
		}

		// A native program does not need the runtime, but the host program does. DOTNET_ROOT names the folder of the runtime when it is not on the PATH.
		var fileName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
		return Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root && File.Exists(Path.Combine(root, fileName))
			? Path.Combine(root, fileName)
			: "dotnet";
	}
}
