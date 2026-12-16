using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Processes;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>Runs a host command with <see cref="IProcessRunner"/>. A command that is not installed gives an <see cref="InstructionException"/>.</summary>
internal static class ProcessRunnerExtensions
{
	public static async Task<ProcessResult> RunHostAsync(this IProcessRunner runner, string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
	{
		try
		{
			return await runner.RunAsync(new ProcessRequest(command, arguments), cancellationToken);
		}
		catch (ProcessStartException exception)
		{
			throw new InstructionException(exception.Message);
		}
	}
}

/// <summary>The agent hosts that <c>plugin install --host</c> supports and the host command lines that install the local plugin.</summary>
internal static class PluginHosts
{
	public const string Copilot = "copilot";
	public const string Claude = "claude";
	public const string Codex = "codex";
	public const string Antigravity = "antigravity";

	public static readonly string[] Names = [Copilot, Claude, Codex, Antigravity];

	public static string Plugin => $"{PluginPackage.PluginName}@{PluginPackage.PluginName}";

	/// <summary>True when the command of the host is a file in a folder of <c>PATH</c>.</summary>
	public static bool IsInstalled(string host)
	{
		var command = Command(host);
		var suffixes = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat", string.Empty } : [string.Empty];
		return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Any(folder => suffixes.Any(suffix => File.Exists(Path.Combine(folder, command + suffix))));
	}

	/// <summary>The program that a host runs. Antigravity has the command <c>agy</c>.</summary>
	public static string Command(string host) => host == Antigravity ? "agy" : host;

	/// <summary>A step that the user does in the host after the command. Codex adds a marketplace from the command line, and the plugin is installed in its app.</summary>
	public static string? NextStep(string host) => host == Codex
		? $"Open the Plugins directory in Codex, choose the {PluginPackage.PluginName} marketplace, and install the {PluginPackage.PluginName} plugin."
		: null;

	/// <summary>Installs the local plugin folder in the host. Returns the commands that ran.</summary>
	public static async Task<IReadOnlyList<string>> InstallAsync(IProcessRunner runner, string host, string pluginFolder, CancellationToken cancellationToken)
	{
		var ran = new List<string>();
		switch (host)
		{
			case Copilot or Claude:
				var list = await RunAsync(runner, host, ["plugin", "marketplace", "list", "--json"], ran, cancellationToken);
				var steps = new List<string[]>
				{
					IsMarketplaceRegistered(list.Output)
						? ["plugin", "marketplace", "update", PluginPackage.PluginName]
						: ["plugin", "marketplace", "add", pluginFolder],
					host == Claude ? ["plugin", "install", Plugin, "--scope", "user"] : ["plugin", "install", Plugin],
				};
				foreach (var step in steps)
				{
					await RunAsync(runner, host, step, ran, cancellationToken);
				}

				break;

			case Codex:
				await RunAsync(runner, host, ["plugin", "marketplace", "add", pluginFolder], ran, cancellationToken);
				break;

			case Antigravity:
				await RunAsync(runner, host, ["plugin", "install", pluginFolder], ran, cancellationToken);
				break;

			default:
				throw new InstructionException($"Unsupported plugin host: {host}.");
		}

		return ran;
	}

	private static async Task<ProcessResult> RunAsync(
		IProcessRunner runner, string host, string[] arguments, List<string> ran, CancellationToken cancellationToken)
	{
		var command = Command(host);
		var text = $"{command} {string.Join(' ', arguments)}";
		var result = await runner.RunHostAsync(command, arguments, cancellationToken);
		if (result.ExitCode != 0)
		{
			var detail = result.Error.Trim();
			throw new InstructionException($"{text} exited with code {result.ExitCode}.{(detail.Length > 0 ? $" {detail}" : string.Empty)}");
		}

		ran.Add(text);
		return result;
	}

	private static bool IsMarketplaceRegistered(string output)
	{
		try
		{
			using var document = JsonDocument.Parse(output);
			return document.RootElement.ValueKind == JsonValueKind.Array
				&& document.RootElement.EnumerateArray().Any(item =>
					item.ValueKind == JsonValueKind.Object
					&& item.TryGetProperty("name", out var name)
					&& name.ValueKind == JsonValueKind.String
					&& name.GetString() == PluginPackage.PluginName);
		}
		catch (JsonException)
		{
			throw new InstructionException("Could not parse the plugin marketplace list output of the host.");
		}
	}
}
