using System.Diagnostics;

namespace AgentWayfinder.Core.Planning;

public sealed record ProcessRequest(
	string FileName,
	IReadOnlyList<string> Arguments,
	TimeSpan Timeout);

public sealed record ProcessResult(
	int ExitCode,
	string StandardOutput,
	string StandardError,
	bool TimedOut,
	TimeSpan Duration);

public interface IProcessRunner
{
	ValueTask<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);
}

public sealed class SystemProcessRunner : IProcessRunner
{
	public static SystemProcessRunner Shared { get; } = new();

	public async ValueTask<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.FileName))
		{
			throw new ArgumentException("Process file name is required.", nameof(request));
		}

		var started = Stopwatch.GetTimestamp();
		var startInfo = new ProcessStartInfo
		{
			FileName = request.FileName,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};

		for (var i = 0; i < request.Arguments.Count; i++)
		{
			startInfo.ArgumentList.Add(request.Arguments[i]);
		}

		using var process = new Process { StartInfo = startInfo };
		if (!process.Start())
		{
			throw new InvalidOperationException($"Failed to start process \"{request.FileName}\".");
		}

		using var timeoutCts = request.Timeout > TimeSpan.Zero
			? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
			: null;
		if (timeoutCts is not null)
		{
			timeoutCts.CancelAfter(request.Timeout);
		}

		var effectiveToken = timeoutCts?.Token ?? cancellationToken;
		var stdoutTask = process.StandardOutput.ReadToEndAsync(effectiveToken);
		var stderrTask = process.StandardError.ReadToEndAsync(effectiveToken);

		var timedOut = false;
		try
		{
			await process.WaitForExitAsync(effectiveToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			timedOut = true;
			TryKillProcess(process);
		}
		catch (OperationCanceledException)
		{
			TryKillProcess(process);
			throw;
		}

		var stdout = await ReadCompletedOutputAsync(stdoutTask).ConfigureAwait(false);
		var stderr = await ReadCompletedOutputAsync(stderrTask).ConfigureAwait(false);
		var duration = Stopwatch.GetElapsedTime(started);
		var exitCode = timedOut ? -1 : process.ExitCode;

		return new ProcessResult(exitCode, stdout, stderr, timedOut, duration);
	}

	private static async Task<string> ReadCompletedOutputAsync(Task<string> task)
	{
		try
		{
			return await task.ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			return string.Empty;
		}
	}

	private static void TryKillProcess(Process process)
	{
		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
			}
		}
		catch (InvalidOperationException)
		{
			// Process already exited.
		}
		catch (System.ComponentModel.Win32Exception)
		{
			// Process could not be killed after exit race.
		}
	}
}
