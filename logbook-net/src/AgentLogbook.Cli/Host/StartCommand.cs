using System.Globalization;
using System.Runtime.InteropServices;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Kanban;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Host;

/// <summary>
/// <c>agent-logbook start</c> starts the Local API host in the background, or runs it in the foreground (<c>--foreground</c>).
/// The host serves the API and the live site on one fixed port, and it runs until <c>agent-logbook stop</c>. No other command starts it.
/// </summary>
internal sealed class StartCommand : IHiddenOptionsCommand
{
	public const string Name = "start";

	/// <summary>The default port of the host and the live site. It is an uncommon port, so it does not clash with other local servers.</summary>
	public const int DefaultPort = 48317;

	public CommandSpec Spec { get; } = new(
		Name,
		"Start the Local API host and the live site in the background.",
		["agent-logbook start [--port <port>]"],
		Options: [new OptionSpec("--port <port>", $"Port for the host and the live site. Defaults to {DefaultPort}.")],
		Examples: ["agent-logbook start", "agent-logbook start --port 48400", "agent-logbook start --json"],
		Notes:
		[
			"The command starts a detached host process, then returns when the host answers. The host runs until 'agent-logbook stop'.",
			"The live site is served at the URL of the host for as long as the host runs.",
			"No other command starts the host. A command that needs it fails when it does not run.",
			"When a host already runs, the command prints its URL and changes nothing.",
		],
		Output: new OutputSpec(
			Human: ["Local API host: started (or running), then the URL, site, process, version and start time on aligned lines."],
			Json: ["command", "state", "url", "port", "processId", "toolVersion", "startedAt", "reason", "stoppedProcessId", "started"]));

	public IReadOnlyList<OptionSpec> HiddenOptions { get; } =
	[
		new OptionSpec("--foreground", "Run the host in this process."),
	];

	/// <summary>How the foreground host starts. The host program sets it. The native client has none and fails; the test tool sets a host on fixed answers.</summary>
	internal static Func<Func<string, string?>, int, CancellationToken, Task<IForegroundHost>>? StartHost { get; set; }

	public int Run(CliInvocation invocation)
	{
		try
		{
			var port = KanbanCommand.ParsePort(invocation.Parse.GetValue<string>("--port"));
			return invocation.Parse.GetValue<bool>("--foreground")
				? ServeAsync(invocation, port ?? DefaultPort).GetAwaiter().GetResult()
				: StartBackgroundAsync(invocation, port, CancellationToken.None).GetAwaiter().GetResult();
		}
		catch (Exception exception) when (exception is CommandInputException or LocalApiUnavailableException or LocalApiHostControlException or ShipyardDataFolderException or IOException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
	}

	private static async Task<int> StartBackgroundAsync(CliInvocation invocation, int? requestedPort, CancellationToken cancellationToken)
	{
		var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		var status = await LocalApiHostControl.InspectAsync(folder, cancellationToken: cancellationToken);
		// The file of an ended process is no host. The new host replaces it.
		if (status.State != LocalApiHostState.Stopped && !(status.State == LocalApiHostState.Stale && !status.ProcessAlive))
		{
			if (status.State != LocalApiHostState.Running)
			{
				return CliStore.Fail(invocation, Name, $"The Local API host is {HostOutput.StateName(status.State)}. {status.Reason} Run 'agent-logbook status'. If no Local API host process exists, remove {folder.DiscoveryFile}.");
			}

			if (requestedPort is { } wanted && wanted != status.Discovery!.Port)
			{
				return CliStore.Fail(invocation, Name, $"The Local API host already runs on port {status.Discovery.Port}. Run 'agent-logbook stop' before you start it on port {wanted}.");
			}

			HostOutput.Print(invocation, HostOutput.From(Name, status.State, status.Discovery, started: false), HostOutput.Running(status.Discovery!));
			return 0;
		}

		var port = requestedPort ?? DefaultPort;
		var tool = ToolLaunch.Current();
		var launch = new LocalApiLaunch(tool.FileName, [.. tool.Arguments, Name, "--foreground", "--port", port.ToString(CultureInfo.InvariantCulture)]);
		await LocalApiStarter.StartAsync(folder, launch, invocation.Runtime.GetEnvironmentVariable, probeClient: null, LocalApiStarter.DefaultStartTimeout, cancellationToken);

		// The route proved a live host. The file says which one it is.
		var started = LocalApiDiscovery.Read(folder)
			?? throw new LocalApiUnavailableException($"The host answered, but {folder.DiscoveryFile} does not describe it.");
		// A start that lost a race to a concurrent start finds the host of the winner. It reports that host and not a start.
		if (requestedPort is { } wantedPort && wantedPort != started.Port)
		{
			return CliStore.Fail(invocation, Name, $"The Local API host already runs on port {started.Port}. Run 'agent-logbook stop' before you start it on port {wantedPort}.");
		}

		HostOutput.Print(invocation, HostOutput.From(Name, LocalApiHostState.Running, started, started: true), HostOutput.Running(started, "Local API host: started"));
		return 0;
	}

	/// <summary>Runs the Local API host on the port until a stop request or a termination signal ends it.</summary>
	private static async Task<int> ServeAsync(CliInvocation invocation, int port)
	{
		using var shutdown = new CancellationTokenSource();
		using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => Cancel(context, shutdown));
		using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => Cancel(context, shutdown));

		IForegroundHost host;
		try
		{
			host = await (StartHost ?? throw new LocalApiStartupException("This program does not run the host. Run it through the host program of the tool."))(invocation.Runtime.GetEnvironmentVariable, port, shutdown.Token);
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
			return 0;
		}
		catch (LocalApiStartupException exception)
		{
			return CliStore.Fail(invocation, Name, $"The Local API host did not start. {exception.Message}");
		}

		await using (host)
		{
			HumanConsole.WriteLine(invocation.Runtime.Stdout, $"Local API host {host.Discovery.ToolVersion} listening on {host.Discovery.Url} (process {host.Discovery.ProcessId}).");
			invocation.Runtime.Stdout.Flush();

			// A termination signal or a stop request through the local control path ends the host the same way.
			using var stopping = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, host.StopRequested);
			try
			{
				await Task.Delay(Timeout.Infinite, stopping.Token);
			}
			catch (OperationCanceledException)
			{
				// A termination signal or a stop request is the normal end of this command.
			}

			await host.StopAsync(CancellationToken.None);
		}

		return 0;
	}

	private static void Cancel(PosixSignalContext context, CancellationTokenSource shutdown)
	{
		context.Cancel = true;
		shutdown.Cancel();
	}
}
