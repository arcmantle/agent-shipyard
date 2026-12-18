using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AgentLogbook.Core.Processes;

/// <summary>One process to run. No shell is used: the arguments pass as they are.</summary>
/// <param name="Command">The program to start.</param>
/// <param name="Arguments">The arguments of the program.</param>
/// <param name="WorkingDirectory">The folder that the process starts in. <see langword="null"/> keeps the folder of this process.</param>
/// <param name="Environment">Variables that are set for the process, for example <c>GIT_TERMINAL_PROMPT=0</c>. A <see langword="null"/> value removes the variable.</param>
/// <param name="Timeout">The longest run time. The process is killed after this time. <see langword="null"/> means no limit.</param>
public sealed record ProcessRequest(
	string Command,
	IReadOnlyList<string> Arguments,
	string? WorkingDirectory = null,
	IReadOnlyDictionary<string, string?>? Environment = null,
	TimeSpan? Timeout = null);

/// <summary>The result of one process. When <see cref="TimedOut"/> is true, the call passed its timeout, the process tree was killed, and the output is what was read so far. <see cref="ExitCode"/> is -1 if the process was killed, and its real code if it had already ended.</summary>
public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut = false);

/// <summary>The process did not start, for example because the program is not installed.</summary>
public sealed class ProcessStartException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Runs a process and collects its output. Tests replace it, so no test starts a real program.</summary>
public interface IProcessRunner
{
	/// <summary>Runs the process. A cancel kills the process and throws <see cref="OperationCanceledException"/>. A timeout kills the process and gives a result with <see cref="ProcessResult.TimedOut"/>.</summary>
	/// <exception cref="ProcessStartException">The process did not start.</exception>
	Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);
}

/// <summary>Starts the process with no terminal input. It kills the process tree on a timeout or a cancel.</summary>
public sealed class ProcessRunner : IProcessRunner
{
	private static readonly string[] WindowsSuffixes = [".exe", ".cmd", ".bat"];
	private static readonly string[] DirectSuffixes = [string.Empty];

	/// <summary>Finds a bare command in <paramref name="pathValue"/>. Quotes around each entry are trimmed, and Windows checks <c>.exe</c>, <c>.cmd</c>, and <c>.bat</c> for extensionless names.</summary>
	public static string? FindOnPath(string command, string? pathValue, bool isWindows)
	{
		if (string.IsNullOrWhiteSpace(command) || HasDirectorySeparator(command))
		{
			return null;
		}

		var separator = isWindows ? ';' : ':';
		var suffixes = GetSuffixes(command, isWindows);
		foreach (var entry in (pathValue ?? string.Empty).Split(separator, StringSplitOptions.RemoveEmptyEntries))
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

		return null;
	}

	/// <summary>Resolves a bare command to its full path on Windows so <c>.cmd</c> and <c>.bat</c> shims can be started reliably.</summary>
	public static string ResolveCommand(string command, string? pathValue, bool isWindows) =>
		isWindows ? FindOnPath(command, pathValue, isWindows: true) ?? command : command;

	internal static ProcessStartInfo CreateStartInfo(
		ProcessRequest request,
		bool isWindows,
		Func<string, string?>? getEnvironmentVariable = null)
	{
		getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
		var command = isWindows
			? ResolveCommand(request.Command, GetEnvironmentValue(request.Environment, "PATH", isWindows: true, getEnvironmentVariable), isWindows: true)
			: request.Command;

		ProcessStartInfo info;
		if (isWindows && IsWindowsBatchFile(command))
		{
			var comSpec = GetEnvironmentValue(request.Environment, "ComSpec", isWindows: true, getEnvironmentVariable);
			var shell = string.IsNullOrWhiteSpace(comSpec) ? "cmd.exe" : comSpec;
			info = new ProcessStartInfo(shell)
			{
				Arguments = BuildWindowsBatchArguments(command, request.Arguments),
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
		}
		else
		{
			info = new ProcessStartInfo(command)
			{
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			foreach (var argument in request.Arguments)
			{
				info.ArgumentList.Add(argument);
			}
		}

		if (request.WorkingDirectory is not null)
		{
			info.WorkingDirectory = request.WorkingDirectory;
		}

		if (request.Environment is not null)
		{
			foreach (var (name, value) in request.Environment)
			{
				if (value is null)
				{
					info.Environment.Remove(name);
				}
				else
				{
					info.Environment[name] = value;
				}
			}
		}

		return info;
	}

	public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
	{
		var info = CreateStartInfo(request, OperatingSystem.IsWindows());

		Process process;
		try
		{
			process = Process.Start(info) ?? throw new ProcessStartException($"Could not run {request.Command}.");
		}
		catch (Win32Exception exception)
		{
			throw new ProcessStartException($"Could not run {request.Command}: {exception.Message}", exception);
		}
		catch (DirectoryNotFoundException exception)
		{
			throw new ProcessStartException($"Could not run {request.Command}: {exception.Message}", exception);
		}

		using (process)
		{
			process.StandardInput.Close();
			using var timeout = new CancellationTokenSource();
			if (request.Timeout is { } limit)
			{
				timeout.CancelAfter(limit);
			}

			using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
			var output = new Pipe(process.StandardOutput);
			var error = new Pipe(process.StandardError);
			var pumps = Task.WhenAll(output.Task, error.Task);
			var timedOut = false;
			try
			{
				var raced = false;
				try
				{
					await process.WaitForExitAsync(linked.Token);
				}
				catch (OperationCanceledException) when (process.HasExited && !cancellationToken.IsCancellationRequested)
				{
					// The timeout fired as the process ended. The exit code is real, so give the pipes a short time to end.
					await process.WaitForExitAsync(CancellationToken.None);
					raced = true;
					await pumps.WaitAsync(PipeGrace, CancellationToken.None);
				}

				// The main process ended. A child that it left can still hold the pipes, so the timeout and the cancel also apply here.
				if (!raced)
				{
					await pumps.WaitAsync(linked.Token);
				}
			}
			catch (OperationCanceledException)
			{
				Kill(process);
				if (cancellationToken.IsCancellationRequested)
				{
					throw;
				}

				timedOut = true;
			}
			catch (TimeoutException)
			{
				// The pipes stayed open after the exit and the grace time: report the output so far.
				timedOut = true;
			}

			if (timedOut)
			{
				// A killed process closes its pipes. A child that was left alone can keep them: do not wait for it.
				try
				{
					await pumps.WaitAsync(PipeGrace, CancellationToken.None);
				}
				catch (TimeoutException)
				{
				}
			}

			if (!process.HasExited)
			{
				await process.WaitForExitAsync(CancellationToken.None);
			}

			return new ProcessResult(timedOut && !process.HasExited ? -1 : process.ExitCode, output.Text, error.Text, timedOut);
		}
	}

	private static readonly TimeSpan PipeGrace = TimeSpan.FromSeconds(1);

	/// <summary>Reads a pipe into text. The text read so far is available at any time, also when the pipe never ends.</summary>
	private sealed class Pipe
	{
		private readonly System.Text.StringBuilder _text = new();

		public Pipe(StreamReader reader) => Task = Task.Run(async () =>
		{
			var buffer = new char[4096];
			try
			{
				int count;
				while ((count = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None)) > 0)
				{
					lock (_text)
					{
						_text.Append(buffer, 0, count);
					}
				}
			}
			catch (Exception exception) when (exception is IOException or ObjectDisposedException)
			{
				// The process was disposed while the pipe was open.
			}
		});

		public Task Task { get; }

		public string Text
		{
			get
			{
				lock (_text)
				{
					return _text.ToString();
				}
			}
		}
	}

	private static bool HasDirectorySeparator(string command) =>
		command.Contains('/') || command.Contains('\\');

	private static bool IsWindowsBatchFile(string command) =>
		command.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
		|| command.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

	private static string[] GetSuffixes(string command, bool isWindows) =>
		!isWindows || Path.HasExtension(command) ? DirectSuffixes : WindowsSuffixes;

	private static string? GetEnvironmentValue(
		IReadOnlyDictionary<string, string?>? environment,
		string variableName,
		bool isWindows,
		Func<string, string?> getEnvironmentVariable)
	{
		if (environment is not null)
		{
			var comparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			foreach (var (name, value) in environment)
			{
				if (string.Equals(name, variableName, comparison))
				{
					return value;
				}
			}
		}

		return getEnvironmentVariable(variableName);
	}

	internal static string BuildWindowsBatchArguments(string command, IReadOnlyList<string> arguments)
	{
		var builder = new StringBuilder("/d /s /c \"");
		builder.Append(QuoteWindowsCmdArgument(command, alwaysQuote: true));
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

	private static void Kill(Process process)
	{
		try
		{
			process.Kill(entireProcessTree: true);
		}
		catch (InvalidOperationException)
		{
			// The process already ended.
		}
	}
}
