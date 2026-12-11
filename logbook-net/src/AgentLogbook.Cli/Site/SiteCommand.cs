using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AgentLogbook.Api;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Kanban;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Cli.Serve;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;

namespace AgentLogbook.Cli.Site;

/// <summary>Where a live site started.</summary>
internal sealed record LiveSiteStarted(string Host, int Port, bool Started, string Url);

/// <summary>What the foreground live site reports when it listens.</summary>
internal sealed record LiveSiteInfo(string Host, int Port, string Url, string DefaultTenant);

/// <summary>What a stop request found at a port.</summary>
internal sealed record StopLiveSiteResult(string Host, int Port, bool Reachable, string Url, bool Stopped);

/// <summary>
/// <c>site</c>: starts the live site in the background, runs it in the foreground (<c>--foreground</c>), or stops it (<c>--stop</c>).
/// The live site is the Local API host on a chosen port. It serves the embedded site, <c>/site-config.json</c>, <c>/events</c> and the API.
/// Its discovery is the Local API discovery file. Its control is the local stop path <c>POST /local/host/stop</c>.
/// </summary>
internal sealed class SiteCommand : IHiddenOptionsCommand
{
	public const string Name = "site";
	public const int DefaultPort = 4173;
	public const string Host = "127.0.0.1";

	private const string StopPath = "/local/host/stop";
	private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

	public CommandSpec Spec { get; } = new(
		Name,
		"Start the live site in the background and print its URL.",
		["agent-logbook site [--port <port>]", "agent-logbook site --stop [--port <port>]", "agent-logbook site --json"],
		Options: [new OptionSpec("--port <port>", $"Port for the local HTTP server. Defaults to {DefaultPort}.")],
		Examples: ["agent-logbook site", "agent-logbook site --port 4300", "agent-logbook site --stop"],
		Notes:
		[
			"The command starts a detached site process, then returns immediately.",
			"Use agent-logbook site --stop to close the live site.",
		],
		Output: new OutputSpec(Human: ["Started live site at <url>"], Json: ["host", "port", "url", "started"]));

	public IReadOnlyList<OptionSpec> HiddenOptions { get; } =
	[
		new OptionSpec("--foreground", "Run the live site in this process."),
		new OptionSpec("--stop", "Stop the live site at the port."),
	];

	public int Run(CliInvocation invocation)
	{
		try
		{
			var port = KanbanCommand.ParsePort(invocation.Parse.GetValue<string>("--port"));
			if (invocation.Parse.GetValue<bool>("--foreground"))
			{
				return ServeAsync(invocation, port ?? DefaultPort).GetAwaiter().GetResult();
			}

			if (invocation.Parse.GetValue<bool>("--stop"))
			{
				var result = StopAsync(port ?? DefaultPort).GetAwaiter().GetResult();
				Print(invocation, result, StopText(result));
				return 0;
			}

			var started = StartBackgroundAsync(port ?? DefaultPort, ServeLaunch.Current(), invocation.Runtime.WorkingDirectory, StartupTimeout, CancellationToken.None)
				.GetAwaiter().GetResult();
			Print(invocation, started, $"Started live site at {started.Url}");
			return 0;
		}
		catch (Exception exception) when (exception is CommandInputException or LiveSiteStartupException or IOException or HttpRequestException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
	}

	/// <summary>How the foreground site starts its host. The test tool replaces it with a host on fixed answers.</summary>
	internal static Func<Func<string, string?>, int, CancellationToken, Task<LocalApiHost>> StartHost { get; set; } =
		(getEnvironmentVariable, port, cancellationToken) => LocalApiHost.StartAsync(CliApp.Version, getEnvironmentVariable, Environment.UserName, port, cancellationToken);

	/// <summary>Runs the Local API host on the port until a stop request or a termination signal ends it.</summary>
	private static async Task<int> ServeAsync(CliInvocation invocation, int port)
	{
		using var shutdown = new CancellationTokenSource();
		using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => Cancel(context, shutdown));
		using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => Cancel(context, shutdown));

		LocalApiHost host;
		try
		{
			host = await StartHost(invocation.Runtime.GetEnvironmentVariable, port, shutdown.Token);
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
			return 0;
		}
		catch (LocalApiStartupException exception)
		{
			return CliStore.Fail(invocation, Name, $"The live site did not start. {exception.Message}");
		}

		await using (host)
		{
			var info = new LiveSiteInfo(Host, host.Discovery.Port, host.Discovery.Url, $"local-{Environment.UserName}");
			Print(
				invocation,
				info,
				string.Join('\n', $"Serving live site at {info.Url}", $"Port: {info.Port}", "Keep this process running to continue serving the live site."));
			invocation.Runtime.Stdout.Flush();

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

	/// <summary>
	/// Starts <c>site --foreground</c> in a detached process and waits until the site answers at its URL. It fails when the process ends first,
	/// and it ends the process when the site does not answer in time.
	/// </summary>
	internal static async Task<LiveSiteStarted> StartBackgroundAsync(
		int port,
		LocalApiLaunch launch,
		string workingDirectory,
		TimeSpan timeout,
		CancellationToken cancellationToken)
	{
		// The launch of the Local API host ends in its `serve` word. The live site starts the same program with its own words.
		var arguments = launch.Arguments.Take(launch.Arguments.Count - 1).Concat([Name, "--foreground", "--port", port.ToString(CultureInfo.InvariantCulture)]);
		var startInfo = new ProcessStartInfo(launch.FileName)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = workingDirectory,
		};
		foreach (var argument in arguments)
		{
			startInfo.ArgumentList.Add(argument);
		}

		Process process;
		try
		{
			process = Process.Start(startInfo) ?? throw new LiveSiteStartupException("The live site process did not start.");
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			throw new LiveSiteStartupException($"The live site process did not start. {exception.Message}");
		}

		using (process)
		{
			var started = false;
			try
			{
				// The detached site runs on its own. The command does not read its output, so close the pipes it holds.
				process.StandardInput.Close();

				var url = $"http://{Host}:{port}";
				using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
				using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				deadline.CancelAfter(timeout);
				try
				{
					while (!deadline.IsCancellationRequested)
					{
						if (process.HasExited)
						{
							throw new LiveSiteStartupException($"Live site process exited before it became reachable with code {process.ExitCode}.");
						}

						// The answer must come from the process that this command started, not from another server on the port.
						if (await IsOwnHostAsync(client, url, process.Id, deadline.Token))
						{
							started = true;
							return new LiveSiteStarted(Host, port, true, url);
						}

						await Task.Delay(25, deadline.Token);
					}
				}
				catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
				{
					// The startup time ran out.
				}

				throw new LiveSiteStartupException($"Live site did not become reachable at {url}.");
			}
			finally
			{
				if (!started && !process.HasExited)
				{
					process.Kill(entireProcessTree: true);
				}
			}
		}
	}

	/// <summary>
	/// Asks the live site at a port to stop. A refused or reset connection means that no site runs there.
	/// A server that does not answer in time, or that does not accept the stop request, is reachable but not stopped.
	/// </summary>
	internal static async Task<StopLiveSiteResult> StopAsync(int port, CancellationToken cancellationToken = default)
	{
		var url = $"http://{Host}:{port}";
		using var client = new HttpClient { Timeout = StopTimeout };
		try
		{
			using var response = await client.PostAsJsonAsync(url + StopPath, new { }, cancellationToken);
			return new StopLiveSiteResult(Host, port, true, url, response.StatusCode == HttpStatusCode.Accepted);
		}
		catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return new StopLiveSiteResult(Host, port, true, url, false);
		}
		catch (HttpRequestException exception) when (IsConnectionRefused(exception))
		{
			return new StopLiveSiteResult(Host, port, false, url, false);
		}
	}

	private static async Task<bool> IsOwnHostAsync(HttpClient client, string url, int processId, CancellationToken cancellationToken)
	{
		try
		{
			using var response = await client.GetAsync(url + "/local/host", cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				return false;
			}

			using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
			return document.RootElement.TryGetProperty("processId", out var id) && id.TryGetInt32(out var value) && value == processId;
		}
		catch (Exception exception) when (exception is HttpRequestException || exception is System.Text.Json.JsonException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			// The background site has not bound its port yet, it did not answer in time, or another server answers.
			return false;
		}
	}

	private static bool IsConnectionRefused(HttpRequestException exception)
	{
		for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
		{
			if (inner is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.ConnectionReset or SocketError.Shutdown })
			{
				return true;
			}
		}

		return exception.InnerException is IOException;
	}

	private static void Cancel(PosixSignalContext context, CancellationTokenSource shutdown)
	{
		context.Cancel = true;
		shutdown.Cancel();
	}

	private static string StopText(StopLiveSiteResult result) =>
		result.Stopped
			? $"Stopped live site at {result.Url}"
			: result.Reachable
				? $"A server is listening at {result.Url}, but it does not expose the agent-logbook stop endpoint."
				: $"No live site was running at {result.Url}";

	private static void Print(CliInvocation invocation, object payload, string text) =>
		HumanConsole.Emit(invocation.Runtime.Stdout, invocation.Json, () => CliJson.Serialize(payload, invocation.Pretty), () => text);
}

/// <summary>The live site did not start. The message is safe to show.</summary>
internal sealed class LiveSiteStartupException(string message) : Exception(message);
