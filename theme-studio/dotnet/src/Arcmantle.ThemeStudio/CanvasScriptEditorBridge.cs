using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Arcmantle.ThemeStudio;

public enum CanvasEditorKind
{
	Zed,
	VsCode,
}

/// <summary>An external editor could not be started.</summary>
public sealed class CanvasEditorLaunchException : Exception
{
	public CanvasEditorLaunchException()
	{
	}

	public CanvasEditorLaunchException(string message) : base(message)
	{
	}

	public CanvasEditorLaunchException(string message, Exception innerException) : base(message, innerException)
	{
	}
}

/// <summary>Starts an external editor. Tests replace it so that no real editor starts.</summary>
public interface ICanvasEditorLauncher
{
	/// <exception cref="CanvasEditorLaunchException">The editor cannot start.</exception>
	Task LaunchAsync(CanvasEditorKind editor, string folder, string scriptFile, CancellationToken cancellationToken);
}

/// <summary>Starts Zed or VS Code with the command line tool of the editor. On macOS it falls back to <c>open -a</c>.</summary>
public sealed class ProcessCanvasEditorLauncher : ICanvasEditorLauncher
{
	private static readonly string[] WindowsSuffixes = [".exe", ".cmd", ".bat"];
	private static readonly string[] DirectSuffixes = [string.Empty];

	private readonly Func<ProcessStartInfo, bool> tryStart;
	private readonly Func<string, string?> getEnvironmentVariable;
	private readonly bool isWindows;
	private readonly bool isMacOs;

	public ProcessCanvasEditorLauncher()
		: this(TryStartProcess, Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS())
	{
	}

	internal ProcessCanvasEditorLauncher(
		Func<ProcessStartInfo, bool> tryStart,
		Func<string, string?> getEnvironmentVariable,
		bool isWindows,
		bool isMacOs)
	{
		this.tryStart = tryStart;
		this.getEnvironmentVariable = getEnvironmentVariable;
		this.isWindows = isWindows;
		this.isMacOs = isMacOs;
	}

	public Task LaunchAsync(CanvasEditorKind editor, string folder, string scriptFile, CancellationToken cancellationToken)
	{
		var (command, application) = editor switch
		{
			CanvasEditorKind.Zed => ("zed", "Zed"),
			CanvasEditorKind.VsCode => ("code", "Visual Studio Code"),
			_ => throw new ArgumentOutOfRangeException(nameof(editor)),
		};

		var executable = isWindows ? ResolveWindowsCommand(command, getEnvironmentVariable("PATH")) : command;
		if (tryStart(CreateStartInfo(executable, [folder, scriptFile], isWindows, getEnvironmentVariable)))
		{
			return Task.CompletedTask;
		}

		if (isMacOs && tryStart(CreateStartInfo("open", ["-a", application, folder, scriptFile], isWindows: false, getEnvironmentVariable)))
		{
			return Task.CompletedTask;
		}

		throw new CanvasEditorLaunchException($"Cannot start {application}. Install it and make its '{command}' command available on the PATH.");
	}

	internal static ProcessStartInfo CreateStartInfo(
		string fileName,
		IReadOnlyList<string> arguments,
		bool isWindows,
		Func<string, string?>? getEnvironmentVariable = null)
	{
		if (isWindows && IsWindowsBatchFile(fileName))
		{
			var comSpec = (getEnvironmentVariable ?? Environment.GetEnvironmentVariable)("ComSpec");
			var shell = string.IsNullOrWhiteSpace(comSpec) ? "cmd.exe" : comSpec;
			return new ProcessStartInfo(shell)
			{
				Arguments = BuildWindowsBatchArguments(fileName, arguments),
				UseShellExecute = false,
				CreateNoWindow = true,
			};
		}

		var info = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true };
		foreach (var argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}

		return info;
	}

	private static string ResolveWindowsCommand(string command, string? pathValue)
	{
		if (string.IsNullOrWhiteSpace(command) || command.Contains('/') || command.Contains('\\'))
		{
			return command;
		}

		var suffixes = Path.HasExtension(command) ? DirectSuffixes : WindowsSuffixes;
		foreach (var entry in (pathValue ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			var folder = entry.Trim().Trim('"').Trim();
			if (folder.Length == 0)
			{
				continue;
			}

			foreach (var suffix in suffixes)
			{
				var candidate = Path.Combine(folder, command + suffix);
				if (File.Exists(candidate))
				{
					return candidate;
				}
			}
		}

		return command;
	}

	private static bool IsWindowsBatchFile(string fileName) =>
		fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
		|| fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

	private static string BuildWindowsBatchArguments(string fileName, IReadOnlyList<string> arguments)
	{
		var builder = new StringBuilder("/d /s /c \"");
		builder.Append(QuoteWindowsCmdArgument(fileName, alwaysQuote: true));
		foreach (var argument in arguments)
		{
			builder.Append(' ');
			builder.Append(QuoteWindowsCmdArgument(argument));
		}

		builder.Append('"');
		return builder.ToString();
	}

	private static string QuoteWindowsCmdArgument(string argument, bool alwaysQuote = false)
	{
		if (argument.Length == 0)
		{
			return "\"\"";
		}

		if (!alwaysQuote && !NeedsWindowsCmdQuoting(argument))
		{
			return argument;
		}

		var builder = new StringBuilder(argument.Length + 2);
		var inQuotes = false;
		var backslashes = 0;

		void OpenQuotes()
		{
			if (!inQuotes)
			{
				builder.Append('"');
				inQuotes = true;
			}
		}

		void CloseQuotes()
		{
			if (inQuotes)
			{
				builder.Append('"');
				inQuotes = false;
			}
		}

		foreach (var character in argument)
		{
			if (character == '\\')
			{
				backslashes++;
				continue;
			}

			if (character == '"')
			{
				if (backslashes > 0)
				{
					OpenQuotes();
					builder.Append('\\', backslashes * 2);
					backslashes = 0;
				}

				CloseQuotes();
				builder.Append(@"\^""");
				continue;
			}

			if (character is '%' or '!')
			{
				if (backslashes > 0)
				{
					OpenQuotes();
					builder.Append('\\', backslashes * 2);
					backslashes = 0;
				}

				CloseQuotes();
				builder.Append('^').Append(character);
				continue;
			}

			OpenQuotes();
			if (backslashes > 0)
			{
				builder.Append('\\', backslashes);
				backslashes = 0;
			}

			builder.Append(character);
		}

		if (backslashes > 0)
		{
			OpenQuotes();
			builder.Append('\\', backslashes * 2);
		}

		CloseQuotes();
		return builder.ToString();
	}

	private static bool NeedsWindowsCmdQuoting(string argument)
	{
		foreach (var character in argument)
		{
			if (char.IsWhiteSpace(character) || character is '"' or '&' or '|' or '<' or '>' or '(' or ')' or '^' or '%' or '!' or ',' or ';' or '=')
			{
				return true;
			}
		}

		return false;
	}

	private static bool TryStartProcess(ProcessStartInfo info)
	{
		try
		{
			using var process = Process.Start(info);
			return process is not null;
		}
		catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException)
		{
			return false;
		}
	}
}

/// <summary>What a script open returns.</summary>
public sealed record CanvasScriptEditorSession(string Folder, string ScriptFile, string SlugFileName);

/// <summary>A save of an external editor that the bridge stored.</summary>
public sealed record CanvasScriptSaved(string OwnerId, Guid ScriptId, DateTimeOffset UpdatedAt, string NotifyKey);

/// <summary>
/// Writes a canvas script, the ambient declarations and a tsconfig into a folder, starts an external editor, and watches the script file.
/// Each save of the file is stored through <see cref="IThemeStore"/> and reported through the callback. The host decides who may use it
/// and what a stored save triggers.
/// </summary>
public sealed class CanvasScriptEditorBridge : IAsyncDisposable
{
	private static readonly UTF8Encoding Utf8NoBom = new(false);

	private readonly Func<string, IThemeStore> resolveStore;
	private readonly ICanvasEditorLauncher launcher;
	private readonly string folder;
	private readonly Action<CanvasScriptSaved> onSaved;
	private readonly TimeSpan debounce;
	private readonly ConcurrentDictionary<string, WatchedScript> watched = new(StringComparer.Ordinal);
	private readonly Lock watcherGate = new();
	private readonly CancellationTokenSource stopping = new();
	private FileSystemWatcher? watcher;
	private int disposed;

	public CanvasScriptEditorBridge(
		IThemeStore store,
		ICanvasEditorLauncher launcher,
		string folder,
		Action<CanvasScriptSaved> onSaved,
		TimeSpan? debounce = null)
		: this(
			store is null ? throw new ArgumentNullException(nameof(store)) : _ => store,
			launcher,
			folder,
			onSaved,
			debounce)
	{
	}

	public CanvasScriptEditorBridge(
		Func<string, IThemeStore> resolveStore,
		ICanvasEditorLauncher launcher,
		string folder,
		Action<CanvasScriptSaved> onSaved,
		TimeSpan? debounce = null)
	{
		this.resolveStore = resolveStore ?? throw new ArgumentNullException(nameof(resolveStore));
		this.launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
		this.onSaved = onSaved ?? throw new ArgumentNullException(nameof(onSaved));
		if (string.IsNullOrWhiteSpace(folder))
		{
			throw new ArgumentException("The folder must not be empty.", nameof(folder));
		}

		this.folder = Path.GetFullPath(folder);
		this.debounce = debounce ?? TimeSpan.FromMilliseconds(250);
	}

	public string Folder => folder;

	/// <summary>
	/// Writes the files of the script, starts watching its file, and starts the editor. <paramref name="notifyKey"/> comes back in
	/// every <see cref="CanvasScriptSaved"/> of this script. Returns null when the script does not exist.
	/// </summary>
	public async Task<CanvasScriptEditorSession?> OpenAsync(
		string ownerId,
		Guid scriptId,
		CanvasEditorKind editor,
		string notifyKey,
		CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);

		var script = await resolveStore(notifyKey).GetCanvasScriptAsync(ownerId, scriptId, cancellationToken);
		if (script is null)
		{
			return null;
		}

		Directory.CreateDirectory(folder);
		// The id keeps names of similar slugs apart, also on case-insensitive file systems.
		var fileName = $"{SafeFileName(script.Slug, script.Id)}-{script.Id.ToString("N")[..8]}.ts";
		var scriptFile = Path.Combine(folder, fileName);

		await File.WriteAllTextAsync(Path.Combine(folder, CanvasScriptTypes.DeclarationsFileName), CanvasScriptTypes.DeclarationsSource, Utf8NoBom, cancellationToken);
		await File.WriteAllTextAsync(Path.Combine(folder, CanvasScriptTypes.TsConfigFileName), CanvasScriptTypes.TsConfigSource, Utf8NoBom, cancellationToken);

		watched.AddOrUpdate(
			fileName,
			_ => new WatchedScript(ownerId, scriptId, notifyKey, script.SourceTs),
			(_, existing) => existing.Reset(ownerId, scriptId, notifyKey, script.SourceTs));
		await File.WriteAllTextAsync(scriptFile, script.SourceTs, Utf8NoBom, cancellationToken);
		EnsureWatcher();

		try
		{
			await launcher.LaunchAsync(editor, folder, scriptFile, cancellationToken);
		}
		catch
		{
			watched.TryRemove(fileName, out _);
			throw;
		}

		return new CanvasScriptEditorSession(folder, scriptFile, fileName);
	}

	private static string SafeFileName(string slug, Guid id)
	{
		var builder = new StringBuilder();
		foreach (var character in slug)
		{
			if (char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
			{
				builder.Append(character);
			}
		}

		return builder.Length == 0 ? $"script-{id:N}" : builder.ToString();
	}

	private void EnsureWatcher()
	{
		lock (watcherGate)
		{
			ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
			if (watcher is not null)
			{
				return;
			}

			var created = new FileSystemWatcher(folder, "*.ts")
			{
				NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
				IncludeSubdirectories = false,
			};
			created.Changed += (_, args) => Schedule(args.Name);
			created.Created += (_, args) => Schedule(args.Name);
			created.Renamed += (_, args) => Schedule(args.Name);
			created.EnableRaisingEvents = true;
			watcher = created;
		}
	}

	private void Schedule(string? fileName)
	{
		if (fileName is null || stopping.IsCancellationRequested || !watched.TryGetValue(fileName, out var entry))
		{
			return;
		}

		CancellationTokenSource cts;
		try
		{
			cts = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
		}
		catch (ObjectDisposedException)
		{
			return;
		}

		var previous = Interlocked.Exchange(ref entry.Pending, cts);
		try
		{
			previous?.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The older sync already ended.
		}

		_ = Task.Run(() => SyncAsync(fileName, entry, cts), CancellationToken.None);
	}

	private async Task SyncAsync(string fileName, WatchedScript entry, CancellationTokenSource cts)
	{
		try
		{
			await Task.Delay(debounce, cts.Token);
			var text = await ReadWithRetryAsync(Path.Combine(folder, fileName), cts.Token);
			if (text is null)
			{
				return;
			}

			await entry.Gate.WaitAsync(cts.Token);
			try
			{
				if (string.Equals(text, entry.LastSource, StringComparison.Ordinal)
					|| string.IsNullOrWhiteSpace(text)
					|| Encoding.UTF8.GetByteCount(text) > ThemeLimits.MaxCanvasScriptBytes)
				{
					return;
				}

				var targetStore = resolveStore(entry.NotifyKey);
				var script = await targetStore.GetCanvasScriptAsync(entry.OwnerId, entry.ScriptId, cts.Token);
				if (script is null)
				{
					return;
				}

				var updated = await targetStore.UpdateCanvasScriptAsync(
					entry.OwnerId,
					entry.ScriptId,
					new CanvasScriptUpsertInput(script.Name, script.Description, text),
					CancellationToken.None);
				if (updated is null)
				{
					return;
				}

				entry.LastSource = text;
				onSaved(new CanvasScriptSaved(entry.OwnerId, entry.ScriptId, updated.UpdatedAt, entry.NotifyKey));
			}
			finally
			{
				entry.Gate.Release();
			}
		}
		catch (Exception exception) when (exception is OperationCanceledException or IOException or ThemeValidationException
			or UnauthorizedAccessException or ObjectDisposedException)
		{
			// A newer save replaced this one, the file is gone, or the content is not valid: the next save syncs again.
		}
		finally
		{
			Interlocked.CompareExchange(ref entry.Pending, null, cts);
			cts.Dispose();
		}
	}

	private static async Task<string?> ReadWithRetryAsync(string path, CancellationToken cancellationToken)
	{
		for (var attempt = 0; attempt < 5; attempt++)
		{
			try
			{
				var text = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken);
				return text.TrimStart('\uFEFF');
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				await Task.Delay(40, cancellationToken);
			}
		}

		return null;
	}

	public ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref disposed, 1) == 1)
		{
			return ValueTask.CompletedTask;
		}

		stopping.Cancel();
		lock (watcherGate)
		{
			watcher?.Dispose();
			watcher = null;
		}

		stopping.Dispose();
		return ValueTask.CompletedTask;
	}

	private sealed class WatchedScript(string ownerId, Guid scriptId, string notifyKey, string lastSource)
	{
		public string OwnerId { get; private set; } = ownerId;

		public Guid ScriptId { get; private set; } = scriptId;

		public string NotifyKey { get; private set; } = notifyKey;

		public string LastSource { get; set; } = lastSource;

		public SemaphoreSlim Gate { get; } = new(1, 1);

		public CancellationTokenSource? Pending;

		public WatchedScript Reset(string newOwnerId, Guid newScriptId, string newNotifyKey, string source)
		{
			OwnerId = newOwnerId;
			ScriptId = newScriptId;
			NotifyKey = newNotifyKey;
			LastSource = source;
			return this;
		}
	}
}
