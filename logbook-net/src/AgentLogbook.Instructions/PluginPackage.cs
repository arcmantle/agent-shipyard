using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentLogbook.Instructions;

/// <summary>One file of the generated plugin folder. <see cref="Path"/> is relative to the plugin folder and uses <c>/</c>.</summary>
public sealed record PluginFile(string Path, string Content);

/// <summary>
/// The plugin folder that the installed tool generates for Claude Code, GitHub Copilot, Codex and Antigravity: skill and agent loaders, one manifest
/// for each host, the local marketplaces, <c>mcp.json</c>, <c>.mcp.json</c> and <c>mcp_config.json</c>. <see cref="RepositoryFiles"/> lays the same plugin out for a git repository. The tool version, the plugin version and the release instruction version are one value.
/// MCP starts the installed command <c>agent-logbook</c> with the argument <c>--mcp</c>.
/// </summary>
public sealed partial class PluginPackage
{
	public const string PluginName = "agent-logbook";
	public const string McpServerName = "com.arcmantle.shipyard/agent-logbook";
	/// <summary>
	/// The server name in <c>mcp_config.json</c>. Antigravity makes a tool name from the plugin, the server and the tool (<c>mcp_&lt;plugin&gt;_&lt;server&gt;_&lt;tool&gt;</c>) and rejects a name outside <c>^[a-zA-Z0-9_-]{1,64}$</c>.
	/// <see cref="McpServerName"/> has a dot and a slash, so with it Antigravity drops every tool of the server. This name has only allowed characters.
	/// </summary>
	public const string AntigravityMcpServerName = "agent-logbook";
	public const string McpCommand = "alog";
	public const string McpArgument = "--mcp";
	public const string McpSchema = "https://agent-plugins.org/schemas/1.0.0/mcp.schema.json";
	public const string AntigravitySchema = "https://antigravity.google/schemas/v1/plugin.json";

	/// <summary>Where the plugin folder is in a git repository. The marketplace files at the root of the repository name this folder.</summary>
	public const string RepositoryFolder = "plugins/agent-logbook";

	private const string DisplayName = "Agent Logbook";

	/// <summary>The size limit of a loader. A loader must be much smaller than the instruction that it loads.</summary>
	public const int LoaderSizeLimit = 2000;

	private const string ClaudeAgentKey = "agent/agent-logbook-claude";
	private const string Description = "Agent Logbook workflow skills and MCP tools.";
	private const string MarketplaceDescription = "Agent Logbook plugins for agent integrations.";
	private const string Author = "Agent Logbook contributors";

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		IndentCharacter = '\t',
		IndentSize = 1,
		NewLine = "\n",
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	private static readonly JsonSerializerOptions LoaderArgumentsOptions = new(JsonOptions) { IndentCharacter = ' ', IndentSize = 2 };

	private PluginPackage(string version, InstructionBundle bundle, IReadOnlyList<PluginFile> files)
	{
		Version = version;
		Bundle = bundle;
		Files = files;
		RepositoryFiles = [.. Marketplaces(version, "./" + RepositoryFolder)
			.Concat(files.Where(file => !IsMarketplace(file.Path)).Select(file => new PluginFile($"{RepositoryFolder}/{file.Path}", file.Content)))
			.OrderBy(file => file.Path, StringComparer.Ordinal)];
	}

	/// <summary>The tool version. It is also the plugin version and the version of the release instructions.</summary>
	public string Version { get; }

	/// <summary>The release instructions that the loaders retrieve.</summary>
	public InstructionBundle Bundle { get; }

	/// <summary>All files of the plugin folder, in path order. Its marketplaces name the folder itself (<c>./</c>), so a host can add the folder as a local marketplace.</summary>
	public IReadOnlyList<PluginFile> Files { get; }

	/// <summary>
	/// The files of a git repository that carries the plugin: the plugin folder under <see cref="RepositoryFolder"/> without its own marketplaces,
	/// and the marketplaces at the root of the repository, where each host looks for them. Paths are relative to the root of the repository.
	/// </summary>
	public IReadOnlyList<PluginFile> RepositoryFiles { get; }

	/// <summary>Generates the plugin of the embedded instruction sources for a tool version.</summary>
	/// <exception cref="InstructionException">A source has no frontmatter or the instructions are not valid.</exception>
	public static PluginPackage Create(string version) => Create(version, EmbeddedInstructions.Files);

	/// <summary>Generates the plugin for any file set. The set holds the files of the <c>plugin</c> source folder, including <c>README.md</c>.</summary>
	/// <exception cref="InstructionException">A source has no frontmatter or the instructions are not valid.</exception>
	public static PluginPackage Create(string version, IReadOnlyList<InstructionSourceFile> sources)
	{
		ArgumentException.ThrowIfNullOrEmpty(version);
		ArgumentNullException.ThrowIfNull(sources);

		var bundle = InstructionBuilder.Build(sources.Where(file => file.Path != "README.md"), version);
		var sourceByPath = sources.ToDictionary(file => file.Path, file => file.Content, StringComparer.Ordinal);
		var readme = sourceByPath.TryGetValue("README.md", out var text)
			? text
			: throw new InstructionException("Required plugin asset not found: README.md");

		var files = new List<PluginFile> { new("README.md", readme) };
		foreach (var item in bundle.Items.Where(item => item.Kind == InstructionKind.Skill))
		{
			var name = item.Key["skill/".Length..];
			files.Add(new($"skills/{name}/SKILL.md", Loader(sourceByPath[$"skills/{name}/SKILL.md"], item.Key)));
		}

		foreach (var agent in InstructionBuilder.Agents)
		{
			var loader = Loader(sourceByPath[agent.Path], agent.Key);
			if (agent.Key == ClaudeAgentKey)
			{
				files.Add(new("agents/agent-logbook.md", loader));
			}
			else
			{
				files.Add(new("agents/copilot/agent-logbook.agent.md", loader));
				files.Add(new("com.github.copilot/agents/agent-logbook.agent.md", loader));
			}
		}

		var mcp = McpConfiguration();
		files.Add(Json("plugin.json", Manifest(version)));
		files.Add(Json("mcp.json", mcp));
		files.Add(Json(".mcp.json", mcp));
		files.Add(Json("hooks/hooks.json", HooksConfiguration()));
		files.Add(Json(".claude-plugin/plugin.json", Manifest(version)));
		files.Add(Json("mcp_config.json", AntigravityMcpConfiguration()));
		files.Add(Json(".antigravity-plugin/plugin.json", AntigravityManifest(version)));
		files.AddRange(Marketplaces(version, "./"));
		var copilotManifest = Manifest(version);
		copilotManifest["agents"] = "agents/copilot/";
		files.Add(Json(".plugin/plugin.json", copilotManifest));

		return new PluginPackage(version, bundle, [.. files.OrderBy(file => file.Path, StringComparer.Ordinal)]);
	}

	/// <summary>
	/// The loader of one skill or agent: the frontmatter of the source, then the instruction to retrieve the full text by key through MCP.
	/// </summary>
	/// <exception cref="InstructionException">The source has no frontmatter, or the loader is not smaller than <see cref="LoaderSizeLimit"/>.</exception>
	internal static string Loader(string source, string key)
	{
		var frontmatter = FrontmatterPattern().Match(source);
		if (!frontmatter.Success)
		{
			throw new InstructionException($"Instruction discovery metadata not found: {key}");
		}

		var slash = key.IndexOf('/', StringComparison.Ordinal);
		var kind = key[..slash];
		var name = key[(slash + 1)..];
		var codeModeArguments = new JsonObject
		{
			["project"] = "<registered project name or current folder path>",
			["code"] = $"return await logbook.instructions.retrieve({{ key: \"{key}\" }});",
		}.ToJsonString(LoaderArgumentsOptions);
		var cliArguments = new JsonObject { ["request"] = new JsonObject { ["requests"] = new JsonArray(new JsonObject { ["key"] = key }) } }.ToJsonString();
		var text = new StringBuilder()
			.Append(frontmatter.Value).Append('\n')
			.Append(CultureInfo.InvariantCulture, $"This file is the loader for the `{name}` {kind}.\n\n")
			.Append(CultureInfo.InvariantCulture, $"Before you use this {kind}, retrieve its instructions. Call the `{McpServerName}` MCP tool `run_code_read` with:\n\n")
			.Append("```json\n").Append(codeModeArguments).Append("\n```\n\n")
			.Append("The result is JSON with `ok: true` and either `value` (`version` and `body` as Markdown) or `file.path` when the document is large. ")
			.Append("If `ok` is `false`, `error` tells why. ")
			.Append(CultureInfo.InvariantCulture, $"Read the whole Markdown, or the whole file, before you use this {kind}.\n\n")
			.Append(CultureInfo.InvariantCulture, $"Only if the MCP server is not available, run `alog tool instruction_retrieve '{cliArguments}'` instead (small text is in `results[0].result.text`; a large file is at `results[0].result.file.path`).\n\n")
			.Append(CultureInfo.InvariantCulture, $"Follow the complete returned document as this {kind}'s instructions. Required fragments are already included. ")
			.Append("Do not read separate fragment files. Use a file tool only for the file that the result names. Do not read other local files to retrieve these instructions.\n\n")
			.Append("If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. ")
			.Append("Do not use cached, bundled, or older-default instructions as a fallback.\n")
			.ToString();
		if (text.Length >= LoaderSizeLimit)
		{
			throw new InstructionException($"The loader of {key} has {text.Length} characters. The limit is {LoaderSizeLimit - 1}.");
		}

		return text;
	}

	// Omit the agent-plugins.org $schema: Copilot CLI enables strict Agent Plugins 1.0.0 validation when it sees it, which rejects argument-hint and disable-model-invocation in SKILL.md frontmatter.
	private static JsonObject Manifest(string version) => new()
	{
		["name"] = PluginName,
		["version"] = version,
		["description"] = Description,
		["author"] = new JsonObject { ["name"] = Author },
		["license"] = "MIT",
		["keywords"] = new JsonArray("agent-logbook", "issue-tracking", "mcp"),
	};

	/// <summary>Antigravity names its MCP file <c>mcp_config.json</c>. Its servers have no <c>type</c>: a server with a <c>command</c> is a stdio server.</summary>
	private static JsonObject AntigravityMcpConfiguration() => new()
	{
		["mcpServers"] = new JsonObject
		{
			[AntigravityMcpServerName] = new JsonObject
			{
				["command"] = McpCommand,
				["args"] = new JsonArray(McpArgument),
			},
		},
	};

	private static JsonObject McpConfiguration() => new()
	{
		["$schema"] = McpSchema,
		["mcpServers"] = new JsonObject
		{
			[McpServerName] = new JsonObject
			{
				["type"] = "stdio",
				["command"] = McpCommand,
				["args"] = new JsonArray(McpArgument),
			},
		},
	};

	/// <summary>Antigravity reads <c>.antigravity-plugin/plugin.json</c> before the root manifest. Its schema allows no other top-level key than the ones here.</summary>
	private static JsonObject AntigravityManifest(string version) => new()
	{
		["$schema"] = AntigravitySchema,
		["name"] = PluginName,
		["displayName"] = DisplayName,
		["version"] = version,
		["description"] = Description,
		["license"] = "MIT",
		["keywords"] = new JsonArray("agent-logbook", "issue-tracking", "mcp"),
	};

	private static readonly string[] MarketplacePaths = [".claude-plugin/marketplace.json", ".github/plugin/marketplace.json", ".agents/plugins/marketplace.json"];

	private static bool IsMarketplace(string path) => MarketplacePaths.Contains(path, StringComparer.Ordinal);

	/// <summary>
	/// The marketplaces of Claude Code, GitHub Copilot and Codex. <paramref name="source"/> is where the plugin folder is, relative to the marketplace root.
	/// Antigravity has no marketplace file; it installs a plugin folder or a git URL.
	/// </summary>
	private static List<PluginFile> Marketplaces(string version, string source) =>
	[
		Json(".claude-plugin/marketplace.json", new JsonObject
		{
			["name"] = PluginName,
			["description"] = MarketplaceDescription,
			["owner"] = new JsonObject { ["name"] = Author },
			["plugins"] = Plugins(version, source),
		}),
		Json(".github/plugin/marketplace.json", new JsonObject
		{
			["name"] = PluginName,
			["owner"] = new JsonObject { ["name"] = Author },
			["metadata"] = new JsonObject { ["description"] = MarketplaceDescription },
			["plugins"] = Plugins(version, source),
		}),
		Json(".agents/plugins/marketplace.json", new JsonObject
		{
			["name"] = PluginName,
			["interface"] = new JsonObject { ["displayName"] = DisplayName },
			["plugins"] = new JsonArray(new JsonObject
			{
				["name"] = PluginName,
				["source"] = new JsonObject { ["source"] = "local", ["path"] = source },
				["policy"] = new JsonObject { ["installation"] = "AVAILABLE", ["authentication"] = "ON_INSTALL" },
				["category"] = "Productivity",
			}),
		}),
	];

	private static JsonArray Plugins(string version, string source) =>
		new(new JsonObject { ["name"] = PluginName, ["source"] = source, ["version"] = version });

	/// <summary>The <c>Stop</c> hook of the plugin (Claude Code reads <c>hooks/hooks.json</c>). It runs <c>alog hook agent-stop</c>, which asks the agent for one skill review when the setting allows it.</summary>
	private static JsonObject HooksConfiguration() => new()
	{
		["hooks"] = new JsonObject
		{
			["Stop"] = new JsonArray(new JsonObject
			{
				["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = $"{McpCommand} hook agent-stop", ["timeout"] = 10 }),
			}),
		},
	};

	private static PluginFile Json(string path, JsonObject value) => new(path, value.ToJsonString(JsonOptions) + "\n");

	[GeneratedRegex(@"^---\r?\n[\s\S]*?\r?\n---\r?\n")]
	private static partial Regex FrontmatterPattern();
}
