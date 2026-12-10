using System.Globalization;
using System.Net;
using AgentLogbook.Cli.Serve;
using AgentLogbook.Cli.Tests.Serve;
using AgentLogbook.Cli.Site;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests.Site;

/// <summary>The <c>site</c> command: the live site is the Local API host on a chosen port. Each test uses its own Shipyard data folder and database.</summary>
[NotInParallel]
public class SiteCommandTests
{
	private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

	private static (int Exit, string Out, string Err) Run(params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static string Text(int port) => port.ToString(CultureInfo.InvariantCulture);

	[Test]
	public async Task Without_a_site_stop_says_so_in_text_and_in_json()
	{
		var port = FreePort();

		var (humanExit, human, _) = Run("site", "--stop", "--port", Text(port));
		var (jsonExit, json, _) = Run("site", "--stop", "--json", "--port", Text(port));

		await Assert.That(humanExit).IsEqualTo(0);
		await Assert.That(human).IsEqualTo($"No live site was running at http://127.0.0.1:{port}{Environment.NewLine}");
		await Assert.That(jsonExit).IsEqualTo(0);
		await Assert.That(json.Trim()).IsEqualTo($$"""{"host":"127.0.0.1","port":{{port}},"reachable":false,"url":"http://127.0.0.1:{{port}}","stopped":false}""");
	}

	[Test]
	public async Task The_command_refuses_an_invalid_port()
	{
		var (exit, _, error) = Run("site", "--stop", "--port", "70000");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(error).IsEqualTo($"agent-logbook site: Invalid port: 70000{Environment.NewLine}");
	}

	[Test]
	public async Task Stop_reports_a_server_that_does_not_expose_the_stop_path()
	{
		using var other = new HttpListener();
		var port = FreePort();
		other.Prefixes.Add($"http://127.0.0.1:{port}/");
		other.Start();
		var answering = Task.Run(async () =>
		{
			var context = await other.GetContextAsync();
			context.Response.StatusCode = 404;
			context.Response.Close();
		});

		var (exit, output, _) = Run("site", "--stop", "--port", Text(port));
		await answering;

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).Contains("does not expose the agent-logbook stop endpoint");
	}

	[Test]
	public async Task The_help_lists_the_site_options_and_hides_the_foreground_option()
	{
		var (exit, output, _) = Run("help", "site");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).Contains("--stop").And.Contains("--port <port>").And.DoesNotContain("--foreground");
	}

	[Test]
	public async Task The_foreground_site_serves_the_embedded_site_on_its_port_publishes_discovery_and_ends_on_a_stop_request()
	{
		var port = FreePort();
		var url = await LocalPostgresServer.CreateDatabaseUrlAsync();
		await using var process = ServeProcess.StartCommand(["site", "--foreground", "--port", Text(port)], ServeProcess.NewShipyardHome(), url);

		var discovery = await process.WaitForDiscoveryAsync();

		await Assert.That(discovery).IsNotNull();
		await Assert.That(discovery!.Port).IsEqualTo(port);
		var page = await Client.GetAsync($"http://127.0.0.1:{port}/");
		var config = await Client.GetAsync($"http://127.0.0.1:{port}/site-config.json");
		await Assert.That(page.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(page.Content.Headers.ContentType!.MediaType).IsEqualTo("text/html");
		await Assert.That(config.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(process.Output).Contains($"Serving live site at http://127.0.0.1:{port}");

		var result = await SiteCommand.StopAsync(port);

		await Assert.That(result.Reachable).IsTrue();
		await Assert.That(result.Stopped).IsTrue();
		await Assert.That(await process.WaitForExitAsync()).IsEqualTo(0);
		await Assert.That(File.Exists(process.Folder.DiscoveryFile)).IsFalse();
		await Assert.That((await SiteCommand.StopAsync(port)).Reachable).IsFalse();
	}

	[Test]
	public async Task The_foreground_site_fails_with_one_line_when_another_Local_API_host_runs()
	{
		var port = FreePort();
		var url = await LocalPostgresServer.CreateDatabaseUrlAsync();
		await using var first = ServeProcess.Start(ServeProcess.NewShipyardHome(), url);
		await first.WaitForDiscoveryAsync();
		// The second process shares the data folder, so the start lock and the discovery file refuse it.
		await using var second = ServeProcess.StartCommand(["site", "--foreground", "--port", Text(port)], first.ShipyardHome, url);

		var exit = await second.WaitForExitAsync();

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(second.Error).Contains("agent-logbook site: The live site did not start.").And.Contains("already running");
	}

	[Test]
	public async Task The_default_command_starts_a_background_site_that_a_stop_ends()
	{
		var port = FreePort();
		var home = ServeProcess.NewShipyardHome();
		var url = await LocalPostgresServer.CreateDatabaseUrlAsync();
		using var environment = new TemporaryEnvironment((ShipyardLogbookFolder.HomeVariable, home), (LocalPostgresSelection.UrlVariable, url));

		var started = await SiteCommand.StartBackgroundAsync(port, Launch(), Directory.GetCurrentDirectory(), TimeSpan.FromSeconds(60), CancellationToken.None);

		try
		{
			await Assert.That(started.Url).IsEqualTo($"http://127.0.0.1:{port}");
			await Assert.That(started.Started).IsTrue();
			var discovery = LocalApiDiscovery.Read(ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home));
			await Assert.That(discovery!.Port).IsEqualTo(port);
		}
		finally
		{
			var stopped = await SiteCommand.StopAsync(port);
			await Assert.That(stopped.Stopped).IsTrue();
			await WaitUntilUnreachableAsync(port);
		}
	}

	[Test]
	public async Task The_background_start_fails_when_the_site_process_ends_first()
	{
		var port = FreePort();
		using var environment = new TemporaryEnvironment(
			(ShipyardLogbookFolder.HomeVariable, ServeProcess.NewShipyardHome()),
			(LocalPostgresSelection.UrlVariable, LocalPostgresServer.UnreachableUrl));

		var failure = await Assert.That(async () => await SiteCommand.StartBackgroundAsync(port, Launch(), Directory.GetCurrentDirectory(), TimeSpan.FromSeconds(60), CancellationToken.None))
			.Throws<LiveSiteStartupException>();

		await Assert.That(failure!.Message).Contains("Live site process exited before it became reachable with code 1.");
	}

	[Test]
	public async Task The_background_start_fails_when_another_server_holds_the_port()
	{
		using var other = new HttpListener();
		var port = FreePort();
		other.Prefixes.Add($"http://127.0.0.1:{port}/");
		other.Start();
		var answering = Task.Run(async () =>
		{
			while (other.IsListening)
			{
				try
				{
					var context = await other.GetContextAsync();
					context.Response.StatusCode = 200;
					context.Response.Close();
				}
				catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
				{
					return;
				}
			}
		});
		using var environment = new TemporaryEnvironment(
			(ShipyardLogbookFolder.HomeVariable, ServeProcess.NewShipyardHome()),
			(LocalPostgresSelection.UrlVariable, await LocalPostgresServer.CreateDatabaseUrlAsync()));

		var failure = await Assert.That(async () => await SiteCommand.StartBackgroundAsync(port, Launch(), Directory.GetCurrentDirectory(), TimeSpan.FromSeconds(60), CancellationToken.None))
			.Throws<LiveSiteStartupException>();
		other.Stop();
		await answering;

		await Assert.That(failure!.Message).Contains("exited before it became reachable");
	}

	private static LocalApiLaunch Launch() =>
		new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", [typeof(CliApp).Assembly.Location, "serve"]);

	private static async Task WaitUntilUnreachableAsync(int port)
	{
		var deadline = DateTime.UtcNow.AddSeconds(15);
		while ((await SiteCommand.StopAsync(port)).Reachable)
		{
			if (DateTime.UtcNow > deadline)
			{
				throw new TimeoutException($"The site at port {port} did not stop.");
			}

			await Task.Delay(50);
		}
	}

	private static int FreePort()
	{
		using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	/// <summary>Sets process environment variables for a test and restores them. The background start passes them to its child process.</summary>
	private sealed class TemporaryEnvironment : IDisposable
	{
		private readonly (string Name, string? Old)[] previous;

		public TemporaryEnvironment(params (string Name, string Value)[] values)
		{
			previous = values.Select(value => (value.Name, Environment.GetEnvironmentVariable(value.Name))).ToArray();
			foreach (var (name, value) in values)
			{
				Environment.SetEnvironmentVariable(name, value);
			}
		}

		public void Dispose()
		{
			foreach (var (name, old) in previous)
			{
				Environment.SetEnvironmentVariable(name, old);
			}
		}
	}
}
