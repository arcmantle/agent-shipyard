using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Export;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;
using AgentLogbook.Cli.Export;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The command <c>import-legacy</c> against a Local API host that stores fixed answers. The bundle file is the fixture archive, written the way
/// the export script of the old tool writes it. The tests check the counts that the command reads from the file, the call to the store, and the refusals.
/// </summary>
public class LegacyImportCommandTests
{
	private static string NewWorkspace()
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-legacy-").FullName, "workspace");
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static (string File, MigrationBundle Bundle) WriteBundleFile(string workspace)
	{
		var bundle = ProjectArchive.Read(ProjectArchiveTests.UnpackFixture()).Bundle;
		var file = Path.Combine(workspace, "legacy-bundle.json");
		File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(bundle, RpcWire.JsonOptions));
		return (file, bundle);
	}

	[Test]
	public async Task A_dry_run_prints_the_counts_of_the_file_and_never_calls_the_store()
	{
		var stores = new ScriptedStores();
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();
		var (file, bundle) = WriteBundleFile(workspace);

		var run = Run(workspace, host, "import-legacy", file, "--dry-run", "--json");

		await Assert.That(run.Exit).IsEqualTo(0);
		var printed = JsonElement.Parse(run.Out);
		await Assert.That(printed.GetProperty("dryRun").GetBoolean()).IsTrue();
		await Assert.That(printed.GetProperty("expected").GetProperty("entities").GetInt32()).IsEqualTo(bundle.Chains.Entities.Count);
		await Assert.That(printed.GetProperty("expected").GetProperty("revisionEntries").GetInt32()).IsEqualTo(MigrationRecordCounts.Of(bundle).RevisionEntries);
		await Assert.That(stores.MigrationScript.CallsOf(nameof(IMigrationBundleStore.ImportAsync)).Count).IsEqualTo(0);
	}

	[Test]
	public async Task An_import_sends_the_bundle_and_agrees_when_the_stored_counts_match_the_file()
	{
		var stores = new ScriptedStores();
		stores.MigrationScript.On(nameof(IMigrationBundleStore.ImportAsync), arguments => MigrationRecordCounts.Of((MigrationBundle)arguments[1]!));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();
		var (file, bundle) = WriteBundleFile(workspace);

		var run = Run(workspace, host, "import-legacy", file, "--json");

		await Assert.That(run.Exit).IsEqualTo(0);
		var printed = JsonElement.Parse(run.Out);
		await Assert.That(printed.GetProperty("mismatched").GetArrayLength()).IsEqualTo(0);
		await Assert.That(printed.GetProperty("imported").GetProperty("entities").GetInt32()).IsEqualTo(bundle.Chains.Entities.Count);
	}

	[Test]
	public async Task A_store_that_keeps_fewer_records_than_the_file_makes_the_command_fail()
	{
		var stores = new ScriptedStores();
		stores.MigrationScript.On(
			nameof(IMigrationBundleStore.ImportAsync),
			arguments => MigrationRecordCounts.Of((MigrationBundle)arguments[1]!) with { Entities = 0 });
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();
		var (file, _) = WriteBundleFile(workspace);

		var run = Run(workspace, host, "import-legacy", file, "--json");

		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(JsonElement.Parse(run.Out).GetProperty("mismatched").EnumerateArray().Select(item => item.GetString())).Contains("entities");
	}

	[Test]
	public async Task A_file_that_is_not_a_migration_bundle_is_refused_before_the_store_is_called()
	{
		var stores = new ScriptedStores();
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();
		var file = Path.Combine(workspace, "not-a-bundle.json");
		File.WriteAllText(file, "{ \"chains\": 12 }");

		var run = Run(workspace, host, "import-legacy", file);

		await Assert.That(run.Exit).IsNotEqualTo(0);
		await Assert.That(run.Err).Contains("is not a migration bundle");
		await Assert.That(stores.MigrationScript.CallsOf(nameof(IMigrationBundleStore.ImportAsync)).Count).IsEqualTo(0);
	}
}
