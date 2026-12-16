using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>The command <c>backup git --now</c> against a Local API host that serves the fixture project, and a temporary bare repository.</summary>
public class BackupGitRunCommandTests
{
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
}
