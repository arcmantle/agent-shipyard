using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Rendering;

namespace AgentLogbook.Cli.Tests;

/// <summary>The progress line of long commands: plain lines when the terminal is not interactive, and a spinner line on standard error when it is.</summary>
[NotInParallel]
public class CliProgressTests
{
	/// <summary>A clock that the test moves by hand. Its timer fires only when the test calls <see cref="Fire"/>.</summary>
#pragma warning disable CA1001 // The fake timer holds no resource.
	private sealed class FakeClock : TimeProvider
	{
		private long _ticks;
		private ManualTimer? _timer;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		public override long GetTimestamp() => _ticks;

		public bool TimerDisposed => _timer?.Disposed ?? false;

		public void Advance(TimeSpan time) => _ticks += time.Ticks;

		public void Fire() => _timer!.Callback(null);

		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => _timer = new ManualTimer(callback);

		private sealed class ManualTimer(TimerCallback callback) : ITimer
		{
			public TimerCallback Callback { get; } = callback;

			public bool Disposed { get; private set; }

			public bool Change(TimeSpan dueTime, TimeSpan period) => true;

			public void Dispose() => Disposed = true;

			public ValueTask DisposeAsync()
			{
				Disposed = true;
				return ValueTask.CompletedTask;
			}
		}
	}

#pragma warning restore CA1001

	private static CliRuntime Runtime(StringWriter stdout, StringWriter stderr, bool terminal, FakeClock? clock = null, Func<string, string?>? environment = null) =>
		new(stdout, stderr, ".", environment ?? (_ => null), StderrIsTerminal: terminal, Clock: clock);

	[Test]
	public async Task Without_a_terminal_each_new_step_is_one_plain_line_on_standard_error_with_no_control_character()
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();

		using (var progress = CliProgress.Start(Runtime(stdout, stderr, terminal: false), json: false, "Mirroring"))
		{
			progress.Report("Reading project 1 of 2: A");
			progress.Report("Reading project 1 of 2: A");
			progress.Report("Pushing (attempt 1)");
		}

		await Assert.That(stderr.ToString()).IsEqualTo("Mirroring\nReading project 1 of 2: A\nPushing (attempt 1)\n");
		await Assert.That(stderr.ToString().Contains('\u001b')).IsFalse();
		await Assert.That(stderr.ToString().Contains('\r')).IsFalse();
		await Assert.That(stdout.ToString()).IsEmpty();
	}

	[Test]
	[Arguments("json")]
	[Arguments("ci")]
	[Arguments("dumb")]
	public async Task A_terminal_with_json_or_CI_or_a_dumb_terminal_gets_plain_lines_too(string reason)
	{
		var stderr = new StringWriter();
		var environment = reason switch
		{
			"ci" => (Func<string, string?>)(name => name == "CI" ? "true" : null),
			"dumb" => name => name == "TERM" ? "dumb" : null,
			_ => _ => null,
		};
		var clock = new FakeClock();

		using (var progress = CliProgress.Start(Runtime(new StringWriter(), stderr, terminal: true, clock, environment), json: reason == "json", "Working"))
		{
			progress.Report("Step two");
		}

		await Assert.That(stderr.ToString()).IsEqualTo("Working\nStep two\n");
	}

	[Test]
	public async Task On_a_terminal_the_line_shows_a_frame_the_step_and_the_elapsed_time_and_is_cleared_with_the_cursor_shown_at_the_end()
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var clock = new FakeClock();

		using (var progress = CliProgress.Start(Runtime(stdout, stderr, terminal: true, clock), json: false, "Mirroring"))
		{
			var first = stderr.ToString();
			progress.Report("Pushing (attempt 1)");
			clock.Advance(TimeSpan.FromSeconds(12));
			clock.Fire();
			var second = stderr.ToString()[first.Length..];

			await Assert.That(first).StartsWith(CliProgress.HideCursor).And.Contains("⠋ Mirroring 0 s");
			await Assert.That(second).IsEqualTo($"{CliProgress.ClearLine}⠙ Pushing (attempt 1) 12 s");
		}

		var all = stderr.ToString();
		await Assert.That(all).EndsWith(CliProgress.ClearLine + CliProgress.ShowCursor);
		await Assert.That(stdout.ToString()).IsEmpty();
	}

	[Test]
	public async Task The_cursor_is_shown_again_after_an_exception()
	{
		var stderr = new StringWriter();
		var clock = new FakeClock();

		try
		{
			using var progress = CliProgress.Start(Runtime(new StringWriter(), stderr, terminal: true, clock), json: false, "Working");
			throw new InvalidOperationException("boom");
		}
		catch (InvalidOperationException)
		{
		}

		await Assert.That(stderr.ToString()).EndsWith(CliProgress.ClearLine + CliProgress.ShowCursor);
		await Assert.That(clock.TimerDisposed).IsTrue();
	}

	[Test]
	public async Task The_cursor_is_shown_again_after_a_cancel_and_a_second_dispose_adds_nothing()
	{
		var stderr = new StringWriter();
		using var source = new CancellationTokenSource();
		var progress = CliProgress.Start(Runtime(new StringWriter(), stderr, terminal: true, new FakeClock()), json: false, "Working");

		try
		{
			await source.CancelAsync();
			source.Token.ThrowIfCancellationRequested();
		}
		catch (OperationCanceledException)
		{
			progress.Dispose();
		}

		var after = stderr.ToString();
		progress.Dispose();

		await Assert.That(after).EndsWith(CliProgress.ClearLine + CliProgress.ShowCursor);
		await Assert.That(stderr.ToString()).IsEqualTo(after);
	}

	[Test]
	public async Task A_timer_tick_after_the_end_draws_nothing()
	{
		var stderr = new StringWriter();
		var clock = new FakeClock();
		CliProgress.Start(Runtime(new StringWriter(), stderr, terminal: true, clock), json: false, "Working").Dispose();
		var after = stderr.ToString();

		clock.Fire();

		await Assert.That(stderr.ToString()).IsEqualTo(after);
	}
}
