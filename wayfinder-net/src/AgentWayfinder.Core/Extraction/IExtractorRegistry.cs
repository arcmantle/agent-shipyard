using System.Diagnostics.CodeAnalysis;

namespace AgentWayfinder.Core.Extraction;

public interface IExtractorRegistry
{
	bool TryGetForPath(string path, [NotNullWhen(true)] out IExtractor? extractor);

	bool TryGetByLanguage(string language, [NotNullWhen(true)] out IExtractor? extractor);

	IReadOnlyList<IExtractor> All { get; }
}

public sealed class ExtractorRegistry : IExtractorRegistry
{
	private readonly Dictionary<string, IExtractor> _byExtension;
	private readonly Dictionary<string, IExtractor> _byLanguage;
	private readonly IExtractor[] _extractors;

	private ExtractorRegistry(
		Dictionary<string, IExtractor> byExtension,
		Dictionary<string, IExtractor> byLanguage,
		IExtractor[] extractors)
	{
		_byExtension = byExtension;
		_byLanguage = byLanguage;
		_extractors = extractors;
	}

	public IReadOnlyList<IExtractor> All => _extractors;

	public static ExtractorRegistry Create(params IExtractor[] extractors)
	{
		ArgumentNullException.ThrowIfNull(extractors);

		var byExtension = new Dictionary<string, IExtractor>(StringComparer.Ordinal);
		var byLanguage = new Dictionary<string, IExtractor>(StringComparer.Ordinal);
		var list = new IExtractor[extractors.Length];

		for (var i = 0; i < extractors.Length; i++)
		{
			var registered = extractors[i] ?? throw new ArgumentException("extractor is null", nameof(extractors));
			var metadata = registered.Metadata;
			metadata.Validate();
			_ = registered.Vocabulary;

			if (!byLanguage.TryAdd(metadata.Name, registered))
			{
				throw new ArgumentException($"extractor language \"{metadata.Name}\" is registered more than once", nameof(extractors));
			}

			for (var j = 0; j < metadata.Extensions.Count; j++)
			{
				var normalized = ExtractorMetadata.NormalizeExtension(metadata.Extensions[j]);
				if (byExtension.TryGetValue(normalized, out var existing))
				{
					throw new ArgumentException(
						$"extension \"{normalized}\" is registered by both \"{existing.Metadata.Name}\" and \"{metadata.Name}\"",
						nameof(extractors));
				}
				byExtension[normalized] = registered;
			}

			list[i] = registered;
		}

		return new ExtractorRegistry(byExtension, byLanguage, list);
	}

	public bool TryGetForPath(string path, [NotNullWhen(true)] out IExtractor? extractor) =>
		_byExtension.TryGetValue(ExtractorMetadata.GetExtension(path), out extractor);

	public bool TryGetByLanguage(string language, [NotNullWhen(true)] out IExtractor? extractor) =>
		_byLanguage.TryGetValue(language, out extractor);
}
