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

	public static bool IsValid([NotNullWhen(true)] string? slug) =>
		slug is not null
		&& !string.Equals(slug, ReservedDefault, StringComparison.Ordinal)
		&& Pattern().IsMatch(slug)
		&& !Guid.TryParse(slug, out _);

	/// <summary>The default database name of a dedicated tenant with <paramref name="slug"/>.</summary>
	public static string DefaultDatabaseName(string slug) => "agent_logbook_tenant_" + slug;

	[GeneratedRegex("^[a-z0-9][a-z0-9-]{0,41}\\z")]
	private static partial Regex Pattern();
}
