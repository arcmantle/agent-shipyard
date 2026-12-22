using System.Globalization;
using AgentWayfinder.Core.Storage;
using Npgsql;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

public sealed class PostgresStoreOptions
{
	private const int DefaultPort = 5432;
	private const int DefaultSocketBufferBytes = 65_536;

	public static StoreMemoryLimits DefaultMemoryLimits { get; } = new(
		ContributionBatchRows: 50_000,
		ContributionBatchBytes: 32 << 20,
		ContributionBatchSources: 512,
		WorkspaceFactBatchRows: 10_000,
		WorkspaceFactBatchBytes: 16 << 20,
		LexicalBatchRows: 10_000,
		LexicalBatchBytes: 32 << 20);

	public required string ConnectionString { get; init; }

	public string? Schema { get; init; }

	public bool DisableNodeFts { get; init; }

	public long MaxResolverProjectionCacheBytes { get; init; } =
		StoreMemoryLimits.DefaultMaxResolverProjectionCacheBytes;

	public Func<DateTimeOffset>? Now { get; init; }

	public StoreMemoryLimits? MemoryLimits { get; init; }

	public bool EnableVectorExtension { get; init; } = true;

	internal StoreMemoryLimits EffectiveMemoryLimits =>
		MemoryLimits ?? DefaultMemoryLimits;

	internal string EffectiveSchema =>
		PostgresSchema.ValidateSchemaName(Schema);

	public static string FormatSafeLocation(string connectionString, string? schema)
	{
		var effectiveSchema = PostgresSchema.ValidateSchemaName(schema);
		var builder = CreateConnectionStringBuilder(connectionString, effectiveSchema);

		var host = string.IsNullOrWhiteSpace(builder.Host) ? "localhost" : builder.Host.Trim();
		if (host.Contains(':', StringComparison.Ordinal) &&
			!host.Contains(',', StringComparison.Ordinal) &&
			!(host.StartsWith('[') && host.EndsWith(']')))
		{
			host = $"[{host}]";
		}

		var port = builder.Port > 0 ? builder.Port : DefaultPort;
		var database = builder.Database?.Trim() ?? string.Empty;

		return string.Create(
			CultureInfo.InvariantCulture,
			$"postgres://{host}:{port}/{database}?schema={effectiveSchema}");
	}

	internal static NpgsqlConnectionStringBuilder CreateConnectionStringBuilder(
		string connectionString,
		string effectiveSchema)
	{
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"PostgreSQL connection string is required");
		}

		var trimmed = connectionString.Trim();
		var builder = trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
			trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
			? ParseConnectionUri(trimmed)
			: ParseKeyValueConnectionString(trimmed);

		builder.SearchPath = string.Equals(effectiveSchema, PostgresSchema.DefaultSchema, StringComparison.Ordinal)
			? PostgresSchema.DefaultSchema
			: $"{PostgresSchema.QuoteIdentifier(effectiveSchema)},{PostgresSchema.DefaultSchema}";

		if (!builder.ShouldSerialize("Write Buffer Size"))
		{
			builder.WriteBufferSize = DefaultSocketBufferBytes;
		}
		if (!builder.ShouldSerialize("Read Buffer Size"))
		{
			builder.ReadBufferSize = DefaultSocketBufferBytes;
		}

		return builder;
	}

	private static NpgsqlConnectionStringBuilder ParseKeyValueConnectionString(string connectionString)
	{
		try
		{
			return new NpgsqlConnectionStringBuilder(connectionString);
		}
		catch (ArgumentException)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"invalid PostgreSQL connection string");
		}
	}

	private static NpgsqlConnectionStringBuilder ParseConnectionUri(string connectionUri)
	{
		if (!Uri.TryCreate(connectionUri, UriKind.Absolute, out var uri))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"invalid PostgreSQL connection URI");
		}

		var builder = new NpgsqlConnectionStringBuilder
		{
			Host = string.IsNullOrEmpty(uri.DnsSafeHost) ? "localhost" : uri.DnsSafeHost,
			Port = uri.Port > 0 ? uri.Port : DefaultPort,
		};

		var databasePath = uri.AbsolutePath.TrimStart('/');
		if (!string.IsNullOrEmpty(databasePath))
		{
			builder.Database = Uri.UnescapeDataString(databasePath);
		}

		if (!string.IsNullOrEmpty(uri.UserInfo))
		{
			var separator = uri.UserInfo.IndexOf(':', StringComparison.Ordinal);
			if (separator < 0)
			{
				builder.Username = Uri.UnescapeDataString(uri.UserInfo);
			}
			else
			{
				builder.Username = Uri.UnescapeDataString(uri.UserInfo[..separator]);
				builder.Password = Uri.UnescapeDataString(uri.UserInfo[(separator + 1)..]);
			}
		}

		if (!string.IsNullOrEmpty(uri.Query))
		{
			var query = uri.Query.TrimStart('?');
			var pairs = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
			for (var i = 0; i < pairs.Length; i++)
			{
				var pair = pairs[i];
				var equals = pair.IndexOf('=', StringComparison.Ordinal);
				var rawKey = equals < 0 ? pair : pair[..equals];
				var rawValue = equals < 0 ? string.Empty : pair[(equals + 1)..];
				var key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
				var value = Uri.UnescapeDataString(rawValue.Replace('+', ' '));
				if (string.IsNullOrWhiteSpace(key) ||
					string.Equals(key, "schema", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				try
				{
					builder[key] = value;
				}
				catch (ArgumentException)
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						$"invalid PostgreSQL connection URI parameter \"{key}\"");
				}
			}
		}

		return builder;
	}
}
