namespace AgentLogbook.Core.ProjectIdentity;

/// <summary>The input that decided a project identity.</summary>
public enum ProjectIdentitySource
{
	Option,
	Environment,
	Map,
}

/// <summary>A resolved project identity and the input that supplied it. <paramref name="MatchedPath"/> is the folder of the map that held the working folder; it is set only for <see cref="ProjectIdentitySource.Map"/>.</summary>
public readonly record struct ProjectIdentityResolution(string Identity, ProjectIdentitySource Source, string? MatchedPath = null)
{
	/// <summary>The source name used in CLI output.</summary>
	public string SourceName => Source switch
	{
		ProjectIdentitySource.Option => "option",
		ProjectIdentitySource.Environment => "environment",
		ProjectIdentitySource.Map => "map",
		_ => throw new InvalidOperationException($"Unknown project identity source {Source}."),
	};
}
