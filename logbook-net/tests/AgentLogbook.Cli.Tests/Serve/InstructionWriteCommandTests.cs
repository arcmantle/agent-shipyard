using System.Text.Json;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The write subcommands of <c>instruction</c> against a real Local API host and real PostgreSQL. The TypeScript CLI without its daemon has no
/// instruction defaults, so the Parity corpus has no success case for them (see the notYetPorted group "CLI family: instruction writes").
/// </summary>
[NotInParallel]
public class InstructionWriteCommandTests
{
	private const string Key = "skill/tdd";

	private static Func<string, string?> Environment(string shipyardHome) =>
		name => name == ShipyardLogbookFolder.HomeVariable ? shipyardHome : null;

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-instruction-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, ServeProcess host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(["instruction", .. args], stdout, stderr, workspace, Environment(host.ShipyardHome));
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task<ServeProcess> StartHostAsync()
	{
		var process = ServeProcess.Start(ServeProcess.NewShipyardHome(), await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await process.WaitForDiscoveryAsync()).IsNotNull();
		return process;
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

	[Test]
	public async Task Save_restore_reset_and_commit_print_the_text_of_the_TypeScript_commands_and_change_the_revisions()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("round-trip");
		var body = Write(workspace, "body.md", Text);

		var saved = Run(workspace, host, "save", Key, "--body-file", body, "--expected-revision", "1");
		Run(workspace, host, "save", Key, "--body-file", Write(workspace, "second.md", Text + "More.\n"), "--expected-revision", "2");
		var restored = Run(workspace, host, "restore", Key, "--revision", "2", "--expected-revision", "3");
		var inspected = Printed(Run(workspace, host, "reset-inspect", Key, "--json"));
		var reset = Run(workspace, host, "reset", Key, "--expected-revision", "4", "--yes");
		var commitFile = Write(workspace, "commit.json", JsonSerializer.Serialize(new { changes = new[] { new { operation = "save", key = Key, body = Text, expectedRevision = 5 } } }));
		var committed = Run(workspace, host, "commit", "--input-file", commitFile);

		await Assert.That(saved.Exit).IsEqualTo(0);
		await Assert.That(saved.Out).IsEqualTo("Saved skill/tdd at revision 2.\n");
		await Assert.That(restored.Out).IsEqualTo("Restored skill/tdd as revision 4.\n");
		await Assert.That(inspected.GetProperty("currentSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(4);
		await Assert.That(reset.Out).IsEqualTo("Reset skill/tdd to the release default at revision 5.\n");
		await Assert.That(committed.Out).IsEqualTo("Committed 1 instruction changes.\n");
	}

	[Test]
	public async Task A_stale_save_prints_the_stored_source_on_stdout_with_json_and_a_description_line_without_it()
	{
		await using var host = await StartHostAsync();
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
	public async Task Reset_and_Reset_All_need_the_confirmation_and_Reset_All_applies_the_inspected_revisions()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("reset-all");
		var body = Write(workspace, "body.md", Text);
		Run(workspace, host, "save", Key, "--body-file", body, "--expected-revision", "1");
		var fragmentBody = Write(workspace, "fragment.md", "A personal fragment.\n");
		Run(workspace, host, "fragment", "create", "fragment/personal-note", "--body-file", fragmentBody);

		var unconfirmed = Run(workspace, host, "reset", Key, "--expected-revision", "2");
		var inspection = Printed(Run(workspace, host, "reset-all-inspect", "--json"));
		var input = Write(workspace, "reset-all.json", JsonSerializer.Serialize(new { expectedRevisions = inspection.GetProperty("expectedRevisions") }));
		var unconfirmedAll = Run(workspace, host, "reset-all", "--input-file", input);
		var stale = Run(workspace, host, "reset-all", "--input-file", Write(workspace, "stale.json", """{"expectedRevisions":[{"key":"skill/tdd","sourceType":"override","expectedRevision":9}]}"""), "--yes", "--json");
		var reset = Run(workspace, host, "reset-all", "--input-file", input, "--yes");

		await Assert.That(unconfirmed.Exit).IsEqualTo(1);
		await Assert.That(unconfirmed.Err).Contains("Run instruction reset-inspect first. Use --yes to confirm the reset.");
		await Assert.That(inspection.GetProperty("overrides").GetArrayLength()).IsEqualTo(1);
		await Assert.That(inspection.GetProperty("personalFragments").GetArrayLength()).IsEqualTo(1);
		await Assert.That(unconfirmedAll.Err).Contains("Run instruction reset-all-inspect first. Use --yes to confirm Reset All.");
		await Assert.That(stale.Exit).IsEqualTo(1);
		await Assert.That(JsonElement.Parse(stale.Out).GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(JsonElement.Parse(stale.Out).GetProperty("currentInspection").GetProperty("overrides").GetArrayLength()).IsEqualTo(1);
		await Assert.That(reset.Exit).IsEqualTo(0);
		await Assert.That(reset.Out).IsEqualTo("Reset 1 overrides and removed 1 personal fragments.\n");
	}

	[Test]
	public async Task Fragment_create_and_remove_print_the_revision_and_a_referenced_fragment_prints_its_references_with_json()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace("fragments");
		var fragmentBody = Write(workspace, "fragment.md", "A personal fragment.\n");

		var created = Run(workspace, host, "fragment", "create", "fragment/personal-note", "--body-file", fragmentBody, "--json");
		var again = Run(workspace, host, "fragment", "create", "fragment/personal-note", "--body-file", fragmentBody, "--json");
		var removed = Run(workspace, host, "fragment", "remove", "fragment/personal-note", "--expected-revision", "1");
		var missingBody = Run(workspace, host, "fragment", "create", "fragment/other");
		var bare = Run(workspace, host, "fragment");

		await Assert.That(JsonElement.Parse(created.Out).GetProperty("key").GetString()).IsEqualTo("fragment/personal-note");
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
		await using var host = await StartHostAsync();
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
	}
}
