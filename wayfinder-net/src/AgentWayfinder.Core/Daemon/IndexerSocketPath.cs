using System.Security.Cryptography;
using System.Text;
using AgentWayfinder.Core.Configuration;

namespace AgentWayfinder.Core.Daemon;

internal static class IndexerSocketPath
{
	// macOS sockaddr_un.sun_path holds 104 bytes including NUL; Linux and Windows hold 108 bytes.
	internal const int MaxUnixSocketPathBytes = 100;

	public static string CanonicalEndpoint(string workspaceRoot)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		var fullRoot = Path.GetFullPath(workspaceRoot);
		return Path.Combine(WayfinderPaths.Directory(fullRoot), WayfinderPaths.EndpointFileName);
	}

	public static string Resolve(string workspaceRoot)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		var fullRoot = Path.GetFullPath(workspaceRoot);
		var canonical = CanonicalEndpoint(fullRoot);
		if (Encoding.UTF8.GetByteCount(canonical) <= MaxUnixSocketPathBytes)
		{
			return canonical;
		}

		var hash = ComputeShortHash(fullRoot);
		var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		if (!string.IsNullOrEmpty(localAppData))
		{
			var candidate = Path.Combine(localAppData, "wayfinder-sock", $"{hash}.sock");
			if (Encoding.UTF8.GetByteCount(candidate) <= MaxUnixSocketPathBytes)
			{
				return candidate;
			}
		}

		var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (!string.IsNullOrEmpty(userProfile))
		{
			var candidate = Path.Combine(userProfile, ".wf", $"{hash}.sock");
			if (Encoding.UTF8.GetByteCount(candidate) <= MaxUnixSocketPathBytes)
			{
				return candidate;
			}
		}

		return Path.Combine(Path.GetTempPath(), $"wf-{hash}.sock");
	}

	public static string ResolveClientEndpoint(string workspaceRoot, string? endpointOverride = null)
	{
		if (!string.IsNullOrEmpty(endpointOverride))
		{
			return endpointOverride;
		}

		var fullRoot = Path.GetFullPath(workspaceRoot);
		var lockPath = Path.Combine(WayfinderPaths.Directory(fullRoot), WayfinderPaths.LockFileName);
		var fromLock = WorkspaceFileLock.TryReadOwnerEndpoint(lockPath);
		if (!string.IsNullOrEmpty(fromLock))
		{
			return fromLock;
		}

		return Resolve(fullRoot);
	}

	private static string ComputeShortHash(string fullRoot)
	{
		var normalized = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		var bytes = Encoding.UTF8.GetBytes(normalized);
		Span<byte> digest = stackalloc byte[32];
		SHA256.HashData(bytes, digest);
		return Convert.ToHexStringLower(digest[..8]);
	}
}
