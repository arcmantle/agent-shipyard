using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>The output of one host command.</summary>
internal sealed record HostCommandResult(int ExitCode, string Output, string Error);

/// <summary>Runs the command line of an agent host, such as <c>copilot</c> or <c>claude</c>. Tests replace it, so no test starts a real host.</summary>
internal interface IPluginHostRunner
{
	Task<HostCommandResult> RunAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Starts the host command as a process. A command that is not installed gives an <see cref="InstructionException"/>.</summary>
internal sealed class ProcessPluginHostRunner : IPluginHostRunner
{
	public async Task<HostCommandResult> RunAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
	{
		var info = new ProcessStartInfo(command)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		foreach (var argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}

		try
		{
			using var process = Process.Start(info) ?? throw new InstructionException($"Could not run {command}.");
			var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var error = process.StandardError.ReadToEndAsync(cancellationToken);
			await process.WaitForExitAsync(cancellationToken);
			return new HostCommandResult(process.ExitCode, await output, await error);
		}
		catch (System.ComponentModel.Win32Exception exception)
		{
			throw new InstructionException($"Could not run {command}: {exception.Message}");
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
	public static async Task<IReadOnlyList<string>> InstallAsync(IPluginHostRunner runner, string host, string pluginFolder, CancellationToken cancellationToken)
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

	private static async Task<HostCommandResult> RunAsync(
		IPluginHostRunner runner, string host, string[] arguments, List<string> ran, CancellationToken cancellationToken)
	{
		var command = Command(host);
		var text = $"{command} {string.Join(' ', arguments)}";
		var result = await runner.RunAsync(command, arguments, cancellationToken);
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
