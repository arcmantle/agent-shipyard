using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>A token source with no Azure: each managed identity gets the database password of its test role, and every request is recorded.</summary>
internal sealed class FakeTokenProvider(IReadOnlyDictionary<string, string> passwords) : IDatabaseTokenProvider
{
	public ConcurrentBag<string> Requested { get; } = [];

	public ValueTask<string> GetTokenAsync(string managedIdentityClientId, CancellationToken cancellationToken)
	{
		Requested.Add(managedIdentityClientId);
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

/// <summary>One production deployment on a real PostgreSQL: its own database and its own role names, so tests do not share state.</summary>
internal sealed class TestDeployment : IAsyncDisposable
{
	public const string TenantId = "11111111-1111-4111-8111-111111111111";
	public const string ClientId = "22222222-2222-4222-8222-222222222222";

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
			["ENTRA_TENANT_ID"] = TenantId,
			["ENTRA_CLIENT_ID"] = ClientId,
			["HOST"] = "127.0.0.1",
			["PORT"] = "0",
		};
		if (setup)
		{
			settings["DATABASE_SETUP_CONFIG"] = JsonSerializer.Serialize(new
			{
				database_url = $"postgres://{Host}:{Port}/{Database}?sslmode=verify-full",
				tenant_id = TenantId,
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

/// <summary>A tenant signing key and the tokens that it signs, so the tests need no Entra tenant.</summary>
internal sealed class TestSigning
{
	private readonly RsaSecurityKey key = new(RSA.Create(2048)) { KeyId = "test-key" };

	public TestSigning()
	{
		var configuration = new OpenIdConnectConfiguration();
		configuration.SigningKeys.Add(key);
		Keys = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
	}

	public IConfigurationManager<OpenIdConnectConfiguration> Keys { get; }

	/// <summary>A valid Entra v2 token for the deployment. Each argument changes one part so that a test can break exactly one rule.</summary>
	public string Token(
		string[]? roles = null,
		string tenant = TestDeployment.TenantId,
		string audience = TestDeployment.ClientId,
		string issuerTenant = TestDeployment.TenantId,
		string? scope = "access_as_user",
		string? user = "33333333-3333-4333-8333-333333333333",
		DateTime? expires = null,
		SecurityKey? signWith = null)
	{
		var claims = new Dictionary<string, object> { ["tid"] = tenant, ["name"] = "Test User" };
		if (user is not null)
		{
			claims["oid"] = user;
		}

		if (scope is not null)
		{
			claims["scp"] = scope;
		}

		if (roles is not null)
		{
			claims["roles"] = roles;
		}

		return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = $"https://login.microsoftonline.com/{issuerTenant}/v2.0",
			Audience = audience,
			Claims = claims,
			NotBefore = DateTime.UtcNow.AddMinutes(-1),
			Expires = expires ?? DateTime.UtcNow.AddHours(1),
			SigningCredentials = new SigningCredentials(signWith ?? key, SecurityAlgorithms.RsaSha256),
		});
	}

	public static RsaSecurityKey OtherKey() => new(RSA.Create(2048)) { KeyId = "test-key" };
}

internal static class HttpHelpers
{
	public static async Task<(HttpStatusCode Status, string Body)> RpcAsync(HttpClient client, Uri url, string method, string? token, string parameters = "{}")
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, "/rpc"))
		{
			Content = new StringContent($$"""{"jsonrpc":"2.0","method":"{{method}}","params":{{parameters}},"id":1}""", System.Text.Encoding.UTF8, "application/json"),
		};
		if (token is not null)
		{
			request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		}

		using var response = await client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}
}
