using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Arcmantle.ThemeStudio.Postgres.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
	private PostgreSqlContainer? container;
	private int databaseCounter;

	public async Task InitializeAsync()
	{
		container = new PostgreSqlBuilder("postgres:16-alpine")
			.WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
			.Build();
		await container.StartAsync();
	}

	public async Task DisposeAsync()
	{
		if (container is not null)
		{
			await container.DisposeAsync();
		}
	}

	public async Task<TestDatabase> CreateDatabaseAsync()
	{
		if (container is null)
		{
			throw new InvalidOperationException("PostgreSQL container is not initialized.");
		}

		var name = $"theme_studio_test_{Interlocked.Increment(ref databaseCounter)}";
		var adminConnectionString = container.GetConnectionString();

		await using (var admin = new NpgsqlConnection(adminConnectionString))
		{
			await admin.OpenAsync();
			await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await command.ExecuteNonQueryAsync();
		}

		var connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString)
		{
			Database = name,
			Pooling = false,
		}.ConnectionString;

		return new TestDatabase(NpgsqlDataSource.Create(connectionString), adminConnectionString, name);
	}
}

public sealed class TestDatabase(NpgsqlDataSource dataSource, string adminConnectionString, string databaseName) : IAsyncDisposable
{
	public NpgsqlDataSource DataSource { get; } = dataSource;

	public async ValueTask DisposeAsync()
	{
		await DataSource.DisposeAsync();
		await using var admin = new NpgsqlConnection(adminConnectionString);
		await admin.OpenAsync();
		await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)", admin);
		await command.ExecuteNonQueryAsync();
	}
}
