using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Plugin;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests;

/// <summary>
/// The host options of <c>plugin install</c>. A fake runner replaces the host command line and every file is in a temporary folder:
/// no test starts <c>copilot</c> or <c>claude</c> or touches the real VS Code settings.
/// </summary>
public partial class PluginHostOptionTests
{
	private sealed class FakeHostRunner(string marketplaceList = "[]", int failOnCall = -1) : IPluginHostRunner
	{
		public List<string> Calls { get; } = [];

		public Task<HostCommandResult> RunAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
		{
			Calls.Add($"{command} {string.Join(' ', arguments)}");
			if (Calls.Count - 1 == failOnCall)
			{
				return Task.FromResult(new HostCommandResult(2, string.Empty, "host failed"));
			}

			return Task.FromResult(new HostCommandResult(0, arguments is ["plugin", "marketplace", "list", ..] ? marketplaceList : string.Empty, string.Empty));
		}
	}

	private static (int Exit, string Out, string Err) Run(IPluginHostRunner runner, string home, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var catalog = new CommandCatalog([new PluginInstallCommand(runner)]);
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
			await Assert.That(json.GetProperty("host").GetString()).IsEqualTo("copilot");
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
	public async Task An_unsupported_host_fails_before_any_file_or_host_command()
	{
		var home = NewHome();
		try
		{
			var runner = new FakeHostRunner();

			var (exit, _, error) = Run(runner, home, "plugin", "install", "--host", "cursor");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(error).Contains("Unsupported plugin host: cursor. Use copilot or claude.");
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
	public async Task Vscode_settings_receive_chat_plugin_locations_and_keep_other_settings()
	{
		var home = NewHome();
		try
		{
			var settings = Path.Combine(home, "Code", "User", "settings.json");
			Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
			File.WriteAllText(settings, """{ "editor.fontSize": 14, "chat.pluginLocations": { "/other": true, }, }""");
			var folder = Path.Combine(home, "logbook", "plugin");

			var first = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode-settings", settings, "--json");
			var second = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode-settings", settings, "--json");

			var written = JsonElement.Parse(File.ReadAllText(settings));
			await Assert.That(first.Exit).IsEqualTo(0);
			await Assert.That(JsonElement.Parse(first.Out).GetProperty("vscodeChanged").GetBoolean()).IsTrue();
			await Assert.That(JsonElement.Parse(second.Out).GetProperty("vscodeChanged").GetBoolean()).IsFalse();
			await Assert.That(written.GetProperty("editor.fontSize").GetInt32()).IsEqualTo(14);
			await Assert.That(written.GetProperty("chat.pluginLocations").GetProperty("/other").GetBoolean()).IsTrue();
			await Assert.That(written.GetProperty("chat.pluginLocations").GetProperty(folder).GetBoolean()).IsTrue();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_missing_vscode_settings_file_is_created()
	{
		var home = NewHome();
		try
		{
			var settings = Path.Combine(home, "new", "settings.json");

			var (exit, _, _) = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode-settings", settings);

			var written = JsonElement.Parse(File.ReadAllText(settings));
			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(written.GetProperty("chat.pluginLocations").EnumerateObject().Count()).IsEqualTo(1);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_vscode_settings_file_with_comments_is_not_rewritten()
	{
		var home = NewHome();
		try
		{
			var settings = Path.Combine(home, "settings.json");
			const string content = "{\n\t// my font\n\t\"editor.fontSize\": 14\n}\n";
			File.WriteAllText(settings, content);

			var (exit, _, error) = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode-settings", settings);

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(error).Contains("has comments");
			await Assert.That(File.ReadAllText(settings)).IsEqualTo(content);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}
}
