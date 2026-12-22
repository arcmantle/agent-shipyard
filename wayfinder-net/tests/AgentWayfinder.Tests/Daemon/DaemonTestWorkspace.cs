using AgentWayfinder.Core.Daemon;

namespace AgentWayfinder.Tests.Daemon;

internal sealed class DaemonTestWorkspace : IDisposable
{
	public DaemonTestWorkspace()
	{
		Root = Path.Combine(
			AppContext.BaseDirectory,
			"daemon-tests",
			Guid.NewGuid().ToString("N")[..8]);
		Directory.CreateDirectory(Root);
	}

	public string Root { get; }

	public string WriteFile(string relativePath, string content)
	{
		var fullPath = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
		var parent = Path.GetDirectoryName(fullPath);
		if (!string.IsNullOrEmpty(parent))
		{
			Directory.CreateDirectory(parent);
		}
		File.WriteAllText(fullPath, content);
		return fullPath;
	}

	public void Dispose()
	{
		var resolvedSocket = IndexerSocketPath.Resolve(Root);
		IndexerControlServer.TryDeleteSocketFile(resolvedSocket);

		if (Directory.Exists(Root))
		{
			try
			{
				Directory.Delete(Root, recursive: true);
			}
			catch (IOException)
			{
				// Best-effort cleanup.
			}
		}
	}
}
