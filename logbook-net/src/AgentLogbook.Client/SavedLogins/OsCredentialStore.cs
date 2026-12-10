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
/// PowerShell with the Windows credential API on Windows. The tool is found in the PATH of the environment that the caller gives, so a caller
/// can put a fake tool first in PATH and never reach the real store.
/// </summary>
public sealed class OsCredentialStore : ICredentialStore
{
	private const int NotFoundExitCode = 44;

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
		var result = await RunAsync(Build(CredentialAction.Set, service, account, secret), "store", cancellationToken);
		if (result.ExitCode != 0)
		{
			throw new SavedLoginException($"Failed to store credential \"{service}\"/\"{account}\": {Describe(result)}");
		}
	}

	public async Task<string?> GetAsync(string service, string account, CancellationToken cancellationToken = default)
	{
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
		OsPlatform.Linux => action switch
		{
			CredentialAction.Set => new ToolCommand("secret-tool", ["store", "--label", $"{service} ({account})", "service", service, "account", account], secret),
			CredentialAction.Get => new ToolCommand("secret-tool", ["lookup", "service", service, "account", account], null),
			_ => new ToolCommand("secret-tool", ["clear", "service", service, "account", account], null),
		},
		_ => BuildWindows(action, $"{service}:{account}", secret),
	};

	private static ToolCommand BuildWindows(CredentialAction action, string target, string? secret)
	{
		var script = WindowsCredentialScript.Build(action == CredentialAction.Set ? "set" : action == CredentialAction.Get ? "get" : "delete", target, secret);
		var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
		return new ToolCommand("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], null);
	}

	private async Task<ToolResult> RunAsync(ToolCommand command, string verb, CancellationToken cancellationToken)
	{
		var path = getEnvironmentVariable("PATH");
		var file = FindTool(command.Tool, path) ?? throw new CredentialToolUnavailableException(
			$"Cannot {verb} a credential: the \"{command.Tool}\" native OS credential tool is not available on this machine. Install it, then try again.");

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

		if (path is not null)
		{
			start.Environment["PATH"] = path;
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

	/// <summary>The first file with the tool name in the PATH folders.</summary>
	private static string? FindTool(string tool, string? path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return null;
		}

		var names = OperatingSystem.IsWindows() ? new[] { tool, tool + ".exe" } : [tool];
		foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			foreach (var name in names)
			{
				var candidate = Path.Combine(folder, name);
				if (File.Exists(candidate))
				{
					return candidate;
				}
			}
		}

		return null;
	}

	private static OsPlatform CurrentPlatform() =>
		OperatingSystem.IsMacOS() ? OsPlatform.MacOs
		: OperatingSystem.IsWindows() ? OsPlatform.Windows
		: OperatingSystem.IsLinux() ? OsPlatform.Linux
		: throw new SavedLoginException("No native OS credential tool support for this platform.");
}
