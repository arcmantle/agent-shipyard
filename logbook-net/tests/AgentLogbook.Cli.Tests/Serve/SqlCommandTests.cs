using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>The sql command against a Local API host (local no-auth mode) whose direct query store serves fixed rows.</summary>
public class SqlCommandTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-sql-").FullName, name);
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

	private static DirectQueryRow Row(params (string Name, object? Value)[] columns) =>
		new([.. columns.Select(column => new KeyValuePair<string, object?>(column.Name, column.Value))]);

	[Test]
	public async Task A_query_prints_rows_as_json_and_as_an_indented_array()
	{
		var stores = new ScriptedStores();
		stores.DirectQueryScript.On(nameof(IDirectQueryStore.RunAsync), arguments => (string)arguments[0]! switch
		{
			"SELECT 1 AS value" => (IReadOnlyList<DirectQueryRow>)[Row(("value", 1))],
			"SELECT 1 AS value WHERE false" => [],
			_ => [Row(("value", 1), ("label", "two"), ("nothing", null))],
		});
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("sql-rows");

		var json = Run(workspace, host, "sql", "SELECT 1 AS value, 'two' AS label, NULL::text AS nothing", "--json");
		var human = Run(workspace, host, "sql", "SELECT 1 AS value");
		var empty = Run(workspace, host, "sql", "SELECT 1 AS value WHERE false");

		await Assert.That(json.Exit).IsEqualTo(0);
		var row = JsonElement.Parse(json.Out).GetProperty("rows")[0];
		await Assert.That(row.GetProperty("value").GetInt32()).IsEqualTo(1);
		await Assert.That(row.GetProperty("label").GetString()).IsEqualTo("two");
		await Assert.That(row.GetProperty("nothing").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(human.Out).IsEqualTo("[\n  {\n    \"value\": 1\n  }\n]\n");
		await Assert.That(empty.Out).IsEqualTo("[]\n");
	}

	[Test]
	public async Task A_refused_statement_and_a_missing_statement_fail_with_a_message()
	{
		var stores = new ScriptedStores();
		stores.DirectQueryScript.On(nameof(IDirectQueryStore.RunAsync), _ => throw new DirectQueryException("cannot execute DELETE in a read-only transaction", "25006"));
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("sql-refusals");

		var write = Run(workspace, host, "sql", "DELETE FROM entities", "--json");
		var missing = Run(workspace, host, "sql", "--json");

		await Assert.That(write.Exit).IsEqualTo(1);
		await Assert.That(write.Err).Contains("read-only transaction");
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Err).IsEqualTo("{\"error\":\"Missing argument. Usage: sql <statement>\"}\n");
		await Assert.That(stores.DirectQueryScript.CallsOf(nameof(IDirectQueryStore.RunAsync)).Count).IsEqualTo(1);
	}
}
