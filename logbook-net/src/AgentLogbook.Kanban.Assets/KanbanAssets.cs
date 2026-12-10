using System.Reflection;

namespace AgentLogbook.Kanban.Assets;

/// <summary>One embedded Kanban file: its bytes and the content type that the server sends.</summary>
public sealed record KanbanAsset(string Path, byte[] Content, string ContentType);

/// <summary>
/// The built Kanban web client. The files are embedded resources named <c>kanban/&lt;path&gt;</c>.
/// A path is looked up by its exact name, so a request can never leave the embedded files.
/// </summary>
public static class KanbanAssets
{
	public const string EntryPoint = "index.html";

	private const string Prefix = "kanban/";

	private static readonly Assembly Source = typeof(KanbanAssets).Assembly;

	// The build names a resource with the separator of the platform. The lookup uses the name with "/" on every platform.
	private static readonly Dictionary<string, string> ResourceNames =
		Source.GetManifestResourceNames().ToDictionary(name => name.Replace('\\', '/'), StringComparer.Ordinal);

	/// <summary>Finds an asset by its request path, for example <c>/assets/index-abc.js</c>. The root path <c>/</c> is the entry point.</summary>
	public static KanbanAsset? Find(string requestPath)
	{
		var relative = requestPath.TrimStart('/');
		if (relative.Length == 0)
		{
			relative = EntryPoint;
		}

		if (!ResourceNames.TryGetValue(Prefix + relative.Replace('\\', '/'), out var resourceName))
		{
			return null;
		}

		using var stream = Source.GetManifestResourceStream(resourceName)!;

		using var buffer = new MemoryStream();
		stream.CopyTo(buffer);
		return new KanbanAsset(relative, buffer.ToArray(), ContentTypeOf(relative));
	}

	/// <summary>The entry point, or null when the package holds no build output.</summary>
	public static KanbanAsset? FindEntryPoint() => Find("/");

	public static string ContentTypeOf(string path) => Path.GetExtension(path) switch
	{
		".html" => "text/html; charset=utf-8",
		".js" => "text/javascript; charset=utf-8",
		".css" => "text/css; charset=utf-8",
		".svg" => "image/svg+xml",
		_ => "application/octet-stream",
	};
}
