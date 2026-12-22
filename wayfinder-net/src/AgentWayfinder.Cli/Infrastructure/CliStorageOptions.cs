using System.Collections.ObjectModel;
using System.CommandLine;

namespace AgentWayfinder.Cli.Infrastructure;

internal sealed record CliStorageSelection(
	string? StorageProvider = null,
	string? DatabasePath = null,
	string? ConnectionString = null,
	string? Schema = null)
{
	public static CliStorageSelection Empty { get; } = new();
}

internal sealed class CliStorageOptions
{
	private CliStorageOptions(
		Option<string?> database,
		Option<string?> storage,
		Option<string?> connectionString,
		Option<string?> schema)
	{
		Database = database;
		Storage = storage;
		ConnectionString = connectionString;
		Schema = schema;
	}

	public Option<string?> Database { get; }

	public Option<string?> Storage { get; }

	public Option<string?> ConnectionString { get; }

	public Option<string?> Schema { get; }

	public static CliStorageOptions Create(bool defaultDescriptions = false)
	{
		var database = defaultDescriptions
			? new Option<string?>("--db", "--database")
			{
				Description = "Optional default path to the graph database file",
			}
			: CliOutput.CreateDatabaseOption();

		var storage = new Option<string?>("--storage")
		{
			Description = defaultDescriptions
				? "Optional default storage provider (sqlite or postgres)"
				: "Storage provider (sqlite or postgres)",
		};

		var connectionString = new Option<string?>("--connection-string")
		{
			Description = defaultDescriptions
				? "Optional default storage connection string"
				: "Storage connection string",
		};

		var schema = new Option<string?>("--schema")
		{
			Description = defaultDescriptions
				? "Optional default storage schema name"
				: "Storage schema name",
		};

		return new CliStorageOptions(database, storage, connectionString, schema);
	}

	public void AddTo(Command command)
	{
		ArgumentNullException.ThrowIfNull(command);
		command.Options.Add(Database);
		command.Options.Add(Storage);
		command.Options.Add(ConnectionString);
		command.Options.Add(Schema);
	}

	public CliStorageSelection Bind(ParseResult parseResult)
	{
		ArgumentNullException.ThrowIfNull(parseResult);
		return new CliStorageSelection(
			StorageProvider: Normalize(parseResult.GetValue(Storage)),
			DatabasePath: Normalize(parseResult.GetValue(Database)),
			ConnectionString: Normalize(parseResult.GetValue(ConnectionString)),
			Schema: Normalize(parseResult.GetValue(Schema)));
	}

	public static void AppendArguments(
		Collection<string> argumentList,
		CliStorageSelection selection,
		bool resolveDatabasePath = false)
	{
		ArgumentNullException.ThrowIfNull(argumentList);
		ArgumentNullException.ThrowIfNull(selection);

		if (!string.IsNullOrWhiteSpace(selection.StorageProvider))
		{
			argumentList.Add("--storage");
			argumentList.Add(selection.StorageProvider);
		}
		if (!string.IsNullOrWhiteSpace(selection.DatabasePath))
		{
			argumentList.Add("--database");
			argumentList.Add(resolveDatabasePath && !string.Equals(selection.DatabasePath, ":memory:", StringComparison.Ordinal)
				? Path.GetFullPath(selection.DatabasePath)
				: selection.DatabasePath);
		}
		if (!string.IsNullOrWhiteSpace(selection.ConnectionString))
		{
			argumentList.Add("--connection-string");
			argumentList.Add(selection.ConnectionString);
		}
		if (!string.IsNullOrWhiteSpace(selection.Schema))
		{
			argumentList.Add("--schema");
			argumentList.Add(selection.Schema);
		}
	}

	private static string? Normalize(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
