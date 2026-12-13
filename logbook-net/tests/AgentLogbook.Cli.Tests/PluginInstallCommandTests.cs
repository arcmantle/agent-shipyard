using System.Text.Json;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Tests;

/// <summary><c>plugin install</c> writes only below a temporary Shipyard data folder. No test touches the real data folder or a host configuration.</summary>
public class PluginInstallCommandTests
{
	private static (int Exit, string Out, string Err) Run(string home, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, getEnvironmentVariable: name => name == ShipyardLogbookFolder.HomeVariable ? home : null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static string NewHome() => Directory.CreateTempSubdirectory("agent-logbook-plugin-cli-").FullName;

	[Test]
	public async Task Install_writes_the_plugin_folder_in_the_shipyard_logbook_folder_and_a_second_run_changes_nothing()
	{
		var home = NewHome();
		try
		{
			var folder = Path.Combine(home, "logbook", "plugin");

			var first = Run(home, "plugin", "install", "--json");
			var second = Run(home, "plugin", "install", "--json");

			var firstJson = JsonElement.Parse(first.Out);
			var secondJson = JsonElement.Parse(second.Out);
			await Assert.That(first.Exit).IsEqualTo(0);
			await Assert.That(first.Err).IsEmpty();
			await Assert.That(firstJson.GetProperty("command").GetString()).IsEqualTo("plugin-install");
			await Assert.That(firstJson.GetProperty("folder").GetString()).IsEqualTo(folder);
			await Assert.That(firstJson.GetProperty("version").GetString()).IsEqualTo(CliApp.Version);
			await Assert.That(firstJson.GetProperty("changed").GetBoolean()).IsTrue();
			await Assert.That(second.Exit).IsEqualTo(0);
			await Assert.That(secondJson.GetProperty("changed").GetBoolean()).IsFalse();
			await Assert.That(secondJson.GetProperty("written").GetInt32()).IsEqualTo(0);

			var manifest = JsonElement.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json")));
			await Assert.That(manifest.GetProperty("version").GetString()).IsEqualTo(CliApp.Version);
			var server = JsonElement.Parse(File.ReadAllText(Path.Combine(folder, ".mcp.json"))).GetProperty("mcpServers").GetProperty(PluginPackage.McpServerName);
			await Assert.That(server.GetProperty("command").GetString()).IsEqualTo("alog");
			await Assert.That(server.GetProperty("args")[0].GetString()).IsEqualTo("--mcp");
			await Assert.That(File.Exists(Path.Combine(folder, "skills", "tdd", "SKILL.md"))).IsTrue();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Install_prints_a_human_line_for_a_new_and_for_an_unchanged_folder()
	{
		var home = NewHome();
		try
		{
			var first = Run(home, "plugin", "install");
			var second = Run(home, "plugin", "install");

			await Assert.That(first.Out).StartsWith($"Installed the Agent Logbook plugin {CliApp.Version} in ");
			await Assert.That(second.Out).Contains("is up to date.");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Install_fails_and_deletes_nothing_when_the_plugin_folder_holds_foreign_files()
	{
		var home = NewHome();
		try
		{
			var folder = Path.Combine(home, "logbook", "plugin");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "notes.txt"), "keep me");

			var (exit, output, error) = Run(home, "plugin", "install");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(output).IsEmpty();
			await Assert.That(error).Contains("plugin install:");
			await Assert.That(File.ReadAllText(Path.Combine(folder, "notes.txt"))).IsEqualTo("keep me");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}
}
