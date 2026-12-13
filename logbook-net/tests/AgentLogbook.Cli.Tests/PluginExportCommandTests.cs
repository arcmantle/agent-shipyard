using System.Text.Json;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Tests;

/// <summary><c>plugin export</c> writes only below a temporary repository folder.</summary>
public class PluginExportCommandTests
{
	private static (int Exit, string Out, string Err) Run(string workingDirectory, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workingDirectory, _ => null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static string NewRepository()
	{
		var root = Directory.CreateTempSubdirectory("agent-logbook-plugin-export-").FullName;
		Directory.CreateDirectory(Path.Combine(root, ".git"));
		return root;
	}

	[Test]
	public async Task Export_writes_the_release_version_into_the_repository_and_check_accepts_it()
	{
		var root = NewRepository();
		try
		{
			var first = Run(root, "plugin", "export", "--json");
			var second = Run(root, "plugin", "export", "--json");
			var check = Run(root, "plugin", "export", "--check", "--json");

			await Assert.That(first.Exit).IsEqualTo(0).Because(first.Err);
			var firstJson = JsonElement.Parse(first.Out);
			await Assert.That(firstJson.GetProperty("command").GetString()).IsEqualTo("plugin-export");
			await Assert.That(firstJson.GetProperty("version").GetString()).IsEqualTo(CliApp.ReleaseVersion);
			await Assert.That(firstJson.GetProperty("changed").GetBoolean()).IsTrue();
			await Assert.That(JsonElement.Parse(second.Out).GetProperty("changed").GetBoolean()).IsFalse();
			await Assert.That(check.Exit).IsEqualTo(0).Because(check.Err);
			await Assert.That(File.Exists(Path.Combine(root, "plugins", "agent-logbook", "plugin.json"))).IsTrue();
			await Assert.That(File.Exists(Path.Combine(root, ".agents", "plugins", "marketplace.json"))).IsTrue();
			await Assert.That(File.Exists(Path.Combine(root, ".claude-plugin", "marketplace.json"))).IsTrue();
			await Assert.That(File.Exists(Path.Combine(root, ".github", "plugin", "marketplace.json"))).IsTrue();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Check_fails_with_exit_1_and_changes_nothing_when_a_committed_file_differs()
	{
		var root = NewRepository();
		try
		{
			Run(root, "plugin", "export");
			var manifest = Path.Combine(root, "plugins", "agent-logbook", "plugin.json");
			File.WriteAllText(manifest, "{}\n");

			var (exit, output, error) = Run(root, "plugin", "export", "--check");

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(output).IsEmpty();
			await Assert.That(error).Contains("plugins/agent-logbook/plugin.json").And.Contains("plugin export");
			await Assert.That(File.ReadAllText(manifest)).IsEqualTo("{}\n");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Export_finds_the_repository_above_the_working_folder_and_fails_outside_a_repository()
	{
		var root = NewRepository();
		var outside = Directory.CreateTempSubdirectory("agent-logbook-plugin-nogit-").FullName;
		try
		{
			var inner = Path.Combine(root, "src", "deep");
			Directory.CreateDirectory(inner);

			var found = Run(inner, "plugin", "export");
			var missing = Run(outside, "plugin", "export");

			await Assert.That(found.Exit).IsEqualTo(0).Because(found.Err);
			await Assert.That(File.Exists(Path.Combine(root, "plugins", "agent-logbook", "plugin.json"))).IsTrue();
			await Assert.That(missing.Exit).IsEqualTo(1);
			await Assert.That(missing.Err).Contains("--repo");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
			Directory.Delete(outside, recursive: true);
		}
	}

	[Test]
	public async Task Help_names_the_options()
	{
		var (exit, output, _) = Run(Directory.GetCurrentDirectory(), "plugin", "export", "--help");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).Contains("--repo").And.Contains("--check");
	}
}
