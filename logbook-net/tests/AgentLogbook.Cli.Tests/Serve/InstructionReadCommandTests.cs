using System.Text.Json;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The read side of <c>instruction</c> against the real Local API host and real PostgreSQL. The host installs the embedded defaults of this tool
/// version, and the commands ask for that release.
/// </summary>
[NotInParallel]
public class InstructionReadCommandTests
{
	private const string Skill = "skill/domain-modeling";
	private const string Fragment = "fragment/agent-logbook-language";

	private static string NewWorkspace()
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-instruction-").FullName, "workspace");
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, ServeProcess host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, name => name == ShipyardLogbookFolder.HomeVariable ? host.ShipyardHome : null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task<ServeProcess> StartHostAsync()
	{
		var process = ServeProcess.Start(ServeProcess.NewShipyardHome(), await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await process.WaitForDiscoveryAsync()).IsNotNull();
		return process;
	}

	[Test]
	public async Task Retrieve_prints_the_expanded_text_and_with_json_the_result_of_the_release_of_the_tool()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace();

		var json = JsonElement.Parse(Run(workspace, host, "instruction", "retrieve", Skill, "--json").Out);
		var human = Run(workspace, host, "instruction", "retrieve", Skill);

		var body = json.GetProperty("body").GetString()!;
		await Assert.That(json.GetProperty("key").GetString()).IsEqualTo(Skill);
		await Assert.That(json.GetProperty("version").GetString()).IsEqualTo(CliApp.Version);
		await Assert.That(body).DoesNotContain("<!-- include:");
		await Assert.That(json.GetProperty("fragments").EnumerateArray().Select(item => item.GetProperty("key").GetString())).Contains(Fragment);
		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Out).IsEqualTo(body);
	}

	[Test]
	public async Task Read_prints_the_source_text_with_its_includes_and_with_json_the_result()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace();

		var json = JsonElement.Parse(Run(workspace, host, "instruction", "read", Skill, "--json").Out);
		var human = Run(workspace, host, "instruction", "read", Skill);

		await Assert.That(json.GetProperty("key").GetString()).IsEqualTo(Skill);
		await Assert.That(json.GetProperty("version").GetString()).IsEqualTo(CliApp.Version);
		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Out).IsEqualTo(json.GetProperty("frontmatter").GetString() + json.GetProperty("body").GetString());
		await Assert.That(human.Out).Contains("<!-- include:");
	}

	[Test]
	public async Task List_prints_one_line_for_each_instruction()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace();

		var human = Run(workspace, host, "instruction", "list");
		var json = JsonElement.Parse(Run(workspace, host, "instruction", "list", "--json").Out);

		await Assert.That(human.Out.Split('\n')).Contains($"{Skill}\tdefault\trevision 1");
		await Assert.That(human.Out.Split('\n')).Contains($"{Fragment}\tdefault\trevision 1");
		await Assert.That(json.GetProperty("version").GetString()).IsEqualTo(CliApp.Version);
		await Assert.That(json.GetProperty("items").GetArrayLength()).IsGreaterThan(5);
	}

	[Test]
	public async Task Compare_and_dependencies_print_the_result_as_indented_json_with_the_whole_text_in_body()
	{
		await using var host = await StartHostAsync();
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
	public async Task Preview_assembles_pending_text_without_saving_it()
	{
		await using var host = await StartHostAsync();
		var workspace = NewWorkspace();
		File.WriteAllText(Path.Combine(workspace, "input.json"), JsonSerializer.Serialize(new { changes = new[] { new { key = Fragment, body = "Pending language text.\n" } } }));

		var human = Run(workspace, host, "instruction", "preview", Skill, "--input-file", "input.json");
		var json = JsonElement.Parse(Run(workspace, host, "instruction", "preview", Skill, "--input-file", "input.json", "--json").Out);
		var after = JsonElement.Parse(Run(workspace, host, "instruction", "retrieve", Skill, "--json").Out);

		await Assert.That(human.Out).StartsWith("Pending\n\n");
		await Assert.That(human.Out).Contains("Pending language text.");
		await Assert.That(human.Out).EndsWith("\n");
		await Assert.That(human.Out).DoesNotEndWith("\n\n");
		await Assert.That(json.GetProperty("pending").GetBoolean()).IsTrue();
		await Assert.That(json.GetProperty("pendingKeys").EnumerateArray().Select(item => item.GetString()!)).IsEquivalentTo([Fragment]);
		await Assert.That(after.GetProperty("body").GetString()).DoesNotContain("Pending language text.");
	}

	[Test]
	public async Task History_is_empty_for_an_instruction_that_was_never_edited_and_a_missing_revision_fails()
	{
		await using var host = await StartHostAsync();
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
		var host = ServeProcess.NewShipyardHome();

		Func<string, string?> environment = name => name == ShipyardLogbookFolder.HomeVariable ? host : null;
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
