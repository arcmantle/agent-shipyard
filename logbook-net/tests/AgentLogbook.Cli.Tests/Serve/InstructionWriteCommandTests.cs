using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The write subcommands of <c>instruction</c> against a Local API host that serves fixed answers. The tests check the arguments that reach the
/// store, the text and exit code of each command, and the refusals that the CLI makes itself.
/// </summary>
public class InstructionWriteCommandTests
{
	private const string Key = "skill/tdd";

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-instruction-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(["instruction", .. args], stdout, stderr, workspace, host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static string Write(string workspace, string name, string text)
	{
		var path = Path.Combine(workspace, name);
		File.WriteAllText(path, text);
		return path;
	}

	private static JsonElement Printed((int Exit, string Out, string Err) run, int exit = 0) =>
		run.Exit == exit ? JsonElement.Parse(run.Out) : throw new InvalidOperationException($"The command exited with {run.Exit}: {run.Out} {run.Err}");

	private const string Text = "---\nname: tdd\ndescription: Edited by a test.\n---\n\nEdited.\n";

	private static InstructionSourceDocument Override(int revision) =>
		InstructionFixtures.Document(Key, source: InstructionFixtures.OverrideSource(revision));

	[Test]
	public async Task Save_restore_reset_and_commit_print_the_revision_that_the_store_answers()
	{
		var stores = new ScriptedStores();
		stores.InstructionScript
			.Returns(nameof(IInstructionStore.SaveAsync), Override(2))
			.Returns(nameof(IInstructionStore.RestoreRevisionAsync), Override(4))
			.Returns(
				nameof(IInstructionStore.InspectResetAsync),
				new InstructionResetInspection("1.0.0", Key, Override(4), InstructionFixtures.Document(Key), [], []))
			.Returns(nameof(IInstructionStore.ResetSourceAsync), InstructionFixtures.Document(Key, source: InstructionFixtures.DefaultSource(5)))
			.Returns(
				nameof(IInstructionStore.CommitChangesAsync),
				new InstructionChangesResult("1.0.0", [new InstructionChangeResult("save", Override(6))]));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("round-trip");
		var body = Write(workspace, "body.md", Text);

		var saved = Run(workspace, host, "save", Key, "--body-file", body, "--expected-revision", "1");
		var restored = Run(workspace, host, "restore", Key, "--revision", "2", "--expected-revision", "3");
		var inspected = Printed(Run(workspace, host, "reset-inspect", Key, "--json"));
		var reset = Run(workspace, host, "reset", Key, "--expected-revision", "4", "--yes");
		var commitFile = Write(workspace, "commit.json", JsonSerializer.Serialize(new { changes = new[] { new { operation = "save", key = Key, body = Text, expectedRevision = 5 } } }));
		var committed = Run(workspace, host, "commit", "--input-file", commitFile);

		await Assert.That(saved.Exit).IsEqualTo(0);
		await Assert.That(saved.Out).IsEqualTo("Saved skill/tdd at revision 2.\n");
		var save = (SaveInstructionSourceRequest)stores.InstructionScript.CallsOf(nameof(IInstructionStore.SaveAsync)).Single()[2]!;
		await Assert.That(save.Key).IsEqualTo(Key);
		await Assert.That(save.ExpectedRevision).IsEqualTo(1);
		await Assert.That(save.Version).IsEqualTo(CliApp.Version);
		await Assert.That(save.Frontmatter + save.Body).IsEqualTo(Text);
		await Assert.That(restored.Out).IsEqualTo("Restored skill/tdd as revision 4.\n");
		var restore = (RestoreInstructionRevisionRequest)stores.InstructionScript.CallsOf(nameof(IInstructionStore.RestoreRevisionAsync)).Single()[2]!;
		await Assert.That(restore.Revision).IsEqualTo(2);
		await Assert.That(restore.ExpectedRevision).IsEqualTo(3);
		await Assert.That(inspected.GetProperty("currentSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(4);
		await Assert.That(reset.Out).IsEqualTo("Reset skill/tdd to the release default at revision 5.\n");
		await Assert.That(committed.Out).IsEqualTo("Committed 1 instruction changes.\n");
		var commit = (CommitInstructionChangesRequest)stores.InstructionScript.CallsOf(nameof(IInstructionStore.CommitChangesAsync)).Single()[2]!;
		await Assert.That(commit.Changes!.Single()!.ExpectedRevision).IsEqualTo(5);
	}

	[Test]
	public async Task A_stale_save_prints_the_stored_source_on_stdout_with_json_and_a_description_line_without_it()
	{
		var stores = new ScriptedStores();
		stores.InstructionScript
			.On(nameof(IInstructionStore.SaveAsync), _ => throw new InstructionWriteException("Stale revision: expected 9, found 1.", "revision-conflict", InstructionFixtures.Document(Key)))
			.On(nameof(IInstructionStore.RestoreRevisionAsync), _ => throw new InstructionRpcException("Stale revision: expected 9, found 1."));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("stale");
		var body = Write(workspace, "body.md", Text);

		var json = Run(workspace, host, "save", Key, "--body-file", body, "--expected-revision", "9", "--json");
		var human = Run(workspace, host, "save", Key, "--body-file", body, "--expected-revision", "9");
		var restore = Run(workspace, host, "restore", Key, "--revision", "1", "--expected-revision", "9");
		var printed = JsonElement.Parse(json.Out);

		await Assert.That(json.Exit).IsEqualTo(1);
		await Assert.That(json.Err).IsEmpty();
		await Assert.That(printed.GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(printed.GetProperty("error").GetString()).IsNotEmpty();
		await Assert.That(printed.GetProperty("currentSource").GetProperty("key").GetString()).IsEqualTo(Key);
		await Assert.That(human.Exit).IsEqualTo(1);
		await Assert.That(human.Out).IsEmpty();
		await Assert.That(human.Err).Contains("\nCurrent source: skill/tdd, revision 1.");
		await Assert.That(restore.Exit).IsEqualTo(1);
		await Assert.That(restore.Err).DoesNotContain("Current source:");
	}

	[Test]
	public async Task Reset_and_Reset_All_need_the_confirmation_and_Reset_All_sends_the_inspected_revisions()
	{
		var inspection = new InstructionResetAllInspection(
			"1.0.0",
			new InstructionOwner("user", "local-tenant", "user-1"),
			[new InstructionResetAllOverride(Override(2), InstructionFixtures.Document(Key))],
			[InstructionFixtures.Document("fragment/personal-note", source: InstructionFixtures.OverrideSource())],
			[],
			[new InstructionExpectedRevision(Key, "override", 2), new InstructionExpectedRevision("fragment/personal-note", "override", 1)]);
		var stores = new ScriptedStores();
		stores.InstructionScript
			.Returns(nameof(IInstructionStore.InspectResetAllAsync), inspection)
			.On(nameof(IInstructionStore.ResetAllAsync), arguments => ((ResetInstructionAllRequest)arguments[2]!).ExpectedRevisions!.Any(revision => revision!.ExpectedRevision == 9)
				? throw new InstructionResetAllException("Stale revisions.", "revision-conflict", inspection)
				: inspection);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("reset-all");

		var unconfirmed = Run(workspace, host, "reset", Key, "--expected-revision", "2");
		var inspected = Printed(Run(workspace, host, "reset-all-inspect", "--json"));
		var input = Write(workspace, "reset-all.json", JsonSerializer.Serialize(new { expectedRevisions = inspected.GetProperty("expectedRevisions") }));
		var unconfirmedAll = Run(workspace, host, "reset-all", "--input-file", input);
		var stale = Run(workspace, host, "reset-all", "--input-file", Write(workspace, "stale.json", """{"expectedRevisions":[{"key":"skill/tdd","sourceType":"override","expectedRevision":9}]}"""), "--yes", "--json");
		var reset = Run(workspace, host, "reset-all", "--input-file", input, "--yes");

		await Assert.That(unconfirmed.Exit).IsEqualTo(1);
		await Assert.That(unconfirmed.Err).Contains("Run instruction reset-inspect first. Use --yes to confirm the reset.");
		await Assert.That(inspected.GetProperty("overrides").GetArrayLength()).IsEqualTo(1);
		await Assert.That(inspected.GetProperty("personalFragments").GetArrayLength()).IsEqualTo(1);
		await Assert.That(unconfirmedAll.Err).Contains("Run instruction reset-all-inspect first. Use --yes to confirm Reset All.");
		await Assert.That(stores.InstructionScript.CallsOf(nameof(IInstructionStore.ResetAllAsync)).Count).IsEqualTo(2);
		await Assert.That(stale.Exit).IsEqualTo(1);
		await Assert.That(JsonElement.Parse(stale.Out).GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(JsonElement.Parse(stale.Out).GetProperty("currentInspection").GetProperty("overrides").GetArrayLength()).IsEqualTo(1);
		await Assert.That(reset.Exit).IsEqualTo(0);
		await Assert.That(reset.Out).IsEqualTo("Reset 1 overrides and removed 1 personal fragments.\n");
		var request = (ResetInstructionAllRequest)stores.InstructionScript.CallsOf(nameof(IInstructionStore.ResetAllAsync))[1][2]!;
		await Assert.That(request.ExpectedRevisions!.Select(revision => $"{revision!.Key}@{revision.ExpectedRevision}")).IsEquivalentTo([$"{Key}@2", "fragment/personal-note@1"]);
	}

	[Test]
	public async Task Fragment_create_and_remove_print_the_revision_and_a_refused_fragment_prints_its_references_with_json()
	{
		var created = InstructionFixtures.Document("fragment/personal-note", "A personal fragment.\n", source: InstructionFixtures.OverrideSource());
		var calls = 0;
		var stores = new ScriptedStores();
		stores.InstructionScript
			.On(nameof(IInstructionStore.CreateFragmentAsync), _ => Interlocked.Increment(ref calls) == 1
				? created
				: throw new InstructionFragmentException("The fragment exists.", "already-exists", created, []))
			.Returns(nameof(IInstructionStore.RemoveFragmentAsync), created);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("fragments");
		var fragmentBody = Write(workspace, "fragment.md", "A personal fragment.\n");

		var first = Run(workspace, host, "fragment", "create", "fragment/personal-note", "--body-file", fragmentBody, "--json");
		var again = Run(workspace, host, "fragment", "create", "fragment/personal-note", "--body-file", fragmentBody, "--json");
		var removed = Run(workspace, host, "fragment", "remove", "fragment/personal-note", "--expected-revision", "1");
		var missingBody = Run(workspace, host, "fragment", "create", "fragment/other");
		var bare = Run(workspace, host, "fragment");

		await Assert.That(JsonElement.Parse(first.Out).GetProperty("key").GetString()).IsEqualTo("fragment/personal-note");
		await Assert.That(again.Exit).IsEqualTo(1);
		var refusal = JsonElement.Parse(again.Out);
		await Assert.That(refusal.GetProperty("reason").GetString()).IsEqualTo("already-exists");
		await Assert.That(refusal.GetProperty("affectedReferences").GetArrayLength()).IsEqualTo(0);
		await Assert.That(removed.Out).StartsWith("Removed fragment/personal-note at revision ");
		await Assert.That(missingBody.Err).Contains("--body-file is required for fragment creation.");
		await Assert.That(bare.Exit).IsEqualTo(0);
		await Assert.That(bare.Out).Contains("instruction fragment create <key>");
	}

	[Test]
	public async Task A_revision_option_must_be_a_positive_whole_number_and_input_files_need_their_arrays()
	{
		await using var host = await FakeLocalHost.StartAsync(new ScriptedStores());
		var workspace = NewWorkspace("input");
		var body = Write(workspace, "body.md", Text);
		var input = Write(workspace, "bad.json", """{"nothing":true}""");

		var zero = Run(workspace, host, "save", Key, "--body-file", body, "--expected-revision", "0");
		var fraction = Run(workspace, host, "restore", Key, "--revision", "1.5", "--expected-revision", "1");
		var missing = Run(workspace, host, "save", Key, "--body-file", body);
		var commit = Run(workspace, host, "commit", "--input-file", input);
		var unreadable = Run(workspace, host, "commit", "--input-file", Path.Combine(workspace, "none.json"));

		await Assert.That(zero.Err).Contains("--expected-revision must be a positive integer.");
		await Assert.That(fraction.Err).Contains("--revision must be a positive integer.");
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(commit.Err).Contains("Instruction input must contain a changes array.");
		await Assert.That(unreadable.Err).Contains("Could not read --input-file");
		await Assert.That(host.Stores.InstructionScript.CallsOf(nameof(IInstructionStore.SaveAsync))).IsEmpty();
	}
}
