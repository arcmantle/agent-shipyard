using System.Collections.Concurrent;
using System.Text.Json;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>A token source with no Azure: each managed identity gets the database password of its test role, and every request is recorded.</summary>
internal sealed class FakeTokenProvider(IReadOnlyDictionary<string, string> passwords) : IDatabaseTokenProvider
{
	public ConcurrentQueue<string> Requested { get; } = [];

	public ValueTask<string> GetTokenAsync(string managedIdentityClientId, CancellationToken cancellationToken)
	{
		Requested.Enqueue(managedIdentityClientId);
		return ValueTask.FromResult(passwords[managedIdentityClientId]);
	}
}

/// <summary>Creates the login roles as the superuser, as the Azure registration would do for a managed identity.</summary>
internal sealed class FakeRegistrar(NpgsqlDataSource admin, string password) : IPrincipalRegistrar
{
	public async Task EnsureRoleAsync(DatabaseIdentity identity, CancellationToken cancellationToken)
	{
		await using var exists = admin.CreateCommand($"SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{identity.Role}')");
		if ((bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
		{
			return;
		}

		await using var create = admin.CreateCommand($"CREATE ROLE \"{identity.Role}\" LOGIN PASSWORD '{password}'");
		await create.ExecuteNonQueryAsync(cancellationToken);
	}
}

/// <summary>The database fixture of <see cref="ProductionDatabaseTests"/>, the only test class that needs a server. One production deployment on a real PostgreSQL: its own database and its own role names, so tests do not share state.</summary>
internal sealed class TestDeployment : IAsyncDisposable
{
	private const string RolePassword = "test-only";

	private static int counter;

	private readonly NpgsqlDataSource admin;

	private TestDeployment(NpgsqlDataSource admin, string database, string prefix, string host, int port)
	{
		this.admin = admin;
		Database = database;
		Prefix = prefix;
		Host = host;
		Port = port;
		var id = Interlocked.Increment(ref counter);
		RuntimeClient = $"aaaaaaaa-0000-4000-8000-{id:D12}";
		MigrationClient = $"bbbbbbbb-0000-4000-8000-{id:D12}";
		SetupClient = $"cccccccc-0000-4000-8000-{id:D12}";
		Tokens = new FakeTokenProvider(new Dictionary<string, string>
		{
			[RuntimeClient] = RolePassword,
			[MigrationClient] = RolePassword,
			[SetupClient] = "postgres",
		});
	}

	public string Database { get; }

	public string Prefix { get; }

	public string Host { get; }

	public int Port { get; }

	public string RuntimeClient { get; }

	public string MigrationClient { get; }

	public string SetupClient { get; }

	public string RuntimeRole => $"{Prefix}_runtime";

	public string MigrationRole => $"{Prefix}_migration";

	public string OwnerRole => $"{Prefix}_owner";

	public FakeTokenProvider Tokens { get; }

	public NpgsqlDataSource Admin => admin;

	public static async Task<TestDeployment> CreateAsync()
	{
		var container = await Postgres.Server;
		var id = Interlocked.Increment(ref counter);
		var prefix = $"lbt{id}";
		var database = $"agent_logbook_{id}";
		var adminSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Pooling = false });
		await using (var create = adminSource.CreateCommand($"CREATE DATABASE {database}"))
		{
			await create.ExecuteNonQueryAsync();
		}

		var scoped = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = database };
		return new TestDeployment(NpgsqlDataSource.Create(scoped), database, prefix, container.Hostname, container.GetMappedPublicPort(5432));
	}

	/// <summary>The environment of a deployment with startup setup. <paramref name="overrides"/> replace or remove (null) a setting.</summary>
	public Dictionary<string, string?> Environment(bool setup = true, params (string Name, string? Value)[] overrides)
	{
		var settings = new Dictionary<string, string?>
		{
			["DATABASE_URL"] = $"postgres://{RuntimeRole}@{Host}:{Port}/{Database}?sslmode=verify-full",
			["DATABASE_MANAGED_IDENTITY_CLIENT_ID"] = RuntimeClient,
			["ENTRA_TENANT_ID"] = TestIds.TenantId,
			["ENTRA_CLIENT_ID"] = TestIds.ClientId,
			["HOST"] = "127.0.0.1",
			["PORT"] = "0",
		};
		if (setup)
		{
			settings["DATABASE_SETUP_CONFIG"] = JsonSerializer.Serialize(new
			{
				database_url = $"postgres://{Host}:{Port}/{Database}?sslmode=verify-full",
				tenant_id = TestIds.TenantId,
				owner_role = OwnerRole,
				identities = new
				{
					setup = new { client_id = SetupClient, principal_id = "dddddddd-0000-4000-8000-000000000001", role = "postgres" },
					runtime = new { client_id = RuntimeClient, principal_id = "dddddddd-0000-4000-8000-000000000002", role = RuntimeRole },
					migration = new { client_id = MigrationClient, principal_id = "dddddddd-0000-4000-8000-000000000003", role = MigrationRole },
				},
			});
		}

		foreach (var (name, value) in overrides)
		{
			settings[name] = value;
		}

		return settings;
	}

	public ProductionSettings Settings(params (string Name, string? Value)[] overrides)
	{
		var environment = Environment(overrides: overrides);
		return ProductionSettings.Parse(name => environment.GetValueOrDefault(name));
	}

	public TestSigning Signing { get; } = new();

	public ProductionHostDependencies Dependencies() => new()
	{
		Tokens = Tokens,
		DatabaseSslMode = SslMode.Disable,
		Registrar = new FakeRegistrar(Admin, RolePassword),
		SigningKeys = Signing.Keys,
		ToolVersion = "0.0.0-production-test",
	};

	public async Task<ProductionHost> StartAsync(params (string Name, string? Value)[] overrides) =>
		await ProductionHost.StartAsync(Settings(overrides), Dependencies());

	public async ValueTask DisposeAsync()
	{
		await admin.DisposeAsync();
	}
}

internal static class Postgres
{
	public static readonly Lazy<Task<PostgreSqlContainer>> Lazy = new(async () =>
	{
		var container = new PostgreSqlBuilder("postgres:16-alpine").WithTmpfsMount("/var/lib/postgresql/data").Build();
		await container.StartAsync();
		return container;
	});

	public static Task<PostgreSqlContainer> Server => Lazy.Value;

	[After(TestSession)]
	public static async Task StopAsync()
	{
		if (Lazy.IsValueCreated)
		{
			await (await Lazy.Value).DisposeAsync();
		}
	}
}
