using System.Text.Json;
using AgentLogbook.Cli;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;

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

		public static async Task<Sandbox> CreateAsync(FakeControlStore? controlStore = null) =>
			new(await FakeLocalHost.StartAsync(new ScriptedStores(), controlStore: controlStore));

		public IReadOnlyList<object?[]> Created => host.Stores.WorkspaceScript.CallsOf(nameof(AgentLogbook.Storage.IWorkspaceInitializer.CreateProjectAsync));

		public ScriptedStores Stores => host.Stores;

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

		var add = sandbox.Run(null, null, "project", "add", "shipyard", ".");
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
		var entry = document.RootElement.GetProperty("projects")[0];
		await Assert.That(entry.GetProperty("alias").GetString()).IsEqualTo("shipyard");
		await Assert.That(entry.GetProperty("project").GetString()).IsEqualTo("shipyard");
		await Assert.That(entry.GetProperty("login").GetString()).IsEqualTo("local");
		await Assert.That(entry.GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(entry.GetProperty("folders").GetArrayLength()).IsEqualTo(2);
		await Assert.That(removeFolder.Exit).IsEqualTo(0);
		await Assert.That(removeProject.Exit).IsEqualTo(0);
		await Assert.That(listEmpty.Out).Contains("The project map is empty");
	}

	[Test]
	public async Task Project_add_refuses_a_folder_that_is_in_another_project_and_a_missing_folder()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		sandbox.Run(null, null, "project", "add", "first", ".");

		var taken = sandbox.Run(null, null, "project", "add", "second", ".");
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
		var addBlocked = sandbox.Run(parent, null, "project", "add", "home", ".");
		var addBelow = sandbox.Run(null, null, "project", "add", "shipyard", ".");
		var list = sandbox.Run(null, null, "project", "list", "--json");
		var blockOwned = sandbox.Run(null, null, "project", "block");
		var unblock = sandbox.Run(parent, null, "project", "unblock");
		var addAfter = sandbox.Run(parent, null, "project", "add", "home", ".");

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
		sandbox.Run(null, null, "project", "add", "shipyard", ".");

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

	[Test]
	public async Task Project_add_with_tenant_stores_binding_and_project_bind_changes_it()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		var otherFolder = Path.Combine(Path.GetDirectoryName(sandbox.Workspace)!, "worktree");
		Directory.CreateDirectory(otherFolder);

		var add = sandbox.Run(null, null, "project", "add", "shipyard", ".", "--tenant", "work", "--json");
		var addSecond = sandbox.Run(null, null, "project", "add", "shipyard", otherFolder, "--json");
		var list = sandbox.Run(null, null, "project", "list", "--json");
		var bindOther = sandbox.Run(null, null, "project", "bind", "shipyard", "--tenant", "other", "--json");
		var bindPersonal = sandbox.Run(null, null, "project", "bind", "shipyard", "--tenant", "personal", "--json");
		var bindProjectName = sandbox.Run(null, null, "project", "bind", "shipyard", "--project-name", "tracker-shipyard", "--json");

		await Assert.That(add.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(add.Out).GetProperty("project").GetProperty("tenant").GetString()).IsEqualTo("work");
		await Assert.That(addSecond.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(addSecond.Out).GetProperty("project").GetProperty("tenant").GetString()).IsEqualTo("work");
		await Assert.That(JsonElement.Parse(list.Out).GetProperty("projects")[0].GetProperty("tenant").GetString()).IsEqualTo("work");
		await Assert.That(JsonElement.Parse(list.Out).GetProperty("projects")[0].GetProperty("folders").GetArrayLength()).IsEqualTo(2);
		await Assert.That(bindOther.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(bindOther.Out).GetProperty("project").GetProperty("tenant").GetString()).IsEqualTo("other");
		await Assert.That(bindPersonal.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(bindPersonal.Out).GetProperty("project").GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(bindProjectName.Exit).IsEqualTo(0);
		var updated = JsonElement.Parse(bindProjectName.Out).GetProperty("project");
		await Assert.That(updated.GetProperty("project").GetString()).IsEqualTo("tracker-shipyard");
		await Assert.That(updated.GetProperty("login").GetString()).IsEqualTo("local");
		await Assert.That(updated.GetProperty("tenant").GetString()).IsEqualTo("personal");
	}

	[Test]
	public async Task Project_add_without_folder_creates_a_folderless_alias_and_list_shows_full_coordinates()
	{
		await using var sandbox = await Sandbox.CreateAsync();

		var addFolderless = sandbox.Run(null, null, "project", "add", "shipyard-profile", "--login", "local", "--tenant", "personal", "--project-name", "shipyard", "--json");
		var listText = sandbox.Run(null, null, "project", "list");

		await Assert.That(addFolderless.Exit).IsEqualTo(0);
		var entry = JsonElement.Parse(addFolderless.Out).GetProperty("project");
		await Assert.That(entry.GetProperty("alias").GetString()).IsEqualTo("shipyard-profile");
		await Assert.That(entry.GetProperty("project").GetString()).IsEqualTo("shipyard");
		await Assert.That(entry.GetProperty("login").GetString()).IsEqualTo("local");
		await Assert.That(entry.GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(entry.GetProperty("folders").GetArrayLength()).IsEqualTo(0);
		await Assert.That((string?)sandbox.Created[0][1]).IsEqualTo("shipyard");
		await Assert.That(listText.Exit).IsEqualTo(0);
		await Assert.That(listText.Out).Contains("shipyard-profile -> shipyard (login: local, tenant: personal)").And.Contains("(no folders)");
	}

	[Test]
	public async Task Project_add_creates_literal_project_name_even_when_it_matches_an_existing_alias()
	{
		await using var sandbox = await Sandbox.CreateAsync();

		var addExisting = sandbox.Run(null, null, "project", "add", "foo", "--project-name", "bar", "--json");
		var addLiteral = sandbox.Run(null, null, "project", "add", "foo-local", "--project-name", "foo", "--json");

		await Assert.That(addExisting.Exit).IsEqualTo(0);
		await Assert.That(addLiteral.Exit).IsEqualTo(0);
		await Assert.That(sandbox.Created.Count).IsEqualTo(2);
		await Assert.That((string?)sandbox.Created[0][1]).IsEqualTo("bar");
		await Assert.That((string?)sandbox.Created[1][1]).IsEqualTo("foo");
		var entry = JsonElement.Parse(addLiteral.Out).GetProperty("project");
		await Assert.That(entry.GetProperty("alias").GetString()).IsEqualTo("foo-local");
		await Assert.That(entry.GetProperty("project").GetString()).IsEqualTo("foo");
	}

	[Test]
	public async Task Project_add_and_project_bind_refuse_an_unregistered_tenant_unknown_login_default_tenant_and_unknown_project()
	{
		await using var sandbox = await Sandbox.CreateAsync(new FakeControlStore());

		var addBad = sandbox.Run(null, null, "project", "add", "shipyard", ".", "--tenant", "missing");
		await Assert.That(addBad.Exit).IsEqualTo(1);
		await Assert.That(addBad.Err).Contains("Tenant 'missing' is not registered.");
		await Assert.That(sandbox.Created.Count).IsEqualTo(0);

		var addDefault = sandbox.Run(null, null, "project", "add", "shipyard", ".", "--tenant", "default");
		await Assert.That(addDefault.Exit).IsEqualTo(1);
		await Assert.That(addDefault.Err).Contains("--tenant personal");

		var addUnknownLogin = sandbox.Run(null, null, "project", "add", "shipyard", ".", "--login", "no-such-login");
		await Assert.That(addUnknownLogin.Exit).IsEqualTo(1);
		await Assert.That(addUnknownLogin.Err).Contains("Saved login \"no-such-login\" was not found");

		var addGood = sandbox.Run(null, null, "project", "add", "shipyard", ".");
		await Assert.That(addGood.Exit).IsEqualTo(0);

		var bindBad = sandbox.Run(null, null, "project", "bind", "shipyard", "--tenant", "missing");
		await Assert.That(bindBad.Exit).IsEqualTo(1);
		await Assert.That(bindBad.Err).Contains("Tenant 'missing' is not registered.");

		var bindDefault = sandbox.Run(null, null, "project", "bind", "shipyard", "--tenant", "default");
		await Assert.That(bindDefault.Exit).IsEqualTo(1);
		await Assert.That(bindDefault.Err).Contains("--tenant personal");

		var bindUnknownLogin = sandbox.Run(null, null, "project", "bind", "shipyard", "--login", "no-such-login");
		await Assert.That(bindUnknownLogin.Exit).IsEqualTo(1);
		await Assert.That(bindUnknownLogin.Err).Contains("Saved login \"no-such-login\" was not found");

		var bindUnknown = sandbox.Run(null, null, "project", "bind", "nope", "--tenant", "personal");
		await Assert.That(bindUnknown.Exit).IsEqualTo(1);
		await Assert.That(bindUnknown.Err).Contains("is not in the project map");

		var bindMissingOption = sandbox.Run(null, null, "project", "bind", "shipyard");
		await Assert.That(bindMissingOption.Exit).IsEqualTo(1);
		await Assert.That(bindMissingOption.Err).Contains("--login").And.Contains("--tenant").And.Contains("--project-name");
	}

	[Test]
	public async Task Project_delete_refuses_while_project_is_bound_to_that_tenant()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		var counts = new ProjectDeleteCounts(2, 1, 0, 0, 0, 0, 0, 2, 0, 0, 0);
		var preview = new ProjectDeletePreview("00000000-0000-0000-0000-000000000010", "PROJ_SHIPYARD", "shipyard", counts);
		sandbox.Stores.TenantScript.On(nameof(ITenantAdmin.InspectProjectDeleteAsync), _ => preview);

		// Added without --tenant: effectively bound to personal.
		await Assert.That(sandbox.Run(null, null, "project", "add", "shipyard", ".").Exit).IsEqualTo(0);

		var boundPersonal = sandbox.Run(null, null, "project", "delete", "shipyard", "--tenant", "personal");
		await Assert.That(boundPersonal.Exit).IsEqualTo(1);
		await Assert.That(boundPersonal.Err).Contains("bound to tenant");
		await Assert.That(sandbox.Stores.TenantScript.CallsOf(nameof(ITenantAdmin.DeleteProjectAsync))).IsEmpty();

		// Also refused when addressed by project reference.
		var boundByRef = sandbox.Run(null, null, "project", "delete", "PROJ_SHIPYARD", "--tenant", "personal");
		await Assert.That(boundByRef.Exit).IsEqualTo(1);
		await Assert.That(boundByRef.Err).Contains("bound to tenant");

		// Rebind to work: deleting from work is refused, deleting from personal is allowed.
		await Assert.That(sandbox.Run(null, null, "project", "bind", "shipyard", "--tenant", "work").Exit).IsEqualTo(0);
		var boundWork = sandbox.Run(null, null, "project", "delete", "shipyard", "--tenant", "work");
		await Assert.That(boundWork.Exit).IsEqualTo(1);
		await Assert.That(boundWork.Err).Contains("bound to tenant");
		await Assert.That(sandbox.Stores.TenantScript.CallsOf(nameof(ITenantAdmin.DeleteProjectAsync))).IsEmpty();
	}

	[Test]
	public async Task Project_delete_inspects_then_deletes_only_with_valid_confirmation_token()
	{
		await using var sandbox = await Sandbox.CreateAsync();
		var counts = new ProjectDeleteCounts(5, 4, 1, 2, 3, 1, 0, 7, 0, 1, 0);
		var preview = new ProjectDeletePreview("00000000-0000-0000-0000-000000000020", "PROJ_SHIPYARD", "shipyard", counts);
		sandbox.Stores.TenantScript
			.On(nameof(ITenantAdmin.InspectProjectDeleteAsync), _ => preview)
			.On(nameof(ITenantAdmin.DeleteProjectAsync), _ => new DeleteProjectResult(preview.ProjectId, preview.ProjectReference, preview.ProjectTitle, counts, Removed: true));

		// Bind project to work so deleting from personal is permitted.
		await Assert.That(sandbox.Run(null, null, "project", "add", "shipyard", ".", "--tenant", "work").Exit).IsEqualTo(0);

		// Missing --tenant is refused.
		var noTenant = sandbox.Run(null, null, "project", "delete", "shipyard");
		await Assert.That(noTenant.Exit).IsEqualTo(1);
		await Assert.That(noTenant.Err).Contains("--tenant");

		// Inspect step returns counts and a confirmation token, and changes nothing.
		var inspect = sandbox.Run(null, null, "project", "delete", "shipyard", "--tenant", "personal", "--json");
		await Assert.That(inspect.Exit).IsEqualTo(0);
		var inspectJson = JsonElement.Parse(inspect.Out);
		var token = inspectJson.GetProperty("confirmationToken").GetString()!;
		await Assert.That(inspectJson.GetProperty("applied").GetBoolean()).IsFalse();
		await Assert.That(inspectJson.GetProperty("counts").GetProperty("entities").GetInt32()).IsEqualTo(5);
		await Assert.That(Guid.TryParseExact(token, "D", out _)).IsTrue();
		await Assert.That(sandbox.Stores.TenantScript.CallsOf(nameof(ITenantAdmin.DeleteProjectAsync))).IsEmpty();

		// Empty or wrong token changes nothing.
		var emptyToken = sandbox.Run(null, null, "project", "delete", "shipyard", "--tenant", "personal", "--confirm", "");
		await Assert.That(emptyToken.Exit).IsEqualTo(1);
		var wrongToken = sandbox.Run(null, null, "project", "delete", "shipyard", "--tenant", "personal", "--confirm", Guid.NewGuid().ToString("D"));
		await Assert.That(wrongToken.Exit).IsEqualTo(1);
		await Assert.That(wrongToken.Err).Contains("Invalid confirmation token");
		await Assert.That(sandbox.Stores.TenantScript.CallsOf(nameof(ITenantAdmin.DeleteProjectAsync))).IsEmpty();

		// Valid token deletes the project.
		var apply = sandbox.Run(null, null, "project", "delete", "shipyard", "--tenant", "personal", "--confirm", token, "--json");
		await Assert.That(apply.Exit).IsEqualTo(0);
		var applyJson = JsonElement.Parse(apply.Out);
		await Assert.That(applyJson.GetProperty("applied").GetBoolean()).IsTrue();
		await Assert.That(applyJson.GetProperty("removed").GetBoolean()).IsTrue();
		await Assert.That(sandbox.Stores.TenantScript.CallsOf(nameof(ITenantAdmin.DeleteProjectAsync)).Count).IsEqualTo(1);
	}
}
