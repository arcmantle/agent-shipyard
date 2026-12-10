using System.Reflection;
using System.Text;

namespace AgentLogbook.Instructions;

/// <summary>
/// The instruction sources of <c>logbook-net/plugin</c>, embedded in this assembly. The tool and the API read the same
/// copy. No build step generates it and Bun is not needed.
/// </summary>
public static class EmbeddedInstructions
{
	private const string Prefix = "plugin/";

	private static readonly Lazy<IReadOnlyList<InstructionSourceFile>> SourceFiles = new(Load);

	/// <summary>All embedded Markdown files, as <c>skills/...</c>, <c>agents/...</c> and <c>README.md</c>, in path order.</summary>
	public static IReadOnlyList<InstructionSourceFile> Files => SourceFiles.Value;

	/// <summary>The text of the plugin README.</summary>
	public static string PluginReadme => Files.Single(file => file.Path == "README.md").Content;

	/// <summary>The release bundle for a tool version, or the development bundle (<c>&lt;version&gt;-dev.&lt;sha256&gt;</c>).</summary>
	/// <exception cref="InstructionException">A link target is missing or a key is not valid.</exception>
	public static InstructionBundle CreateBundle(string version, bool development = false) =>
		InstructionBuilder.Build(Files.Where(file => file.Path != "README.md"), version, development);

	private static IReadOnlyList<InstructionSourceFile> Load()
	{
		var assembly = typeof(EmbeddedInstructions).Assembly;
		return
		[
			.. assembly.GetManifestResourceNames()
				.Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
				.Order(StringComparer.Ordinal)
				.Select(name =>
				{
					using var stream = assembly.GetManifestResourceStream(name)!;
					using var buffer = new MemoryStream();
					stream.CopyTo(buffer);
					// GetString keeps a byte order mark as a character, like the TypeScript read.
					return new InstructionSourceFile(name[Prefix.Length..].Replace('\\', '/'), Encoding.UTF8.GetString(buffer.ToArray()));
				})
		];
	}
}
