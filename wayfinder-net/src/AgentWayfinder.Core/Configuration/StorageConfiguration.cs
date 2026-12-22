using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Configuration;

public static class StorageEnvironmentVariables
{
	public const string Provider = "WAYFINDER_STORAGE_PROVIDER";
	public const string DatabasePath = "WAYFINDER_DATABASE_PATH";
	public const string PostgresConnectionString = "WAYFINDER_POSTGRES_CONNECTION_STRING";
	public const string ConnectionString = "WAYFINDER_STORAGE_CONNECTION_STRING";
	public const string PostgresSchema = "WAYFINDER_POSTGRES_SCHEMA";
	public const string Schema = "WAYFINDER_STORAGE_SCHEMA";
}

public sealed record ResolvedStorageOptions(
	string ProviderName,
	StorageOpenOptions OpenOptions);

public static class StorageConfiguration
{
	public static ResolvedStorageOptions Resolve(
		WayfinderConfig config,
		string workspaceRoot,
		string? providerOverride = null,
		string? databasePathOverride = null,
		string? connectionStringOverride = null,
		string? schemaOverride = null,
		bool disableNodeFts = false,
		bool requireExisting = false,
		Func<string, string?>? getEnvironmentVariable = null)
	{
		ArgumentNullException.ThrowIfNull(config);
		ArgumentNullException.ThrowIfNull(workspaceRoot);

		var readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
		var storage = config.Storage;

		var explicitProvider = FirstNonEmpty(providerOverride);
		var envProvider = FirstNonEmpty(readEnv(StorageEnvironmentVariables.Provider));
		var configProvider = FirstNonEmpty(storage?.Provider);

		var explicitDbPath = FirstNonEmpty(databasePathOverride);
		var databasePath = FirstNonEmpty(
			explicitDbPath,
			readEnv(StorageEnvironmentVariables.DatabasePath),
			storage?.DatabasePath);

		var explicitConnectionString = FirstNonEmpty(connectionStringOverride);
		var connectionString = FirstNonEmpty(
			explicitConnectionString,
			readEnv(StorageEnvironmentVariables.PostgresConnectionString),
			readEnv(StorageEnvironmentVariables.ConnectionString),
			storage?.ConnectionString);

		var schema = FirstNonEmpty(
			schemaOverride,
			readEnv(StorageEnvironmentVariables.PostgresSchema),
			readEnv(StorageEnvironmentVariables.Schema),
			storage?.Schema);

		var provider = explicitProvider;
		if (provider is null)
		{
			if (explicitConnectionString is not null && explicitDbPath is null)
			{
				provider = StorageProviderNames.Postgres;
			}
			else if (explicitDbPath is not null && explicitConnectionString is null)
			{
				provider = StorageProviderNames.Sqlite;
			}
			else
			{
				provider = FirstNonEmpty(envProvider, configProvider);
				if (provider is null)
				{
					provider = connectionString is not null
						? StorageProviderNames.Postgres
						: StorageProviderNames.Sqlite;
				}
			}
		}

		var normalizedProvider = provider.ToLowerInvariant();
		var openOptions = new StorageOpenOptions
		{
			WorkspaceRoot = workspaceRoot,
			DatabasePath = databasePath,
			ConnectionString = connectionString,
			Schema = schema,
			DisableNodeFts = disableNodeFts,
			RequireExisting = requireExisting,
		};

		return new ResolvedStorageOptions(normalizedProvider, openOptions);
	}

	private static string? FirstNonEmpty(params string?[] candidates)
	{
		for (var i = 0; i < candidates.Length; i++)
		{
			var value = candidates[i];
			if (!string.IsNullOrWhiteSpace(value))
			{
				return value.Trim();
			}
		}
		return null;
	}
}
