using System.ComponentModel;
using System.Diagnostics;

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
	public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
	{
		var info = new ProcessStartInfo(request.Command)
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
