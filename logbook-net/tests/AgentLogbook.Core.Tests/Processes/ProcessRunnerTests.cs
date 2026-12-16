using AgentLogbook.Core.Processes;

namespace AgentLogbook.Core.Tests.Processes;

/// <summary>Runs real, small processes (<c>sh</c>). These tests need a POSIX shell.</summary>
[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
public class ProcessRunnerTests
{
	private static readonly ProcessRunner Runner = new();

	private static ProcessRequest Sh(string script, string? directory = null, IReadOnlyDictionary<string, string?>? environment = null, TimeSpan? timeout = null) =>
		new("sh", ["-c", script], directory, environment, timeout);

	[Test]
	public async Task Runs_in_the_given_directory_with_the_given_environment()
	{
		var directory = Directory.CreateTempSubdirectory().FullName;
		try
		{
			var result = await Runner.RunAsync(
				Sh("pwd -P; echo \"$GIT_TERMINAL_PROMPT\"", directory, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" }),
				CancellationToken.None);

			await Assert.That(result.ExitCode).IsEqualTo(0);
			await Assert.That(result.TimedOut).IsFalse();
			var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
			await Assert.That(Path.GetFileName(lines[0])).IsEqualTo(Path.GetFileName(directory));
			await Assert.That(lines[1]).IsEqualTo("0");
		}
		finally
		{
			Directory.Delete(directory);
		}
	}

	[Test]
	public async Task Returns_exit_code_and_error_output()
	{
		var result = await Runner.RunAsync(Sh("echo bad >&2; exit 3"), CancellationToken.None);

		await Assert.That(result.ExitCode).IsEqualTo(3);
		await Assert.That(result.Error.Trim()).IsEqualTo("bad");
	}

	[Test]
	public async Task Kills_a_process_that_passes_its_timeout_and_reports_it()
	{
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var result = await Runner.RunAsync(Sh("sleep 30", timeout: TimeSpan.FromMilliseconds(300)), CancellationToken.None);

		await Assert.That(result.TimedOut).IsTrue();
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	public async Task Kills_the_process_when_the_token_is_cancelled()
	{
		using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
		var watch = System.Diagnostics.Stopwatch.StartNew();

		await Assert.That(async () => await Runner.RunAsync(Sh("sleep 30"), cancel.Token)).Throws<OperationCanceledException>();
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	public async Task The_timeout_also_applies_when_a_child_holds_the_pipes_after_the_process_ends()
	{
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var result = await Runner.RunAsync(Sh("sleep 30 & echo hi", timeout: TimeSpan.FromMilliseconds(500)), CancellationToken.None);

		await Assert.That(result.TimedOut).IsTrue();
		await Assert.That(result.Output.Trim()).IsEqualTo("hi");
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	public async Task The_cancel_also_applies_when_a_child_holds_the_pipes_after_the_process_ends()
	{
		using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
		var watch = System.Diagnostics.Stopwatch.StartNew();

		await Assert.That(async () => await Runner.RunAsync(Sh("sleep 30 & echo hi"), cancel.Token)).Throws<OperationCanceledException>();
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	public async Task A_process_that_ends_before_the_timeout_keeps_its_exit_code()
	{
		var result = await Runner.RunAsync(Sh("exit 7", timeout: TimeSpan.FromSeconds(30)), CancellationToken.None);

		await Assert.That(result.ExitCode).IsEqualTo(7);
		await Assert.That(result.TimedOut).IsFalse();
	}

	[Test]
	public async Task A_missing_program_throws_a_start_exception()
	{
		await Assert.That(async () => await Runner.RunAsync(new ProcessRequest("alog-no-such-program", []), CancellationToken.None))
			.Throws<ProcessStartException>();
	}
}
