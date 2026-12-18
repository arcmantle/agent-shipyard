using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Cli.Host;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;

namespace AgentLogbook.Cli.Kanban;

/// <summary>The help text of the command <c>kanban</c>.</summary>
internal static class KanbanSpecs
{
	public static CommandSpec Kanban { get; } = new(
		"kanban",
		"Open the Kanban board in the browser, or run or stop its local server.",
		["alog kanban [--port <port>] [--serve] [--stop]"],
		Options:
		[
			new OptionSpec("--port <port>", $"Port of the Kanban server (default {KanbanEndpoint.DefaultPort})."),
			new OptionSpec("--serve", "Run the Kanban server in the foreground until it gets a stop request or a termination signal."),
			new OptionSpec("--stop", "Stop the Kanban server at the port."),
		],
		Examples: ["alog kanban", "alog kanban --serve --port 4174", "alog kanban --stop"],
		Notes:
		[
			"Without --serve or --stop, the command starts the server in the background, waits until it answers, and opens the Kanban board in the browser.",
			"The server listens on 127.0.0.1 only. The Kanban web client comes from the separate Kanban asset package of the tool.",
		],
		Output: new OutputSpec(
			Human: ["Opened Kanban at <url>", "Stopped Kanban at <url>", "No Kanban server was running at <url>"],
			Json: ["host", "port", "url", "reachable", "stopped"]));
}

/// <summary>
/// <c>kanban</c>: starts the Kanban server in the background and opens it, runs it in the foreground (<c>--serve</c>), or stops it (<c>--stop</c>).
/// The server answers the control paths under <c>/__agent_logbook/kanban/</c> (health, stop and discovery).
/// </summary>
internal sealed class KanbanCommand : ICliCommand
{
	public const string Name = "kanban";

	/// <summary>How the foreground server starts. The host program sets it; the native client has no server and fails.</summary>
	internal static Func<int, CancellationToken, Task<IKanbanServer>>? StartKanbanServer { get; set; }

	private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(3);

	public CommandSpec Spec => KanbanSpecs.Kanban;

	public int Run(CliInvocation invocation)
	{
		try
		{
			var port = ParsePort(invocation.Parse.GetValue<string>("--port")) ?? KanbanEndpoint.DefaultPort;
			var serve = invocation.Parse.GetValue<bool>("--serve");
			if (invocation.Parse.GetValue<bool>("--stop"))
			{
				if (serve)
				{
					throw new CommandInputException("--serve and --stop cannot be used together.");
				}

				var result = KanbanEndpoint.StopAsync(port).GetAwaiter().GetResult();
				Print(invocation, result, StopText(result));
				return 0;
			}

			if (serve)
			{
				return ServeAsync(port).GetAwaiter().GetResult();
			}

			var info = StartBackgroundAsync(port, ToolLaunch.Current(), OpenUrl, StartupTimeout, CancellationToken.None).GetAwaiter().GetResult();
			Print(invocation, info, $"Opened Kanban at {info.Url}");
			return 0;
		}
		catch (Exception exception) when (exception is CommandInputException or KanbanStartupException or IOException or HttpRequestException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
	}

	private static Task<IKanbanServer> StartServer(int port, CancellationToken cancellationToken) =>
		(StartKanbanServer ?? throw new KanbanStartupException("This program does not run the Kanban server. Run it through the host program of the tool."))(port, cancellationToken);

	/// <summary>Runs the server until a stop request or a termination signal ends it.</summary>
	internal static async Task<int> ServeAsync(int port)
	{
		using var shutdown = new CancellationTokenSource();
		using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => Cancel(context, shutdown));
		using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => Cancel(context, shutdown));

		await using var server = await StartServer(port, shutdown.Token);
		try
		{
			await Task.WhenAny(server.StopRequested, Task.Delay(Timeout.Infinite, shutdown.Token));
		}
		catch (OperationCanceledException)
		{
			// A termination signal is the normal end of this command.
		}

		await server.StopHostAsync(CancellationToken.None);
		return 0;
	}

	/// <summary>
	/// Starts <c>kanban --serve</c> in a detached process, waits until its health path answers, and opens the URL with <paramref name="openUrl"/>.
	/// </summary>
	internal static async Task<KanbanServerInfo> StartBackgroundAsync(
		int port,
		LocalApiLaunch launch,
		Action<string> openUrl,
		TimeSpan timeout,
		CancellationToken cancellationToken)
	{
		var startInfo = CreateBackgroundStartInfo(port, launch, OperatingSystem.IsWindows());
		using var process = Process.Start(startInfo) ?? throw new KanbanStartupException("The Kanban server process did not start.");

		var url = $"http://{KanbanEndpoint.Host}:{port}";
		using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(timeout);
		try
		{
			while (!deadline.IsCancellationRequested)
			{
				if (await KanbanEndpoint.IsHealthyAsync(client, url, deadline.Token))
				{
					openUrl(url);
					return new KanbanServerInfo(KanbanEndpoint.Host, port, url);
				}

				await Task.Delay(25, deadline.Token);
			}
		}
		catch (Exception exception) when (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
		{
			// The startup time ran out.
		}

		throw new KanbanStartupException($"Kanban server did not start at {url}.");
	}

	/// <summary>
	/// Builds the detached process start info for <c>kanban --serve</c>, binding standard streams to the OS null device
	/// so no unread redirected pipes remain attached when the parent CLI exits.
	/// </summary>
	internal static ProcessStartInfo CreateBackgroundStartInfo(int port, LocalApiLaunch launch, bool isWindows)
	{
		// The Kanban server starts the same program with its own words.
		var arguments = launch.Arguments.Concat([Name, "--serve", "--port", port.ToString(CultureInfo.InvariantCulture)]).ToList();
		if (isWindows)
		{
			var parts = new List<string> { launch.FileName };
			parts.AddRange(arguments);
			var command = string.Join(' ', parts.Select(QuoteForCommandShell)) + " > NUL 2>&1 < NUL";

			// "/s" removes the outer quotes, so the quotes of the parts stay as they are.
			return new ProcessStartInfo("cmd.exe")
			{
				Arguments = "/d /s /c \"" + command + "\"",
				UseShellExecute = false,
				CreateNoWindow = true,
			};
		}

		var info = new ProcessStartInfo("/bin/sh")
		{
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		info.ArgumentList.Add("-c");
		info.ArgumentList.Add("trap '' INT HUP; exec \"$@\" >/dev/null 2>&1 </dev/null");
		info.ArgumentList.Add("alog-kanban");
		info.ArgumentList.Add(launch.FileName);
		foreach (var argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}

		return info;
	}

	private static string QuoteForCommandShell(string value)
	{
		if (value.IndexOfAny(['"', '%', '\r', '\n']) >= 0)
		{
			throw new KanbanStartupException($"The value '{value}' cannot be passed to the Kanban server: it has a quote, a percent sign, or a line break.");
		}

		return "\"" + value + "\"";
	}

	private static void Cancel(PosixSignalContext context, CancellationTokenSource shutdown)
	{
		context.Cancel = true;
		shutdown.Cancel();
	}

	internal static int? ParsePort(string? value)
	{
		if (value is null)
		{
			return null;
		}

		if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
		{
			throw new CommandInputException($"Invalid port: {value}");
		}

		return port;
	}

	private static string StopText(StopKanbanServerResult result) =>
		result.Stopped
			? $"Stopped Kanban at {result.Url}"
			: !result.Reachable
				? $"No Kanban server was running at {result.Url}"
				: $"A server is listening at {result.Url}, but it does not expose the Kanban stop endpoint.";

	private static void Print(CliInvocation invocation, object payload, string text) =>
		HumanConsole.Emit(invocation.Runtime.Stdout, invocation.Json, () => CliJson.Serialize(payload, invocation.Pretty), () => text);

	private static void OpenUrl(string url)
	{
		var startInfo = OperatingSystem.IsWindows()
			? new ProcessStartInfo("cmd") { ArgumentList = { "/c", "start", "", url } }
			: new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { url } };
		startInfo.UseShellExecute = false;
		startInfo.CreateNoWindow = true;
		try
		{
			Process.Start(startInfo)?.Dispose();
		}
		catch (System.ComponentModel.Win32Exception)
		{
			// No browser opener exists on this machine. The command still prints the URL.
		}
	}
}

/// <summary>The background Kanban server did not start. The message is safe to show.</summary>
internal sealed class KanbanStartupException(string message) : Exception(message);
