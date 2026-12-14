using System.Diagnostics.CodeAnalysis;

namespace AgentLogbook.Mcp;

/// <summary>Picks the workspace of an MCP session from the roots that the client lists.</summary>
internal static class WorkspaceRoots
{
	/// <summary>The paths of the roots that are <c>file:</c> URIs, in the order of the host.</summary>
	public static IReadOnlyList<string> SelectAll(IEnumerable<string> rootUris) =>
		[.. rootUris.Select(uri => TryFilePath(uri, out var path) ? path : null).OfType<string>()];

	private static bool TryFilePath(string uri, [NotNullWhen(true)] out string? path)
	{
		path = null;
		if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
		{
			return false;
		}

		path = parsed.LocalPath;
		return true;
	}
}
