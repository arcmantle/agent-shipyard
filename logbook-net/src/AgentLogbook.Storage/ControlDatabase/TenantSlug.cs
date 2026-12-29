using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace AgentLogbook.Storage.ControlDatabase;

/// <summary>
/// The names of a hosted tenant. A slug has lower case letters, digits and hyphens, and starts with a letter or digit.
/// Its length lets the default dedicated database name fit in a PostgreSQL identifier. A slug cannot look like a
/// tenant ID, because a request names a tenant by ID or slug, and it cannot be the reserved name <c>default</c>.
/// </summary>
public static partial class TenantSlug
{
	public const int MaxLength = 42;

	public const string ReservedDefault = "default";

	public const string PersonalPrefix = "personal-";

	private const string Base32Alphabet = "0123456789abcdefghjkmnpqrstvwxyz";

	public static bool IsValid([NotNullWhen(true)] string? slug) =>
		slug is not null
		&& !string.Equals(slug, ReservedDefault, StringComparison.Ordinal)
		&& Pattern().IsMatch(slug)
		&& !Guid.TryParse(slug, out _);

	/// <summary>The default short slug of a personal tenant: <c>personal-</c> plus six lowercase Crockford Base32 characters of a 32-bit FNV-1a hash of the tenant ID.</summary>
	public static string PersonalSlug(Guid tenantId)
	{
		var id = tenantId.ToString("D");
		var hash = 0x811c9dc5u;
		foreach (var unit in id)
		{
			hash ^= unit;
			hash = unchecked(hash * 0x01000193u);
		}

		Span<char> code = stackalloc char[6];
		for (var index = 5; index >= 0; index--)
		{
			code[index] = Base32Alphabet[(int)(hash & 31)];
			hash >>= 5;
		}

		return string.Concat(PersonalPrefix, code);
	}

	/// <summary>The default database name of a dedicated tenant with <paramref name="slug"/>.</summary>
	public static string DefaultDatabaseName(string slug) => "agent_logbook_tenant_" + slug;

	[GeneratedRegex("^[a-z0-9][a-z0-9-]{0,41}\\z")]
	private static partial Regex Pattern();
}
