using System.Text.Json;

namespace AgentLogbook.Instructions.Tests;

public class PluginRepositoryTests
{
	private const string Version = "1.2.3";

	private static string Read(PluginPackage package, string path) => package.Files.Single(file => file.Path == path).Content;

	private static JsonElement ReadJson(PluginPackage package, string path) => JsonElement.Parse(Read(package, path));

	[Test]
	public async Task The_antigravity_manifest_uses_only_the_keys_that_its_schema_allows()
	{
		var package = PluginPackage.Create(Version);
		var manifest = ReadJson(package, ".antigravity-plugin/plugin.json");

		var keys = manifest.EnumerateObject().Select(property => property.Name).ToArray();
		await Assert.That(keys).IsEquivalentTo(["$schema", "name", "displayName", "version", "description", "license", "keywords"]);
		await Assert.That(manifest.GetProperty("$schema").GetString()).IsEqualTo(PluginPackage.AntigravitySchema);
		await Assert.That(manifest.GetProperty("name").GetString()).IsEqualTo("agent-logbook");
		await Assert.That(manifest.GetProperty("version").GetString()).IsEqualTo(Version);
	}

	[Test]
	public async Task The_antigravity_mcp_file_starts_the_installed_command_without_a_type()
	{
		var package = PluginPackage.Create(Version);

		var server = ReadJson(package, "mcp_config.json").GetProperty("mcpServers").EnumerateObject().Single();
		await Assert.That(server.Name).IsEqualTo(PluginPackage.AntigravityMcpServerName);
		// Antigravity rejects every tool when the plugin, the server and the longest tool name make a name outside this pattern.
		var longestTool = "plan_entry_entity_unlink";
		await Assert.That($"mcp_{PluginPackage.PluginName}_{server.Name}_{longestTool}").Matches("^[a-zA-Z0-9_-]{1,64}$");
		await Assert.That(server.Value.GetProperty("command").GetString()).IsEqualTo("alog");
		await Assert.That(server.Value.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!).ToArray()).IsEquivalentTo(["--mcp"]);
		await Assert.That(server.Value.TryGetProperty("type", out _)).IsFalse();
		await Assert.That(ReadJson(package, "mcp_config.json").TryGetProperty("$schema", out _)).IsFalse();
	}

	[Test]
	public async Task The_codex_marketplace_lists_the_plugin_with_a_policy_and_a_category()
	{
		var package = PluginPackage.Create(Version);

		var marketplace = ReadJson(package, ".agents/plugins/marketplace.json");
		var plugin = marketplace.GetProperty("plugins").EnumerateArray().Single();
		await Assert.That(marketplace.GetProperty("name").GetString()).IsEqualTo("agent-logbook");
		await Assert.That(marketplace.GetProperty("interface").GetProperty("displayName").GetString()).IsEqualTo("Agent Logbook");
		await Assert.That(plugin.GetProperty("name").GetString()).IsEqualTo("agent-logbook");
		await Assert.That(plugin.GetProperty("source").GetProperty("source").GetString()).IsEqualTo("local");
		await Assert.That(plugin.GetProperty("source").GetProperty("path").GetString()).IsEqualTo("./");
		await Assert.That(plugin.GetProperty("policy").GetProperty("installation").GetString()).IsEqualTo("AVAILABLE");
		await Assert.That(plugin.GetProperty("policy").GetProperty("authentication").GetString()).IsEqualTo("ON_INSTALL");
		await Assert.That(plugin.GetProperty("category").GetString()).IsNotEmpty();
	}

	[Test]
	public async Task The_repository_files_hold_the_plugin_folder_and_marketplaces_at_the_root_that_name_it()
	{
		var package = PluginPackage.Create(Version);
		var paths = package.RepositoryFiles.Select(file => file.Path).ToArray();
		string[] marketplaces = [".claude-plugin/marketplace.json", ".github/plugin/marketplace.json", ".agents/plugins/marketplace.json"];

		foreach (var marketplace in marketplaces)
		{
			await Assert.That(paths).Contains(marketplace);
			await Assert.That(paths).DoesNotContain($"{PluginPackage.RepositoryFolder}/{marketplace}");
		}

		foreach (var file in package.Files.Where(file => !marketplaces.Contains(file.Path)))
		{
			var repositoryFile = package.RepositoryFiles.SingleOrDefault(candidate => candidate.Path == $"{PluginPackage.RepositoryFolder}/{file.Path}");
			await Assert.That(repositoryFile?.Content).IsEqualTo(file.Content);
		}

		await Assert.That(paths.Where(path => !marketplaces.Contains(path))).All().Satisfy(path => path.StartsWith("plugins/agent-logbook/", StringComparison.Ordinal));
		var claude = JsonElement.Parse(package.RepositoryFiles.Single(file => file.Path == ".claude-plugin/marketplace.json").Content);
		var copilot = JsonElement.Parse(package.RepositoryFiles.Single(file => file.Path == ".github/plugin/marketplace.json").Content);
		var codex = JsonElement.Parse(package.RepositoryFiles.Single(file => file.Path == ".agents/plugins/marketplace.json").Content);
		await Assert.That(claude.GetProperty("plugins")[0].GetProperty("source").GetString()).IsEqualTo("./plugins/agent-logbook");
		await Assert.That(copilot.GetProperty("plugins")[0].GetProperty("source").GetString()).IsEqualTo("./plugins/agent-logbook");
		await Assert.That(codex.GetProperty("plugins")[0].GetProperty("source").GetProperty("path").GetString()).IsEqualTo("./plugins/agent-logbook");
		await Assert.That(PluginPackage.RepositoryFolder).IsEqualTo("plugins/agent-logbook");
	}

	[Test]
	public async Task The_package_folder_marketplaces_name_the_folder_itself()
	{
		var package = PluginPackage.Create(Version);

		foreach (var path in new[] { ".claude-plugin/marketplace.json", ".github/plugin/marketplace.json" })
		{
			await Assert.That(ReadJson(package, path).GetProperty("plugins")[0].GetProperty("source").GetString()).IsEqualTo("./");
		}
	}

	[Test]
	public async Task Write_then_differences_is_empty_and_a_second_write_changes_nothing()
	{
		using var repository = new TemporaryFolder();
		var package = PluginPackage.Create(Version);

		var first = PluginRepository.Write(package, repository.Path);
		var second = PluginRepository.Write(package, repository.Path);

		await Assert.That(first.Changed).IsTrue();
		await Assert.That(first.Written).IsEqualTo(package.RepositoryFiles.Count);
		await Assert.That(second.Changed).IsFalse();
		await Assert.That(PluginRepository.Differences(package, repository.Path)).IsEmpty();
	}

	[Test]
	public async Task An_edited_file_and_a_stale_file_are_reported_and_a_write_fixes_them_without_touching_other_files()
	{
		using var repository = new TemporaryFolder();
		var package = PluginPackage.Create(Version);
		PluginRepository.Write(package, repository.Path);
		var edited = Path.Combine(repository.Path, "plugins", "agent-logbook", "plugin.json");
		var stale = Path.Combine(repository.Path, "plugins", "agent-logbook", "skills", "old", "SKILL.md");
		var foreign = Path.Combine(repository.Path, "README.md");
		var foreignInFolder = Path.Combine(repository.Path, "docs", "notes.txt");
		Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
		Directory.CreateDirectory(Path.GetDirectoryName(foreignInFolder)!);
		File.WriteAllText(edited, "{}\n");
		File.WriteAllText(stale, "old");
		File.WriteAllText(foreign, "keep");
		File.WriteAllText(foreignInFolder, "keep");

		var differences = PluginRepository.Differences(package, repository.Path);
		var result = PluginRepository.Write(package, repository.Path);

		await Assert.That(differences).IsEquivalentTo(["plugins/agent-logbook/plugin.json", "plugins/agent-logbook/skills/old/SKILL.md"]);
		await Assert.That(result.Written).IsEqualTo(1);
		await Assert.That(result.Removed).IsEqualTo(1);
		await Assert.That(File.Exists(stale)).IsFalse();
		await Assert.That(PluginRepository.Differences(package, repository.Path)).IsEmpty();
		await Assert.That(File.ReadAllText(foreign)).IsEqualTo("keep");
		await Assert.That(File.ReadAllText(foreignInFolder)).IsEqualTo("keep");
	}

	[Test]
	public async Task A_missing_file_is_a_difference()
	{
		using var repository = new TemporaryFolder();
		var package = PluginPackage.Create(Version);
		PluginRepository.Write(package, repository.Path);
		File.Delete(Path.Combine(repository.Path, ".agents", "plugins", "marketplace.json"));

		await Assert.That(PluginRepository.Differences(package, repository.Path)).IsEquivalentTo([".agents/plugins/marketplace.json"]);
	}

	[Test]
	public async Task The_committed_plugin_files_of_this_repository_are_current()
	{
		var root = FindRepositoryRoot();
		if (root is null)
		{
			Skip.Test("No git repository with plugins/agent-logbook was found above the test assembly, so the committed plugin files cannot be checked.");
			return;
		}

		var release = typeof(PluginPackage).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
			.Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
		var differences = PluginRepository.Differences(PluginPackage.Create(release), root);

		await Assert.That(differences).IsEmpty().Because("Run 'alog plugin export' and commit the result.");
	}

	private static string? FindRepositoryRoot()
	{
		for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
		{
			if ((Directory.Exists(Path.Combine(folder.FullName, ".git")) || File.Exists(Path.Combine(folder.FullName, ".git")))
				&& Directory.Exists(Path.Combine(folder.FullName, "plugins", "agent-logbook")))
			{
				return folder.FullName;
			}
		}

		return null;
	}

	private sealed class TemporaryFolder : IDisposable
	{
		public string Path { get; } = Directory.CreateTempSubdirectory("agent-logbook-plugin-repository-").FullName;

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}
}
