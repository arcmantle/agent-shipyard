using System.Text.Json;
using AgentLogbook.Cli;
using AgentLogbook.Cli.FakeHost;

namespace AgentLogbook.Cli.Tests;

public class ProjectCommandTests
{
	/// <summary>A Shipyard home with a running fake host (project add makes the project on the server) and one workspace folder.</summary>
	private sealed class Sandbox : IAsyncDisposable
	{
		private readonly string parent = Directory.CreateTempSubdirectory("logbook-cli-project-").FullName;
		private readonly FakeLocalHost host;

		private Sandbox(FakeLocalHost host)
		{
			this.host = host;
			Home = host.ShipyardHome;
			Workspace = Path.Combine(parent, "repo");
			Directory.CreateDirectory(Path.Combine(Workspace, "src"));
			File.WriteAllText(Path.Combine(Workspace, "pnpm-workspace.yaml"), "");
		}

		public static async Task<Sandbox> CreateAsync() => new(await FakeLocalHost.StartAsync(new ScriptedStores()));

		public IReadOnlyList<object?[]> Created => host.Stores.WorkspaceScript.CallsOf(nameof(AgentLogbook.Storage.IWorkspaceInitializer.CreateProjectAsync));

		public string Home { get; }

		public string Workspace { get; }

		public Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
			name => name == "AGENT_SHIPYARD_HOME" ? Home : variables.Where(variable => variable.Name == name).Select(variable => variable.Value).FirstOrDefault();

		public (int Exit, string Out, string Err) Run(string? folder, Func<string, string?>? environment, params string[] args)
		{
			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var exit = CliApp.Run(args, stdout, stderr, folder ?? Workspace, environment ?? Environment());
			return (exit, stdout.ToString(), stderr.ToString());
		}

		public async ValueTask DisposeAsync()
		{
			await host.DisposeAsync();
			Directory.Delete(parent, recursive: true);
		}
	}

	[Test]
	public async Task Project_add_list_and_remove_change_the_map()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		var other = Path.Combine(Path.GetDirectoryName(sandbox.Workspace)!, "worktree");
		Directory.CreateDirectory(other);

		var add = sandbox.Run(null, null, "project", "add", "shipyard");
		var addOther = sandbox.Run(null, null, "project", "add", "shipyard", other);
		var list = sandbox.Run(null, null, "project", "list", "--json");
		var removeFolder = sandbox.Run(null, null, "project", "remove", "shipyard", other);
		var removeProject = sandbox.Run(null, null, "project", "remove", "shipyard");
		var listEmpty = sandbox.Run(null, null, "project", "list");

		await Assert.That(add.Exit).IsEqualTo(0);
		await Assert.That(addOther.Exit).IsEqualTo(0);
		await Assert.That(sandbox.Created.Count).IsEqualTo(2);
		await Assert.That((string?)sandbox.Created[0][1]).IsEqualTo("shipyard");
		using var document = JsonDocument.Parse(list.Out);
		var folders = document.RootElement.GetProperty("projects")[0].GetProperty("folders");
		await Assert.That(folders.GetArrayLength()).IsEqualTo(2);
		await Assert.That(removeFolder.Exit).IsEqualTo(0);
		await Assert.That(removeProject.Exit).IsEqualTo(0);
		await Assert.That(listEmpty.Out).Contains("The project map is empty");
	}

	[Test]
	public async Task Project_add_refuses_a_folder_that_is_in_another_project_and_a_missing_folder()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		sandbox.Run(null, null, "project", "add", "first");

		var taken = sandbox.Run(null, null, "project", "add", "second");
		var missing = sandbox.Run(null, null, "project", "add", "second", Path.Combine(sandbox.Workspace, "nope"));

		await Assert.That(taken.Exit).IsEqualTo(1);
		await Assert.That(taken.Err).Contains("already belongs to the project \"first\"");
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Err).Contains("does not exist");
		await Assert.That(sandbox.Created.Count).IsEqualTo(1);
	}

	[Test]
	public async Task A_blocked_folder_is_never_a_project_but_the_folders_below_it_can_be()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		var parent = Path.GetDirectoryName(sandbox.Workspace)!;

		var block = sandbox.Run(parent, null, "project", "block");
		var addBlocked = sandbox.Run(parent, null, "project", "add", "home");
		var addBelow = sandbox.Run(null, null, "project", "add", "shipyard");
		var list = sandbox.Run(null, null, "project", "list", "--json");
		var blockOwned = sandbox.Run(null, null, "project", "block");
		var unblock = sandbox.Run(parent, null, "project", "unblock");
		var addAfter = sandbox.Run(parent, null, "project", "add", "home");

		await Assert.That(block.Exit).IsEqualTo(0);
		await Assert.That(addBlocked.Exit).IsEqualTo(1);
		await Assert.That(addBlocked.Err).Contains("is blocked");
		await Assert.That(addBelow.Exit).IsEqualTo(0);
		using var document = JsonDocument.Parse(list.Out);
		await Assert.That(document.RootElement.GetProperty("blocked").GetArrayLength()).IsEqualTo(1);
		await Assert.That(blockOwned.Exit).IsEqualTo(1);
		await Assert.That(blockOwned.Err).Contains("belongs to the project");
		await Assert.That(unblock.Exit).IsEqualTo(0);
		await Assert.That(addAfter.Exit).IsEqualTo(0);
	}

	[Test]
	public async Task Project_remove_names_an_unknown_project_and_an_unknown_folder()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		sandbox.Run(null, null, "project", "add", "shipyard");

		var unknownProject = sandbox.Run(null, null, "project", "remove", "nothing");
		var unknownFolder = sandbox.Run(null, null, "project", "remove", "shipyard", Path.Combine(sandbox.Workspace, "src"));

		await Assert.That(unknownProject.Exit).IsEqualTo(1);
		await Assert.That(unknownProject.Err).Contains("The project \"nothing\" is not in the project map");
		await Assert.That(unknownFolder.Exit).IsEqualTo(1);
		await Assert.That(unknownFolder.Err).Contains("is not in the project \"shipyard\"");
	}

	[Test]
	public async Task A_command_that_moves_the_whole_tenant_needs_no_project()
	{
		await using var sandbox = await Sandbox.CreateAsync();

		var (_, _, error) = sandbox.Run(null, null, "cloud", "migrate", "--dry-run");

		await Assert.That(error).DoesNotContain("is not in a project");
	}
}
