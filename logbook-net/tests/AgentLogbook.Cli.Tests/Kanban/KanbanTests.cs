using System.Net;
using AgentLogbook.Cli.Kanban;
using AgentLogbook.Client;
using AgentLogbook.Kanban.Assets;
using AgentLogbook.LocalHost;

namespace AgentLogbook.Cli.Tests.Kanban;

/// <summary>The Kanban server and the <c>kanban</c> command. The tests start loopback servers on free ports and open no browser.</summary>
public partial class KanbanTests
{
	private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

	private static (int Exit, string Out, string Err) Run(params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task The_asset_package_embeds_the_built_client()
	{
		var entry = KanbanAssets.FindEntryPoint();

		await Assert.That(entry).IsNotNull();
		await Assert.That(System.Text.Encoding.UTF8.GetString(entry!.Content)).Contains("<div id=\"app\"></div>");
		await Assert.That(KanbanAssets.Find("/../index.html")).IsNull();
		await Assert.That(KanbanAssets.Find("/assets/missing.js")).IsNull();
	}

	[Test]
	public async Task The_server_serves_the_shell_for_root_and_component_routes_and_the_assets_with_their_cache_rules()
	{
		await using var server = await KanbanServer.StartAsync(0);

		var root = await Client.GetAsync(server.Info.Url);
		var component = await Client.GetAsync($"{server.Info.Url}/components/kanban-button");
		await Assert.That(root.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(component.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await root.Content.ReadAsStringAsync()).Contains("<div id=\"app\"></div>");
		await Assert.That(await component.Content.ReadAsStringAsync()).Contains("<div id=\"app\"></div>");
		await Assert.That(root.Headers.CacheControl!.NoStore).IsTrue();

		var script = Regex().Match(await root.Content.ReadAsStringAsync()).Value;
		var asset = await Client.GetAsync(server.Info.Url + script);
		await Assert.That(asset.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(asset.Content.Headers.ContentType!.MediaType).IsEqualTo("text/javascript");
		await Assert.That(asset.Headers.CacheControl!.ToString()).IsEqualTo("public, max-age=31536000, immutable");
	}

	[Test]
	public async Task The_discovery_route_lists_the_projects_and_boards()
	{
		await using var server = await KanbanServer.StartAsync(0);

		var response = await Client.GetAsync(server.Info.Url + KanbanEndpoint.DiscoveryPath);
		var json = System.Text.Json.JsonElement.Parse(await response.Content.ReadAsStringAsync());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
		await Assert.That(json.GetProperty("projects")[0].GetProperty("id").GetString()).IsEqualTo("agent-logbook");
		await Assert.That(json.GetProperty("projects")[0].GetProperty("boards")[0].GetProperty("id").GetString()).IsEqualTo("active-work");
	}

	[Test]
	public async Task The_control_paths_accept_only_their_method()
	{
		await using var server = await KanbanServer.StartAsync(0);

		var health = await Client.GetAsync(server.Info.Url + KanbanEndpoint.HealthPath);
		var postHealth = await Client.PostAsync(server.Info.Url + KanbanEndpoint.HealthPath, null);
		var getStop = await Client.GetAsync(server.Info.Url + KanbanEndpoint.StopPath);
		var postRoot = await Client.PostAsync(server.Info.Url, null);

		await Assert.That(await health.Content.ReadAsStringAsync()).IsEqualTo("Kanban server running");
		await Assert.That(postHealth.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
		await Assert.That(getStop.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
		await Assert.That(postRoot.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
		await Assert.That(server.StopRequested.IsCompleted).IsFalse();
	}

	[Test]
	public async Task A_stop_request_completes_StopRequested_and_the_command_reports_it()
	{
		await using var server = await KanbanServer.StartAsync(0);

		var (exit, output, _) = Run("kanban", "--stop", "--port", server.Info.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).IsEqualTo($"Stopped Kanban at {server.Info.Url}{Environment.NewLine}");
		await server.StopRequested.WaitAsync(TimeSpan.FromSeconds(5));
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

		var (exit, output, _) = Run("kanban", "--stop", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
		await answering;

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).Contains("does not expose the Kanban stop endpoint");
	}

	[Test]
	public async Task Serve_runs_until_a_stop_request_ends_it()
	{
		var port = FreePort();
		KanbanCommand.StartKanbanServer = async (listenPort, cancellationToken) => await KanbanServer.StartAsync(listenPort, cancellationToken);
		var serving = Task.Run(() => KanbanCommand.ServeAsync(port));
		var url = $"http://127.0.0.1:{port}";
		await WaitUntilHealthyAsync(url);

		var result = await KanbanEndpoint.StopAsync(port);

		await Assert.That(result.Stopped).IsTrue();
		await Assert.That(await serving.WaitAsync(TimeSpan.FromSeconds(10))).IsEqualTo(0);
		await Assert.That((await KanbanEndpoint.StopAsync(port)).Reachable).IsFalse();
		KanbanCommand.StartKanbanServer = null;
	}

	[Test]
	public async Task Without_a_server_stop_says_so_in_text_and_in_json()
	{
		var port = FreePort();

		var (humanExit, human, _) = Run("kanban", "--stop", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
		var (jsonExit, json, _) = Run("kanban", "--stop", "--json", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));

		await Assert.That(humanExit).IsEqualTo(0);
		await Assert.That(human).IsEqualTo($"No Kanban server was running at http://127.0.0.1:{port}{Environment.NewLine}");
		await Assert.That(jsonExit).IsEqualTo(0);
		await Assert.That(json.Trim()).IsEqualTo($$"""{"host":"127.0.0.1","port":{{port}},"reachable":false,"stopped":false,"url":"http://127.0.0.1:{{port}}"}""");
	}

	[Test]
	public async Task The_command_refuses_serve_with_stop_and_an_invalid_port()
	{
		var (bothExit, _, bothError) = Run("kanban", "--serve", "--stop");
		var (portExit, _, portError) = Run("kanban", "--stop", "--port", "70000");

		await Assert.That(bothExit).IsEqualTo(1);
		await Assert.That(bothError).IsEqualTo($"alog kanban: --serve and --stop cannot be used together.{Environment.NewLine}");
		await Assert.That(portExit).IsEqualTo(1);
		await Assert.That(portError).IsEqualTo($"alog kanban: Invalid port: 70000{Environment.NewLine}");
	}

	[Test]
	public async Task The_help_lists_the_kanban_options()
	{
		var (exit, output, _) = Run("help", "kanban");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).Contains("--serve").And.Contains("--stop").And.Contains("--port <port>");
	}

	[Test]
	public async Task The_background_start_detaches_standard_streams_without_redirected_pipes_on_Windows_and_Unix()
	{
		var windowsLaunch = new LocalApiLaunch(@"C:\Program Files\dotnet\dotnet.exe", [@"C:\tools\host dir\AgentLogbook.LocalHost.dll"]);
		var windowsInfo = KanbanCommand.CreateBackgroundStartInfo(4174, windowsLaunch, isWindows: true);

		await Assert.That(windowsInfo.FileName).IsEqualTo("cmd.exe");
		await Assert.That(windowsInfo.UseShellExecute).IsFalse();
		await Assert.That(windowsInfo.CreateNoWindow).IsTrue();
		await Assert.That(windowsInfo.RedirectStandardInput).IsFalse();
		await Assert.That(windowsInfo.RedirectStandardOutput).IsFalse();
		await Assert.That(windowsInfo.RedirectStandardError).IsFalse();
		await Assert.That(windowsInfo.Arguments).IsEqualTo(
			"/d /s /c \"\"C:\\Program Files\\dotnet\\dotnet.exe\" \"C:\\tools\\host dir\\AgentLogbook.LocalHost.dll\" \"kanban\" \"--serve\" \"--port\" \"4174\" > NUL 2>&1 < NUL\"");

		var unixLaunch = new LocalApiLaunch("/usr/local/bin/dotnet", ["/opt/logbook/AgentLogbook.LocalHost.dll"]);
		var unixInfo = KanbanCommand.CreateBackgroundStartInfo(4174, unixLaunch, isWindows: false);

		await Assert.That(unixInfo.FileName).IsEqualTo("/bin/sh");
		await Assert.That(unixInfo.UseShellExecute).IsFalse();
		await Assert.That(unixInfo.CreateNoWindow).IsTrue();
		await Assert.That(unixInfo.RedirectStandardInput).IsFalse();
		await Assert.That(unixInfo.RedirectStandardOutput).IsFalse();
		await Assert.That(unixInfo.RedirectStandardError).IsFalse();
		await Assert.That(unixInfo.ArgumentList).IsEquivalentTo([
			"-c",
			"trap '' INT HUP; exec \"$@\" >/dev/null 2>&1 </dev/null",
			"alog-kanban",
			"/usr/local/bin/dotnet",
			"/opt/logbook/AgentLogbook.LocalHost.dll",
			"kanban",
			"--serve",
			"--port",
			"4174",
		]);
	}

	[Test]
	[Arguments("C:\\a\"b\\host.dll")]
	[Arguments("C:\\%PATH%\\host.dll")]
	[Arguments("C:\\a\nb\\host.dll")]
	public async Task The_Windows_background_start_refuses_unsafe_command_shell_characters(string argument)
	{
		var launch = new LocalApiLaunch("dotnet.exe", [argument]);

		await Assert.That(() => KanbanCommand.CreateBackgroundStartInfo(4174, launch, isWindows: true))
			.Throws<KanbanStartupException>();
	}

	[Test]
	public async Task The_default_command_starts_a_background_server_that_a_stop_ends()
	{
		var port = FreePort();
		// The host program runs the server. The native client has none.
		var cli = typeof(KanbanServer).Assembly.Location;
		var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
		var opened = new List<string>();

		var info = await KanbanCommand.StartBackgroundAsync(port, new LocalApiLaunch(dotnet, [cli]), opened.Add, TimeSpan.FromSeconds(30), CancellationToken.None);

		try
		{
			await Assert.That(info.Url).IsEqualTo($"http://127.0.0.1:{port}");
			await Assert.That(opened).IsEquivalentTo([info.Url]);
			var response = await Client.GetAsync(info.Url + KanbanEndpoint.DiscoveryPath);
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		}
		finally
		{
			await KanbanEndpoint.StopAsync(port);
		}
	}

	private static async Task WaitUntilHealthyAsync(string url)
	{
		var deadline = DateTime.UtcNow.AddSeconds(10);
		while (!await KanbanEndpoint.IsHealthyAsync(Client, url, CancellationToken.None))
		{
			if (DateTime.UtcNow > deadline)
			{
				throw new TimeoutException($"{url} did not become healthy.");
			}

			await Task.Delay(25);
		}
	}

	private static int FreePort()
	{
		using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	[System.Text.RegularExpressions.GeneratedRegex("/assets/[^\"]+\\.js")]
	private static partial System.Text.RegularExpressions.Regex Regex();
}
