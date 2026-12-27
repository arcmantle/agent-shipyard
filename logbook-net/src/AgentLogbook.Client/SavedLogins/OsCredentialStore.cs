using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>Reads, writes and deletes secrets by service and account.</summary>
public interface ICredentialStore
{
	Task SetAsync(string service, string account, string secret, CancellationToken cancellationToken = default);

	/// <summary>The secret, or null when none exists for the service and account.</summary>
	Task<string?> GetAsync(string service, string account, CancellationToken cancellationToken = default);

	/// <summary>Removes the secret. It is not an error when none exists.</summary>
	Task DeleteAsync(string service, string account, CancellationToken cancellationToken = default);
}

/// <summary>Thin boundary over the Windows Credential Manager (<c>advapi32.dll</c>) so tests can substitute an in-memory store.</summary>
internal interface IWindowsCredentialApi
{
	void Write(string target, byte[] blob);

	/// <summary>The raw credential blob, or null when no credential exists for <paramref name="target"/>.</summary>
	byte[]? Read(string target);

	/// <summary>Deletes the credential for <paramref name="target"/>. Returns false when none exists.</summary>
	bool Delete(string target);
}

/// <summary>
/// The credential store of the operating system: <c>security</c> on macOS, <c>secret-tool</c> on Linux, and direct <c>advapi32.dll</c> calls to the
/// Windows Credential Manager on Windows. On macOS and Linux, the tool runs from a fixed system path and is never found through PATH, so a program that
/// a user or a project puts in PATH cannot read the secrets; a test sets <see cref="ToolFolderVariable"/> to a folder with fake tools so it never
/// reaches the real store.
/// </summary>
public sealed partial class OsCredentialStore : ICredentialStore
{
	/// <summary>The folder that holds the credential tools instead of the system path. Only tests set it.</summary>
	public const string ToolFolderVariable = "AGENT_LOGBOOK_CREDENTIAL_TOOL_FOLDER";

	private const int NotFoundExitCode = 44;

	/// <summary>
	/// The Windows credential store keeps at most 2560 bytes for one credential. A character takes two bytes there, so a secret is split in parts
	/// of this many characters. The first part has a short header.
	/// </summary>
	internal const int WindowsChunkLength = 1000;

	private readonly Func<string, string?> getEnvironmentVariable;
	private readonly OsPlatform platform;
	private readonly IWindowsCredentialApi windowsApi;

	public OsCredentialStore(Func<string, string?> getEnvironmentVariable)
		: this(getEnvironmentVariable, CurrentPlatform(), null)
	{
	}

	internal OsCredentialStore(Func<string, string?> getEnvironmentVariable, OsPlatform platform, IWindowsCredentialApi? windowsApi = null)
	{
		ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
		this.getEnvironmentVariable = getEnvironmentVariable;
		this.platform = platform;
		this.windowsApi = windowsApi ?? NativeWindowsCredentialApi.Instance;
	}

	internal enum OsPlatform
	{
		MacOs,
		Linux,
		Windows,
	}

	public async Task SetAsync(string service, string account, string secret, CancellationToken cancellationToken = default)
	{
		if (platform == OsPlatform.Windows)
		{
			cancellationToken.ThrowIfCancellationRequested();
			SetWindows(service, account, secret);
			return;
		}

		var result = await RunAsync(Build(CredentialAction.Set, service, account, secret), "store", cancellationToken);
		if (result.ExitCode != 0)
		{
			throw new SavedLoginException($"Failed to store credential \"{service}\"/\"{account}\": {Describe(result)}");
		}
	}

	public async Task<string?> GetAsync(string service, string account, CancellationToken cancellationToken = default)
	{
		if (platform == OsPlatform.Windows)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return GetWindows(service, account);
		}

		var result = await RunAsync(Build(CredentialAction.Get, service, account, null), "read", cancellationToken);
		if (IsNotFound(result))
		{
			return null;
		}

		if (result.ExitCode != 0)
		{
			throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": {Describe(result)}");
		}

		var text = result.Stdout;
		text = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
		return platform == OsPlatform.MacOs ? DecodeMacOsSecret(text) : text;
	}

	/// <summary>
	/// macOS <c>security find-generic-password -w</c> hex-encodes any secret containing a byte outside printable ASCII (such as JSON newlines).
	/// Decode lowercase even-length hex only when its decoded bytes actually contain a byte outside <c>0x20..0x7E</c>, so literal hex secrets stay untouched.
	/// </summary>
	internal static string DecodeMacOsSecret(string text)
	{
		if (text.Length == 0 || (text.Length & 1) != 0)
		{
			return text;
		}

		foreach (var ch in text)
		{
			if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
			{
				return text;
			}
		}

		var bytes = Convert.FromHexString(text);
		var requiresHexEncoding = false;
		foreach (var b in bytes)
		{
			if (b < 0x20 || b > 0x7E)
			{
				requiresHexEncoding = true;
				break;
			}
		}

		return requiresHexEncoding ? Encoding.UTF8.GetString(bytes) : text;
	}

	public async Task DeleteAsync(string service, string account, CancellationToken cancellationToken = default)
	{
		if (platform == OsPlatform.Windows)
		{
			cancellationToken.ThrowIfCancellationRequested();
			DeleteWindows(service, account);
			return;
		}

		var result = await RunAsync(Build(CredentialAction.Delete, service, account, null), "remove", cancellationToken);
		if (IsNotFound(result))
		{
			return;
		}

		if (result.ExitCode != 0)
		{
			throw new SavedLoginException($"Failed to delete credential \"{service}\"/\"{account}\": {Describe(result)}");
		}
	}

	private enum CredentialAction
	{
		Set,
		Get,
		Delete,
	}

	private sealed record ToolCommand(string Tool, IReadOnlyList<string> Arguments, string? Input);

	private sealed record ToolResult(string Stdout, string Stderr, int ExitCode);

	private static string Describe(ToolResult result) => string.IsNullOrWhiteSpace(result.Stderr) ? $"exit code {result.ExitCode}" : result.Stderr.Trim();

	/// <summary>The macOS tool has a not-found exit code. The Linux tool has none, so every failure of a lookup or a clear counts as absent.</summary>
	private bool IsNotFound(ToolResult result) =>
		result.ExitCode != 0 && (platform == OsPlatform.Linux || result.ExitCode == NotFoundExitCode);

	private ToolCommand Build(CredentialAction action, string service, string account, string? secret) => platform switch
	{
		OsPlatform.MacOs => action switch
		{
			CredentialAction.Set => new ToolCommand("security", ["add-generic-password", "-a", account, "-s", service, "-w", secret ?? string.Empty, "-U"], null),
			CredentialAction.Get => new ToolCommand("security", ["find-generic-password", "-a", account, "-s", service, "-w"], null),
			_ => new ToolCommand("security", ["delete-generic-password", "-a", account, "-s", service], null),
		},
		_ => action switch
		{
			CredentialAction.Set => new ToolCommand("secret-tool", ["store", "--label", $"{service} ({account})", "service", service, "account", account], secret),
			CredentialAction.Get => new ToolCommand("secret-tool", ["lookup", "service", service, "account", account], null),
			_ => new ToolCommand("secret-tool", ["clear", "service", service, "account", account], null),
		},
	};

	// On Windows a secret is stored as UTF-16LE parts in Windows Credential Manager. Part 0 is under "service:account" and starts with "<part count>|".
	// Part N (N > 0) is under "partN:service:account".

	private void SetWindows(string service, string account, string secret)
	{
		var target = $"{service}:{account}";
		var parts = SplitSecret(secret);
		for (var index = parts.Count - 1; index >= 0; index--)
		{
			var value = index == 0 ? $"{parts.Count}|{parts[0]}" : parts[index];
			WriteWindowsPart(target, index, value, service, account);
		}

		DeleteParts(target, parts.Count, service, account);
	}

	private string? GetWindows(string service, string account)
	{
		var target = $"{service}:{account}";
		var first = ReadWindowsPart(target, 0, service, account);
		if (first is null)
		{
			return null;
		}

		var separator = first.IndexOf('|');
		if (separator < 1 || !int.TryParse(first.AsSpan(0, separator), out var count) || count < 1)
		{
			throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": the stored value has no part header.");
		}

		var text = new StringBuilder(first[(separator + 1)..]);
		for (var index = 1; index < count; index++)
		{
			text.Append(ReadWindowsPart(target, index, service, account)
				?? throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": part {index} of {count} is missing."));
		}

		return text.ToString();
	}

	/// <summary>Deletes the extra parts first and part 0 last, so a failed delete leaves the header and a second delete finds the rest.</summary>
	private void DeleteWindows(string service, string account)
	{
		var target = $"{service}:{account}";
		DeleteParts(target, 1, service, account);
		_ = DeleteWindowsPart(target, 0, service, account);
	}

	private void WriteWindowsPart(string target, int index, string value, string service, string account)
	{
		try
		{
			windowsApi.Write(PartTarget(target, index), Encoding.Unicode.GetBytes(value));
		}
		catch (Win32Exception exception)
		{
			throw new SavedLoginException($"Failed to store credential \"{service}\"/\"{account}\": {exception.Message}", exception);
		}
	}

	private string? ReadWindowsPart(string target, int index, string service, string account)
	{
		byte[]? blob;
		try
		{
			blob = windowsApi.Read(PartTarget(target, index));
		}
		catch (Win32Exception exception)
		{
			throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": {exception.Message}", exception);
		}

		return blob is null ? null : Encoding.Unicode.GetString(blob);
	}

	private bool DeleteWindowsPart(string target, int index, string service, string account)
	{
		try
		{
			return windowsApi.Delete(PartTarget(target, index));
		}
		catch (Win32Exception exception)
		{
			throw new SavedLoginException($"Failed to delete credential \"{service}\"/\"{account}\": {exception.Message}", exception);
		}
	}

	/// <summary>Deletes the parts from <paramref name="firstIndex"/> on, until a part does not exist.</summary>
	private void DeleteParts(string target, int firstIndex, string service, string account)
	{
		for (var index = firstIndex; DeleteWindowsPart(target, index, service, account); index++)
		{
		}
	}

	private static string PartTarget(string target, int index) => index == 0 ? target : $"part{index}:{target}";

	/// <summary>The secret in parts of <see cref="WindowsChunkLength"/> characters. A pair of surrogate characters is never split.</summary>
	internal static List<string> SplitSecret(string secret)
	{
		var parts = new List<string>();
		var start = 0;
		do
		{
			var length = Math.Min(WindowsChunkLength, secret.Length - start);
			if (length == WindowsChunkLength && char.IsHighSurrogate(secret[start + length - 1]))
			{
				length--;
			}

			parts.Add(secret.Substring(start, length));
			start += length;
		}
		while (start < secret.Length);

		return parts;
	}

	private async Task<ToolResult> RunAsync(ToolCommand command, string verb, CancellationToken cancellationToken)
	{
		var file = FindTool(command.Tool);
		if (file is null)
		{
			throw new CredentialToolUnavailableException(
				$"Cannot {verb} a credential: the \"{command.Tool}\" native OS credential tool is not available on this machine. Install it, then try again.");
		}

		var start = new ProcessStartInfo(file)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = command.Input is not null,
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		foreach (var argument in command.Arguments)
		{
			start.ArgumentList.Add(argument);
		}

		using var process = new Process { StartInfo = start };
		try
		{
			process.Start();
		}
		catch (Win32Exception exception)
		{
			throw new CredentialToolUnavailableException($"Cannot {verb} a credential: the \"{command.Tool}\" tool did not start: {exception.Message}");
		}

		var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
		var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
		if (command.Input is not null)
		{
			try
			{
				await process.StandardInput.WriteAsync(command.Input.AsMemory(), cancellationToken);
				process.StandardInput.Close();
			}
			catch (IOException exception)
			{
				throw new SavedLoginException($"Cannot {verb} a credential: the \"{command.Tool}\" tool stopped before it read the secret.", exception);
			}
		}

		await process.WaitForExitAsync(cancellationToken);
		return new ToolResult(await stdout, await stderr, process.ExitCode);
	}

	/// <summary>The tool file in the test folder when <see cref="ToolFolderVariable"/> is set, otherwise at the fixed system path. A missing file gives null.</summary>
	private string? FindTool(string tool)
	{
		var folder = getEnvironmentVariable(ToolFolderVariable);
		var candidate = string.IsNullOrEmpty(folder) ? SystemToolPath(tool) : Path.Combine(folder, tool);
		return File.Exists(candidate) ? candidate : null;
	}

	private string SystemToolPath(string tool) => platform switch
	{
		OsPlatform.MacOs or OsPlatform.Linux => $"/usr/bin/{tool}",
		_ => throw new UnreachableException(),
	};

	private static OsPlatform CurrentPlatform() =>
		OperatingSystem.IsMacOS() ? OsPlatform.MacOs
		: OperatingSystem.IsWindows() ? OsPlatform.Windows
		: OperatingSystem.IsLinux() ? OsPlatform.Linux
		: throw new SavedLoginException("No native OS credential tool support for this platform.");

	private sealed class NativeWindowsCredentialApi : IWindowsCredentialApi
	{
		public static NativeWindowsCredentialApi Instance { get; } = new();

		public unsafe void Write(string target, byte[] blob)
		{
			fixed (char* targetPtr = target)
			fixed (byte* blobPtr = blob)
			{
				var credential = new NativeMethods.NativeCredential
				{
					Type = NativeMethods.CredTypeGeneric,
					TargetName = (nint)targetPtr,
					CredentialBlobSize = checked((uint)blob.Length),
					CredentialBlob = (nint)blobPtr,
					Persist = NativeMethods.CredPersistLocalMachine,
				};
				if (!NativeMethods.CredWrite(ref credential, 0))
				{
					throw new Win32Exception(Marshal.GetLastPInvokeError());
				}
			}
		}

		public unsafe byte[]? Read(string target)
		{
			if (!NativeMethods.CredRead(target, NativeMethods.CredTypeGeneric, 0, out var credentialPtr))
			{
				var error = Marshal.GetLastPInvokeError();
				if (error == NativeMethods.ErrorNotFound)
				{
					return null;
				}

				throw new Win32Exception(error);
			}

			try
			{
				if (credentialPtr == nint.Zero)
				{
					return [];
				}

				var credential = *(NativeMethods.NativeCredential*)credentialPtr;
				if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == nint.Zero)
				{
					return [];
				}

				return new ReadOnlySpan<byte>((void*)credential.CredentialBlob, checked((int)credential.CredentialBlobSize)).ToArray();
			}
			finally
			{
				if (credentialPtr != nint.Zero)
				{
					NativeMethods.CredFree(credentialPtr);
				}
			}
		}

		public bool Delete(string target)
		{
			if (NativeMethods.CredDelete(target, NativeMethods.CredTypeGeneric, 0))
			{
				return true;
			}

			var error = Marshal.GetLastPInvokeError();
			if (error == NativeMethods.ErrorNotFound)
			{
				return false;
			}

			throw new Win32Exception(error);
		}
	}

	private static partial class NativeMethods
	{
		internal const uint CredTypeGeneric = 1;
		internal const uint CredPersistLocalMachine = 2;
		internal const int ErrorNotFound = 1168;

		[StructLayout(LayoutKind.Sequential)]
		internal struct NativeCredential
		{
			public uint Flags;
			public uint Type;
			public nint TargetName;
			public nint Comment;
			public uint LastWrittenLow;
			public uint LastWrittenHigh;
			public uint CredentialBlobSize;
			public nint CredentialBlob;
			public uint Persist;
			public uint AttributeCount;
			public nint Attributes;
			public nint TargetAlias;
			public nint UserName;
		}

		[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
		[LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool CredWrite(ref NativeCredential credential, uint flags);

		[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
		[LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool CredRead(string target, uint type, uint reservedFlag, out nint credentialPtr);

		[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
		[LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool CredDelete(string target, uint type, uint flags);

		[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
		[LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
		internal static partial void CredFree(nint cred);
	}
}
