using Npgsql;
using Testcontainers.PostgreSql;

namespace ThemeStudio.Tests;

internal static class PostgresFixture
{
	private static readonly Lazy<Task<PostgreSqlContainer>> Server = new(StartAsync);
	private static int databaseCounter;

	private static async Task<PostgreSqlContainer> StartAsync()
	{
		var container = new PostgreSqlBuilder("postgres:16-alpine")
			.WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
			.Build();
		await container.StartAsync();
		return container;
	}

	[After(TestSession)]
	public static async Task StopAsync()
	{
		if (Server.IsValueCreated)
		{
			await (await Server.Value).DisposeAsync();
		}
	}

	[AfterEvery(Test)]
	public static async Task DropTestDatabasesAsync(TestContext context)
	{
		if (!Server.IsValueCreated || !context.StateBag.Items.TryGetValue("databases", out var value) || value is not List<string> names)
		{
			return;
		}

		var container = await Server.Value;
		await using var admin = new NpgsqlConnection(container.GetConnectionString());
		await admin.OpenAsync();
		foreach (var name in names.ToArray())
		{
			await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin);
			await command.ExecuteNonQueryAsync();
		}
	}

	internal static async Task<NpgsqlDataSource> CreateDatabaseAsync()
	{
		var container = await Server.Value;
		var name = $"theme_studio_test_{Interlocked.Increment(ref databaseCounter)}";

		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await command.ExecuteNonQueryAsync();
		}

		TestContext.Current?.StateBag.Items.AddOrUpdate(
			"databases",
			_ => new List<string> { name },
			(_, list) =>
			{
				((List<string>)list!).Add(name);
				return list;
			});

		var connectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString())
		{
			Database = name,
			Pooling = false,
		}.ConnectionString;

		return NpgsqlDataSource.Create(connectionString);
	}
}
