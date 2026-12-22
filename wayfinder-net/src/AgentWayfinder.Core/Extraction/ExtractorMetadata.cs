namespace AgentWayfinder.Core.Extraction;

public sealed record ExtractorMetadata(
	string Name,
	string Version,
	IReadOnlyList<string> Extensions)
{
	public void Validate()
	{
		if (string.IsNullOrEmpty(Name))
		{
			throw new ArgumentException("extractor name is empty", nameof(Name));
		}
		if (string.IsNullOrEmpty(Version))
		{
			throw new ArgumentException($"extractor \"{Name}\" version is empty", nameof(Version));
		}
		if (Extensions is null || Extensions.Count == 0)
		{
			throw new ArgumentException($"extractor \"{Name}\" has no supported extensions", nameof(Extensions));
		}

		var seen = new HashSet<string>(Extensions.Count, StringComparer.Ordinal);
		for (var i = 0; i < Extensions.Count; i++)
		{
			var normalized = NormalizeExtension(Extensions[i]);
			if (string.IsNullOrEmpty(normalized))
			{
				throw new ArgumentException($"extractor \"{Name}\" has an empty extension", nameof(Extensions));
			}
			if (!seen.Add(normalized))
			{
				throw new ArgumentException($"extractor \"{Name}\" registers extension \"{normalized}\" more than once", nameof(Extensions));
			}
		}
	}

	public static string NormalizeExtension(string? extension)
	{
		if (string.IsNullOrWhiteSpace(extension))
		{
			return string.Empty;
		}
		var trimmed = extension.Trim().ToLowerInvariant();
		return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
	}

	public static string GetExtension(string path) =>
		NormalizeExtension(Path.GetExtension(path));
}
