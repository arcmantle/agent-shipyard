using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The read side of <c>instruction</c> against a Local API host that serves fixed answers. The commands ask for the release of this tool
/// version, and the tests check the arguments that reach the store and the output of each command.
/// </summary>
public class InstructionReadCommandTests
{
	private const string Skill = InstructionFixtures.SkillKey;
	private const string Fragment = InstructionFixtures.FragmentKey;

	private static readonly string Version = CliApp.Version;
	private static readonly InstructionSourceDocument SkillSource = InstructionFixtures.Document(Skill, "Text with <!-- include: fragment/agent-logbook-language -->\n", version: Version);

	private static string NewWorkspace()
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-instruction-").FullName, "workspace");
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

	private static Task<FakeLocalHost> StartHostAsync(Action<ScriptedStore<IInstructionStore>>? script = null)
	{
		var stores = new ScriptedStores();
		script?.Invoke(stores.InstructionScript);
		return FakeLocalHost.StartAsync(stores);
	}

	[Test]
	public async Task Retrieve_prints_the_expanded_text_and_with_json_the_result_of_the_release_of_the_tool()
	{
		await using var host = await StartHostAsync(script => script.Returns(
			nameof(IInstructionStore.RetrieveAsync), InstructionFixtures.Retrieved(Skill, "Expanded text.\n", Version, Fragment)));
		var workspace = NewWorkspace();

		var json = JsonElement.Parse(Run(workspace, host, "instruction", "retrieve", Skill, "--json").Out);
		var human = Run(workspace, host, "instruction", "retrieve", Skill);

		await Assert.That(json.GetProperty("key").GetString()).IsEqualTo(Skill);
		await Assert.That(json.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(json.GetProperty("fragments").EnumerateArray().Select(item => item.GetProperty("key").GetString())).Contains(Fragment);
		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Out).IsEqualTo(json.GetProperty("body").GetString());
		var call = host.Stores.InstructionScript.CallsOf(nameof(IInstructionStore.RetrieveAsync))[0];
		await Assert.That((string?)call[2]).IsEqualTo(Version);
		await Assert.That((string?)call[3]).IsEqualTo(Skill);
	}

	[Test]
	public async Task A_large_instruction_is_written_to_a_file_in_both_output_forms()
	{
		var text = string.Join("\n", Enumerable.Range(0, 400).Select(index => $"Instruction line {index}."));
		await using var host = await StartHostAsync(script => script.Returns(
			nameof(IInstructionStore.RetrieveAsync), InstructionFixtures.Retrieved(Skill, text, Version, Fragment)));
		var workspace = NewWorkspace();

		var human = Run(workspace, host, "instruction", "retrieve", Skill);
		var json = JsonElement.Parse(Run(workspace, host, "instruction", "retrieve", Skill, "--json").Out);

		var humanPath = human.Out.Split(' ')[2];
		await Assert.That(human.Out).StartsWith("Result file: ");
		await Assert.That(humanPath).StartsWith(Path.Combine(workspace, ".agent-logbook", "out"));
		await Assert.That(humanPath).EndsWith(".md");
		await Assert.That(await File.ReadAllTextAsync(humanPath)).IsEqualTo(text);
		var jsonPath = json.GetProperty("file").GetProperty("path").GetString()!;
		await Assert.That(jsonPath).EndsWith(".json");
		await Assert.That(JsonElement.Parse(await File.ReadAllTextAsync(jsonPath)).GetProperty("body").GetString()).IsEqualTo(text);
	}

	[Test]
	public async Task Read_prints_the_source_text_with_its_includes_and_with_json_the_result()
	{
		await using var host = await StartHostAsync(script => script.Returns(nameof(IInstructionStore.ReadSourceAsync), SkillSource));
		var workspace = NewWorkspace();

		var json = JsonElement.Parse(Run(workspace, host, "instruction", "read", Skill, "--json").Out);
		var human = Run(workspace, host, "instruction", "read", Skill);

		await Assert.That(json.GetProperty("key").GetString()).IsEqualTo(Skill);
		await Assert.That(json.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Out).IsEqualTo(json.GetProperty("frontmatter").GetString() + json.GetProperty("body").GetString());
		await Assert.That(human.Out).Contains("<!-- include:");
	}

	[Test]
	public async Task List_prints_one_line_for_each_instruction()
	{
		var items = new[] { Skill, Fragment, "skill/tdd", "skill/plan", "skill/handoff", "skill/implement" }
			.Select(key => new InstructionManagedItem(key, key.StartsWith("fragment/", StringComparison.Ordinal) ? "fragment" : "skill", "Body.\n", InstructionFixtures.DefaultSource()))
			.ToArray();
		await using var host = await StartHostAsync(script => script.Returns(nameof(IInstructionStore.ListAsync), new InstructionCatalog(Version, items)));
		var workspace = NewWorkspace();

		var human = Run(workspace, host, "instruction", "list");
		var json = JsonElement.Parse(Run(workspace, host, "instruction", "list", "--json").Out);

		await Assert.That(human.Out.Split('\n')).Contains($"{Skill}\tdefault\trevision 1");
		await Assert.That(human.Out.Split('\n')).Contains($"{Fragment}\tdefault\trevision 1");
		await Assert.That(json.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(json.GetProperty("items").GetArrayLength()).IsEqualTo(6);
	}

	[Test]
	public async Task Compare_and_dependencies_print_the_result_as_indented_json_with_the_whole_text_in_body()
	{
		await using var host = await StartHostAsync(script => script
			.Returns(nameof(IInstructionStore.CompareAsync), new InstructionComparison(Version, Skill, SkillSource, null, null, []))
			.Returns(
				nameof(IInstructionStore.InspectDependenciesAsync),
				new InstructionDependencyInspection(Version, Skill, InstructionFixtures.DefaultSource(), [new InstructionDependency(Fragment, true, InstructionFixtures.DefaultSource())], [], [])));
		var workspace = NewWorkspace();

		var compare = Run(workspace, host, "instruction", "compare", Skill);
		var dependencies = Run(workspace, host, "instruction", "dependencies", Skill);
		var compareJson = JsonElement.Parse(Run(workspace, host, "instruction", "compare", Skill, "--json").Out);

		var shown = JsonElement.Parse(compare.Out);
		await Assert.That(compare.Out).StartsWith("{\n  \"key\"");
		await Assert.That(shown.GetProperty("currentSource").TryGetProperty("frontmatter", out _)).IsFalse();
		await Assert.That(shown.GetProperty("currentSource").GetProperty("body").GetString()).StartsWith("---\n");
		await Assert.That(compareJson.GetProperty("currentSource").GetProperty("frontmatter").GetString()).StartsWith("---\n");
		await Assert.That(JsonElement.Parse(dependencies.Out).GetProperty("dependencies").EnumerateArray().Select(item => item.GetProperty("key").GetString())).Contains(Fragment);
	}

	[Test]
	public async Task Preview_sends_the_pending_changes_and_prints_the_assembled_text()
	{
		await using var host = await StartHostAsync(script => script.Returns(
			nameof(IInstructionStore.PreviewAsync),
			new InstructionPreview(Skill, "skill", "---\n", "Pending language text.\n", InstructionFixtures.DefaultSource(), Version, [], true, [Fragment])));
		var workspace = NewWorkspace();
		File.WriteAllText(Path.Combine(workspace, "input.json"), JsonSerializer.Serialize(new { changes = new[] { new { key = Fragment, body = "Pending language text.\n" } } }));

		var human = Run(workspace, host, "instruction", "preview", Skill, "--input-file", "input.json");
		var json = JsonElement.Parse(Run(workspace, host, "instruction", "preview", Skill, "--input-file", "input.json", "--json").Out);

		await Assert.That(human.Out).StartsWith("Pending\n\n");
		await Assert.That(human.Out).Contains("Pending language text.");
		await Assert.That(human.Out).EndsWith("\n");
		await Assert.That(human.Out).DoesNotEndWith("\n\n");
		await Assert.That(json.GetProperty("pending").GetBoolean()).IsTrue();
		await Assert.That(json.GetProperty("pendingKeys").EnumerateArray().Select(item => item.GetString()!)).IsEquivalentTo([Fragment]);
		var changes = (IReadOnlyList<PreviewInstructionChange?>)host.Stores.InstructionScript.CallsOf(nameof(IInstructionStore.PreviewAsync))[0][4]!;
		await Assert.That(changes.Single()!.Key).IsEqualTo(Fragment);
		await Assert.That(changes.Single()!.Body).IsEqualTo("Pending language text.\n");
	}

	[Test]
	public async Task History_prints_what_the_store_lists_and_a_missing_revision_fails()
	{
		await using var host = await StartHostAsync(script => script
			.Returns(nameof(IInstructionStore.ListHistoryAsync), new InstructionHistory(Version, Skill, []))
			.On(nameof(IInstructionStore.ReadRevisionAsync), _ => throw new InstructionRpcException($"Instruction revision not found: {Skill}@1")));
		var workspace = NewWorkspace();

		var history = Run(workspace, host, "instruction", "history", Skill);
		var historyJson = JsonElement.Parse(Run(workspace, host, "instruction", "history", Skill, "--json").Out);
		var revision = Run(workspace, host, "instruction", "revision", Skill, "--revision", "1");

		await Assert.That(history.Exit).IsEqualTo(0);
		await Assert.That(history.Out.Trim()).IsEmpty();
		await Assert.That(historyJson.GetProperty("revisions").GetArrayLength()).IsEqualTo(0);
		await Assert.That(revision.Exit).IsEqualTo(1);
		await Assert.That(revision.Err).Contains($"Instruction revision not found: {Skill}@1");
	}

	[Test]
	public async Task A_wrong_input_fails_before_the_host_is_asked()
	{
		var workspace = NewWorkspace();
		File.WriteAllText(Path.Combine(workspace, "input.json"), "{\"items\":[]}");
		var home = ServeProcess.NewShipyardHome();

		Func<string, string?> environment = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
		var changesError = new StringWriter();
		var revisionError = new StringWriter();
		var changes = CliApp.Run(["instruction", "preview", Skill, "--input-file", "input.json", "--json"], new StringWriter(), changesError, workspace, environment);
		var revision = CliApp.Run(["instruction", "revision", Skill, "--revision", "0"], new StringWriter(), revisionError, workspace, environment);

		await Assert.That(changes).IsEqualTo(1);
		await Assert.That(changesError.ToString()).IsEqualTo("{\"error\":\"Instruction input must contain a changes array.\"}\n");
		await Assert.That(revision).IsEqualTo(1);
		await Assert.That(revisionError.ToString()).Contains("--revision must be a positive integer.");
	}
}
