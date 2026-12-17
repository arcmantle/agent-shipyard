using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>The command <c>backup git --now</c> against a Local API host that serves the fixture project, and a temporary bare repository.</summary>
[NotInParallel]
public class BackupGitRunCommandTests
{
	[Before(Class)]
	public static void IsolateGit() => GitTestIsolation.Apply();

	private static (int Exit, string Out, string Err) Run(string workspace, FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static ScriptedStores Stores()
	{
		var bundle = ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;
		var chain = bundle.Chains.Entities.Single(item => item.Head.Kind == "project").Head;
		var project = new WorkspaceEntity(chain.Id, chain.Reference, chain.ShortReference ?? chain.Reference, chain.Title);
		var stores = new ScriptedStores();
		stores.WorkspaceScript.On(nameof(IWorkspaceInitializer.InitializeAsync), arguments => new InitializedWorkspace((string)arguments[0]!, project, project, false, project, project));
		stores.MigrationScript.Returns(nameof(IMigrationBundleStore.ExportAsync), bundle);
		stores.MigrationScript.Returns(nameof(IMigrationBundleStore.ExportTenantContentAsync), TenantFixture.WithSecrets());
		return stores;
	}

	private static string NewWorkspace()
	{
		var root = Directory.CreateTempSubdirectory("logbook-cli-backup-").FullName;
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static async Task<string> NewBare()
	{
		var path = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-bare-").FullName, "remote.git");
		var result = await new ProcessRunner().RunAsync(new ProcessRequest("git", ["init", "--bare", "--quiet", "-b", "main", path]), CancellationToken.None);
		return result.ExitCode == 0 ? path : throw new InvalidOperationException(result.Error);
	}

	[Test]
	public async Task The_run_mirrors_to_the_repository_exits_0_and_status_shows_the_result()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		var bare = await NewBare();
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", bare);

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");
		var status = Run(NewWorkspace(), host, "backup", "git", "status");

		await Assert.That(run.Exit).IsEqualTo(0);
		await Assert.That(run.Out).Contains("Pushed");
		await Assert.That(status.Out).Contains("succeeded").And.Contains("Pushed");
		await Assert.That(Directory.Exists(Path.Combine(host.Folder.Path, "backup-repo", ".git"))).IsTrue();
	}

	[Test]
	public async Task The_steps_go_to_standard_error_as_plain_lines_and_standard_output_has_only_the_result()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		var bare = await NewBare();
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", bare);

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");
		var json = Run(NewWorkspace(), host, "backup", "git", "--now", "--json");

		await Assert.That(run.Exit).IsEqualTo(0).Because(run.Err);
		var steps = run.Err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		await Assert.That(steps).Contains("Reading the login of the host");
		await Assert.That(steps.Any(step => step.StartsWith("Reading project 1 of ", StringComparison.Ordinal))).IsTrue();
		await Assert.That(steps).Contains("Cloning or fetching the repository").And.Contains("Committing").And.Contains("Pushing (attempt 1)");
		await Assert.That(steps.Distinct().Count()).IsEqualTo(steps.Length);
		await Assert.That(run.Err.Contains('\u001b') || run.Err.Contains('\r')).IsFalse();
		await Assert.That(run.Out).Contains("Pushed").And.DoesNotContain("Cloning or fetching").And.DoesNotContain("Pushing (attempt");
		await Assert.That(json.Out).StartsWith("{").And.DoesNotContain("Cloning or fetching");
		await Assert.That(json.Err).Contains("Cloning or fetching the repository");
	}

	[Test]
	public async Task A_failed_run_keeps_its_exit_code_and_message_and_prints_them_after_the_steps()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		var missing = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-missing-").FullName, "none.git");
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", missing);

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");

		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(run.Out).IsEmpty();
		await Assert.That(run.Err).Contains("Cloning or fetching the repository");
		await Assert.That(run.Err.LastIndexOf("git clone failed", StringComparison.Ordinal)).IsGreaterThan(run.Err.IndexOf("Cloning or fetching the repository", StringComparison.Ordinal));
	}

	[Test]
	public async Task The_run_writes_the_tenant_folder_from_the_host_and_no_secret_of_it_reaches_the_repository_or_the_output()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		var bare = await NewBare();
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", bare);

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");

		await Assert.That(run.Exit).IsEqualTo(0).Because(run.Err);
		var clone = Path.Combine(host.Folder.Path, "backup-repo");
		var tenantFolder = Directory.GetDirectories(clone).Where(folder => Path.GetFileName(folder) != ".git").SelectMany(folder => Directory.GetDirectories(folder, "tenant")).Single();
		await Assert.That(File.Exists(Path.Combine(tenantFolder, "tenant.json"))).IsTrue();
		// The restore side reads the folder that the run wrote: the secrets are placeholders and the sections are valid.
		var content = ProjectArchive.ReadTenantFolder(tenantFolder);
		await Assert.That(content.Themes.Single().Name).IsEqualTo("Night [REDACTED:github-token]");
		var history = (await new ProcessRunner().RunAsync(new ProcessRequest("git", ["--git-dir", bare, "log", "-p", "--all"]), CancellationToken.None)).Output;
		var files = (await new ProcessRunner().RunAsync(new ProcessRequest("git", ["--git-dir", bare, "ls-tree", "-r", "--name-only", "main"]), CancellationToken.None)).Output;
		foreach (var secret in new[] { TenantFixture.Secret, TenantFixture.OlderSecret })
		{
			await Assert.That(history.Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
			await Assert.That(files.Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
			await Assert.That((run.Out + run.Err).Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
		}

		await Assert.That(files).Contains("/tenant/tenant.json");
		await Assert.That(run.Out).Contains("Redacted");
	}

	[Test]
	public async Task The_run_mirrors_every_registered_tenant_in_one_commit_each_in_its_own_folder_and_the_same_project_does_not_clash()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		File.WriteAllText(host.Folder.SettingsFile, "{ \"tenants\": [ { \"name\": \"work\", \"database\": \"agent_logbook_work\" } ] }");
		var bare = await NewBare();
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", bare);

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");

		await Assert.That(run.Exit).IsEqualTo(0).Because(run.Err);
		await Assert.That(run.Out).Contains("2 tenants");
		var files = (await new ProcessRunner().RunAsync(new ProcessRequest("git", ["--git-dir", bare, "ls-tree", "-r", "--name-only", "main"]), CancellationToken.None)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		var commits = (await new ProcessRunner().RunAsync(new ProcessRequest("git", ["--git-dir", bare, "rev-list", "--count", "main"]), CancellationToken.None)).Output.Trim();
		var login = "local-" + Environment.UserName;
		await Assert.That(commits).IsEqualTo("1");
		await Assert.That(files.Any(file => file.StartsWith(login + "/projects/", StringComparison.Ordinal) && file.EndsWith("/manifest.json", StringComparison.Ordinal))).IsTrue();
		await Assert.That(files.Any(file => file.StartsWith(login + ".work/projects/", StringComparison.Ordinal) && file.EndsWith("/manifest.json", StringComparison.Ordinal))).IsTrue();
		await Assert.That(files).Contains(login + "/tenant/tenant.json");
		await Assert.That(files).Contains(login + ".work/tenant/tenant.json");
	}

	private static async Task<string[]> FilesOf(string bare) =>
		(await new ProcessRunner().RunAsync(new ProcessRequest("git", ["--git-dir", bare, "ls-tree", "-r", "--name-only", "main"]), CancellationToken.None)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

	[Test]
	public async Task The_run_on_the_local_route_needs_no_project_in_the_folder()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		var bare = await NewBare();
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", bare);
		var plain = Directory.CreateTempSubdirectory("logbook-cli-noproject-").FullName;
		var stdout = new StringWriter();
		var stderr = new StringWriter();

		// Only the data folder is set: no project identity, no project in the folder.
		var exit = CliApp.Run(["backup", "git", "--now"], stdout, stderr, plain, name => name == AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.HomeVariable ? host.ShipyardHome : null);

		await Assert.That(exit).IsEqualTo(0).Because(stderr.ToString());
		await Assert.That((await FilesOf(bare)).Any(file => file.StartsWith("local-" + Environment.UserName + "/projects/", StringComparison.Ordinal))).IsTrue();
	}

	[Test]
	public async Task A_tenant_that_is_down_fails_alone_the_others_are_pushed_the_exit_is_1_and_the_message_names_the_tenant()
	{
		var stores = Stores();
		var bundle = ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;
		var bundleCalls = 0;
		// The tenants are read in the order of the registry: default first, work second.
		stores.MigrationScript.On(nameof(IMigrationBundleStore.ExportAsync), _ => ++bundleCalls == 2 ? throw new InvalidOperationException("Host=db.internal;Password=hunter2hunter2;") : bundle);
		await using var host = await FakeLocalHost.StartAsync(stores);
		File.WriteAllText(host.Folder.SettingsFile, "{ \"tenants\": [ { \"name\": \"work\", \"database\": \"agent_logbook_work\" } ] }");
		var bare = await NewBare();
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", bare);

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");
		var status = Run(NewWorkspace(), host, "backup", "git", "status");

		var files = await FilesOf(bare);
		var login = "local-" + Environment.UserName;
		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(run.Err).Contains("Partial failure").And.Contains("Tenant work:");
		await Assert.That(run.Out + run.Err + status.Out).DoesNotContain("hunter2").And.DoesNotContain("db.internal");
		await Assert.That(files.Any(file => file.StartsWith(login + "/projects/", StringComparison.Ordinal))).IsTrue();
		await Assert.That(files.Any(file => file.StartsWith(login + ".work/", StringComparison.Ordinal))).IsFalse();
		await Assert.That(status.Out).Contains("failed").And.Contains("Tenant work:").And.Contains("Last success: none yet");
	}

	[Test]
	public async Task A_failed_run_exits_non_zero_prints_the_cause_and_status_shows_it()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", Path.Combine(Path.GetTempPath(), "logbook-no-such-repo-" + Guid.NewGuid().ToString("N") + ".git"));

		var run = Run(NewWorkspace(), host, "backup", "git", "--now");
		var status = Run(NewWorkspace(), host, "backup", "git", "status");

		await Assert.That(run.Exit).IsNotEqualTo(0);
		await Assert.That(run.Err).Contains("git clone failed");
		await Assert.That(status.Out).Contains("failed").And.Contains("git clone failed");
	}

	[Test]
	public async Task Without_a_repository_or_without_now_the_command_refuses()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());

		var noRepo = Run(NewWorkspace(), host, "backup", "git", "--now");
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", "https://example.com/a.git");
		var noNow = Run(NewWorkspace(), host, "backup", "git");

		await Assert.That(noRepo.Exit).IsNotEqualTo(0);
		await Assert.That(noRepo.Err).Contains("alog backup git set --repo");
		await Assert.That(noNow.Exit).IsNotEqualTo(0);
		await Assert.That(noNow.Err).Contains("--now");
	}

	[Test]
	public async Task A_missing_git_exits_non_zero_with_a_clear_message_and_status_shows_it()
	{
		await using var host = await FakeLocalHost.StartAsync(Stores());
		Run(NewWorkspace(), host, "backup", "git", "set", "--repo", "https://example.invalid/me/logbook-backup.git");
		var empty = Directory.CreateTempSubdirectory("logbook-no-git-").FullName;
		var path = Environment.GetEnvironmentVariable("PATH");

		(int Exit, string Out, string Err) run;
		try
		{
			Environment.SetEnvironmentVariable("PATH", empty);
			run = Run(NewWorkspace(), host, "backup", "git", "--now");
		}
		finally
		{
			Environment.SetEnvironmentVariable("PATH", path);
			Directory.Delete(empty);
		}

		var status = Run(NewWorkspace(), host, "backup", "git", "status");

		await Assert.That(run.Exit).IsNotEqualTo(0);
		await Assert.That(run.Err).Contains("Git could not be started").And.Contains("Install git");
		await Assert.That(run.Err).DoesNotContain("Exception").And.DoesNotContain("   at ");
		await Assert.That(status.Out).Contains("failed").And.Contains("Git could not be started");
	}
}
