namespace AgentLogbook.SiteAssets;

/// <summary>One file of the built website. <paramref name="Path"/> is the path below the site root, for example <c>assets/index-ABC.js</c>.</summary>
public sealed record SiteAsset(string Path, string ContentType, byte[] Content)
{
	/// <summary>The entry page is never cached. A file in <c>assets/</c> has a hash in its name, so a client can keep it. Any other file may change without a new name.</summary>
	public string CacheControl => Path.StartsWith("assets/", StringComparison.Ordinal) ? "public, max-age=31536000, immutable" : "no-store";
}

/// <summary>The website that <c>web/site</c> builds, embedded in this assembly by <c>tools/export-site-assets.ts</c>.</summary>
public static class EmbeddedSite
{
	public const string EntryPath = "index.html";

	private const string ResourcePrefix = "site/";

	private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.Ordinal)
	{
		[".css"] = "text/css; charset=utf-8",
		[".html"] = "text/html; charset=utf-8",
		[".ico"] = "image/x-icon",
		[".js"] = "text/javascript; charset=utf-8",
		[".json"] = "application/json; charset=utf-8",
		[".png"] = "image/png",
		[".svg"] = "image/svg+xml",
		[".webmanifest"] = "application/manifest+json; charset=utf-8",
		[".woff2"] = "font/woff2",
	};

	private static readonly Lazy<IReadOnlyDictionary<string, SiteAsset>> Assets = new(Load);

	/// <summary>The files of the site, by path below the site root.</summary>
	public static IReadOnlyCollection<SiteAsset> All => [.. Assets.Value.Values];

	/// <summary>The file that a request path names. The root path names the entry page. A path with a leading slash is read as a path below the root.</summary>
	public static bool TryGet(string? requestPath, out SiteAsset asset)
	{
		var path = requestPath is null or "" or "/" ? EntryPath : requestPath.TrimStart('/');
		return Assets.Value.TryGetValue(path, out asset!);
	}

	private static Dictionary<string, SiteAsset> Load()
	{
		var assembly = typeof(EmbeddedSite).Assembly;
		var assets = new Dictionary<string, SiteAsset>(StringComparer.Ordinal);
		foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
		{
			var path = name[ResourcePrefix.Length..].Replace('\\', '/');
			using var stream = assembly.GetManifestResourceStream(name)!;
			using var buffer = new MemoryStream();
			stream.CopyTo(buffer);
			var contentType = ContentTypes.GetValueOrDefault(System.IO.Path.GetExtension(path), "application/octet-stream");
			assets[path] = new SiteAsset(path, contentType, buffer.ToArray());
		}

		return assets;
	}
}
