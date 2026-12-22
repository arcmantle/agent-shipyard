namespace AgentWayfinder.Core.Discovery;

public sealed record DiscoverOptions(IReadOnlyList<string>? ConfiguredRoots = null)
{
	public static DiscoverOptions Default { get; } = new();
}

public readonly record struct DiscoveredProject(string Id, string Root);

public readonly record struct DiscoveredSource(string Path, string ProjectId);

public sealed record DiscoveryResult(
	IReadOnlyList<DiscoveredProject> Projects,
	IReadOnlyList<DiscoveredSource> Sources);

public interface IWorkspaceDiscoverer
{
	ValueTask<(IReadOnlyList<DiscoveredProject> Projects, int SourceCount)> DiscoverStreamAsync(
		string root,
		DiscoverOptions options,
		Func<DiscoveredSource, CancellationToken, ValueTask> emit,
		CancellationToken cancellationToken);

	DiscoveryResult Discover(string root, DiscoverOptions? options = null);
}
