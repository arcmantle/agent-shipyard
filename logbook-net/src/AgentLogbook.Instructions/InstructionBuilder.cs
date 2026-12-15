using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace AgentLogbook.Instructions;

/// <summary>An agent source file and the explicit key of the agent. Agent keys do not follow from the file name.</summary>
public sealed record InstructionAgentSource(string Path, string Key);

/// <summary>
/// Turns the source files into the instruction bundle. It derives the keys, appends the reference-key section to each
/// document that links to another document, and calculates the version.
/// </summary>
public static partial class InstructionBuilder
{
	public const string SkillsFolder = "skills/";
	public const string AgentsFolder = "agents/";

	/// <summary>The agents of the plugin. The order is the order of the bundle.</summary>
	public static readonly IReadOnlyList<InstructionAgentSource> Agents =
	[
		new("agents/agent-logbook.agent.md", "agent/agent-logbook"),
		new("agents/agent-logbook.claude.md", "agent/agent-logbook-claude")
	];

	/// <summary>
	/// Builds the bundle. Keys: a <c>skills/&lt;name&gt;/SKILL.md</c> file gives <c>skill/&lt;name&gt;</c>, every other Markdown file below
	/// <c>skills</c> gives <c>fragment/&lt;path without .md, lower case&gt;</c>, and each agent has its explicit key. The version is
	/// <paramref name="version"/>, or <c>&lt;version&gt;-dev.&lt;sha256&gt;</c> of the item list when <paramref name="development"/> is set.
	/// </summary>
	/// <exception cref="InstructionException">A key is not valid, an agent file is missing or not named, or a local link has no target.</exception>
	public static InstructionBundle Build(IEnumerable<InstructionSourceFile> files, string version, bool development = false, IReadOnlyList<InstructionAgentSource>? agents = null)
	{
		ArgumentNullException.ThrowIfNull(files);
		ArgumentException.ThrowIfNullOrEmpty(version);
		agents ??= Agents;

		var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var file in files)
		{
			byPath[file.Path] = file.Content;
		}

		var documents = DeriveSkillDocuments(byPath);
		foreach (var agent in agents)
		{
			if (!byPath.TryGetValue(agent.Path, out var content))
			{
				throw new InstructionException($"Required plugin asset not found: {agent.Path}");
			}

			documents.Add(new Document(agent.Path, agent.Key, InstructionKind.Agent, content));
		}

		var unnamedAgent = byPath.Keys.Where(path => path.StartsWith(AgentsFolder, StringComparison.Ordinal) && path.EndsWith(".md", StringComparison.Ordinal))
			.Order(StringComparer.Ordinal).FirstOrDefault(path => agents.All(agent => agent.Path != path));
		if (unnamedAgent is not null)
		{
			throw new InstructionException($"Agent file has no explicit key: {unnamedAgent}");
		}

		var keysByPath = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var document in documents)
		{
			if (!InstructionKeys.IsValid(document.Kind, document.Key))
			{
				throw new InstructionException($"Invalid instruction key: {document.Key}");
			}

			keysByPath[document.Path] = document.Key;
		}

		var items = documents
			.Select(document => new InstructionItem(document.Key, document.Kind, AppendReferences(document.Content, document.Path, document.Key, keysByPath)))
			.ToList();
		if (items.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != items.Count)
		{
			throw new InstructionException("Invalid instruction item or duplicate key.");
		}

		return new InstructionBundle(development ? DevelopmentVersion(version, items) : version, items);
	}

	/// <summary><c>&lt;version&gt;-dev.&lt;sha256 hex&gt;</c>. The hash is over the JSON text that <c>JSON.stringify</c> gives for the item list.</summary>
	public static string DevelopmentVersion(string version, IReadOnlyList<InstructionItem> items) =>
		$"{version}-dev.{ItemsHash(items)}";

	/// <summary>Does the version have the form of <see cref="DevelopmentVersion"/>: a release name, <c>-dev.</c> and a SHA-256 hex digest?</summary>
	public static bool IsDevelopmentVersion(string version) => DevelopmentVersionPattern.IsMatch(version);

	private static readonly System.Text.RegularExpressions.Regex DevelopmentVersionPattern = new(
		"-dev\\.[0-9a-f]{64}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

	/// <summary>The SHA-256 hex digest of <see cref="ItemsJson"/>. The default import stores it as the content hash of a bundle.</summary>
	public static string ItemsHash(IReadOnlyList<InstructionItem> items) =>
		Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ItemsJson(items))));

	/// <summary>The JSON text that <c>JSON.stringify</c> gives for the item list: objects of <c>key</c>, <c>kind</c> and <c>body</c>.</summary>
	public static string ItemsJson(IReadOnlyList<InstructionItem> items)
	{
		var json = new StringBuilder("[");
		for (var i = 0; i < items.Count; i++)
		{
			if (i > 0)
			{
				json.Append(',');
			}

			json.Append("{\"key\":");
			AppendJsonString(json, items[i].Key);
			json.Append(",\"kind\":");
			AppendJsonString(json, items[i].Kind.ToWireName());
			json.Append(",\"body\":");
			AppendJsonString(json, items[i].Body);
			json.Append('}');
		}

		json.Append(']');
		return json.ToString();
	}

	/// <summary>The path below the plugin folder of the source file of each key, for example <c>skill/tdd</c> to <c>skills/tdd/SKILL.md</c>. Agents are included.</summary>
	public static IReadOnlyDictionary<string, string> SourcePaths(IEnumerable<InstructionSourceFile> files)
	{
		ArgumentNullException.ThrowIfNull(files);
		var byPath = files.ToDictionary(file => file.Path, file => file.Content, StringComparer.Ordinal);
		var paths = DeriveSkillDocuments(byPath).ToDictionary(document => document.Key, document => document.Path, StringComparer.Ordinal);
		foreach (var agent in Agents)
		{
			paths[agent.Key] = agent.Path;
		}

		return paths;
	}

	/// <summary>The path of a new fragment below the plugin folder: <c>fragment/tdd/notes</c> gives <c>skills/tdd/notes.md</c>.</summary>
	public static string FragmentPath(string key) => SkillsFolder + key["fragment/".Length..] + ".md";

	private sealed record Document(string Path, string Key, InstructionKind Kind, string Content);

	private static List<Document> DeriveSkillDocuments(Dictionary<string, string> byPath)
	{
		var relativePaths = byPath.Keys
			.Where(path => path.StartsWith(SkillsFolder, StringComparison.Ordinal) && path.EndsWith(".md", StringComparison.Ordinal))
			.Select(path => path[SkillsFolder.Length..])
			.Order(StringComparer.Ordinal)
			.ToList();
		var skillNames = relativePaths.Where(path => path.EndsWith("/SKILL.md", StringComparison.Ordinal) && path.IndexOf('/') == path.Length - "/SKILL.md".Length)
			.Select(path => path[..path.IndexOf('/')]).ToHashSet(StringComparer.Ordinal);
		if (skillNames.Count == 0)
		{
			throw new InstructionException("No instruction skills found.");
		}

		return relativePaths.Select(relative =>
		{
			var separator = relative.IndexOf('/');
			var isSkill = separator > 0 && relative == $"{relative[..separator]}/SKILL.md" && skillNames.Contains(relative[..separator]);
			return new Document(
				SkillsFolder + relative,
				isSkill ? $"skill/{relative[..separator]}" : $"fragment/{relative[..^".md".Length].ToLowerInvariant()}",
				isSkill ? InstructionKind.Skill : InstructionKind.Fragment,
				byPath[SkillsFolder + relative]);
		}).ToList();
	}

	private static string AppendReferences(string body, string sourcePath, string sourceKey, Dictionary<string, string> keysByPath)
	{
		var references = new List<KeyValuePair<string, string>>();
		var document = Markdown.Parse(body, new MarkdownPipelineBuilder().Build());
		foreach (var link in document.Descendants<LinkInline>())
		{
			var href = link.Url ?? string.Empty;
			if (link.IsImage || AbsoluteUrl().IsMatch(href))
			{
				continue;
			}

			var relativePath = DecodeUriComponent(href.Split('?', '#')[0]);
			if (!relativePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			if (!TryResolve(sourcePath, relativePath, out var targetPath) || !keysByPath.TryGetValue(targetPath, out var key))
			{
				throw new InstructionException($"Instruction reference not found: {sourceKey}: {href}");
			}

			var existing = references.FindIndex(pair => pair.Key == href);
			if (existing >= 0)
			{
				references[existing] = new(href, key);
			}
			else
			{
				references.Add(new(href, key));
			}
		}

		if (references.Count == 0)
		{
			return body;
		}

		var entries = string.Join("\n", references.Select(pair => $"- `{pair.Key}`: `{pair.Value}`."));
		return $"{body.TrimEnd()}\n\n## Referenced Instruction Keys For `{sourceKey}`\n\nUse these exact keys with `instruction_retrieve` when a linked document is required. Keep each key's directory.\n\n{entries}\n";
	}

	/// <summary>Resolves a relative link against the folder of the source. A path that leaves the plugin folder has no target.</summary>
	private static bool TryResolve(string sourcePath, string relativePath, out string targetPath)
	{
		targetPath = string.Empty;
		if (relativePath.StartsWith('/'))
		{
			return false;
		}

		var segments = sourcePath.Split('/').SkipLast(1).ToList();
		foreach (var segment in relativePath.Split('/'))
		{
			if (segment is "" or ".")
			{
				continue;
			}

			if (segment == "..")
			{
				if (segments.Count == 0)
				{
					return false;
				}

				segments.RemoveAt(segments.Count - 1);
			}
			else
			{
				segments.Add(segment);
			}
		}

		targetPath = string.Join('/', segments);
		return true;
	}

	/// <summary>Like <c>decodeURIComponent</c>: a malformed sequence is an error.</summary>
	private static string DecodeUriComponent(string value)
	{
		if (!value.Contains('%'))
		{
			return value;
		}

		var result = new StringBuilder();
		var bytes = new List<byte>();
		for (var i = 0; i < value.Length; i++)
		{
			if (value[i] != '%')
			{
				FlushBytes(result, bytes);
				result.Append(value[i]);
				continue;
			}

			if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2]))
			{
				throw new InstructionException("URI malformed");
			}

			bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
			i += 2;
		}

		FlushBytes(result, bytes);
		return result.ToString();
	}

	private static void FlushBytes(StringBuilder result, List<byte> bytes)
	{
		if (bytes.Count == 0)
		{
			return;
		}

		try
		{
			result.Append(new UTF8Encoding(false, true).GetString([.. bytes]));
		}
		catch (DecoderFallbackException)
		{
			throw new InstructionException("URI malformed");
		}

		bytes.Clear();
	}

	/// <summary>The JSON text of a string, as <c>JSON.stringify</c> writes it.</summary>
	public static string JsonString(string value)
	{
		var json = new StringBuilder();
		AppendJsonString(json, value);
		return json.ToString();
	}

	private static void AppendJsonString(StringBuilder json, string value)
	{
		json.Append('"');
		for (var i = 0; i < value.Length; i++)
		{
			var c = value[i];
			switch (c)
			{
				case '"': json.Append("\\\""); break;
				case '\\': json.Append("\\\\"); break;
				case '\b': json.Append("\\b"); break;
				case '\f': json.Append("\\f"); break;
				case '\n': json.Append("\\n"); break;
				case '\r': json.Append("\\r"); break;
				case '\t': json.Append("\\t"); break;
				default:
					var isLoneSurrogate = char.IsHighSurrogate(c) ? i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]) : char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(value[i - 1]));
					if (c < 0x20 || isLoneSurrogate)
					{
						json.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
					}
					else
					{
						json.Append(c);
					}

					break;
			}
		}

		json.Append('"');
	}

	[GeneratedRegex(@"^[a-z][a-z\d+.-]*:|^//", RegexOptions.IgnoreCase)]
	private static partial Regex AbsoluteUrl();
}
