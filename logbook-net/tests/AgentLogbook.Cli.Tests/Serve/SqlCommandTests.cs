using System.Text.Json;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>The sql command against a real Local API host (local no-auth mode, real PostgreSQL).</summary>
[NotInParallel]
public class SqlCommandTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-sql-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, string shipyardHome, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, name => name == ShipyardLogbookFolder.HomeVariable ? shipyardHome : null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task<ServeProcess> StartHostAsync()
	{
		var process = ServeProcess.Start(ServeProcess.NewShipyardHome(), await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await process.WaitForDiscoveryAsync()).IsNotNull();
		return process;
	}

	[Test]
	public async Task A_query_prints_rows_as_json_and_as_an_indented_array()
	{
		await using var process = await StartHostAsync();
		var workspace = NewWorkspace("sql-rows");

		var json = Run(workspace, process.ShipyardHome, "sql", "SELECT 1 AS value, 'two' AS label, NULL::text AS nothing", "--json");
		var human = Run(workspace, process.ShipyardHome, "sql", "SELECT 1 AS value");
		var empty = Run(workspace, process.ShipyardHome, "sql", "SELECT 1 AS value WHERE false");

		await Assert.That(json.Exit).IsEqualTo(0);
		var row = JsonElement.Parse(json.Out).GetProperty("rows")[0];
		await Assert.That(row.GetProperty("value").GetInt32()).IsEqualTo(1);
		await Assert.That(row.GetProperty("label").GetString()).IsEqualTo("two");
		await Assert.That(row.GetProperty("nothing").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(human.Out).IsEqualTo("[\n  {\n    \"value\": 1\n  }\n]\n");
		await Assert.That(empty.Out).IsEqualTo("[]\n");
	}

	[Test]
	public async Task A_write_and_a_missing_statement_fail_with_a_message_and_change_nothing()
	{
		await using var process = await StartHostAsync();
		var workspace = NewWorkspace("sql-refusals");
		Run(workspace, process.ShipyardHome, "create", "initiative", "--title", "Initiative", "--json");

		var write = Run(workspace, process.ShipyardHome, "sql", "DELETE FROM entities", "--json");
		var twoStatements = Run(workspace, process.ShipyardHome, "sql", "COMMIT; DELETE FROM entities", "--json");
		var missing = Run(workspace, process.ShipyardHome, "sql", "--json");
		var count = JsonElement.Parse(Run(workspace, process.ShipyardHome, "sql", "SELECT count(*)::int AS total FROM entities", "--json").Out);

		await Assert.That(write.Exit).IsEqualTo(1);
		await Assert.That(write.Err).Contains("read-only transaction");
		await Assert.That(twoStatements.Exit).IsEqualTo(1);
		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Err).IsEqualTo("{\"error\":\"Missing argument. Usage: sql <statement>\"}\n");
		await Assert.That(count.GetProperty("rows")[0].GetProperty("total").GetInt32()).IsGreaterThan(0);
	}
}
