using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.AutoStart;
using AgentLogbook.Client;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

public class InitCommandTests
{
	private static Func<string, string?> Environment(string shipyardHome, params (string Name, string Value)[] extra) =>
		name => name == ShipyardLogbookFolder.HomeVariable
			? shipyardHome
			: extra.Any(item => item.Name == name)
				? extra.First(item => item.Name == name).Value
				: name == "AGENT_SHIPYARD_PROJECT_IDENTITY" ? "test-project" : null;

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-init-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, Func<string, string?> environment, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static Task<FakeLocalHost> StartHostAsync() => FakeLocalHost.StartAsync(new ScriptedStores());

	private static IReadOnlyList<object?[]> Opened(FakeLocalHost host) => host.Stores.WorkspaceScript.CallsOf(nameof(IWorkspaceInitializer.InitializeAsync));

	[Test]
	public async Task Init_opens_the_workspace_of_the_folder_and_prints_the_api_url_as_json()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("My Init Repo");

		var (exit, output, error) = Run(workspace, host.Environment, "init", "--json");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).IsEqualTo($"{{\"command\":\"init\",\"dbPath\":\"{host.Url}\",\"status\":\"ok\"}}\n");
		await Assert.That(error).IsEmpty();
		var open = Opened(host).Single();
		await Assert.That((string?)open[0]).IsEqualTo($"local-{System.Environment.UserName}");
		await Assert.That((string?)open[1]).IsEqualTo("test-project");
	}

	[Test]
	public async Task Init_prints_a_sentence_for_humans_and_a_repeat_run_prints_the_same()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("repeat-repo");

		var first = Run(workspace, host.Environment, "init");
		var second = Run(workspace, host.Environment, "init");
		var pretty = Run(workspace, host.Environment, "init", "--json", "--pretty");

		await Assert.That(first).IsEqualTo((0, $"Initialized data store at {host.Url}\n", string.Empty));
		await Assert.That(second).IsEqualTo(first);
		await Assert.That(pretty.Out).IsEqualTo($"{{\n  \"command\": \"init\",\n  \"dbPath\": \"{host.Url}\",\n  \"status\": \"ok\"\n}}\n");
		await Assert.That(Opened(host).Count).IsEqualTo(3);
	}

	[Test]
	public async Task Init_uses_the_project_of_the_project_map_not_the_folder_name()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("folder-name");
		Func<string, string?> homeOnly = name => name == ShipyardLogbookFolder.HomeVariable ? host.ShipyardHome : null;
		AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver.OpenMap(homeOnly).Add("From The Map", workspace);

		var (exit, _, _) = Run(workspace, homeOnly, "init");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That((string?)Opened(host).Single()[1]).IsEqualTo("From The Map");
	}

	[Test]
	public async Task The_project_identity_option_replaces_the_identity_of_the_workspace_for_a_store_command()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("folder-name");

		var (exit, _, error) = Run(workspace, host.Environment, "init", "--project-identity", "chosen-identity");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(error).IsEmpty();
		await Assert.That((string?)Opened(host).Single()[1]).IsEqualTo("chosen-identity");
	}

	[Test]
	public async Task The_project_identity_option_needs_a_value()
	{
		var (exit, output, error) = Run(NewWorkspace("no-value"), Environment(ServeProcess.NewShipyardHome()), "init", "--project-identity");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).Contains("--project-identity");
	}

	[Test]
	public async Task Init_through_the_api_url_override_reaches_that_host()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("override-repo");
		var emptyHome = ServeProcess.NewShipyardHome();

		var (exit, output, _) = Run(workspace, Environment(emptyHome, (BackendRouter.ApiUrlVariable, host.Url)), "init", "--json");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).IsEqualTo($"{{\"command\":\"init\",\"dbPath\":\"{host.Url}\",\"status\":\"ok\"}}\n");
		await Assert.That(Opened(host).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Init_without_a_running_host_says_to_run_start_and_writes_nothing_to_stdout()
	{
		var workspace = NewWorkspace("no-host");
		var emptyHome = ServeProcess.NewShipyardHome();

		var human = await CliProcess.RunAsync(workspace, emptyHome, "init");
		var json = await CliProcess.RunAsync(workspace, emptyHome, "init", "--json");

		await Assert.That(human.Exit).IsEqualTo(1);
		await Assert.That(human.Out).IsEmpty();
		await Assert.That(human.Err).StartsWith("agent-logbook init: No Local API host is running").And.Contains("agent-logbook start");
		await Assert.That(json.Exit).IsEqualTo(1);
		await Assert.That(json.Out).IsEmpty();
		using var error = JsonDocument.Parse(json.Err);
		await Assert.That(error.RootElement.GetProperty("error").GetString()).StartsWith("No Local API host is running");
		await Assert.That(File.Exists(Path.Combine(emptyHome, "logbook", ShipyardLogbookFolder.DiscoveryFileName))).IsFalse();
	}

	[Test]
	public async Task Init_reports_an_unusable_override_and_an_unreachable_host()
	{
		var workspace = NewWorkspace("bad-route");
		var home = ServeProcess.NewShipyardHome();

		var bad = Run(workspace, Environment(home, (BackendRouter.ApiUrlVariable, "not a url")), "init");
		var unreachable = Run(workspace, Environment(home, (BackendRouter.ApiUrlVariable, "http://127.0.0.1:1")), "init");

		await Assert.That(bad.Exit).IsEqualTo(1);
		await Assert.That(bad.Err).Contains("AGENT_LOGBOOK_API_URL must be an absolute http or https URL");
		await Assert.That(unreachable.Exit).IsEqualTo(1);
		await Assert.That(unreachable.Out).IsEmpty();
		await Assert.That(unreachable.Err).Contains("could not reach");
	}

	[Test]
	public async Task Init_rejects_an_unknown_option_and_an_extra_argument_without_calling_a_host()
	{
		var workspace = NewWorkspace("bad-args");
		var home = ServeProcess.NewShipyardHome();

		var option = Run(workspace, Environment(home), "init", "--bogus");
		var argument = Run(workspace, Environment(home), "init", "extra");

		await Assert.That(option).IsEqualTo((1, string.Empty, "agent-logbook: unknown option '--bogus' for init. Use agent-logbook init --help.\n"));
		await Assert.That(argument.Exit).IsEqualTo(1);
		await Assert.That(argument.Out).IsEmpty();
	}

	[Test]
	public async Task Init_help_describes_the_command_and_names_the_output_fields()
	{
		var workspace = NewWorkspace("help");
		var home = ServeProcess.NewShipyardHome();

		var help = Run(workspace, Environment(home), "init", "--help");
		var viaHelp = Run(workspace, Environment(home), "help", "init");

		await Assert.That(help.Exit).IsEqualTo(0);
		await Assert.That(help.Out).Contains("Initialize the local data store.");
		await Assert.That(help.Out).Contains("Initialized data store at <dbPath>");
		await Assert.That(help.Out).Contains("    dbPath");
		await Assert.That(viaHelp).IsEqualTo(help);
	}
}
