using AgentLogbook.Instructions;
using Dapper;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Api.Tests;

/// <summary>The Local API host on a persistent database when the instruction text changes between two builds.</summary>
public class LocalApiHostDevelopmentInstructionTests
{
	private sealed record TestDatabase(string Url, string ConnectionString);

	private static InstructionBundle Bundle(string text, string version = "0.1.0", bool development = true)
	{
		IReadOnlyList<InstructionItem> items = [new InstructionItem("skill/tdd", InstructionKind.Skill, $"---\nname: tdd\n---\n{text}\n")];
		return new InstructionBundle(development ? InstructionBuilder.DevelopmentVersion(version, items) : version, items);
	}

	private static async Task<TestDatabase> NewDatabaseAsync()
	{
		var container = await ApiPostgresServer.Container();
		var name = "dev_" + Guid.NewGuid().ToString("N");
		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"CREATE DATABASE {name}").ExecuteNonQueryAsync();
		}

		var url = $"postgres://{PostgreSqlBuilder.DefaultUsername}:{PostgreSqlBuilder.DefaultPassword}@{container.Hostname}:{container.GetMappedPublicPort(5432)}/{name}";
		var connectionString = $"Host={container.Hostname};Port={container.GetMappedPublicPort(5432)};Username={PostgreSqlBuilder.DefaultUsername};Password={PostgreSqlBuilder.DefaultPassword};Database={name};Pooling=false";
		return new TestDatabase(url, connectionString);
	}

	private static async Task<List<string>> VersionsAsync(TestDatabase database)
	{
		await using var connection = new NpgsqlConnection(database.ConnectionString);
		return (await connection.QueryAsync<string>("SELECT version FROM instruction_bundles ORDER BY version")).ToList();
	}

	private static async Task StartAndStopAsync(TestDatabase database, InstructionBundle bundle)
	{
		var home = Directory.CreateTempSubdirectory("dev-instructions-shipyard-").FullName;
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => database.Url,
			_ => null,
		};

		try
		{
			await using var host = await LocalApiHost.StartAsync(bundle.Version, Environment, "tester", _ => bundle);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_second_start_with_changed_text_installs_a_new_development_release_and_removes_the_unused_old_one()
	{
		var database = await NewDatabaseAsync();
		var first = Bundle("first text");
		var second = Bundle("second text");

		await StartAndStopAsync(database, first);
		await Assert.That(await VersionsAsync(database)).IsEquivalentTo([first.Version]);
		await StartAndStopAsync(database, second);

		await Assert.That(first.Version).IsNotEqualTo(second.Version);
		await Assert.That(await VersionsAsync(database)).IsEquivalentTo([second.Version]);
	}

	[Test]
	public async Task A_development_release_that_an_override_names_stays_and_a_release_row_is_never_removed()
	{
		var database = await NewDatabaseAsync();
		var first = Bundle("first text");
		var second = Bundle("second text");

		await StartAndStopAsync(database, first);
		await using (var connection = new NpgsqlConnection(database.ConnectionString))
		{
			await connection.ExecuteAsync("INSERT INTO instruction_bundles (version, content_hash) VALUES ('0.0.9', 'x')");
			await connection.ExecuteAsync(
				"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES ('t', 'u', 'tdd', 'skill', 'b', 1, 'h', @version)",
				new { version = first.Version });
		}

		await StartAndStopAsync(database, second);

		await Assert.That(await VersionsAsync(database)).IsEquivalentTo(new[] { "0.0.9", first.Version, second.Version }.Order(StringComparer.Ordinal));
	}

	[Test]
	public async Task A_release_start_with_changed_text_still_fails_on_the_immutable_release()
	{
		var database = await NewDatabaseAsync();
		var first = Bundle("one", "1.0.0", development: false);
		var changed = Bundle("two", "1.0.0", development: false);

		await StartAndStopAsync(database, first);

		await Assert.That(async () => await StartAndStopAsync(database, changed)).Throws<LocalApiStartupException>();
	}
}
