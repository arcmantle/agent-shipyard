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
/// The Local plugin folder that the installed tool generates: skill and agent loaders, manifests, the unpublished local marketplace,
/// <c>mcp.json</c> and <c>.mcp.json</c>. The tool version, the plugin version and the release instruction version are one value.
/// MCP starts the installed command <c>agent-logbook</c> with the argument <c>--mcp</c>.
/// </summary>
public sealed partial class PluginPackage
{
	public const string PluginName = "agent-logbook";
	public const string McpCommand = "agent-logbook";
	public const string McpArgument = "--mcp";
	public const string PluginSchema = "https://agent-plugins.org/schemas/1.0.0/plugin.schema.json";
	public const string McpSchema = "https://agent-plugins.org/schemas/1.0.0/mcp.schema.json";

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
	}

	/// <summary>The tool version. It is also the plugin version and the version of the release instructions.</summary>
	public string Version { get; }

	/// <summary>The release instructions that the loaders retrieve.</summary>
	public InstructionBundle Bundle { get; }

	/// <summary>All files of the plugin folder, in path order.</summary>
	public IReadOnlyList<PluginFile> Files { get; }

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
		files.Add(Json(".claude-plugin/plugin.json", Manifest(version)));
		files.Add(Json(".claude-plugin/marketplace.json", new JsonObject
		{
			["name"] = PluginName,
			["description"] = MarketplaceDescription,
			["owner"] = new JsonObject { ["name"] = Author },
			["plugins"] = Plugins(version),
		}));
		var copilotManifest = Manifest(version);
		copilotManifest["agents"] = "agents/copilot/";
		files.Add(Json(".plugin/plugin.json", copilotManifest));
		files.Add(Json(".github/plugin/marketplace.json", new JsonObject
		{
			["name"] = PluginName,
			["owner"] = new JsonObject { ["name"] = Author },
			["metadata"] = new JsonObject { ["description"] = MarketplaceDescription },
			["plugins"] = Plugins(version),
		}));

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
		var arguments = new JsonObject { ["key"] = key }.ToJsonString(LoaderArgumentsOptions);
		var text = new StringBuilder()
			.Append(frontmatter.Value).Append('\n')
			.Append(CultureInfo.InvariantCulture, $"This file is the loader for the `{name}` {kind}.\n\n")
			.Append(CultureInfo.InvariantCulture, $"Before you use this {kind}, call the {PluginName} MCP tool `instruction_retrieve` with these arguments:\n\n")
			.Append("```json\n").Append(arguments).Append("\n```\n\n")
			.Append("The first text block contains JSON metadata. The second contains one Markdown part.\n")
			.Append("If `nextOffset` is not null, call `instruction_retrieve` again with the same `key` and `documentHash`, with `nextOffset` as `offset`. ")
			.Append("Copy the returned offset; do not calculate it. Continue until `nextOffset` is null. ")
			.Append(CultureInfo.InvariantCulture, $"Read all Markdown parts in order before you use this {kind}. All parts must have the same `documentHash` and `version`.\n\n")
			.Append(CultureInfo.InvariantCulture, $"Follow the complete returned document as this {kind}'s instructions. Required fragments are already included. ")
			.Append("Do not read separate fragment files. Do not use shell commands or local files to retrieve these instructions.\n\n")
			.Append("If the document changes, discard all parts and restart with `key` only. ")
			.Append("If the tool is unavailable or another retrieval failure occurs, stop and report the failure. Do not continue the task. ")
			.Append("Do not use cached, bundled, or older-default instructions as a fallback.\n")
			.ToString();
		if (text.Length >= LoaderSizeLimit)
		{
			throw new InstructionException($"The loader of {key} has {text.Length} characters. The limit is {LoaderSizeLimit - 1}.");
		}

		return text;
	}

	private static JsonObject Manifest(string version) => new()
	{
		["$schema"] = PluginSchema,
		["name"] = PluginName,
		["version"] = version,
		["description"] = Description,
		["author"] = new JsonObject { ["name"] = Author },
		["license"] = "MIT",
		["keywords"] = new JsonArray("agent-logbook", "issue-tracking", "mcp"),
	};

	private static JsonObject McpConfiguration() => new()
	{
		["$schema"] = McpSchema,
		["mcpServers"] = new JsonObject
		{
			[PluginName] = new JsonObject
			{
				["type"] = "stdio",
				["command"] = McpCommand,
				["args"] = new JsonArray(McpArgument),
			},
		},
	};

	private static JsonArray Plugins(string version) =>
		new(new JsonObject { ["name"] = PluginName, ["source"] = "./", ["version"] = version });

	private static PluginFile Json(string path, JsonObject value) => new(path, value.ToJsonString(JsonOptions) + "\n");

	[GeneratedRegex(@"^---\r?\n[\s\S]*?\r?\n---\r?\n")]
	private static partial Regex FrontmatterPattern();
}
