using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Cli;

public sealed class StorageSelectionTests
{
	[Test]
	[NotInParallel]
	public async Task WayfinderConfigLoad_MergesGlobalAndWorkspaceStorageConfiguration()
	{
		var testRoot = Path.Combine(
			AppContext.BaseDirectory,
			"storage-config-tests",
			Guid.NewGuid().ToString("N")[..10]);
		var fakeHome = Path.Combine(testRoot, "home");
		var workspace = Path.Combine(testRoot, "workspace");

		Directory.CreateDirectory(WayfinderPaths.Directory(fakeHome));
		Directory.CreateDirectory(WayfinderPaths.Directory(workspace));

		await File.WriteAllTextAsync(
			WayfinderPaths.ConfigPath(fakeHome),
			"""
			{
			  "storage": {
			    "provider": "postgres",
			    "databasePath": "/global/wayfinder.db",
			    "connectionString": "Host=global-db;Database=wayfinder",
			    "schema": "global_schema"
			  }
			}
			""");

		await File.WriteAllTextAsync(
			WayfinderPaths.ConfigPath(workspace),
			"""
			{
			  "storage": {
			    "connectionString": "Host=workspace-db;Database=wayfinder_ws",
			    "schema": "  workspace_schema  "
			  }
			}
			""");

		var homeVar = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";
		var originalHome = Environment.GetEnvironmentVariable(homeVar);
		try
		{
			Environment.SetEnvironmentVariable(homeVar, fakeHome);

			var loaded = WayfinderConfig.Load(workspace);
			await Assert.That(loaded.Storage).IsNotNull();
			await Assert.That(loaded.Storage!.Provider).IsEqualTo("postgres");
			await Assert.That(loaded.Storage.DatabasePath).IsEqualTo("/global/wayfinder.db");
			await Assert.That(loaded.Storage.ConnectionString).IsEqualTo("Host=workspace-db;Database=wayfinder_ws");
			await Assert.That(loaded.Storage.Schema).IsEqualTo("workspace_schema");
		}
		finally
		{
			Environment.SetEnvironmentVariable(homeVar, originalHome);
			if (Directory.Exists(testRoot))
			{
				Directory.Delete(testRoot, recursive: true);
			}
		}
	}

	[Test]
	public async Task StorageConfigurationResolve_EnforcesPrecedence_CliOverEnvOverConfigOverDefault()
	{
		var config = new WayfinderConfig
		{
			Storage = new StorageConfig
			{
				Provider = "postgres",
				DatabasePath = "/config/wayfinder.db",
				ConnectionString = "Host=config-db;Database=cfg",
				Schema = "config_schema",
			},
		};

		var env = new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			[StorageEnvironmentVariables.Provider] = "sqlite",
			[StorageEnvironmentVariables.DatabasePath] = "/env/wayfinder.db",
			[StorageEnvironmentVariables.PostgresConnectionString] = "Host=env-pg;Database=pg",
			[StorageEnvironmentVariables.ConnectionString] = "Host=env-generic;Database=gen",
			[StorageEnvironmentVariables.PostgresSchema] = "env_pg_schema",
			[StorageEnvironmentVariables.Schema] = "env_generic_schema",
		};

		string? ReadEnv(string key) => env.TryGetValue(key, out var val) ? val : null;

		// 1. CLI overrides beat env and config
		var fromCli = StorageConfiguration.Resolve(
			config,
			"/ws",
			providerOverride: "POSTGRES",
			databasePathOverride: "/cli/wayfinder.db",
			connectionStringOverride: "Host=cli-db;Database=cli",
			schemaOverride: "cli_schema",
			disableNodeFts: true,
			requireExisting: true,
			getEnvironmentVariable: ReadEnv);

		await Assert.That(fromCli.ProviderName).IsEqualTo(StorageProviderNames.Postgres);
		await Assert.That(fromCli.OpenOptions.DatabasePath).IsEqualTo("/cli/wayfinder.db");
		await Assert.That(fromCli.OpenOptions.ConnectionString).IsEqualTo("Host=cli-db;Database=cli");
		await Assert.That(fromCli.OpenOptions.Schema).IsEqualTo("cli_schema");
		await Assert.That(fromCli.OpenOptions.DisableNodeFts).IsTrue();
		await Assert.That(fromCli.OpenOptions.RequireExisting).IsTrue();

		// 2. Env overrides beat config, and POSTGRES_* env vars beat generic STORAGE_* env vars
		var fromEnv = StorageConfiguration.Resolve(
			config,
			"/ws",
			getEnvironmentVariable: ReadEnv);

		await Assert.That(fromEnv.ProviderName).IsEqualTo(StorageProviderNames.Sqlite);
		await Assert.That(fromEnv.OpenOptions.DatabasePath).IsEqualTo("/env/wayfinder.db");
		await Assert.That(fromEnv.OpenOptions.ConnectionString).IsEqualTo("Host=env-pg;Database=pg");
		await Assert.That(fromEnv.OpenOptions.Schema).IsEqualTo("env_pg_schema");

		// 3. Generic STORAGE_* env vars beat config when POSTGRES_* env vars are absent
		env.Remove(StorageEnvironmentVariables.PostgresConnectionString);
		env.Remove(StorageEnvironmentVariables.PostgresSchema);
		env.Remove(StorageEnvironmentVariables.Provider);

		var fromGenericEnv = StorageConfiguration.Resolve(
			config,
			"/ws",
			getEnvironmentVariable: ReadEnv);

		await Assert.That(fromGenericEnv.ProviderName).IsEqualTo(StorageProviderNames.Postgres);
		await Assert.That(fromGenericEnv.OpenOptions.ConnectionString).IsEqualTo("Host=env-generic;Database=gen");
		await Assert.That(fromGenericEnv.OpenOptions.Schema).IsEqualTo("env_generic_schema");

		// 4. Config beats defaults when CLI and env are empty
		var fromConfig = StorageConfiguration.Resolve(
			config,
			"/ws",
			getEnvironmentVariable: _ => null);

		await Assert.That(fromConfig.ProviderName).IsEqualTo(StorageProviderNames.Postgres);
		await Assert.That(fromConfig.OpenOptions.DatabasePath).IsEqualTo("/config/wayfinder.db");
		await Assert.That(fromConfig.OpenOptions.ConnectionString).IsEqualTo("Host=config-db;Database=cfg");
		await Assert.That(fromConfig.OpenOptions.Schema).IsEqualTo("config_schema");

		// 5. Default is sqlite when nothing is configured
		var fromDefault = StorageConfiguration.Resolve(
			new WayfinderConfig(),
			"/ws",
			getEnvironmentVariable: _ => null);

		await Assert.That(fromDefault.ProviderName).IsEqualTo(StorageProviderNames.Sqlite);
		await Assert.That(fromDefault.OpenOptions.DatabasePath).IsNull();
		await Assert.That(fromDefault.OpenOptions.ConnectionString).IsNull();
		await Assert.That(fromDefault.OpenOptions.Schema).IsNull();
	}

	[Test]
	public async Task StorageConfigurationResolve_AutoSelectsProviderFromConnectionStringOrDatabasePath()
	{
		var emptyConfig = new WayfinderConfig();
		static string? NoEnv(string _) => null;

		// --connection-string without --storage selects postgres
		var byConnectionString = StorageConfiguration.Resolve(
			emptyConfig,
			"/ws",
			connectionStringOverride: "Host=localhost;Database=wayfinder",
			getEnvironmentVariable: NoEnv);
		await Assert.That(byConnectionString.ProviderName).IsEqualTo(StorageProviderNames.Postgres);

		// --db without --storage selects sqlite (even when env has WAYFINDER_POSTGRES_CONNECTION_STRING)
		var byDbFlag = StorageConfiguration.Resolve(
			emptyConfig,
			"/ws",
			databasePathOverride: "/tmp-local/wayfinder.db",
			getEnvironmentVariable: key => key == StorageEnvironmentVariables.PostgresConnectionString
				? "Host=env-pg;Database=wayfinder"
				: null);
		await Assert.That(byDbFlag.ProviderName).IsEqualTo(StorageProviderNames.Sqlite);
		await Assert.That(byDbFlag.OpenOptions.DatabasePath).IsEqualTo("/tmp-local/wayfinder.db");

		// Explicit --storage sqlite overrides WAYFINDER_POSTGRES_CONNECTION_STRING and config postgres provider
		var explicitSqlite = StorageConfiguration.Resolve(
			new WayfinderConfig
			{
				Storage = new StorageConfig
				{
					Provider = "postgres",
					ConnectionString = "Host=cfg-pg;Database=wayfinder",
				},
			},
			"/ws",
			providerOverride: "sqlite",
			getEnvironmentVariable: key => key == StorageEnvironmentVariables.PostgresConnectionString
				? "Host=env-pg;Database=wayfinder"
				: null);
		await Assert.That(explicitSqlite.ProviderName).IsEqualTo(StorageProviderNames.Sqlite);

		// WAYFINDER_POSTGRES_CONNECTION_STRING without explicit provider auto-selects postgres
		var byEnvConnectionString = StorageConfiguration.Resolve(
			emptyConfig,
			"/ws",
			getEnvironmentVariable: key => key == StorageEnvironmentVariables.PostgresConnectionString
				? "Host=env-pg;Database=wayfinder"
				: null);
		await Assert.That(byEnvConnectionString.ProviderName).IsEqualTo(StorageProviderNames.Postgres);
	}

	[Test]
	public async Task StorageProviderRegistry_ResolvesCaseInsensitively_AndRejectsUnknownOrDuplicateProviders()
	{
		var sqliteStub = new StubStorageProvider(StorageProviderNames.Sqlite);
		var postgresStub = new StubStorageProvider(StorageProviderNames.Postgres);
		var registry = StorageProviderRegistry.Create(sqliteStub, postgresStub);

		await Assert.That(registry.ProviderNames.Count).IsEqualTo(2);
		await Assert.That(registry.TryGet("SQLITE", out var foundSqlite)).IsTrue();
		await Assert.That(foundSqlite).IsSameReferenceAs(sqliteStub);
		await Assert.That(registry.GetRequired("  Postgres  ")).IsSameReferenceAs(postgresStub);
		await Assert.That(registry.TryGet("", out var foundBlank)).IsFalse();
		await Assert.That(foundBlank).IsNull();

		var unknownError = Assert.Throws<StorageException>(() => registry.GetRequired("mysql"));
		await Assert.That(unknownError!.ErrorCode).IsEqualTo(StorageErrorCode.InvalidRequest);
		await Assert.That(unknownError.Message).Contains("mysql");
		await Assert.That(unknownError.Message).Contains("postgres");
		await Assert.That(unknownError.Message).Contains("sqlite");

		_ = Assert.Throws<ArgumentException>(() =>
			StorageProviderRegistry.Create(new StubStorageProvider("sqlite"), new StubStorageProvider("SQLITE")));
		_ = Assert.Throws<ArgumentException>(() =>
			StorageProviderRegistry.Create(new StubStorageProvider("   ")));
	}

	private sealed class StubStorageProvider(string name) : IWayfinderStorageProvider
	{
		public string Name { get; } = name;

		public bool Exists(StorageOpenOptions options) => false;

		public IWayfinderStoreBundle Open(StorageOpenOptions options) =>
			throw new NotSupportedException("Stub provider does not open bundles.");
	}
}
