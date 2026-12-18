using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// <c>alog tool</c>: an MCP tool run from the command line. The command calls the same server code as the MCP server,
/// so these tests check the input forms, the discovery options, and one tool against a Local API host that serves fixed answers.
/// </summary>
public class ToolCommandTests
{
	private static string NewWorkspace()
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-tool-").FullName, "workspace");
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static async Task<(int Exit, string Out, string Err)> RunAsync(string workspace, Func<string, string?> environment, string stdin, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = await CliApp.RunAsync(args, stdout, stderr, CancellationToken.None, workspace, environment, new StringReader(stdin));
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task List_names_every_tool_and_schema_shows_the_input_schema_of_one_tool()
	{
		var workspace = NewWorkspace();

		var list = await RunAsync(workspace, _ => null, "", "tool", "--list");
		var schema = await RunAsync(workspace, _ => null, "", "tool", "relation_query", "--schema");

		await Assert.That(list.Exit).IsEqualTo(0);
		await Assert.That(list.Out.Split('\n').Select(line => line.Split('\t')[0])).Contains("resource_show").And.Contains("relation_query");
		await Assert.That(schema.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(schema.Out).GetProperty("required").EnumerateArray().Select(item => item.GetString())).Contains("request");
	}

	[Test]
	public async Task A_tool_without_input_runs_with_an_empty_object_and_uses_the_working_directory_as_the_workspace()
	{
		var workspace = NewWorkspace();

		var result = await RunAsync(workspace, name => name == "AGENT_SHIPYARD_PROJECT_IDENTITY" ? "test-project" : null, "", "tool", "project_identity");

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(result.Out).GetProperty("workspaceRoot").GetString()).IsEqualTo(workspace);
	}

	[Test]
	public async Task The_input_is_an_argument_or_the_standard_input_and_gives_the_result_of_the_MCP_tool()
	{
		var version = CliApp.Version;
		var stores = new ScriptedStores();
		stores.InstructionScript.Returns(nameof(IInstructionStore.RetrieveAsync), InstructionFixtures.Retrieved(InstructionFixtures.SkillKey, "Expanded text.\n", version, InstructionFixtures.FragmentKey));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();
		var input = $$$"""{"request":{"requests":[{"key":"{{{InstructionFixtures.SkillKey}}}"}]}}""";

		var argument = await RunAsync(workspace, host.Environment, "", "tool", "instruction_retrieve", input);
		var standardInput = await RunAsync(workspace, host.Environment, input, "tool", "instruction_retrieve", "-");

		await Assert.That(argument.Exit).IsEqualTo(0);
		await Assert.That(argument.Out).Contains("Expanded text.");
		await Assert.That(standardInput.Out).IsEqualTo(argument.Out);
	}

	[Test]
	[Arguments("nope", "{}", "Unknown tool: nope")]
	[Arguments("project_identity", "{", "not valid JSON")]
	[Arguments("project_identity", "[]", "must be a JSON object")]
	[Arguments("instruction_retrieve", "{}", "request")]
	public async Task A_wrong_name_or_input_fails_with_a_message_and_exit_code_1(string name, string input, string message)
	{
		var result = await RunAsync(NewWorkspace(), _ => null, "", "tool", name, input);

		await Assert.That(result.Exit).IsEqualTo(1);
		await Assert.That(result.Err).Contains(message);
	}

	[Test]
	public async Task Orchestration_tools_run_through_alog_tool_with_the_same_MCP_contract()
	{
		var run = new OrchestrationRunRecord(
			"run-1", "ORUN_TOOL1", "init-1", "INIT_TOOL1", "running", false, "planning", 1, "Starting",
			null, null, null, "roen", "2026-12-16T16:00:00.000Z", "2026-12-16T16:00:00.000Z", null, null, null, []);
		var stores = new ScriptedStores();
		stores.OrchestrationScript
			.Returns(nameof(IOrchestrationStore.StartRunAsync), run)
			.Returns(nameof(IOrchestrationStore.GetRunAsync), run);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();

		var write = await RunAsync(workspace, host.Environment, "", "tool", "orchestration_run", """{"request":{"action":"start","initiativeId":"INIT_TOOL1","phase":"planning","currentWave":1}}""");
		var read = await RunAsync(workspace, host.Environment, "", "tool", "orchestration_read", """{"request":{"requests":[{"action":"show","runId":"ORUN_TOOL1"}]}}""");

		await Assert.That(write.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(write.Out).GetProperty("run").GetProperty("reference").GetString()).IsEqualTo("ORUN_TOOL1");
		await Assert.That(read.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(read.Out).GetProperty("results")[0].GetProperty("result").GetProperty("run").GetProperty("reference").GetString()).IsEqualTo("ORUN_TOOL1");
	}

	[Test]
	public async Task Code_mode_tools_appear_in_list_and_expose_their_input_schemas()
	{
		var workspace = NewWorkspace();

		var list = await RunAsync(workspace, _ => null, "", "tool", "--list");
		var searchSchema = await RunAsync(workspace, _ => null, "", "tool", "search_api", "--schema");
		var readSchema = await RunAsync(workspace, _ => null, "", "tool", "run_code_read", "--schema");
		var writeSchema = await RunAsync(workspace, _ => null, "", "tool", "run_code_write", "--schema");

		await Assert.That(list.Exit).IsEqualTo(0);
		var names = list.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t')[0]).ToArray();
		await Assert.That(names).Contains("search_api").And.Contains("run_code_read").And.Contains("run_code_write").And.Contains("resource_show");

		await Assert.That(searchSchema.Exit).IsEqualTo(0);
		var searchProps = JsonElement.Parse(searchSchema.Out).GetProperty("properties");
		await Assert.That(searchProps.TryGetProperty("query", out _)).IsTrue();
		await Assert.That(searchProps.TryGetProperty("namespace", out _)).IsTrue();
		await Assert.That(searchProps.TryGetProperty("mode", out _)).IsTrue();

		await Assert.That(readSchema.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(readSchema.Out).GetProperty("required").EnumerateArray().Select(item => item.GetString())).Contains("code");

		await Assert.That(writeSchema.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(writeSchema.Out).GetProperty("required").EnumerateArray().Select(item => item.GetString())).Contains("code");
	}

	[Test]
	public async Task Code_mode_tools_run_through_alog_tool_with_the_same_JSON_contract()
	{
		var issue = Fixtures.Record("issue", "CLI Code Mode Issue", status: "todo", serial: 1, body: "Issue body.");
		var updatedIssue = issue with { Status = "in-progress", Revision = 2 };
		var stores = new ScriptedStores();
		stores.EntityScript.On(
			nameof(IEntityStore.GetDetailsAsync),
			arguments => issue.Reference == (string?)arguments[2] || issue.Id == (string?)arguments[2]
				? Fixtures.Details(issue)
				: throw new EntityException($"Entity not found: {arguments[2]}"));
		stores.EntityScript.On(nameof(IEntityStore.UpdateStatusAsync), _ => new StatusUpdateResult(updatedIssue.ToSummary(), "todo"));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace();
		Func<string, string?> environment = name => host.Environment(name) ?? (name is "PATH" or "PATHEXT" ? Environment.GetEnvironmentVariable(name) : null);

		var searchOverview = await RunAsync(workspace, environment, "", "tool", "search_api");
		var searchPlans = await RunAsync(workspace, environment, "", "tool", "search_api", """{"namespace":"plans","mode":"read"}""");
		var readScript = JsonSerializer.Serialize(new { project = "test-project", code = $$"""const shown = await logbook.entities.show({ reference: "{{issue.Reference}}" }); return shown.entity.title;""" });
		var writeScript = JsonSerializer.Serialize(new { project = "test-project", code = $$"""const updated = await logbook.entities.status({ entityId: "{{issue.Reference}}", status: "in-progress" }); return updated.entity.status;""" });
		var read = await RunAsync(workspace, environment, "", "tool", "run_code_read", readScript);
		var write = await RunAsync(workspace, environment, "", "tool", "run_code_write", writeScript);
		var missingCode = await RunAsync(workspace, environment, "", "tool", "run_code_read", "{}");

		await Assert.That(searchOverview.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(searchOverview.Out).GetProperty("mode").GetString()).IsEqualTo("overview");

		await Assert.That(searchPlans.Exit).IsEqualTo(0);
		var plansPayload = JsonElement.Parse(searchPlans.Out);
		await Assert.That(plansPayload.GetProperty("mode").GetString()).IsEqualTo("detail");
		await Assert.That(plansPayload.GetProperty("operations").GetArrayLength()).IsGreaterThan(0);

		await Assert.That(read.Exit).IsEqualTo(0);
		var readPayload = JsonElement.Parse(read.Out);
		await Assert.That(readPayload.GetProperty("ok").GetBoolean()).IsTrue();
		await Assert.That(readPayload.GetProperty("value").GetString()).IsEqualTo("CLI Code Mode Issue");
		await Assert.That(readPayload.GetProperty("calls")[0].GetProperty("operation").GetString()).IsEqualTo("entities.show");

		await Assert.That(write.Exit).IsEqualTo(0);
		var writePayload = JsonElement.Parse(write.Out);
		await Assert.That(writePayload.GetProperty("ok").GetBoolean()).IsTrue();
		await Assert.That(writePayload.GetProperty("value").GetString()).IsEqualTo("in-progress");
		await Assert.That(writePayload.GetProperty("calls")[0].GetProperty("operation").GetString()).IsEqualTo("entities.status");

		await Assert.That(missingCode.Exit).IsEqualTo(1);
		await Assert.That(missingCode.Err).Contains("code");
	}
}
