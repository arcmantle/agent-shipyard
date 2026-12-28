using AgentLogbook.Core.LocalApi;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.Instructions;
using Dapper;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The only tests of this project that use a real database. A start of <see cref="LocalApiHost"/> or <see cref="DevelopmentApiHost"/> takes a PostgreSQL URL itself, builds the schema,
/// imports the instruction bundle, removes the unused development releases and only then starts the host. A fake store cannot check that order, because the start code builds
/// its own PostgreSQL stores. Every other test of this project uses fake stores (<see cref="FakeStores"/>); the rows and rules of the database are checked in
/// <c>AgentLogbook.Storage.Postgres.Tests</c>. This class stays in this project until the start code takes its steps behind a store interface (gap G2 of <c>docs/test-layout.md</c>).
/// </summary>
public class RealDatabaseHostStartTests
{
	private sealed record TestDatabase(string Name, string Url, string ConnectionString, string DataConnectionString);

	private static Lazy<Task<PostgreSqlContainer>> Server => RealDatabaseServer.Server;

	private static InstructionBundle Bundle(string text, string version = "0.1.0", bool development = true)
	{
		IReadOnlyList<InstructionItem> items = [new InstructionItem("skill/tdd", InstructionKind.Skill, $"---\nname: tdd\n---\n{text}\n")];
		return new InstructionBundle(development ? InstructionBuilder.DevelopmentVersion(version, items) : version, items);
	}

	private static async Task<TestDatabase> NewDatabaseAsync()
	{
		var container = await Server.Value;
		var name = "start_" + Guid.NewGuid().ToString("N");
		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"CREATE DATABASE {name}").ExecuteNonQueryAsync();
		}

		var port = container.GetMappedPublicPort(5432);
		var url = $"postgres://{PostgreSqlBuilder.DefaultUsername}:{PostgreSqlBuilder.DefaultPassword}@{container.Hostname}:{port}/{name}";
		var connectionString = $"Host={container.Hostname};Port={port};Username={PostgreSqlBuilder.DefaultUsername};Password={PostgreSqlBuilder.DefaultPassword};Database={name};Pooling=false";
		var dataConnectionString = $"Host={container.Hostname};Port={port};Username={PostgreSqlBuilder.DefaultUsername};Password={PostgreSqlBuilder.DefaultPassword};Database={LocalApiHost.DataDatabaseNameFor(name)};Pooling=false";
		return new TestDatabase(name, url, connectionString, dataConnectionString);
	}

	private static async Task<List<string>> VersionsAsync(TestDatabase database)
	{
		await using var connection = new NpgsqlConnection(database.DataConnectionString);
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
	public async Task The_started_Local_API_host_serves_the_direct_query_on_loopback()
	{
		var database = await NewDatabaseAsync();
		var home = Directory.CreateTempSubdirectory("direct-query-shipyard-").FullName;
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => database.Url,
			_ => null,
		};

		try
		{
			await using var host = await LocalApiHost.StartAsync("9.9.9", Environment, "tester");
			using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

			var response = await client.PostAsJsonAsync("/direct-query", new { statement = "SELECT 1 AS one" });

			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
			using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
			await Assert.That(body.RootElement.GetProperty("rows")[0].GetProperty("one").GetInt32()).IsEqualTo(1);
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
		await using (var connection = new NpgsqlConnection(database.DataConnectionString))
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

	[Test]
	public async Task The_development_host_installs_a_development_release_so_a_persistent_database_survives_a_changed_text()
	{
		var database = await NewDatabaseAsync();
		await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		var port = FreePort();
		var home = Path.Combine(Path.GetTempPath(), "instruction-dev-host-" + Guid.NewGuid().ToString("N"));
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			DevelopmentApiHost.ConnectionStringVariable => database.ConnectionString,
			DevelopmentApiHost.PortVariable => port.ToString(System.Globalization.CultureInfo.InvariantCulture),
			_ => null,
		};

		try
		{
			// An older build of the same tool version left other items under the plain version. A release name would fail the start.
			await InstructionDefaultsStore.ImportAsync(dataSource, new InstructionBundle("0.1.0", [new InstructionItem("fragment/old", InstructionKind.Fragment, "Old.\n")]));
			await using var first = await DevelopmentApiHost.StartAsync("0.1.0", Environment, "tester");
			await first.StopAsync(CancellationToken.None);
			await using var second = await DevelopmentApiHost.StartAsync("0.1.0", Environment, "tester");

			var expected = EmbeddedInstructions.CreateBundle("0.1.0", development: true).Version;
			await using var command = dataSource.CreateCommand("SELECT version FROM instruction_bundles WHERE version LIKE '0.1.0-dev.%'");
			await using var reader = await command.ExecuteReaderAsync();
			var versions = new List<string>();
			while (await reader.ReadAsync())
			{
				versions.Add(reader.GetString(0));
			}

			await Assert.That(expected).StartsWith("0.1.0-dev.");
			await Assert.That(versions).IsEquivalentTo([expected]);
			var retrieved = await TestApi.ResultAsync(second, InstructionRpc.RetrieveMethod, new { version = expected, key = "skill/tdd" });
			await Assert.That(retrieved.GetProperty("version").GetString()).IsEqualTo(expected);
		}
		finally
		{
			if (Directory.Exists(home))
			{
				Directory.Delete(home, recursive: true);
			}
		}
	}

	private static int FreePort()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}
}

/// <summary>The one PostgreSQL server of <see cref="RealDatabaseHostStartTests"/>, stopped at the end of the run.</summary>
internal static class RealDatabaseServer
{
	internal static readonly Lazy<Task<PostgreSqlContainer>> Server = new(async () =>
	{
		var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
		await container.StartAsync();
		return container;
	});

	[After(TestSession)]
	public static async Task StopAsync()
	{
		if (Server.IsValueCreated)
		{
			await (await Server.Value).DisposeAsync();
		}
	}
}
