using System.Collections.Frozen;
using System.Security.Cryptography;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.ProjectGroups;

/// <summary>Stored tenant-scoped project group with its ordered member project IDs.</summary>
public sealed record ProjectGroupRecord(
	string Id,
	string Name,
	string? Description,
	string Color,
	string Icon,
	int SortOrder,
	IReadOnlyList<string> ProjectIds,
	string CreatedAt,
	string UpdatedAt,
	string? CustomIconHash = null,
	string? ParentGroupId = null);

/// <summary>Stored binary payload for a project group's uploaded custom icon.</summary>
public sealed record ProjectGroupCustomIcon(
	string ContentType,
	byte[] Bytes,
	string Hash);

/// <summary>Result of removing a project group's custom icon.</summary>
public sealed record ProjectGroupCustomIconDeleteResult(
	ProjectGroupRecord Group,
	bool Removed);

/// <summary>Parameters for creating a tenant-scoped project group.</summary>
public sealed record CreateProjectGroupRequest
{
	public required string Name { get; init; }

	public string? Description { get; init; }

	public string? Color { get; init; }

	public string? Icon { get; init; }

	public int SortOrder { get; init; }

	public string? ParentGroupId { get; init; }
}

/// <summary>Parameters for editing an existing tenant-scoped project group.</summary>
public sealed record EditProjectGroupRequest
{
	public string? Name { get; init; }

	public string? Description { get; init; }

	public bool ClearDescription { get; init; }

	public string? Color { get; init; }

	public string? Icon { get; init; }

	public int? SortOrder { get; init; }

	public string? ParentGroupId { get; init; }

	public bool ClearParentGroup { get; init; }
}

/// <summary>A project group request that the rules or data do not allow. The message is safe to show to the caller.</summary>
public sealed class ProjectGroupException(string message) : RpcDomainException(message);

/// <summary>Curated icon keys, curated theme-safe accent color tokens, and validation rules for project groups.</summary>
public static class ProjectGroupContract
{
	public const string DefaultIcon = "layers";

	public const string DefaultColor = "slate";

	/// <summary>Maximum allowed size in bytes for an uploaded custom project group icon (1 MB).</summary>
	public const int MaxCustomIconBytes = 1024 * 1024;

	/// <summary>Allowed safe raster image media types and their canonical file extensions for custom project group icons.</summary>
	public static IReadOnlyDictionary<string, string> AllowedCustomIconContentTypes { get; } =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["image/png"] = ".png",
			["image/jpeg"] = ".jpg",
			["image/webp"] = ".webp",
			["image/gif"] = ".gif",
			["image/avif"] = ".avif",
		}.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

	/// <summary>Curated theme-safe accent color tokens that keep expanded group panels legible in light and dark themes.</summary>
	public static IReadOnlyList<string> CuratedColors { get; } =
	[
		"slate",
		"blue",
		"indigo",
		"violet",
		"purple",
		"pink",
		"rose",
		"red",
		"orange",
		"amber",
		"yellow",
		"lime",
		"green",
		"emerald",
		"teal",
		"cyan",
		"sky",
	];

	/// <summary>Wide curated Lucide icon keys allowed for project groups, defaulting to <see cref="DefaultIcon"/>.</summary>
	public static IReadOnlyList<string> CuratedIcons { get; } =
	[
		"layers",
		"folder",
		"folder-kanban",
		"anchor",
		"ship",
		"rocket",
		"compass",
		"navigation",
		"map",
		"map-pin",
		"globe",
		"cloud",
		"server",
		"database",
		"hard-drive",
		"cpu",
		"terminal",
		"code",
		"file-code",
		"git-branch",
		"network",
		"workflow",
		"blocks",
		"boxes",
		"package",
		"puzzle",
		"layout-grid",
		"wrench",
		"hammer",
		"sliders-horizontal",
		"settings",
		"shield",
		"lock",
		"key",
		"bug",
		"flask-conical",
		"microscope",
		"atom",
		"dna",
		"telescope",
		"radar",
		"satellite",
		"bot",
		"brain",
		"sparkles",
		"lightbulb",
		"zap",
		"flame",
		"star",
		"gem",
		"crown",
		"award",
		"target",
		"crosshair",
		"flag",
		"tag",
		"bookmark",
		"archive",
		"inbox",
		"briefcase",
		"building-2",
		"users",
		"user-cog",
		"message-square",
		"send",
		"bell",
		"book-open",
		"book-text",
		"library",
		"scroll-text",
		"file-text",
		"list-todo",
		"list-tree",
		"drafting-compass",
		"palette",
		"gauge",
		"activity",
		"bar-chart-3",
		"pie-chart",
		"trending-up",
		"wallet",
		"shopping-bag",
		"truck",
		"clock",
		"calendar",
		"heart",
		"leaf",
		"trees",
		"mountain",
		"sun",
		"moon",
		"umbrella",
		"coffee",
		"music",
		"camera",
		"film",
		"gamepad-2",
		"headphones",
		"radio",
		"wifi",
		"plug",
	];

	private static readonly FrozenSet<string> ColorSet = CuratedColors.ToFrozenSet(StringComparer.Ordinal);
	private static readonly FrozenSet<string> IconSet = CuratedIcons.ToFrozenSet(StringComparer.Ordinal);

	/// <summary>Returns true when <paramref name="color"/> is an exact curated accent color token.</summary>
	public static bool IsColor(string color) => ColorSet.Contains(color);

	/// <summary>Returns true when <paramref name="icon"/> is an exact curated Lucide icon key.</summary>
	public static bool IsIcon(string icon) => IconSet.Contains(icon);

	/// <summary>Validates and trims a required project group name.</summary>
	/// <exception cref="ProjectGroupException">The name is missing or blank.</exception>
	public static string NormalizeName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new ProjectGroupException("Project group name is required.");
		}

		return name.Trim();
	}

	/// <summary>Trims an optional project group description and normalizes blank text to null.</summary>
	public static string? NormalizeDescription(string? description)
	{
		if (string.IsNullOrWhiteSpace(description))
		{
			return null;
		}

		return description.Trim();
	}

	/// <summary>Validates and normalizes an optional parent project group UUID.</summary>
	/// <exception cref="ProjectGroupException">The parent group ID is blank or not a valid UUID.</exception>
	public static string? NormalizeParentGroupId(string? parentGroupId)
	{
		if (parentGroupId is null)
		{
			return null;
		}

		var trimmed = parentGroupId.Trim();
		if (trimmed.Length == 0 || !Guid.TryParse(trimmed, out var parsed))
		{
			throw new ProjectGroupException(
				trimmed.Length == 0
					? "Parent project group ID must be a valid UUID."
					: $"Parent project group \"{trimmed}\" is not a valid UUID.");
		}

		return parsed.ToString("D");
	}

	/// <summary>Validates and normalizes a curated Lucide icon key, defaulting null to <see cref="DefaultIcon"/>.</summary>
	/// <exception cref="ProjectGroupException">The icon key is blank or not in <see cref="CuratedIcons"/>.</exception>
	public static string NormalizeIcon(string? icon)
	{
		if (icon is null)
		{
			return DefaultIcon;
		}

		var normalized = icon.Trim().ToLowerInvariant();
		if (normalized.Length == 0 || !IconSet.Contains(normalized))
		{
			throw new ProjectGroupException($"Unsupported project group icon \"{icon.Trim()}\".");
		}

		return normalized;
	}

	/// <summary>Validates and normalizes a curated theme-safe accent color token, defaulting null to <see cref="DefaultColor"/>.</summary>
	/// <exception cref="ProjectGroupException">The color token is blank or not in <see cref="CuratedColors"/>.</exception>
	public static string NormalizeColor(string? color)
	{
		if (color is null)
		{
			return DefaultColor;
		}

		var normalized = color.Trim().ToLowerInvariant();
		if (normalized.Length == 0 || !ColorSet.Contains(normalized))
		{
			throw new ProjectGroupException($"Unsupported project group color \"{color.Trim()}\".");
		}

		return normalized;
	}

	/// <summary>Strips media-type parameters, trims, and lowercases a content type string (same normalization pattern as <c>Arcmantle.ThemeStudio</c>).</summary>
	public static string NormalizeMediaType(string? contentType)
	{
		if (string.IsNullOrWhiteSpace(contentType))
		{
			return "";
		}

		var semicolon = contentType.IndexOf(';', StringComparison.Ordinal);
		var raw = semicolon >= 0 ? contentType[..semicolon] : contentType;
		return raw.Trim().ToLowerInvariant();
	}

	/// <summary>Returns true when <paramref name="contentType"/> normalizes to an allowed raster custom icon media type.</summary>
	public static bool IsCustomIconContentType(string? contentType) =>
		AllowedCustomIconContentTypes.ContainsKey(NormalizeMediaType(contentType));

	/// <summary>Validates and normalizes a custom icon MIME type.</summary>
	/// <exception cref="ProjectGroupException">The MIME type is missing or not in <see cref="AllowedCustomIconContentTypes"/>.</exception>
	public static string NormalizeCustomIconContentType(string? contentType)
	{
		var normalized = NormalizeMediaType(contentType);
		if (!AllowedCustomIconContentTypes.ContainsKey(normalized))
		{
			throw new ProjectGroupException("Unsupported custom icon format. Use PNG, JPEG, WebP, GIF, or AVIF.");
		}

		return normalized;
	}

	/// <summary>Returns the canonical file extension for an allowed custom icon MIME type.</summary>
	/// <exception cref="ProjectGroupException">The MIME type is not in <see cref="AllowedCustomIconContentTypes"/>.</exception>
	public static string GetCustomIconExtension(string? contentType)
	{
		var normalized = NormalizeMediaType(contentType);
		if (!AllowedCustomIconContentTypes.TryGetValue(normalized, out var extension))
		{
			throw new ProjectGroupException("Unsupported custom icon format. Use PNG, JPEG, WebP, GIF, or AVIF.");
		}

		return extension;
	}

	/// <summary>Computes the lowercase 64-character SHA-256 hex digest of custom icon bytes.</summary>
	public static string ComputeCustomIconHash(byte[] bytes)
	{
		ArgumentNullException.ThrowIfNull(bytes);
		return Convert.ToHexStringLower(SHA256.HashData(bytes));
	}

	/// <summary>Validates a custom icon upload (allowed raster MIME type, non-empty, max 1 MB) and computes its SHA-256 hash.</summary>
	/// <exception cref="ProjectGroupException">The media type, emptiness, or size fails validation.</exception>
	public static ProjectGroupCustomIcon ValidateCustomIcon(string? contentType, byte[]? bytes)
	{
		var normalizedContentType = NormalizeCustomIconContentType(contentType);
		if (bytes is null || bytes.Length == 0)
		{
			throw new ProjectGroupException("Custom icon image data is required.");
		}

		if (bytes.Length > MaxCustomIconBytes)
		{
			throw new ProjectGroupException("Custom icon exceeds maximum allowed size (1 MB).");
		}

		return new ProjectGroupCustomIcon(normalizedContentType, bytes, ComputeCustomIconHash(bytes));
	}
}
