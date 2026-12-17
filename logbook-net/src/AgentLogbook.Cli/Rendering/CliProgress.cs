using System.Text;
using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Rendering;

/// <summary>
/// The progress line of a long command. It always writes to standard error, never to standard output, so a pipe and <c>--json</c> output do not change.
/// On an interactive terminal it shows one line: a frame, the latest step and the elapsed time, drawn again about 10 times a second.
/// In every other case (redirected, <c>--json</c>, <c>CI</c> set, <c>TERM=dumb</c>) it writes each step as its own plain line, and only when the step text changes.
/// Dispose it before the command prints its result or its error: this clears the line and shows the cursor again, also after an exception or a cancel.
/// A step text must hold no secret and no URL with credentials.
/// </summary>
internal sealed class CliProgress : IDisposable
{
	/// <summary>The time between two redraws.</summary>
	public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

	internal const string HideCursor = "\u001b[?25l";
	internal const string ShowCursor = "\u001b[?25h";
	internal const string ClearLine = "\r\u001b[2K";

	private static readonly string[] Frames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

	private readonly TextWriter _writer;
	private readonly bool _interactive;
	private readonly TimeProvider _clock;
	private readonly long _start;
	private readonly object _gate = new();
	private readonly ITimer? _timer;
	private readonly ConsoleCancelEventHandler? _onCancel;
	private string _step;
	private string? _lastPlain;
	private int _frame;
	private bool _active;
	private bool _disposed;

	private CliProgress(TextWriter writer, bool interactive, TimeProvider clock, string label)
	{
		_writer = writer;
		_interactive = interactive;
		_clock = clock;
		_start = clock.GetTimestamp();
		_step = label;
		if (!interactive)
		{
			WritePlain(label);
			return;
		}

		_active = true;
		_writer.Write(HideCursor);
		Draw();
		_timer = clock.CreateTimer(_ => Tick(), null, Interval, Interval);
		// A command that runs with no cancellation token ends at Ctrl+C with no finally block. The cursor must come back first.
		_onCancel = (_, _) => Restore();
		Console.CancelKeyPress += _onCancel;
	}

	/// <summary>
	/// Starts the progress line of a command with its first <paramref name="label"/>. The line is interactive only when standard error of the runtime is a terminal,
	/// <c>--json</c> is not set, and the environment does not say CI or a dumb terminal.
	/// </summary>
	public static CliProgress Start(CliInvocation invocation, string label) => Start(invocation.Runtime, invocation.Json, label);

	/// <summary>The same, from the runtime and the <c>--json</c> flag. A test uses it with a fake terminal writer and a fake clock.</summary>
	public static CliProgress Start(CliRuntime runtime, bool json, string label)
	{
		var environment = runtime.GetEnvironmentVariable;
		var interactive = runtime.StderrIsTerminal
			&& !json
			&& string.IsNullOrEmpty(environment("CI"))
			&& !string.Equals(environment("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);
		return new CliProgress(runtime.Stderr, interactive, runtime.Clock ?? TimeProvider.System, label);
	}

	/// <summary>Sets the step that the line shows. The same text again changes nothing. It can be called from any thread.</summary>
	public void Report(string step)
	{
		lock (_gate)
		{
			if (_disposed || step == _step)
			{
				return;
			}

			_step = step;
			if (!_interactive)
			{
				WritePlain(step);
			}
		}
	}

	/// <inheritdoc />
	public void Dispose()
	{
		_timer?.Dispose();
		if (_onCancel is not null)
		{
			Console.CancelKeyPress -= _onCancel;
		}

		lock (_gate)
		{
			_disposed = true;
		}

		Restore();
	}

	private void Tick()
	{
		lock (_gate)
		{
			if (!_disposed && _active)
			{
				_frame++;
				Draw();
			}
		}
	}

	private void Draw()
	{
		var seconds = (int)_clock.GetElapsedTime(_start).TotalSeconds;
		_writer.Write($"{ClearLine}{Frames[_frame % Frames.Length]} {_step} {seconds} s");
		_writer.Flush();
	}

	private void Restore()
	{
		lock (_gate)
		{
			if (!_active)
			{
				return;
			}

			_active = false;
			_writer.Write(ClearLine + ShowCursor);
			_writer.Flush();
		}
	}

	private void WritePlain(string text)
	{
		if (text == _lastPlain)
		{
			return;
		}

		_lastPlain = text;
		_writer.WriteLine(text);
	}
}
