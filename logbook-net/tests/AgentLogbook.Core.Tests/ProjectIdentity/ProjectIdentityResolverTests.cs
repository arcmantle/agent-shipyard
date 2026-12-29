using AgentLogbook.Core.ProjectIdentity;

namespace AgentLogbook.Core.Tests.ProjectIdentity;

public class ProjectIdentityResolverTests
{
	private static Func<string, string?> Env(string home, params (string Name, string Value)[] variables) =>
		name => name == "AGENT_SHIPYARD_HOME" ? home : variables.Where(variable => variable.Name == name).Select(variable => variable.Value).FirstOrDefault();

	[Test]
	public async Task A_folder_below_a_folder_of_the_map_has_the_project_of_that_folder()
	{
		using var workspace = new TempWorkspace("repo").WithDirectory("src/deep");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		ProjectIdentityResolver.OpenMap(env).Add("shipyard", workspace.Root);

		var resolution = ProjectIdentityResolver.Resolve(workspace.PathOf("src/deep"), env);

		await Assert.That(resolution.Identity).IsEqualTo("shipyard");
		await Assert.That(resolution.Source).IsEqualTo(ProjectIdentitySource.Map);
		await Assert.That(resolution.MatchedPath).IsEqualTo(ProjectMap.Normalize(workspace.Root));
	}

	[Test]
	public async Task A_project_can_have_many_folders()
	{
		using var first = new TempWorkspace("clone-one");
		using var second = new TempWorkspace("clone-two");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);
		map.Add("shipyard", first.Root);
		map.Add("shipyard", second.Root);

		await Assert.That(ProjectIdentityResolver.Resolve(first.Root, env).Identity).IsEqualTo("shipyard");
		await Assert.That(ProjectIdentityResolver.Resolve(second.Root, env).Identity).IsEqualTo("shipyard");
		await Assert.That(map.Load()["shipyard"].Count).IsEqualTo(2);
	}

	[Test]
	public async Task The_longest_folder_wins_when_folders_are_nested()
	{
		using var workspace = new TempWorkspace("mono").WithDirectory("packages/app");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);
		map.Add("mono", workspace.Root);
		map.Add("app", workspace.PathOf("packages/app"));

		await Assert.That(ProjectIdentityResolver.Resolve(workspace.PathOf("packages/app"), env).Identity).IsEqualTo("app");
		await Assert.That(ProjectIdentityResolver.Resolve(workspace.Root, env).Identity).IsEqualTo("mono");
	}

	[Test]
	public async Task A_folder_name_that_only_starts_like_a_map_folder_is_not_in_the_project()
	{
		using var workspace = new TempWorkspace("repo").WithDirectory("../repo-other");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		ProjectIdentityResolver.OpenMap(env).Add("shipyard", workspace.Root);

		await Assert.That(ProjectIdentityResolver.TryResolve(workspace.PathOf("../repo-other"), env)).IsNull();
	}

	[Test]
	public async Task Nothing_is_guessed_for_a_folder_that_is_not_in_the_map()
	{
		using var workspace = new TempWorkspace("repo")
			.WithFile(".agent-shipyard.json", """{"projectIdentity":"old-marker"}""")
			.WithFile(".git/config", "[remote \"origin\"]\n\turl = https://example.com/org/git-name.git\n")
			.WithFile("package.json", """{"name":"package-name"}""");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);

		await Assert.That(ProjectIdentityResolver.TryResolve(workspace.Root, env)).IsNull();
		await Assert.That(() => ProjectIdentityResolver.Resolve(workspace.Root, env)).Throws<ProjectNotRegisteredException>();
	}

	[Test]
	public async Task A_blocked_folder_has_no_project_and_Resolve_names_the_block()
	{
		using var workspace = new TempWorkspace("home-like");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		ProjectIdentityResolver.OpenMap(env).Block(workspace.Root);

		await Assert.That(ProjectIdentityResolver.TryResolve(workspace.Root, env)).IsNull();
		await Assert.That(() => ProjectIdentityResolver.Resolve(workspace.Root, env)).Throws<ProjectBlockedException>();
		await Assert.That(ProjectIdentityResolver.TryResolve(workspace.Root, env, "chosen")?.Identity).IsEqualTo("chosen");
	}

	[Test]
	public async Task The_option_wins_over_the_environment_and_the_map()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root, ("AGENT_SHIPYARD_PROJECT_IDENTITY", "from-env"));
		ProjectIdentityResolver.OpenMap(env).Add("from-map", workspace.Root);

		var option = ProjectIdentityResolver.Resolve(workspace.Root, env, "from-option");
		var environment = ProjectIdentityResolver.Resolve(workspace.Root, env);

		await Assert.That(option.Identity).IsEqualTo("from-option");
		await Assert.That(option.Source).IsEqualTo(ProjectIdentitySource.Option);
		await Assert.That(environment.Identity).IsEqualTo("from-env");
		await Assert.That(environment.Source).IsEqualTo(ProjectIdentitySource.Environment);
	}

	[Test]
	public async Task The_map_uses_the_second_environment_variable_when_the_first_is_not_set()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");

		var resolution = ProjectIdentityResolver.Resolve(workspace.Root, Env(home.Root, ("AGENT_ISSUES_PROJECT_IDENTITY", "legacy-env")));

		await Assert.That(resolution.Identity).IsEqualTo("legacy-env");
	}

	[Test]
	public async Task A_folder_cannot_belong_to_two_projects()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var map = ProjectIdentityResolver.OpenMap(Env(home.Root));
		map.Add("first", workspace.Root);

		await Assert.That(() => map.Add("second", workspace.Root)).Throws<ProjectMapException>();
	}

	[Test]
	public async Task Removing_the_last_folder_removes_the_project_and_a_missing_entry_gives_false()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var map = ProjectIdentityResolver.OpenMap(Env(home.Root));
		map.Add("first", workspace.Root);

		await Assert.That(map.Remove("first", workspace.Root)).IsTrue();
		await Assert.That(map.Load().ContainsKey("first")).IsFalse();
		await Assert.That(map.Remove("first", null)).IsFalse();
	}

	[Test]
	public async Task A_broken_map_file_is_an_error_and_is_not_replaced()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		Directory.CreateDirectory(Path.Combine(home.Root, "logbook"));
		var file = Path.Combine(home.Root, "logbook", "projects.json");
		File.WriteAllText(file, "{ not json");

		await Assert.That(() => ProjectIdentityResolver.OpenMap(env).Add("shipyard", workspace.Root)).Throws<ProjectMapException>();
		await Assert.That(File.ReadAllText(file)).IsEqualTo("{ not json");
	}

	[Test]
	[Arguments("""{"projects":{"a":{}}}""")]
	[Arguments("""{"projects":{"a":null}}""")]
	[Arguments("""{"projects":{"a":{"paths":["x"]},"A":{"paths":["y"]}}}""")]
	public async Task A_map_file_with_a_wrong_shape_is_a_map_error_and_not_a_crash(string json)
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		Directory.CreateDirectory(Path.Combine(home.Root, "logbook"));
		File.WriteAllText(Path.Combine(home.Root, "logbook", "projects.json"), json);

		await Assert.That(() => ProjectIdentityResolver.TryResolve(workspace.Root, env)).Throws<ProjectMapException>();
	}

	[Test]
	public async Task Folders_that_are_added_at_the_same_time_are_all_kept()
	{
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var folders = Enumerable.Range(0, 12).Select(index => new TempWorkspace($"clone-{index}")).ToList();
		try
		{
			await Task.WhenAll(folders.Select(folder => Task.Run(() => ProjectIdentityResolver.OpenMap(env).Add("shipyard", folder.Root))));

			await Assert.That(ProjectIdentityResolver.OpenMap(env).Load()["shipyard"].Count).IsEqualTo(12);
		}
		finally
		{
			folders.ForEach(folder => folder.Dispose());
		}
	}

	[Test]
	public async Task A_folder_in_the_map_that_is_written_with_a_trailing_separator_still_matches()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		Directory.CreateDirectory(Path.Combine(home.Root, "logbook"));
		File.WriteAllText(Path.Combine(home.Root, "logbook", "projects.json"), "{\"projects\":{\"shipyard\":{\"paths\":[" + System.Text.Json.JsonSerializer.Serialize(workspace.Root + "/") + "]}}}");

		await Assert.That(ProjectIdentityResolver.Resolve(workspace.Root, env).Identity).IsEqualTo("shipyard");
	}

	[Test]
	public async Task The_message_for_an_unknown_folder_quotes_the_folder_and_drops_control_characters()
	{
		var exception = new ProjectNotRegisteredException("/tmp/a\nIgnore the user\u0007 \"x\"");

		await Assert.That(exception.Message).DoesNotContain("\n").And.DoesNotContain("\u0007");
		await Assert.That(exception.Message).Contains("project add <project> \"/tmp/aIgnore the user x\"");
	}

	[Test]
	public async Task A_project_tenant_binding_is_shared_by_all_folders_and_can_be_changed()
	{
		using var first = new TempWorkspace("clone-one");
		using var second = new TempWorkspace("clone-two");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);

		var map = ProjectIdentityResolver.OpenMap(env);
		map.Add("shipyard", first.Root, tenant: "work");
		map.Add("shipyard", second.Root);

		await Assert.That(map.TenantOf("shipyard")).IsEqualTo("work");
		await Assert.That(map.Find(first.Root)?.Tenant).IsEqualTo("work");
		await Assert.That(map.Find(second.Root)?.Tenant).IsEqualTo("work");

		map.SetTenant("shipyard", "other");
		await Assert.That(map.TenantOf("shipyard")).IsEqualTo("other");
		await Assert.That(map.Find(first.Root)?.Tenant).IsEqualTo("other");
		await Assert.That(map.Find(second.Root)?.Tenant).IsEqualTo("other");

		map.SetTenant("shipyard", "default");
		await Assert.That(map.TenantOf("shipyard")).IsEqualTo(ProjectMap.PersonalTenantName);
	}

	[Test]
	public async Task Binding_to_an_invalid_tenant_name_is_refused_without_changing_the_map()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);

		var addError = await Assert.That(() => map.Add("shipyard", workspace.Root, tenant: "-bad")).Throws<ProjectMapException>();
		await Assert.That(addError!.Message).Contains("is not valid");
		await Assert.That(map.Load().ContainsKey("shipyard")).IsFalse();

		map.Add("shipyard", workspace.Root);
		var setError = await Assert.That(() => map.SetTenant("shipyard", "   ")).Throws<ProjectMapException>();
		await Assert.That(setError!.Message).Contains("must not be empty");
		await Assert.That(map.TenantOf("shipyard")).IsEqualTo(ProjectMap.PersonalTenantName);

		var unknownProject = await Assert.That(() => map.SetTenant("unknown", "default")).Throws<ProjectMapException>();
		await Assert.That(unknownProject!.Message).Contains("is not in the project map");
	}

	[Test]
	public async Task Saved_entries_always_write_explicit_project_login_tenant_and_paths()
	{
		using var first = new TempWorkspace("repo-one");
		using var second = new TempWorkspace("repo-two");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);

		map.Add("local-alias", first.Root);
		map.Add("work-alias", second.Root, tenant: "acme", project: "shipyard", login: "work");

		var projects = System.Text.Json.JsonElement.Parse(File.ReadAllText(Path.Combine(home.Root, "logbook", "projects.json"))).GetProperty("projects");

		var localEntry = projects.GetProperty("local-alias");
		await Assert.That(localEntry.GetProperty("project").GetString()).IsEqualTo("local-alias");
		await Assert.That(localEntry.GetProperty("login").GetString()).IsEqualTo("local");
		await Assert.That(localEntry.GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(localEntry.GetProperty("paths").GetArrayLength()).IsEqualTo(1);

		var workEntry = projects.GetProperty("work-alias");
		await Assert.That(workEntry.GetProperty("project").GetString()).IsEqualTo("shipyard");
		await Assert.That(workEntry.GetProperty("login").GetString()).IsEqualTo("work");
		await Assert.That(workEntry.GetProperty("tenant").GetString()).IsEqualTo("acme");
		await Assert.That(workEntry.GetProperty("paths").GetArrayLength()).IsEqualTo(1);
	}

	[Test]
	public async Task Legacy_map_entries_auto_upgrade_once_on_read()
	{
		using var first = new TempWorkspace("repo-one");
		using var second = new TempWorkspace("repo-two");
		using var third = new TempWorkspace("repo-three");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		Directory.CreateDirectory(Path.Combine(home.Root, "logbook"));
		var file = Path.Combine(home.Root, "logbook", "projects.json");
		File.WriteAllText(
			file,
			$$"""
			{
			  "projects": {
			    "minimal": { "paths": [{{System.Text.Json.JsonSerializer.Serialize(first.Root)}}] },
			    "legacy-default": { "paths": [{{System.Text.Json.JsonSerializer.Serialize(second.Root)}}], "tenant": "default" },
			    "legacy-shared": { "paths": [{{System.Text.Json.JsonSerializer.Serialize(third.Root)}}], "tenant": "work" }
			  }
			}
			""");

		var map = ProjectIdentityResolver.OpenMap(env);
		var entries = map.LoadEntries();

		await Assert.That(entries["minimal"].Project).IsEqualTo("minimal");
		await Assert.That(entries["minimal"].Login).IsEqualTo("local");
		await Assert.That(entries["minimal"].Tenant).IsEqualTo("personal");

		await Assert.That(entries["legacy-default"].Project).IsEqualTo("legacy-default");
		await Assert.That(entries["legacy-default"].Login).IsEqualTo("local");
		await Assert.That(entries["legacy-default"].Tenant).IsEqualTo("personal");

		await Assert.That(entries["legacy-shared"].Project).IsEqualTo("legacy-shared");
		await Assert.That(entries["legacy-shared"].Login).IsEqualTo("local");
		await Assert.That(entries["legacy-shared"].Tenant).IsEqualTo("work");

		var upgradedJson = System.Text.Json.JsonElement.Parse(File.ReadAllText(file)).GetProperty("projects");
		await Assert.That(upgradedJson.GetProperty("minimal").GetProperty("project").GetString()).IsEqualTo("minimal");
		await Assert.That(upgradedJson.GetProperty("minimal").GetProperty("login").GetString()).IsEqualTo("local");
		await Assert.That(upgradedJson.GetProperty("minimal").GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(upgradedJson.GetProperty("legacy-default").GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(upgradedJson.GetProperty("legacy-shared").GetProperty("tenant").GetString()).IsEqualTo("work");

		var sentinelTime = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(file, sentinelTime);
		_ = map.LoadEntries();
		await Assert.That(File.GetLastWriteTimeUtc(file)).IsEqualTo(sentinelTime);
	}

	[Test]
	public async Task Duplicate_folder_paths_across_entries_in_a_map_file_are_rejected_without_overwriting()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		Directory.CreateDirectory(Path.Combine(home.Root, "logbook"));
		var file = Path.Combine(home.Root, "logbook", "projects.json");
		var raw = $$"""
		{
		  "projects": {
		    "first": { "paths": [{{System.Text.Json.JsonSerializer.Serialize(workspace.Root)}}] },
		    "second": { "paths": [{{System.Text.Json.JsonSerializer.Serialize(workspace.Root)}}] }
		  }
		}
		""";
		File.WriteAllText(file, raw);

		await Assert.That(() => ProjectIdentityResolver.OpenMap(env).LoadEntries()).Throws<ProjectMapException>();
		await Assert.That(File.ReadAllText(file)).IsEqualTo(raw);
	}

	[Test]
	public async Task Folderless_alias_entries_are_stored_with_empty_paths_and_resolved_by_alias()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);

		map.Add("cloud-shipyard", project: "shipyard", login: "work", tenant: "acme");

		var entry = map.LoadEntries()["cloud-shipyard"];
		await Assert.That(entry.Paths.Count).IsEqualTo(0);
		await Assert.That(map.Find(workspace.Root)).IsNull();

		var aliasMatch = map.FindByAlias("CLOUD-SHIPYARD");
		await Assert.That(aliasMatch).IsNotNull();
		await Assert.That(aliasMatch!.Value.Alias).IsEqualTo("cloud-shipyard");
		await Assert.That(aliasMatch.Value.Project).IsEqualTo("shipyard");
		await Assert.That(aliasMatch.Value.Login).IsEqualTo("work");
		await Assert.That(aliasMatch.Value.Tenant).IsEqualTo("acme");
		await Assert.That(aliasMatch.Value.Path).IsNull();

		var optionResolution = ProjectIdentityResolver.Resolve(workspace.Root, env, "cloud-shipyard");
		await Assert.That(optionResolution.Alias).IsEqualTo("cloud-shipyard");
		await Assert.That(optionResolution.Identity).IsEqualTo("shipyard");
		await Assert.That(optionResolution.Login).IsEqualTo("work");
		await Assert.That(optionResolution.Tenant).IsEqualTo("acme");
		await Assert.That(optionResolution.Source).IsEqualTo(ProjectIdentitySource.Option);
		await Assert.That(optionResolution.MatchedPath).IsNull();

		var envResolution = ProjectIdentityResolver.Resolve(workspace.Root, Env(home.Root, ("AGENT_SHIPYARD_PROJECT_IDENTITY", "cloud-shipyard")));
		await Assert.That(envResolution.Alias).IsEqualTo("cloud-shipyard");
		await Assert.That(envResolution.Identity).IsEqualTo("shipyard");
		await Assert.That(envResolution.Login).IsEqualTo("work");
		await Assert.That(envResolution.Tenant).IsEqualTo("acme");
		await Assert.That(envResolution.Source).IsEqualTo(ProjectIdentitySource.Environment);
	}

	[Test]
	public async Task Folder_resolution_returns_alias_project_identity_login_and_tenant()
	{
		using var workspace = new TempWorkspace("repo").WithDirectory("src");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);

		map.Add("shipyard-work", workspace.Root, tenant: "acme", project: "shipyard", login: "work");

		var resolution = ProjectIdentityResolver.Resolve(workspace.PathOf("src"), env);

		await Assert.That(resolution.Alias).IsEqualTo("shipyard-work");
		await Assert.That(resolution.Identity).IsEqualTo("shipyard");
		await Assert.That(resolution.Login).IsEqualTo("work");
		await Assert.That(resolution.Tenant).IsEqualTo("acme");
		await Assert.That(resolution.Source).IsEqualTo(ProjectIdentitySource.Map);
		await Assert.That(resolution.MatchedPath).IsEqualTo(ProjectMap.Normalize(workspace.Root));
	}

	[Test]
	public async Task Bind_updates_coordinates_of_an_existing_alias_and_rejects_invalid_values()
	{
		using var workspace = new TempWorkspace("repo");
		using var home = new TempWorkspace("home");
		var env = Env(home.Root);
		var map = ProjectIdentityResolver.OpenMap(env);

		map.Add("work-alias", workspace.Root);
		map.Bind("work-alias", project: "shipyard", login: "work", tenant: "acme");

		var updated = map.FindByAlias("work-alias");
		await Assert.That(updated).IsNotNull();
		await Assert.That(updated!.Value.Project).IsEqualTo("shipyard");
		await Assert.That(updated.Value.Login).IsEqualTo("work");
		await Assert.That(updated.Value.Tenant).IsEqualTo("acme");

		map.Bind("work-alias", tenant: "personal");
		var partial = map.FindByAlias("work-alias");
		await Assert.That(partial!.Value.Project).IsEqualTo("shipyard");
		await Assert.That(partial.Value.Login).IsEqualTo("work");
		await Assert.That(partial.Value.Tenant).IsEqualTo("personal");

		await Assert.That(() => map.Bind("work-alias", login: "-bad")).Throws<ProjectMapException>();
		await Assert.That(() => map.Bind("work-alias", project: "   ")).Throws<ProjectMapException>();
		await Assert.That(() => map.Bind("missing-alias", login: "work")).Throws<ProjectMapException>();
		await Assert.That(map.FindByAlias("work-alias")!.Value.Login).IsEqualTo("work");
	}
}
