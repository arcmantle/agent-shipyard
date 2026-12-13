using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.AutoStart;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Core.LocalApi;

namespace AgentLogbook.Cli.Tests.Host;

/// <summary>
/// <c>agent-logbook status</c> and <c>agent-logbook stop</c> as real processes against a host process that serves fixed answers. Each test owns one
/// Shipyard data folder and touches only the processes that it started itself. A slow request is a query of the fixed answers that waits.
/// </summary>
[NotInParallel]
public class HostCommandTests
{
	private static string NewWorkspace() => Directory.CreateTempSubdirectory("logbook-host-workspace-").FullName;

	private static Task<(int Exit, string Out, string Err)> HostAsync(string home, params string[] args) =>
		CliProcess.RunAsync(NewWorkspace(), home, args);

	private static JsonElement Json(string text) => JsonElement.Parse(text);

	/// <summary>Starts the host process. A <paramref name="queryDelayMs"/> above 0 makes every entity query of the host wait that long.</summary>
	private static async Task<ServeProcess> StartHostAsync(int queryDelayMs = 0)
	{
		var process = ServeProcess.Start(ServeProcess.NewShipyardHome(), (FixedAnswers.DelayVariable, queryDelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture)));
		await Assert.That(await process.WaitForDiscoveryAsync()).IsNotNull();
		return process;
	}

	/// <summary>Sends one entity query to the host. The host answers it after the delay of its fixed answers, so the request stays active.</summary>
	private static Task<HttpResponseMessage> SendSlowQueryAsync(HttpClient client, string hostUrl)
	{
		var body = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"queryEntities\",\"params\":{\"kind\":\"initiative\"}}", Encoding.UTF8, "application/json");
		return client.PostAsync(new Uri(new Uri(hostUrl), "/rpc"), body);
	}

	private static void WriteDiscovery(string home, Uri url, int processId, DateTimeOffset startedAt)
	{
		var folder = CliProcess.Folder(home).EnsureExists();
		new LocalApiDiscovery(url.GetLeftPart(UriPartial.Authority), url.Port, processId, CliApp.Version, startedAt).Write(folder);
	}

	private static int FreePort()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	/// <summary>A process that is not a Local API host: a long sleep.</summary>
	private static Process StartUnrelatedProcess() =>
		Process.Start(new ProcessStartInfo("sleep", "300") { UseShellExecute = false })!;

	private static async Task WaitUntilGoneAsync(int processId)
	{
		var clock = Stopwatch.StartNew();
		while (clock.Elapsed < TimeSpan.FromSeconds(30))
		{
			try
			{
				using var process = Process.GetProcessById(processId);
				if (process.HasExited)
				{
					return;
				}
			}
			catch (ArgumentException)
			{
				return;
			}

			await Task.Delay(50);
		}

		throw new TimeoutException($"Process {processId} is still running.");
	}

	[Test]
	public async Task Status_of_a_stopped_host_starts_nothing()
	{
		var home = ServeProcess.NewShipyardHome();
		try
		{

			var human = await HostAsync(home, "status");
			var json = await HostAsync(home, "status", "--json");

			await Assert.That(human).IsEqualTo((0, "No Local API host is running. Start it with 'agent-logbook start'.\n", string.Empty));
			await Assert.That(json.Exit).IsEqualTo(0);
			await Assert.That(json.Out).IsEqualTo("{\"command\":\"status\",\"state\":\"stopped\"}\n");
			await Assert.That(LocalApiDiscovery.Read(CliProcess.Folder(home))).IsNull();
			await Assert.That(File.Exists(CliProcess.Folder(home).LogFile)).IsFalse();
		}
		finally
		{
			await CliProcess.StopHostAndCleanAsync(home);
		}
	}

	[Test]
	public async Task Status_of_a_running_host_reports_the_facts_of_the_discovery_file()
	{
		await using var host = await StartHostAsync();
		var discovery = LocalApiDiscovery.Read(host.Folder)!;

		var human = await HostAsync(host.ShipyardHome, "status");
		var json = await HostAsync(host.ShipyardHome, "status", "--json");

		await Assert.That(human.Exit).IsEqualTo(0).Because(human.Err);
		await Assert.That(human.Out).StartsWith("Local API host: running\n");
		await Assert.That(human.Out).Contains($"  URL      {discovery.Url}").And.Contains($"  Process  {discovery.ProcessId}").And.Contains("  Started  ");
		var status = Json(json.Out);
		await Assert.That(status.GetProperty("state").GetString()).IsEqualTo("running");
		await Assert.That(status.GetProperty("url").GetString()).IsEqualTo(discovery.Url);
		await Assert.That(status.GetProperty("port").GetInt32()).IsEqualTo(discovery.Port);
		await Assert.That(status.GetProperty("processId").GetInt32()).IsEqualTo(discovery.ProcessId);
		await Assert.That(status.GetProperty("toolVersion").GetString()).IsEqualTo(CliApp.Version);
		await Assert.That(DateTimeOffset.Parse(status.GetProperty("startedAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture)).IsEqualTo(discovery.StartedAt);
		await Assert.That(LocalApiDiscovery.Read(host.Folder)).IsEqualTo(discovery);
	}

	[Test]
	public async Task Stop_lets_an_active_request_finish_then_ends_the_host_and_a_repeated_stop_changes_nothing()
	{
		await using var host = await StartHostAsync(queryDelayMs: 4000);
		var discovery = LocalApiDiscovery.Read(host.Folder)!;

		using var client = new HttpClient();
		var inFlight = SendSlowQueryAsync(client, discovery.Url);
		await Task.Delay(1000);

		var stopClock = Stopwatch.StartNew();
		var stop = await HostAsync(host.ShipyardHome, "stop");
		stopClock.Stop();
		var answer = await inFlight;
		var body = await answer.Content.ReadAsStringAsync();

		await Assert.That(stop).IsEqualTo((0, $"Stopped the Local API host (process {discovery.ProcessId}).\n", string.Empty));
		await Assert.That(stopClock.Elapsed).IsLessThan(TimeSpan.FromSeconds(20));
		await Assert.That((int)answer.StatusCode).IsEqualTo(200).Because(body);
		await Assert.That(Json(body).GetProperty("result").GetProperty("total").GetInt32()).IsEqualTo(1);
		await Assert.That(await host.WaitForExitAsync()).IsEqualTo(0);
		await Assert.That(LocalApiDiscovery.Read(host.Folder)).IsNull();

		var again = await HostAsync(host.ShipyardHome, "stop", "--json");
		var status = await HostAsync(host.ShipyardHome, "status");

		await Assert.That(again.Exit).IsEqualTo(0).Because(again.Err);
		await Assert.That(again.Out).IsEqualTo("{\"command\":\"stop\",\"state\":\"stopped\"}\n");
		await Assert.That(status.Out).IsEqualTo("No Local API host is running. Start it with 'agent-logbook start'.\n");
	}

	[Test]
	public async Task While_a_stopped_host_drains_status_says_stopping_and_a_repeated_stop_waits_for_the_same_end()
	{
		await using var host = await StartHostAsync(queryDelayMs: 6000);
		var discovery = LocalApiDiscovery.Read(host.Folder)!;

		using var client = new HttpClient();
		var inFlight = SendSlowQueryAsync(client, discovery.Url);
		await Task.Delay(1000);

		var firstStop = HostAsync(host.ShipyardHome, "stop");
		var clock = Stopwatch.StartNew();
		while (LocalApiDiscovery.Read(host.Folder) is not { Stopping: true } && clock.Elapsed < TimeSpan.FromSeconds(10))
		{
			await Task.Delay(50);
		}

		var status = await HostAsync(host.ShipyardHome, "status", "--json");
		var secondStop = await HostAsync(host.ShipyardHome, "stop");
		var first = await firstStop;
		using var answer = await inFlight;

		await Assert.That(status.Exit).IsEqualTo(0).Because(status.Err);
		await Assert.That(Json(status.Out).GetProperty("state").GetString()).IsEqualTo("stopping");
		await Assert.That(secondStop.Exit).IsEqualTo(0).Because(secondStop.Err);
		await Assert.That(secondStop.Out).IsEqualTo($"Stopped the Local API host (process {discovery.ProcessId}).\n");
		await Assert.That(first.Exit).IsEqualTo(0).Because(first.Err);
		await Assert.That((int)answer.StatusCode).IsEqualTo(200);

	}

	[Test]
	public async Task Stopping_an_idle_host_returns_promptly()
	{
		await using var host = await StartHostAsync();
		var clock = Stopwatch.StartNew();

		var stop = await HostAsync(host.ShipyardHome, "stop");

		await Assert.That(stop.Exit).IsEqualTo(0).Because(stop.Err);
		await Assert.That(clock.Elapsed).IsLessThan(TimeSpan.FromSeconds(15));
	}

	[Test]
	public async Task The_stale_file_of_an_ended_host_is_reported_and_start_replaces_it()
	{
		await using var host = await StartHostAsync();
		var home = host.ShipyardHome;
		var discovery = LocalApiDiscovery.Read(host.Folder)!;
		using (var kill = Process.Start("kill", ["-KILL", discovery.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)])!)
		{
			await kill.WaitForExitAsync();
		}

		await host.WaitForExitAsync();
		try
		{
			var status = await HostAsync(home, "status", "--json");
			var stop = await HostAsync(home, "stop");

			await Assert.That(status.Exit).IsEqualTo(1);
			await Assert.That(Json(status.Out).GetProperty("state").GetString()).IsEqualTo("stale");
			await Assert.That(Json(status.Out).GetProperty("processId").GetInt32()).IsEqualTo(discovery.ProcessId);
			await Assert.That(Json(status.Out).GetProperty("reason").GetString()).Contains("which is not running");
			await Assert.That(stop.Exit).IsEqualTo(0).Because(stop.Err);
			await Assert.That(stop.Out).StartsWith("No Local API host is running. The discovery file names process");
			await Assert.That(LocalApiDiscovery.Read(host.Folder)).IsEqualTo(discovery);

			var restart = await HostAsync(home, "start", "--port", CliProcess.FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture), "--json");

			await Assert.That(restart.Exit).IsEqualTo(0).Because(restart.Err);
			await Assert.That(LocalApiDiscovery.Read(host.Folder)!.ProcessId).IsNotEqualTo(discovery.ProcessId);
			await Assert.That((await HostAsync(home, "status")).Exit).IsEqualTo(0);
		}
		finally
		{
			await CliProcess.StopHostAndCleanAsync(home);
		}
	}

	[Test]
	public async Task An_unrelated_process_that_holds_the_discovery_file_is_neither_stopped_nor_adopted()
	{
		var home = ServeProcess.NewShipyardHome();
		using var unrelated = StartUnrelatedProcess();
		try
		{
			// The process runs, and nothing answers at the URL of the file.
			WriteDiscovery(home, new Uri($"http://127.0.0.1:{FreePort()}"), unrelated.Id, DateTimeOffset.UtcNow);
			var before = File.ReadAllBytes(CliProcess.Folder(home).DiscoveryFile);

			var status = await HostAsync(home, "status", "--json");
			var stop = await HostAsync(home, "stop", "--json");
			var start = await HostAsync(home, "start", "--json");

			await Assert.That(status.Exit).IsEqualTo(1);
			await Assert.That(Json(status.Out).GetProperty("state").GetString()).IsEqualTo("stale");
			await Assert.That(Json(status.Out).GetProperty("reason").GetString()).Contains("nothing at").And.Contains("answers as that Local API host");
			await Assert.That(stop.Exit).IsEqualTo(1);
			await Assert.That(stop.Out).IsEmpty();
			await Assert.That(Json(stop.Err).GetProperty("error").GetString()).Contains($"Process {unrelated.Id} is running").And.Contains("is not touched");
			await Assert.That(start.Exit).IsEqualTo(1);
			await Assert.That(start.Out).IsEmpty();
			await Assert.That(Json(start.Err).GetProperty("error").GetString()).Contains("stale");

			await Assert.That(unrelated.HasExited).IsFalse();
			await Assert.That(File.ReadAllBytes(CliProcess.Folder(home).DiscoveryFile)).IsEquivalentTo(before);
		}
		finally
		{
			unrelated.Kill();
			await unrelated.WaitForExitAsync();
			await CliProcess.StopHostAndCleanAsync(home);
		}
	}

	[Test]
	public async Task A_service_that_answers_as_another_process_is_not_the_host()
	{
		var home = ServeProcess.NewShipyardHome();
		using var unrelated = StartUnrelatedProcess();
		var port = FreePort();
		using var listener = new HttpListener();
		listener.Prefixes.Add($"http://127.0.0.1:{port}/");
		listener.Start();
		var stopRequests = 0;
		var serving = ServeAsync(listener, unrelated.Id + 1, () => stopRequests++);
		try
		{
			WriteDiscovery(home, new Uri($"http://127.0.0.1:{port}"), unrelated.Id, DateTimeOffset.UtcNow);

			var status = await HostAsync(home, "status", "--json");
			var stop = await HostAsync(home, "stop");

			await Assert.That(Json(status.Out).GetProperty("state").GetString()).IsEqualTo("stale");
			await Assert.That(stop.Exit).IsEqualTo(1);
			await Assert.That(stop.Err).StartsWith("agent-logbook stop: Process").And.Contains("is not touched");
			await Assert.That(stopRequests).IsEqualTo(0);
			await Assert.That(unrelated.HasExited).IsFalse();
		}
		finally
		{
			listener.Close();
			await serving;
			unrelated.Kill();
			await unrelated.WaitForExitAsync();
			await CliProcess.StopHostAndCleanAsync(home);
		}
	}

	[Test]
	public async Task A_host_that_refuses_the_stop_request_is_reported_and_its_process_keeps_running()
	{
		var home = ServeProcess.NewShipyardHome();
		using var unrelated = StartUnrelatedProcess();
		var port = FreePort();
		using var listener = new HttpListener();
		listener.Prefixes.Add($"http://127.0.0.1:{port}/");
		listener.Start();
		var stopRequests = 0;
		var serving = ServeAsync(listener, unrelated.Id, () => stopRequests++);
		try
		{
			WriteDiscovery(home, new Uri($"http://127.0.0.1:{port}"), unrelated.Id, DateTimeOffset.UtcNow);

			var status = await HostAsync(home, "status", "--json");
			var stop = await HostAsync(home, "stop");

			await Assert.That(Json(status.Out).GetProperty("state").GetString()).IsEqualTo("running");
			{
				var failed = stop;
				await Assert.That(failed.Exit).IsEqualTo(1);
				await Assert.That(failed.Out).IsEmpty();
				await Assert.That(failed.Err).StartsWith("agent-logbook stop: The Local API host at").And.Contains($"(process {unrelated.Id}) refused the stop request with HTTP 500");
			}

			await Assert.That(stopRequests).IsEqualTo(1);
			await Assert.That(unrelated.HasExited).IsFalse();
		}
		finally
		{
			listener.Close();
			await serving;
			unrelated.Kill();
			await unrelated.WaitForExitAsync();
			await CliProcess.StopHostAndCleanAsync(home);
		}
	}

	/// <summary>A host that answers the identity path as <paramref name="reportedProcessId"/> and refuses every stop request with HTTP 500.</summary>
	private static async Task ServeAsync(HttpListener listener, int reportedProcessId, Action onStopRequest)
	{
		while (listener.IsListening)
		{
			HttpListenerContext context;
			try
			{
				context = await listener.GetContextAsync();
			}
			catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
			{
				return;
			}

			if (context.Request.HttpMethod == "POST")
			{
				onStopRequest();
				context.Response.StatusCode = 500;
			}
			else
			{
				var bytes = Encoding.UTF8.GetBytes($"{{\"processId\":{reportedProcessId},\"toolVersion\":\"x\"}}");
				context.Response.ContentType = "application/json";
				await context.Response.OutputStream.WriteAsync(bytes);
			}

			context.Response.Close();
		}
	}
}
