using System.Text.RegularExpressions;

namespace AgentLogbook.Core.Search;

/// <summary>How close the code of a completed issue is to the code of the reader. The order of the cases is the order of search ranking.</summary>
public enum CodeCompatibility
{
	ExactCommit,
	ExactVersion,
	SameMinorVersion,
	SameMajorVersion,
	DifferentMajorVersion,
	Unknown,
}

/// <summary>The workspace of the reader, as a search request carries it. Any diagnostic makes every compatibility unknown.</summary>
public sealed record WorkspaceRetrievalContext(string? RepositoryIdentity, string? CommitSha, string? CalculatedVersion, bool HasDiagnostics);

/// <summary>The completion observation of an issue, as far as the compatibility reads it.</summary>
public sealed record CompletionObservationSource(string? RepositoryIdentity, string? CommitSha, string CalculatedVersionState, string? CalculatedVersion);

public static partial class CodeCompatibilityRules
{
	public static CodeCompatibility Get(CompletionObservationSource observation, WorkspaceRetrievalContext context)
	{
		ArgumentNullException.ThrowIfNull(observation);
		ArgumentNullException.ThrowIfNull(context);
		if (context.HasDiagnostics || context.RepositoryIdentity is null || observation.RepositoryIdentity != context.RepositoryIdentity)
		{
			return CodeCompatibility.Unknown;
		}

		if (context.CommitSha is not null && observation.CommitSha == context.CommitSha)
		{
			return CodeCompatibility.ExactCommit;
		}

		if (context.CalculatedVersion is null || observation.CalculatedVersionState != "available" || observation.CalculatedVersion is null)
		{
			return CodeCompatibility.Unknown;
		}

		if (observation.CalculatedVersion == context.CalculatedVersion)
		{
			return CodeCompatibility.ExactVersion;
		}

		if (ParseVersion(observation.CalculatedVersion) is not { } observed || ParseVersion(context.CalculatedVersion) is not { } current)
		{
			return CodeCompatibility.Unknown;
		}

		if (observed.Major != current.Major)
		{
			return CodeCompatibility.DifferentMajorVersion;
		}

		return observed.Minor == current.Minor ? CodeCompatibility.SameMinorVersion : CodeCompatibility.SameMajorVersion;
	}

	/// <summary>The wire name of a compatibility, as the TypeScript release writes it.</summary>
	public static string ToWire(CodeCompatibility compatibility) => compatibility switch
	{
		CodeCompatibility.ExactCommit => "exact-commit",
		CodeCompatibility.ExactVersion => "exact-version",
		CodeCompatibility.SameMinorVersion => "same-minor-version",
		CodeCompatibility.SameMajorVersion => "same-major-version",
		CodeCompatibility.DifferentMajorVersion => "different-major-version",
		_ => "unknown",
	};

	private static (double Major, double Minor)? ParseVersion(string value)
	{
		var match = VersionPattern().Match(value);
		return match.Success ? (double.Parse(match.Groups["major"].Value, System.Globalization.CultureInfo.InvariantCulture), double.Parse(match.Groups["minor"].Value, System.Globalization.CultureInfo.InvariantCulture)) : null;
	}

	[GeneratedRegex(@"^(?<major>0|[1-9][0-9]*)\.(?<minor>0|[1-9][0-9]*)\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z", RegexOptions.None)]
	private static partial Regex VersionPattern();
}
