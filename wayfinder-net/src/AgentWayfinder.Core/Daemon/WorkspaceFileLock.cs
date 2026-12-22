using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using AgentWayfinder.Core.Configuration;
using Microsoft.Win32.SafeHandles;

namespace AgentWayfinder.Core.Daemon;

public sealed partial class WorkspaceFileLock : IWorkspaceFileLock
{
	private const int LockEx = 2;
	private const int LockNb = 4;
	private const int LockUn = 8;
	private const int UnixOReadOnly = 0x0000;
	private const int UnixOReadWrite = 0x0002;
	private const int MacOsOCloExec = 0x01000000;
	private const int LinuxOCloExec = 0x00080000;
	private const int UnixEintr = 4;
	private const int MacOsEWouldBlock = 35;
	private const int LinuxEWouldBlock = 11;
	private const long WindowsLockOffset = 1L << 30;
	private const int WindowsErrorLockViolationHResult = unchecked((int)0x80070021);

	private FileStream? _stream;
	private bool _disposed;

	private WorkspaceFileLock(FileStream stream, string lockPath, string endpoint)
	{
		_stream = stream;
		LockPath = lockPath;
		Endpoint = endpoint;
	}

	public string LockPath { get; }

	public string Endpoint { get; }

	public static WorkspaceFileLock Acquire(string workspaceRoot) =>
		Acquire(workspaceRoot, endpointOverride: null);

	public static WorkspaceFileLock Acquire(string workspaceRoot, string? endpointOverride)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);

		var fullRoot = Path.GetFullPath(workspaceRoot);
		var statePath = WayfinderPaths.EnsureDirectory(fullRoot);
		var lockPath = Path.Combine(statePath, WayfinderPaths.LockFileName);
		var endpoint = !string.IsNullOrEmpty(endpointOverride)
			? endpointOverride
			: IndexerSocketPath.Resolve(fullRoot);

		var stream = OpenLockStream(lockPath);
		var locked = false;
		try
		{
			if (!TryAcquireOsLock(stream))
			{
				var existingEndpoint = ReadActiveOwnerEndpoint(stream, endpoint);
				stream.Dispose();
				throw new ExistingIndexerOwnerException(existingEndpoint, isEndpoint: true);
			}

			locked = true;
			WriteOwnerMetadata(stream, endpoint);
			return new WorkspaceFileLock(stream, lockPath, endpoint);
		}
		catch
		{
			if (locked)
			{
				TryReleaseOsLock(stream);
			}
			stream.Dispose();
			throw;
		}
	}

	internal static bool IsLockHeld(string lockPath)
	{
		if (!File.Exists(lockPath))
		{
			return false;
		}

		try
		{
			using var stream = OpenLockStream(lockPath);
			if (!TryAcquireOsLock(stream))
			{
				return true;
			}

			TryReleaseOsLock(stream);
			return false;
		}
		catch (IOException)
		{
			return true;
		}
	}

	internal static string? TryReadOwnerEndpoint(string lockPath) =>
		TryReadOwnerMetadata(lockPath)?.Endpoint is { Length: > 0 } endpoint ? endpoint : null;

	internal static LockOwnerMetadata? TryReadOwnerMetadata(string lockPath)
	{
		if (!File.Exists(lockPath))
		{
			return null;
		}

		try
		{
			using var stream = OpenReadOnlyStream(lockPath);
			if (stream.Length == 0)
			{
				return null;
			}

			return JsonSerializer.Deserialize(stream, DaemonJsonContext.Default.LockOwnerMetadata);
		}
		catch (IOException)
		{
			return null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;

		var stream = Interlocked.Exchange(ref _stream, null);
		if (stream is null)
		{
			return;
		}

		try
		{
			TryReleaseOsLock(stream);
		}
		finally
		{
			stream.Dispose();
			GC.KeepAlive(this);
		}
	}

	private static FileStream OpenLockStream(string lockPath)
	{
		if (OperatingSystem.IsWindows())
		{
			var options = new FileStreamOptions
			{
				Mode = FileMode.OpenOrCreate,
				Access = FileAccess.ReadWrite,
				Share = FileShare.ReadWrite,
			};
			return new FileStream(lockPath, options);
		}

		// On Unix, .NET FileStream acquires a shared flock during open(), which conflicts with an
		// active exclusive flock and prevents reading owner metadata on contention. Ensure the file
		// exists and open via POSIX open(2) directly without O_CREAT (non-variadic ABI safe).
		EnsureUnixLockFileExists(lockPath);
		return OpenUnixStream(lockPath, UnixOReadWrite, FileAccess.ReadWrite);
	}

	private static FileStream OpenReadOnlyStream(string lockPath)
	{
		if (OperatingSystem.IsWindows())
		{
			return new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		}

		return OpenUnixStream(lockPath, UnixOReadOnly, FileAccess.Read);
	}

	[UnsupportedOSPlatform("windows")]
	private static void EnsureUnixLockFileExists(string lockPath)
	{
		if (File.Exists(lockPath))
		{
			return;
		}

		try
		{
			var options = new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.ReadWrite,
				Share = FileShare.ReadWrite,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
			};
			using var created = new FileStream(lockPath, options);
		}
		catch (IOException) when (File.Exists(lockPath))
		{
			// Created concurrently by another owner.
		}
	}

	private static FileStream OpenUnixStream(string lockPath, int accessFlags, FileAccess fileAccess)
	{
		var cloExec = OperatingSystem.IsMacOS() ? MacOsOCloExec : LinuxOCloExec;
		var flags = accessFlags | cloExec;
		while (true)
		{
			var fd = UnixOpen(lockPath, flags);
			if (fd >= 0)
			{
				var handle = new SafeFileHandle((nint)fd, ownsHandle: true);
				try
				{
					return new FileStream(handle, fileAccess);
				}
				catch
				{
					handle.Dispose();
					throw;
				}
			}

			var errno = Marshal.GetLastPInvokeError();
			if (errno == UnixEintr)
			{
				continue;
			}

			throw new IOException($"open workspace indexer lock \"{lockPath}\" failed with errno {errno}");
		}
	}

	private static string ReadActiveOwnerEndpoint(FileStream stream, string fallbackEndpoint)
	{
		stream.Seek(0, SeekOrigin.Begin);
		if (stream.Length == 0)
		{
			return fallbackEndpoint;
		}

		try
		{
			var metadata = JsonSerializer.Deserialize(stream, DaemonJsonContext.Default.LockOwnerMetadata);
			return !string.IsNullOrEmpty(metadata?.Endpoint) ? metadata.Endpoint : fallbackEndpoint;
		}
		catch (JsonException ex)
		{
			throw new InvalidDataException($"read active workspace indexer identity: {ex.Message}", ex);
		}
	}

	private static void WriteOwnerMetadata(FileStream stream, string endpoint)
	{
		var payload = JsonSerializer.SerializeToUtf8Bytes(
			new LockOwnerMetadata
			{
				Endpoint = endpoint,
				Pid = Environment.ProcessId,
			},
			DaemonJsonContext.Default.LockOwnerMetadata);

		stream.SetLength(0);
		stream.Seek(0, SeekOrigin.Begin);
		stream.Write(payload);
		stream.Flush();
	}

	private static bool TryAcquireOsLock(FileStream stream)
	{
		if (OperatingSystem.IsWindows())
		{
			try
			{
				stream.Lock(WindowsLockOffset, 1);
				return true;
			}
			catch (IOException ex) when (ex.HResult == WindowsErrorLockViolationHResult)
			{
				return false;
			}
		}

		return TryAcquireUnixFlock(stream.SafeFileHandle);
	}

	private static void TryReleaseOsLock(FileStream stream)
	{
		if (OperatingSystem.IsWindows())
		{
			try
			{
				stream.Unlock(WindowsLockOffset, 1);
			}
			catch (IOException)
			{
				// Ignore unlock failures during teardown.
			}
			return;
		}

		TryReleaseUnixFlock(stream.SafeFileHandle);
	}

	private static bool TryAcquireUnixFlock(SafeFileHandle handle)
	{
		var addedRef = false;
		try
		{
			handle.DangerousAddRef(ref addedRef);
			var fd = checked((int)handle.DangerousGetHandle());
			while (true)
			{
				if (UnixFlock(fd, LockEx | LockNb) == 0)
				{
					return true;
				}

				var errno = Marshal.GetLastPInvokeError();
				if (errno == UnixEintr)
				{
					continue;
				}

				if (IsUnixWouldBlock(errno))
				{
					return false;
				}

				throw new IOException($"lock workspace indexer failed with errno {errno}");
			}
		}
		finally
		{
			if (addedRef)
			{
				handle.DangerousRelease();
			}
		}
	}

	private static void TryReleaseUnixFlock(SafeFileHandle handle)
	{
		if (handle.IsInvalid || handle.IsClosed)
		{
			return;
		}

		var addedRef = false;
		try
		{
			handle.DangerousAddRef(ref addedRef);
			var fd = checked((int)handle.DangerousGetHandle());
			while (UnixFlock(fd, LockUn) != 0)
			{
				var errno = Marshal.GetLastPInvokeError();
				if (errno != UnixEintr)
				{
					break;
				}
			}
		}
		finally
		{
			if (addedRef)
			{
				handle.DangerousRelease();
			}
		}
	}

	private static bool IsUnixWouldBlock(int errno) =>
		OperatingSystem.IsMacOS()
			? errno == MacOsEWouldBlock
			: errno is LinuxEWouldBlock or MacOsEWouldBlock;

	[LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
	private static partial int UnixOpen(string path, int flags);

	[LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
	private static partial int UnixFlock(int fd, int operation);
}
