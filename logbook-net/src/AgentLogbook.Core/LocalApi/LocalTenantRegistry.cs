using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.LocalApi;

/// <summary>One registered local tenant and the PostgreSQL database that holds its data.</summary>
public sealed record LocalTenantEntry(string Name, string Database);

/// <summary>The runtime state of a registered local tenant in the Local API host.</summary>
public enum LocalTenantState
{
	Unopened,
	Open,
	Failed,
}

/// <summary>The name, database, current runtime state, and optional failure reason of a registered local tenant.</summary>
public sealed record LocalTenantStatus(
	string Name,
	string Database,
	LocalTenantState State,
	string? Reason = null);

/// <summary>The request named a local tenant that is not in the tenant registry.</summary>
public sealed class UnknownLocalTenantException(string tenantName)
	: RpcDomainException(string.IsNullOrWhiteSpace(tenantName)
		? "Tenant header must name a registered tenant."
		: $"Tenant '{tenantName}' is not registered.")
{
	public string TenantName { get; } = tenantName;
}

/// <summary>The request named a registered local tenant whose database failed to open.</summary>
public sealed class LocalTenantUnavailableException(string tenantName, string reason)
	: RpcDomainException($"Tenant '{tenantName}' is unavailable: {reason}")
{
	public string TenantName { get; } = tenantName;

	public string Reason { get; } = reason;
}

/// <summary>
/// The local tenant registry read from <c>local-api.settings.json</c>. The tenant <c>default</c> is always present
/// and maps to the database of the selected local PostgreSQL connection.
/// </summary>
public sealed class LocalTenantRegistry
{
	public const string DefaultTenantName = "default";

	public const string DatabasePrefix = "agent_logbook_";

	public const string SettingName = "tenants";

	public const int MaxNameLength = 32;

	private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

	private readonly Dictionary<string, LocalTenantEntry> byName;

	private LocalTenantRegistry(IReadOnlyList<LocalTenantEntry> tenants, Dictionary<string, LocalTenantEntry> byName)
	{
		Tenants = tenants;
		this.byName = byName;
	}

	public IReadOnlyList<LocalTenantEntry> Tenants { get; }

	public LocalTenantEntry Default => Tenants[0];

	public bool Contains(string name) => byName.ContainsKey(name);

	public bool TryGet(string name, [NotNullWhen(true)] out LocalTenantEntry? entry) => byName.TryGetValue(name, out entry);

	/// <summary>Returns the PostgreSQL database name for a valid non-default local tenant.</summary>
	public static string DatabaseNameFor(string name)
	{
		if (!TryValidateTenantName(name, out var error))
		{
			throw new ArgumentException(error, nameof(name));
		}

		return DatabasePrefix + name;
	}

	/// <summary>True when <paramref name="name"/> is a valid non-reserved local tenant name.</summary>
	public static bool IsValidTenantName(string? name) => TryValidateTenantName(name, out _);

	/// <summary>Validates <paramref name="name"/> as a non-reserved local tenant name and explains why an invalid name is refused.</summary>
	public static bool TryValidateTenantName(string? name, [NotNullWhen(false)] out string? error)
	{
		if (string.IsNullOrEmpty(name))
		{
			error = "Tenant name must not be empty.";
			return false;
		}

		if (name == DefaultTenantName)
		{
			error = $"The tenant name '{DefaultTenantName}' is reserved.";
			return false;
		}

		if (name.Length > MaxNameLength)
		{
			error = $"Tenant name '{name}' is too long. Use at most {MaxNameLength} characters.";
			return false;
		}

		foreach (var character in name)
		{
			var valid = (character is >= 'a' and <= 'z') || (character is >= '0' and <= '9') || character == '-';
			if (!valid)
			{
				error = $"Tenant name '{name}' is not valid. Use lowercase letters, digits, and hyphens, at most {MaxNameLength} characters.";
				return false;
			}
		}

		error = null;
		return true;
	}

	/// <summary>
	/// Adds <paramref name="entry"/> to <c>tenants</c> in <c>local-api.settings.json</c>, preserving all other settings.
	/// </summary>
	/// <exception cref="LocalPostgresSettingsException">The entry is invalid, duplicates an existing tenant, or the settings file cannot be read or written.</exception>
	public static void Add(ShipyardLogbookFolder folder, LocalTenantEntry entry)
	{
		ArgumentNullException.ThrowIfNull(folder);
		ArgumentNullException.ThrowIfNull(entry);

		if (!TryValidateTenantName(entry.Name, out var nameError))
		{
			throw new LocalPostgresSettingsException(nameError);
		}

		if (string.IsNullOrWhiteSpace(entry.Database))
		{
			throw new LocalPostgresSettingsException($"The database for tenant '{entry.Name}' must not be empty.");
		}

		var file = folder.SettingsFile;
		var root = ReadSettingsRoot(file);

		JsonArray tenantsArray;
		if (root[SettingName] is null)
		{
			tenantsArray = [];
			root[SettingName] = tenantsArray;
		}
		else if (root[SettingName] is JsonArray existingArray)
		{
			foreach (var item in existingArray)
			{
				if (item is JsonObject obj && obj["name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var existingName)
					&& string.Equals(existingName, entry.Name, StringComparison.Ordinal))
				{
					throw new LocalPostgresSettingsException($"Tenant '{entry.Name}' is already registered in '{file}'.");
				}
			}

			tenantsArray = existingArray;
		}
		else
		{
			throw new LocalPostgresSettingsException($"The setting '{SettingName}' in '{file}' must be a JSON array.");
		}

		tenantsArray.Add((JsonNode)new JsonObject
		{
			["name"] = entry.Name,
			["database"] = entry.Database,
		});

		WriteSettingsRoot(folder, root);
	}

	/// <summary>
	/// Removes the registered tenant named <paramref name="name"/> from <c>tenants</c> in <c>local-api.settings.json</c>,
	/// preserving all other settings and tenants.
	/// </summary>
	/// <exception cref="LocalPostgresSettingsException">The tenant is <c>default</c>, is not registered, or the settings file cannot be read or written.</exception>
	public static LocalTenantEntry Remove(ShipyardLogbookFolder folder, string name)
	{
		ArgumentNullException.ThrowIfNull(folder);

		if (name == DefaultTenantName)
		{
			throw new LocalPostgresSettingsException($"The '{DefaultTenantName}' tenant cannot be removed.");
		}

		if (string.IsNullOrWhiteSpace(name))
		{
			throw new LocalPostgresSettingsException("Tenant name must not be empty.");
		}

		var file = folder.SettingsFile;
		var root = ReadSettingsRoot(file);
		if (root[SettingName] is null)
		{
			throw new LocalPostgresSettingsException($"Tenant '{name}' is not registered in '{file}'.");
		}

		if (root[SettingName] is not JsonArray tenantsArray)
		{
			throw new LocalPostgresSettingsException($"The setting '{SettingName}' in '{file}' must be a JSON array.");
		}

		var index = -1;
		string? database = null;
		for (var i = 0; i < tenantsArray.Count; i++)
		{
			if (tenantsArray[i] is JsonObject obj
				&& obj["name"] is JsonValue nameValue
				&& nameValue.TryGetValue<string>(out var existingName)
				&& string.Equals(existingName, name, StringComparison.Ordinal))
			{
				index = i;
				database = obj["database"] is JsonValue dbValue && dbValue.TryGetValue<string>(out var db) ? db : string.Empty;
				break;
			}
		}

		if (index < 0)
		{
			throw new LocalPostgresSettingsException($"Tenant '{name}' is not registered in '{file}'.");
		}

		tenantsArray.RemoveAt(index);
		WriteSettingsRoot(folder, root);
		return new LocalTenantEntry(name, database ?? string.Empty);
	}

	private static JsonObject ReadSettingsRoot(string file)
	{
		if (Directory.Exists(file))
		{
			throw new LocalPostgresSettingsException($"Cannot read the Local API settings file '{file}': The path is a folder.");
		}

		if (!File.Exists(file))
		{
			return [];
		}

		try
		{
			var text = File.ReadAllText(file);
			return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject
				?? throw new LocalPostgresSettingsException($"The Local API settings file '{file}' must contain one JSON object.");
		}
		catch (LocalPostgresSettingsException)
		{
			throw;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or JsonException)
		{
			throw new LocalPostgresSettingsException(
				$"Cannot read the Local API settings file '{file}': {exception.Message}",
				exception);
		}
	}

	private static void WriteSettingsRoot(ShipyardLogbookFolder folder, JsonObject root)
	{
		var file = folder.SettingsFile;
		var temporary = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.SettingsFileName}.{Guid.NewGuid():N}.tmp");
		try
		{
			folder.EnsureExists();
			File.WriteAllText(temporary, root.ToJsonString(Indented));
			File.Move(temporary, file, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
		{
			throw new LocalPostgresSettingsException(
				$"Cannot write the Local API settings file '{file}': {exception.Message}",
				exception);
		}
		finally
		{
			if (File.Exists(temporary))
			{
				File.Delete(temporary);
			}
		}
	}

	/// <summary>Builds a registry with <c>default</c> mapped to <paramref name="defaultDatabase"/> and the supplied extra tenants.</summary>
	public static LocalTenantRegistry FromEntries(string defaultDatabase, IEnumerable<LocalTenantEntry> extraTenants)
	{
		if (string.IsNullOrWhiteSpace(defaultDatabase))
		{
			throw new ArgumentException("The default database name must not be empty.", nameof(defaultDatabase));
		}

		ArgumentNullException.ThrowIfNull(extraTenants);

		var defaultEntry = new LocalTenantEntry(DefaultTenantName, defaultDatabase);
		var list = new List<LocalTenantEntry> { defaultEntry };
		var map = new Dictionary<string, LocalTenantEntry>(StringComparer.Ordinal)
		{
			[DefaultTenantName] = defaultEntry,
		};

		foreach (var entry in extraTenants)
		{
			ArgumentNullException.ThrowIfNull(entry);
			if (!IsValidTenantName(entry.Name))
			{
				throw new ArgumentException($"The tenant name '{entry.Name}' is not valid.", nameof(extraTenants));
			}

			if (string.IsNullOrWhiteSpace(entry.Database))
			{
				throw new ArgumentException($"The database for tenant '{entry.Name}' must not be empty.", nameof(extraTenants));
			}

			if (!map.TryAdd(entry.Name, entry))
			{
				throw new ArgumentException($"Duplicate tenant name '{entry.Name}'.", nameof(extraTenants));
			}

			list.Add(entry);
		}

		return new LocalTenantRegistry(list, map);
	}

	/// <summary>
	/// Reads the tenant registry from <c>local-api.settings.json</c> in <paramref name="folder"/>, with <c>default</c>
	/// mapped to <paramref name="defaultDatabase"/>.
	/// </summary>
	/// <exception cref="LocalPostgresSettingsException">The settings file or its <c>tenants</c> list is not valid.</exception>
	public static LocalTenantRegistry Read(ShipyardLogbookFolder folder, string defaultDatabase)
	{
		ArgumentNullException.ThrowIfNull(folder);
		if (string.IsNullOrWhiteSpace(defaultDatabase))
		{
			throw new ArgumentException("The default database name must not be empty.", nameof(defaultDatabase));
		}

		var file = folder.SettingsFile;
		string text;
		try
		{
			if (Directory.Exists(file))
			{
				throw new IOException("The path is a folder.");
			}

			if (!File.Exists(file))
			{
				return FromEntries(defaultDatabase, []);
			}

			text = File.ReadAllText(file);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
		{
			throw new LocalPostgresSettingsException(
				$"Cannot read the Local API settings file '{file}': {exception.Message}",
				exception);
		}

		try
		{
			using var document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				throw new LocalPostgresSettingsException($"The Local API settings file '{file}' must contain one JSON object.");
			}

			if (!document.RootElement.TryGetProperty(SettingName, out var tenantsElement))
			{
				return FromEntries(defaultDatabase, []);
			}

			if (tenantsElement.ValueKind != JsonValueKind.Array)
			{
				throw new LocalPostgresSettingsException($"The setting '{SettingName}' in '{file}' must be a JSON array.");
			}

			var entries = new List<LocalTenantEntry>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var item in tenantsElement.EnumerateArray())
			{
				if (item.ValueKind != JsonValueKind.Object)
				{
					throw new LocalPostgresSettingsException($"Each entry in '{SettingName}' in '{file}' must be a JSON object.");
				}

				if (!item.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
				{
					throw new LocalPostgresSettingsException($"Each entry in '{SettingName}' in '{file}' must have a string 'name'.");
				}

				if (!item.TryGetProperty("database", out var databaseElement) || databaseElement.ValueKind != JsonValueKind.String)
				{
					throw new LocalPostgresSettingsException($"Each entry in '{SettingName}' in '{file}' must have a string 'database'.");
				}

				var name = nameElement.GetString()!;
				var database = databaseElement.GetString()!;
				if (name == DefaultTenantName)
				{
					throw new LocalPostgresSettingsException($"The tenant name '{DefaultTenantName}' in '{file}' is reserved.");
				}

				if (!IsValidTenantName(name))
				{
					throw new LocalPostgresSettingsException(
						$"The tenant name '{name}' in '{file}' is not valid. Use lowercase letters, digits and hyphens, at most {MaxNameLength} characters.");
				}

				if (string.IsNullOrWhiteSpace(database))
				{
					throw new LocalPostgresSettingsException($"The database for tenant '{name}' in '{file}' must be a non-empty string.");
				}

				if (!seen.Add(name))
				{
					throw new LocalPostgresSettingsException($"Duplicate tenant name '{name}' in '{file}'.");
				}

				entries.Add(new LocalTenantEntry(name, database));
			}

			return FromEntries(defaultDatabase, entries);
		}
		catch (JsonException exception)
		{
			throw new LocalPostgresSettingsException(
				$"The Local API settings file '{file}' is not valid JSON: {exception.Message}",
				exception);
		}
	}
}
