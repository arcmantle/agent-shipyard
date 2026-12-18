using AgentLogbook.Core.Processes;
using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Plugin;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests;

/// <summary>
/// The host options of <c>plugin install</c>. A fake runner replaces the host command line and every file is in a temporary folder:
/// no test starts <c>copilot</c>, <c>claude</c>, <c>codex</c> or <c>agy</c>.
/// </summary>
public class PluginHostOptionTests
{
	private sealed class FakeHostRunner(string marketplaceList = "[]", int failOnCall = -1) : IProcessRunner
	{
		public List<string> Calls { get; } = [];

		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			var command = request.Command;
			var arguments = request.Arguments;
			Calls.Add($"{command} {string.Join(' ', arguments)}");
			if (Calls.Count - 1 == failOnCall)
			{
				return Task.FromResult(new ProcessResult(2, string.Empty, "host failed"));
			}

			return Task.FromResult(new ProcessResult(0, arguments is ["plugin", "marketplace", "list", ..] ? marketplaceList : string.Empty, string.Empty));
		}
	}

	/// <summary>Chooses the hosts that a test names, and records the hosts that it was offered. No test waits for a key.</summary>
	private sealed class FakeSelector(params string[] chosen) : IPluginHostSelector
	{
		public int Asked { get; private set; }

		public IReadOnlyList<string> Select(CliInvocation invocation, IReadOnlyList<string> installedHosts)
		{
			Asked++;
			return chosen;
		}
	}

	private static (int Exit, string Out, string Err) Run(IProcessRunner runner, string home, params string[] args) =>
		Run(runner, new FakeSelector(), home, args);

	private static (int Exit, string Out, string Err) Run(IProcessRunner runner, IPluginHostSelector selector, string home, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var catalog = new CommandCatalog([new PluginInstallCommand(runner, selector)]);
		var exit = CliApp.Run(catalog, args, stdout, stderr, home, name => name == ShipyardLogbookFolder.HomeVariable ? home : null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static string NewHome() => Directory.CreateTempSubdirectory("agent-logbook-plugin-host-").FullName;

	[Test]
	public async Task Host_copilot_adds_the_local_marketplace_and_installs_the_plugin()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();
			var folder = Path.Combine(home, "logbook", "plugin");

			var (exit, output, error) = Run(runner, home, "plugin", "install", "--host", "copilot", "--json");

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(error).IsEmpty();
			await Assert.That(runner.Calls).IsEquivalentTo([
				"copilot plugin marketplace list --json",
				$"copilot plugin marketplace add {folder}",
				"copilot plugin install agent-logbook@agent-logbook",
			]);
			var json = JsonElement.Parse(output);
			await Assert.That(json.GetProperty("hosts").EnumerateArray().Select(item => item.GetString()!)).IsEquivalentTo(["copilot"]);
			await Assert.That(json.GetProperty("hostCommands").GetArrayLength()).IsEqualTo(3);
			await Assert.That(File.Exists(Path.Combine(folder, "plugin.json"))).IsTrue();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Host_claude_installs_in_the_user_scope_and_updates_a_marketplace_that_the_host_knows()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner("""[{"name":"agent-logbook"}]""");

			var (exit, output, _) = Run(runner, home, "plugin", "install", "--host", "claude");

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(runner.Calls).IsEquivalentTo([
				"claude plugin marketplace list --json",
				"claude plugin marketplace update agent-logbook",
				"claude plugin install agent-logbook@agent-logbook --scope user",
			]);
			await Assert.That(output).Contains("Installed the plugin in claude.");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Host_codex_adds_the_marketplace_and_tells_the_user_to_install_the_plugin_in_codex()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();
			var folder = Path.Combine(home, "logbook", "plugin");

			var (exit, output, _) = Run(runner, home, "plugin", "install", "--host", "codex", "--json");

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(runner.Calls).IsEquivalentTo([$"codex plugin marketplace add {folder}"]);
			var json = JsonElement.Parse(output);
			await Assert.That(json.GetProperty("hosts").EnumerateArray().Select(item => item.GetString()!)).IsEquivalentTo(["codex"]);
			await Assert.That(json.GetProperty("nextSteps")[0].GetString()).Contains("Plugins directory");
			await Assert.That(File.Exists(Path.Combine(folder, ".agents", "plugins", "marketplace.json"))).IsTrue();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Host_antigravity_installs_the_plugin_folder_with_the_agy_command()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();
			var folder = Path.Combine(home, "logbook", "plugin");

			var (exit, output, _) = Run(runner, home, "plugin", "install", "--host", "antigravity");

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(runner.Calls).IsEquivalentTo([$"agy plugin install {folder}"]);
			await Assert.That(output).Contains("Installed the plugin in antigravity.");
			await Assert.That(File.Exists(Path.Combine(folder, ".antigravity-plugin", "plugin.json"))).IsTrue();
			await Assert.That(File.Exists(Path.Combine(folder, "mcp_config.json"))).IsTrue();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task The_removed_vscode_options_are_refused()
	{
		var home = NewHome();
		try
		{
			var (exit, _, error) = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(error).Contains("--vscode");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task An_unsupported_host_fails_before_any_file_or_host_command()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();

			var (exit, _, error) = Run(runner, home, "plugin", "install", "--host", "cursor");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(error).Contains("Unsupported plugin host: cursor.");
			await Assert.That(runner.Calls).IsEmpty();
			await Assert.That(Directory.Exists(Path.Combine(home, "logbook"))).IsFalse();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_failing_host_command_fails_the_install_and_stops_the_next_command()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner(failOnCall: 1);

			var (exit, output, error) = Run(runner, home, "plugin", "install", "--host", "copilot");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(output).IsEmpty();
			await Assert.That(error).Contains("exited with code 2. host failed");
			await Assert.That(runner.Calls.Count).IsEqualTo(2);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Without_host_the_hosts_that_the_selector_returns_get_the_plugin()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();
			var selector = new FakeSelector("claude", "codex", "antigravity");
			var folder = Path.Combine(home, "logbook", "plugin");

			var (exit, output, error) = Run(runner, selector, home, "plugin", "install", "--json");

			await Assert.That(exit).IsEqualTo(0).Because(error);
			await Assert.That(selector.Asked).IsEqualTo(1);
			await Assert.That(runner.Calls).IsEquivalentTo([
				"claude plugin marketplace list --json",
				$"claude plugin marketplace add {folder}",
				"claude plugin install agent-logbook@agent-logbook --scope user",
				$"codex plugin marketplace add {folder}",
				$"agy plugin install {folder}",
			]);
			var json = JsonElement.Parse(output);
			await Assert.That(json.GetProperty("hosts").EnumerateArray().Select(item => item.GetString()!)).IsEquivalentTo(["claude", "codex", "antigravity"]);
			await Assert.That(json.GetProperty("nextSteps").GetArrayLength()).IsEqualTo(1);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Without_host_and_with_an_empty_selection_only_the_folder_is_written()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();

			var (exit, output, _) = Run(runner, new FakeSelector(), home, "plugin", "install");

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(runner.Calls).IsEmpty();
			await Assert.That(output).DoesNotContain("Installed the plugin in");
			await Assert.That(File.Exists(Path.Combine(home, "logbook", "plugin", "plugin.json"))).IsTrue();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task An_explicit_host_does_not_ask_the_selector()
	{
		var home = NewHome();
		try
		{
			var selector = new FakeSelector("claude");

			var (exit, _, _) = Run(new FakeHostRunner(), selector, home, "plugin", "install", "--host", "antigravity");

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(selector.Asked).IsEqualTo(0);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_failing_host_does_not_stop_the_other_selected_hosts_but_fails_the_command()
	{
		var home = NewHome();
		try
		{
			// The first call is the marketplace list of copilot.
			var runner = new FakeHostRunner(failOnCall: 0);
			var folder = Path.Combine(home, "logbook", "plugin");

			var (exit, _, error) = Run(runner, new FakeSelector("copilot", "antigravity"), home, "plugin", "install");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(error).Contains("copilot:").And.Contains("Installed in: antigravity.");
			await Assert.That(runner.Calls).Contains($"agy plugin install {folder}");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	[Arguments("copilot", "copilot.exe")]
	[Arguments("claude", "claude.cmd")]
	[Arguments("codex", "codex.bat")]
	[Arguments("antigravity", "agy.cmd")]
	public async Task Windows_path_resolution_agrees_between_IsInstalled_and_ProcessRunner_for_exe_cmd_and_bat(string host, string fileName)
	{
		var root = Directory.CreateTempSubdirectory("agent-logbook-win-path-").FullName;
		var bin = Path.Combine(root, "Host Tools");
		Directory.CreateDirectory(bin);
		try
		{
			var expected = Path.Combine(bin, fileName);
			await File.WriteAllTextAsync(expected, string.Empty);
			// Also place an extensionless POSIX shim alongside .cmd/.bat to verify Windows prefers executable extensions.
			var bare = Path.Combine(bin, PluginHosts.Command(host));
			if (!string.Equals(bare, expected, StringComparison.OrdinalIgnoreCase))
			{
				await File.WriteAllTextAsync(bare, "#!/bin/sh\n");
			}

			var quotedPath = $" \"{bin}\" ;\"\"";

			await Assert.That(PluginHosts.IsInstalled(host, quotedPath, isWindows: true)).IsTrue();
			await Assert.That(ProcessRunner.ResolveCommand(PluginHosts.Command(host), quotedPath, isWindows: true)).IsEqualTo(expected);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Windows_path_resolution_ignores_extensionless_shims_in_earlier_path_folders()
	{
		var root = Directory.CreateTempSubdirectory("agent-logbook-win-shim-").FullName;
		var posixBin = Path.Combine(root, "POSIX Bin");
		var winBin = Path.Combine(root, "Windows Bin");
		Directory.CreateDirectory(posixBin);
		Directory.CreateDirectory(winBin);
		try
		{
			await File.WriteAllTextAsync(Path.Combine(posixBin, "claude"), "#!/bin/sh\n");
			var cmdFile = Path.Combine(winBin, "claude.cmd");
			await File.WriteAllTextAsync(cmdFile, "@echo off\r\n");

			await Assert.That(PluginHosts.IsInstalled("claude", $"\"{posixBin}\"", isWindows: true)).IsFalse();
			await Assert.That(ProcessRunner.FindOnPath("claude", $"\"{posixBin}\"", isWindows: true)).IsNull();

			var combinedPath = $"\"{posixBin}\";\"{winBin}\"";
			await Assert.That(PluginHosts.IsInstalled("claude", combinedPath, isWindows: true)).IsTrue();
			await Assert.That(ProcessRunner.ResolveCommand("claude", combinedPath, isWindows: true)).IsEqualTo(cmdFile);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Path_resolution_handles_missing_commands_explicit_paths_and_non_windows_platforms()
	{
		var bin = Directory.CreateTempSubdirectory("agent-logbook-posix-path-").FullName;
		try
		{
			await File.WriteAllTextAsync(Path.Combine(bin, "copilot.cmd"), string.Empty);

			await Assert.That(PluginHosts.IsInstalled("copilot", string.Empty, isWindows: true)).IsFalse();
			await Assert.That(ProcessRunner.ResolveCommand("copilot", string.Empty, isWindows: true)).IsEqualTo("copilot");
			await Assert.That(ProcessRunner.ResolveCommand(@"C:\tools\copilot", $"\"{bin}\"", isWindows: true)).IsEqualTo(@"C:\tools\copilot");

			// On non-Windows, a .cmd file does not satisfy bare "copilot" and ResolveCommand keeps the bare command.
			await Assert.That(PluginHosts.IsInstalled("copilot", bin, isWindows: false)).IsFalse();
			await Assert.That(ProcessRunner.ResolveCommand("copilot", bin, isWindows: false)).IsEqualTo("copilot");
		}
		finally
		{
			Directory.Delete(bin, recursive: true);
		}
	}
}
