using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentLogbook.Instructions.Tests;

public partial class PluginPackageTests
{
	private const string Version = "1.2.3";

	private static string Read(PluginPackage package, string path) => package.Files.Single(file => file.Path == path).Content;

	private static JsonElement ReadJson(PluginPackage package, string path) => JsonElement.Parse(Read(package, path));

	private static string KeyOf(string loader)
	{
		var code = JsonElement.Parse(JsonBlock().Match(loader).Groups[1].Value).GetProperty("code").GetString()!;
		return RetrieveKeyPattern().Match(code).Groups[1].Value;
	}

	[GeneratedRegex("""logbook\.instructions\.retrieve\(\{\s*key:\s*"([^"]+)"\s*\}\)""", RegexOptions.CultureInvariant)]
	private static partial Regex RetrieveKeyPattern();

	[Test]
	public async Task Every_skill_and_agent_has_a_loader_with_the_frontmatter_of_its_source_and_its_key()
	{
		var package = PluginPackage.Create(Version);
		var sources = EmbeddedInstructions.Files.ToDictionary(file => file.Path, file => file.Content);
		var loaders = package.Bundle.Items
			.Where(item => item.Kind == InstructionKind.Skill)
			.Select(item => (Output: $"skills/{item.Key["skill/".Length..]}/SKILL.md", Source: $"skills/{item.Key["skill/".Length..]}/SKILL.md", item.Key))
			.Concat([
				("agents/agent-logbook.md", "agents/agent-logbook.claude.md", "agent/agent-logbook-claude"),
				("agents/copilot/agent-logbook.agent.md", "agents/agent-logbook.agent.md", "agent/agent-logbook"),
				("com.github.copilot/agents/agent-logbook.agent.md", "agents/agent-logbook.agent.md", "agent/agent-logbook"),
			])
			.ToList();

		await Assert.That(loaders.Count).IsGreaterThan(10);
		foreach (var (output, source, key) in loaders)
		{
			var content = Read(package, output);
			var frontmatter = FrontmatterPattern().Match(sources[source]).Value;
			var name = key[(key.IndexOf('/', StringComparison.Ordinal) + 1)..];
			var kind = key[..key.IndexOf('/', StringComparison.Ordinal)];

			await Assert.That(frontmatter).IsNotEmpty();
			await Assert.That(content.StartsWith(frontmatter, StringComparison.Ordinal)).IsTrue();
			await Assert.That(content).Contains($"This file is the loader for the `{name}` {kind}.");
			await Assert.That(content).Contains($"Call the `{PluginPackage.McpServerName}` MCP tool `run_code_read` with:");
			await Assert.That(content).Contains("\"project\": \"<registered project name or current folder path>\"");
			await Assert.That(KeyOf(content)).IsEqualTo(key);
			await Assert.That(content).Contains("`file.path` when the document is large");
			await Assert.That(content).Contains("Only if the MCP server is not available, run `alog tool instruction_retrieve");
			await Assert.That(content).Contains("Do not read other local files to retrieve these instructions.");
			await Assert.That(content).DoesNotContain("nextOffset");
			await Assert.That(content).DoesNotContain("documentHash");
			await Assert.That(content).Contains("Do not use cached, bundled, or older-default instructions");
			await Assert.That(content).DoesNotContain("## Required Workflow");
			await Assert.That(content.Length).IsLessThan(2000);
		}

		await Assert.That(package.Files.Count(file => file.Path.EndsWith("SKILL.md", StringComparison.Ordinal)))
			.IsEqualTo(package.Bundle.Items.Count(item => item.Kind == InstructionKind.Skill));
	}

	[Test]
	public async Task Every_loader_key_is_a_key_of_the_release_bundle()
	{
		var package = PluginPackage.Create(Version);
		var keys = package.Bundle.Items.Select(item => item.Key).ToHashSet();
		var loaderKeys = package.Files
			.Where(file => file.Path.EndsWith("SKILL.md", StringComparison.Ordinal) || file.Path.EndsWith(".agent.md", StringComparison.Ordinal) || file.Path == "agents/agent-logbook.md")
			.Select(file => KeyOf(file.Content))
			.ToList();

		await Assert.That(loaderKeys.Count).IsGreaterThan(10);
		foreach (var key in loaderKeys)
		{
			await Assert.That(keys.Contains(key)).IsTrue();
		}
	}

	[Test]
	public async Task A_source_without_frontmatter_has_no_loader()
	{
		var sources = EmbeddedInstructions.Files
			.Select(file => file.Path == "skills/tdd/SKILL.md" ? file with { Content = "No frontmatter." } : file)
			.ToList();

		var error = Assert.Throws<InstructionException>(() => PluginPackage.Create(Version, sources));

		await Assert.That(error.Message).IsEqualTo("Instruction discovery metadata not found: skill/tdd");
	}

	[Test]
	public async Task A_loader_of_2000_characters_or_more_is_refused()
	{
		var description = new string('x', 2000);
		var sources = EmbeddedInstructions.Files
			.Select(file => file.Path == "skills/tdd/SKILL.md" ? file with { Content = $"---\nname: tdd\ndescription: {description}\n---\nBody\n" } : file)
			.ToList();

		var error = Assert.Throws<InstructionException>(() => PluginPackage.Create(Version, sources));

		await Assert.That(error.Message).Contains("The loader of skill/tdd has");
	}

	[Test]
	public async Task The_manifests_name_the_plugin_and_carry_the_tool_version()
	{
		var package = PluginPackage.Create(Version);

		foreach (var path in new[] { "plugin.json", ".claude-plugin/plugin.json", ".plugin/plugin.json" })
		{
			var manifest = ReadJson(package, path);
			await Assert.That(manifest.TryGetProperty("$schema", out _)).IsFalse();
			await Assert.That(manifest.GetProperty("name").GetString()).IsEqualTo("agent-logbook");
			await Assert.That(manifest.GetProperty("version").GetString()).IsEqualTo(Version);
			await Assert.That(manifest.TryGetProperty("repository", out _)).IsFalse();
		}

		await Assert.That(ReadJson(package, ".plugin/plugin.json").GetProperty("agents").GetString()).IsEqualTo("agents/copilot/");
		await Assert.That(ReadJson(package, "plugin.json").TryGetProperty("agents", out _)).IsFalse();
	}

	[Test]
	public async Task The_local_marketplaces_list_only_the_local_plugin_folder()
	{
		var package = PluginPackage.Create(Version);

		foreach (var path in new[] { ".claude-plugin/marketplace.json", ".github/plugin/marketplace.json" })
		{
			var marketplace = ReadJson(package, path);
			var plugin = marketplace.GetProperty("plugins").EnumerateArray().Single();
			await Assert.That(marketplace.GetProperty("name").GetString()).IsEqualTo("agent-logbook");
			await Assert.That(plugin.GetProperty("name").GetString()).IsEqualTo("agent-logbook");
			await Assert.That(plugin.GetProperty("source").GetString()).IsEqualTo("./");
			await Assert.That(plugin.GetProperty("version").GetString()).IsEqualTo(Version);
		}
	}

	[Test]
	public async Task Mcp_starts_the_installed_command_with_the_mcp_argument()
	{
		var package = PluginPackage.Create(Version);

		await Assert.That(Read(package, ".mcp.json")).IsEqualTo(Read(package, "mcp.json"));
		var configuration = ReadJson(package, "mcp.json");
		await Assert.That(configuration.GetProperty("$schema").GetString()).IsEqualTo(PluginPackage.McpSchema);
		var server = configuration.GetProperty("mcpServers").GetProperty(PluginPackage.McpServerName);
		await Assert.That(server.GetProperty("type").GetString()).IsEqualTo("stdio");
		await Assert.That(server.GetProperty("command").GetString()).IsEqualTo("alog");
		await Assert.That(server.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!).ToArray()).IsEquivalentTo(["--mcp"]);
		await Assert.That(Read(package, "mcp.json")).DoesNotContain("dnx");

		var antigravityServer = ReadJson(package, "mcp_config.json").GetProperty("mcpServers").GetProperty(PluginPackage.AntigravityMcpServerName);
		await Assert.That(antigravityServer.GetProperty("command").GetString()).IsEqualTo("alog");
		await Assert.That(antigravityServer.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!).ToArray()).IsEquivalentTo(["--mcp"]);
	}

	[Test]
	public async Task The_tool_plugin_and_release_instruction_versions_are_equal()
	{
		var package = PluginPackage.Create(Version);

		await Assert.That(package.Version).IsEqualTo(Version);
		await Assert.That(package.Bundle.Version).IsEqualTo(Version);
		await Assert.That(ReadJson(package, "plugin.json").GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(package.Files.Any(file => file.Path.EndsWith("instruction-defaults.json", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task The_generated_text_has_lf_line_endings_and_json_has_a_final_line_feed()
	{
		var package = PluginPackage.Create(Version);

		foreach (var file in package.Files.Where(file => file.Path != "README.md"))
		{
			await Assert.That(file.Content).DoesNotContain("\r");
			if (file.Path.EndsWith(".json", StringComparison.Ordinal))
			{
				await Assert.That(file.Content.EndsWith("}\n", StringComparison.Ordinal)).IsTrue();
				await Assert.That(file.Content).Contains("\n\t\"");
			}
		}
	}

	[Test]
	public async Task Install_writes_every_file_and_a_second_run_changes_nothing()
	{
		using var folder = new TemporaryFolder();
		var target = Path.Combine(folder.Path, "logbook", "plugin");
		var package = PluginPackage.Create(Version);

		var first = PluginInstaller.Install(package, target);
		var snapshot = Snapshot(target);
		var firstWriteTimes = package.Files.ToDictionary(file => file.Path, file => File.GetLastWriteTimeUtc(Path.Combine(target, file.Path)));
		var second = PluginInstaller.Install(package, target);

		await Assert.That(first.Changed).IsTrue();
		await Assert.That(first.Written).IsEqualTo(package.Files.Count);
		await Assert.That(snapshot.Keys.Order(StringComparer.Ordinal).ToArray()).IsEquivalentTo(package.Files.Select(file => file.Path).ToArray());
		await Assert.That(second.Changed).IsFalse();
		await Assert.That(second.Written).IsEqualTo(0);
		await Assert.That(second.Removed).IsEqualTo(0);
		await Assert.That(Snapshot(target)).IsEquivalentTo(snapshot);
		foreach (var file in package.Files)
		{
			await Assert.That(File.GetLastWriteTimeUtc(Path.Combine(target, file.Path))).IsEqualTo(firstWriteTimes[file.Path]);
		}
	}

	[Test]
	public async Task Install_after_a_tool_update_replaces_the_versions_and_removes_files_that_the_plugin_no_longer_has()
	{
		using var folder = new TemporaryFolder();
		var package = PluginPackage.Create(Version);
		PluginInstaller.Install(package, folder.Path);
		File.WriteAllText(Path.Combine(folder.Path, "skills", "tdd", "SKILL.md"), "changed by hand");
		Directory.CreateDirectory(Path.Combine(folder.Path, "skills", "old-skill"));
		File.WriteAllText(Path.Combine(folder.Path, "skills", "old-skill", "SKILL.md"), "old");

		var result = PluginInstaller.Install(PluginPackage.Create("1.2.4"), folder.Path);

		await Assert.That(result.Changed).IsTrue();
		await Assert.That(result.Removed).IsEqualTo(1);
		await Assert.That(Directory.Exists(Path.Combine(folder.Path, "skills", "old-skill"))).IsFalse();
		await Assert.That(ReadManifestVersion(folder.Path)).IsEqualTo("1.2.4");
		await Assert.That(File.ReadAllText(Path.Combine(folder.Path, "skills", "tdd", "SKILL.md"))).Contains("`run_code_read`");
	}

	[Test]
	public async Task Install_refuses_a_folder_with_files_of_something_else_and_deletes_nothing()
	{
		using var folder = new TemporaryFolder();
		var foreign = Path.Combine(folder.Path, "notes.txt");
		File.WriteAllText(foreign, "keep me");

		var error = Assert.Throws<InstructionException>(() => PluginInstaller.Install(PluginPackage.Create(Version), folder.Path));

		await Assert.That(error.Message).Contains("holds no agent-logbook plugin");
		await Assert.That(File.ReadAllText(foreign)).IsEqualTo("keep me");
		await Assert.That(Directory.EnumerateFileSystemEntries(folder.Path).Count()).IsEqualTo(1);
	}

	[Test]
	public async Task Install_never_deletes_files_behind_a_link_in_the_plugin_folder()
	{
		using var folder = new TemporaryFolder();
		using var outside = new TemporaryFolder();
		var package = PluginPackage.Create(Version);
		PluginInstaller.Install(package, folder.Path);
		File.WriteAllText(Path.Combine(outside.Path, "precious.txt"), "keep me");
		CreateDirectorySymbolicLinkOrSkip(Path.Combine(folder.Path, "skills", "linked"), outside.Path);

		PluginInstaller.Install(package, folder.Path);

		await Assert.That(File.ReadAllText(Path.Combine(outside.Path, "precious.txt"))).IsEqualTo("keep me");
	}

	[Test]
	public async Task Install_recovers_a_folder_that_holds_only_the_manifest_of_an_interrupted_first_run()
	{
		using var folder = new TemporaryFolder();
		var package = PluginPackage.Create(Version);
		File.WriteAllText(Path.Combine(folder.Path, "plugin.json"), package.Files.Single(file => file.Path == "plugin.json").Content);

		var result = PluginInstaller.Install(package, folder.Path);

		await Assert.That(result.Written).IsEqualTo(package.Files.Count - 1);
		await Assert.That(Directory.EnumerateFiles(folder.Path, "*", SearchOption.AllDirectories).Count()).IsEqualTo(package.Files.Count);
	}

	private static string ReadManifestVersion(string folder) =>
		JsonElement.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json"))).GetProperty("version").GetString()!;

	private static Dictionary<string, string> Snapshot(string folder) =>
		Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
			.ToDictionary(path => Path.GetRelativePath(folder, path).Replace('\\', '/'), File.ReadAllText);

	private static void CreateDirectorySymbolicLinkOrSkip(string path, string pathToTarget)
	{
		try
		{
			Directory.CreateSymbolicLink(path, pathToTarget);
		}
		catch (Exception exception) when (OperatingSystem.IsWindows()
			&& (exception is UnauthorizedAccessException || (exception is IOException && (exception.HResult & 0xFFFF) == 1314)))
		{
			Skip.Test("Symbolic link creation requires Developer Mode or Administrator privileges on Windows.");
		}
	}

	[GeneratedRegex(@"^---\r?\n[\s\S]*?\r?\n---\r?\n")]
	private static partial Regex FrontmatterPattern();

	[GeneratedRegex(@"```json\n([\s\S]*?)\n```")]
	private static partial Regex JsonBlock();

	private sealed class TemporaryFolder : IDisposable
	{
		public string Path { get; } = Directory.CreateTempSubdirectory("agent-logbook-plugin-test-").FullName;

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}
}
