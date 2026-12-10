using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentLogbook.Storage.Postgres.Instructions;

/// <summary>
/// A semantic version as the <c>semver</c> package of the TypeScript host reads it for release comparison: <c>valid</c> accepts one leading <c>v</c>
/// and surrounding spaces, and rejects a leading zero in a number. The build metadata is read and ignored in the order.
/// </summary>
internal sealed partial class SemanticVersion : IComparable<SemanticVersion>
{
	private const int MaxLength = 256;
	private const long MaxSafeInteger = 9007199254740991;

	private SemanticVersion(long major, long minor, long patch, string[] prerelease)
	{
		Major = major;
		Minor = minor;
		Patch = patch;
		Prerelease = prerelease;
	}

	public long Major { get; }

	public long Minor { get; }

	public long Patch { get; }

	public string[] Prerelease { get; }

	public static SemanticVersion? TryParse(string? text)
	{
		if (text is null || text.Length > MaxLength)
		{
			return null;
		}

		var match = Pattern().Match(text.Trim());
		if (!match.Success
			|| !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
			|| !long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
			|| !long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
			|| major > MaxSafeInteger || minor > MaxSafeInteger || patch > MaxSafeInteger)
		{
			return null;
		}

		var prerelease = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
		return prerelease.All(IsValidIdentifier) ? new SemanticVersion(major, minor, patch, prerelease) : null;
	}

	public int CompareTo(SemanticVersion? other)
	{
		ArgumentNullException.ThrowIfNull(other);
		var numbers = Major.CompareTo(other.Major);
		numbers = numbers != 0 ? numbers : Minor.CompareTo(other.Minor);
		numbers = numbers != 0 ? numbers : Patch.CompareTo(other.Patch);
		if (numbers != 0)
		{
			return numbers;
		}

		// A release is newer than its own prerelease.
		if (Prerelease.Length == 0 || other.Prerelease.Length == 0)
		{
			return other.Prerelease.Length.CompareTo(Prerelease.Length);
		}

		for (var i = 0; i < Math.Max(Prerelease.Length, other.Prerelease.Length); i++)
		{
			if (i >= Prerelease.Length)
			{
				return -1;
			}

			if (i >= other.Prerelease.Length)
			{
				return 1;
			}

			var order = CompareIdentifier(Prerelease[i], other.Prerelease[i]);
			if (order != 0)
			{
				return order;
			}
		}

		return 0;
	}

	public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

	public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

	public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

	public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

	private static bool IsValidIdentifier(string identifier) =>
		identifier.Length > 0 && (!IsNumeric(identifier) || identifier == "0" || identifier[0] != '0') && (!IsNumeric(identifier) || long.TryParse(identifier, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value <= MaxSafeInteger);

	private static bool IsNumeric(string identifier) => identifier.All(char.IsAsciiDigit);

	private static int CompareIdentifier(string left, string right)
	{
		var leftNumeric = IsNumeric(left);
		var rightNumeric = IsNumeric(right);
		if (leftNumeric && rightNumeric)
		{
			return long.Parse(left, CultureInfo.InvariantCulture).CompareTo(long.Parse(right, CultureInfo.InvariantCulture));
		}

		// A numeric identifier is lower than a text identifier.
		return leftNumeric ? -1 : rightNumeric ? 1 : Math.Sign(string.CompareOrdinal(left, right));
	}

	[GeneratedRegex(@"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$")]
	private static partial Regex Pattern();
}
