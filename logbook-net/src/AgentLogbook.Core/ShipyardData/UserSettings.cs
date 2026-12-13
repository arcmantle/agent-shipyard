using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentLogbook.Core.ShipyardData;

/// <summary>The user settings file cannot be read or written, or a name or value is not valid. The message says why. A broken file is never replaced.</summary>
public sealed class UserSettingsException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The settings of one user, in <c>user-settings.json</c> in the Logbook folder of the Shipyard data folder. They follow the user across projects.
/// A missing file or a missing value gives the default. Skill improvement is on by default.
/// A write keeps every key of the file, also a key that this release does not know, so an older tool does not drop the setting of a newer one.
/// </summary>
public sealed class UserSettings(ShipyardLogbookFolder folder)
{
	/// <summary>After an agent performs a skill, the agent reviews the run and saves a small improvement of that skill. On by default.</summary>
	public const string SkillImprovementName = "skillImprovement";

	/// <summary>The names of the settings, in the order of the list.</summary>
	public static IReadOnlyList<string> Names { get; } = [SkillImprovementName];

	public bool SkillImprovement => ReadBool(Read(), SkillImprovementName) ?? true;

	/// <summary>The name of a setting as this release spells it. The match ignores case.</summary>
	/// <exception cref="UserSettingsException">There is no setting with this name.</exception>
	public static string CanonicalName(string name) =>
		Names.FirstOrDefault(known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase))
		?? throw new UserSettingsException($"There is no setting \"{name}\". The settings are: {string.Join(", ", Names)}.");

	/// <summary>The value of one setting as text: <c>on</c> or <c>off</c>.</summary>
	public string Get(string name) => CanonicalName(name) switch
	{
		SkillImprovementName => Format(SkillImprovement),
		var other => throw new UserSettingsException($"There is no setting \"{other}\"."),
	};

	/// <summary>Saves one setting. <paramref name="value"/> is <c>on</c>, <c>off</c>, <c>true</c> or <c>false</c>.</summary>
	/// <exception cref="UserSettingsException">The name or the value is not valid, or the file cannot be read or written.</exception>
	public void Set(string name, string value)
	{
		var canonical = CanonicalName(name);
		var enabled = value.ToLowerInvariant() switch
		{
			"on" or "true" => true,
			"off" or "false" => false,
			_ => throw new UserSettingsException($"The value \"{value}\" is not valid. Use on or off."),
		};

		var document = Read();
		document[canonical] = enabled;
		Write(document);
	}

	public static string Format(bool value) => value ? "on" : "off";

	private bool? ReadBool(JsonObject document, string name) => document[name] switch
	{
		null => null,
		JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
		_ => throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be read: \"{name}\" must be true or false."),
	};

	private JsonObject Read()
	{
		if (!File.Exists(folder.UserSettingsFile))
		{
			return [];
		}

		try
		{
			return JsonNode.Parse(File.ReadAllText(folder.UserSettingsFile)) as JsonObject
				?? throw new JsonException("The file must hold one JSON object.");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be read: {exception.Message}", exception);
		}
	}

	private void Write(JsonObject document)
	{
		var temporary = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.UserSettingsFileName}.{Guid.NewGuid():N}.tmp");
		try
		{
			folder.EnsureExists();
			File.WriteAllText(temporary, document.ToJsonString(Indented));
			File.Move(temporary, folder.UserSettingsFile, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be written: {exception.Message}", exception);
		}
		finally
		{
			File.Delete(temporary);
		}
	}

	private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
