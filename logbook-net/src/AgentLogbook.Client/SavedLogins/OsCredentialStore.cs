using System.ComponentModel;
using System.Diagnostics;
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

/// <summary>
/// The credential store of the operating system, reached through its own tool: <c>security</c> on macOS, <c>secret-tool</c> on Linux and
/// PowerShell with the Windows credential API on Windows. The tool runs from a fixed system path and is never found through PATH, so a program that
/// a user or a project puts in PATH cannot read the secrets. A test sets the environment variable <see cref="ToolFolderVariable"/> to a folder with
/// fake tools, so it never reaches the real store.
/// </summary>
public sealed class OsCredentialStore : ICredentialStore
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

	public OsCredentialStore(Func<string, string?> getEnvironmentVariable)
		: this(getEnvironmentVariable, CurrentPlatform())
	{
	}

	internal OsCredentialStore(Func<string, string?> getEnvironmentVariable, OsPlatform platform)
	{
		ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
		this.getEnvironmentVariable = getEnvironmentVariable;
		this.platform = platform;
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
			await SetWindowsAsync(service, account, secret, cancellationToken);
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
			return await GetWindowsAsync(service, account, cancellationToken);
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
		return text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
	}

	public async Task DeleteAsync(string service, string account, CancellationToken cancellationToken = default)
	{
		if (platform == OsPlatform.Windows)
		{
			await DeleteWindowsAsync(service, account, cancellationToken);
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

	/// <summary>The macOS and Windows tools have a not-found exit code. The Linux tool has none, so every failure of a lookup or a clear counts as absent.</summary>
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

	// On Windows a secret is stored as parts. The part 0 is under the target "service:account" and starts with "<part count>|". The part N (N > 0) is
	// under "partN:service:account". The script never has the secret in its text: the secret goes in on standard input and comes out on standard output.

	private async Task SetWindowsAsync(string service, string account, string secret, CancellationToken cancellationToken)
	{
		var target = $"{service}:{account}";
		var parts = SplitSecret(secret);
		for (var index = parts.Count - 1; index >= 0; index--)
		{
			var value = index == 0 ? $"{parts.Count}|{parts[0]}" : parts[index];
			var result = await RunAsync(BuildWindows("set", PartTarget(target, index), Convert.ToBase64String(Encoding.UTF8.GetBytes(value))), "store", cancellationToken);
			if (result.ExitCode != 0)
			{
				throw new SavedLoginException($"Failed to store credential \"{service}\"/\"{account}\": {Describe(result)}");
			}
		}

		await DeletePartsAsync(target, parts.Count, service, account, cancellationToken);
	}

	private async Task<string?> GetWindowsAsync(string service, string account, CancellationToken cancellationToken)
	{
		var target = $"{service}:{account}";
		var first = await ReadWindowsPartAsync(target, 0, service, account, cancellationToken);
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
			text.Append(await ReadWindowsPartAsync(target, index, service, account, cancellationToken)
				?? throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": part {index} of {count} is missing."));
		}

		return text.ToString();
	}

	/// <summary>Deletes the extra parts first and part 0 last, so a failed delete leaves the header and a second delete finds the rest.</summary>
	private async Task DeleteWindowsAsync(string service, string account, CancellationToken cancellationToken)
	{
		var target = $"{service}:{account}";
		await DeletePartsAsync(target, 1, service, account, cancellationToken);
		var result = await RunAsync(BuildWindows("delete", target, null), "remove", cancellationToken);
		if (!IsNotFound(result) && result.ExitCode != 0)
		{
			throw new SavedLoginException($"Failed to delete credential \"{service}\"/\"{account}\": {Describe(result)}");
		}
	}

	private async Task<string?> ReadWindowsPartAsync(string target, int index, string service, string account, CancellationToken cancellationToken)
	{
		var result = await RunAsync(BuildWindows("get", PartTarget(target, index), null), "read", cancellationToken);
		if (IsNotFound(result))
		{
			return null;
		}

		if (result.ExitCode != 0)
		{
			throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": {Describe(result)}");
		}

		try
		{
			return Encoding.UTF8.GetString(Convert.FromBase64String(result.Stdout.Trim()));
		}
		catch (FormatException exception)
		{
			throw new SavedLoginException($"Failed to read credential \"{service}\"/\"{account}\": the credential tool returned text that is not valid.", exception);
		}
	}

	/// <summary>Deletes the parts from <paramref name="firstIndex"/> on, until a part does not exist.</summary>
	private async Task DeletePartsAsync(string target, int firstIndex, string service, string account, CancellationToken cancellationToken)
	{
		for (var index = firstIndex; ; index++)
		{
			var result = await RunAsync(BuildWindows("delete", PartTarget(target, index), null), "remove", cancellationToken);
			if (IsNotFound(result))
			{
				return;
			}

			if (result.ExitCode != 0)
			{
				throw new SavedLoginException($"Failed to delete credential \"{service}\"/\"{account}\": {Describe(result)}");
			}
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

	private static ToolCommand BuildWindows(string action, string target, string? input)
	{
		var script = WindowsCredentialScript.Build(action, target);
		var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
		return new ToolCommand("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], input);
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
		OsPlatform.MacOs => $"/usr/bin/{tool}",
		OsPlatform.Linux => $"/usr/bin/{tool}",
		_ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", tool),
	};

	private static OsPlatform CurrentPlatform() =>
		OperatingSystem.IsMacOS() ? OsPlatform.MacOs
		: OperatingSystem.IsWindows() ? OsPlatform.Windows
		: OperatingSystem.IsLinux() ? OsPlatform.Linux
		: throw new SavedLoginException("No native OS credential tool support for this platform.");
}
