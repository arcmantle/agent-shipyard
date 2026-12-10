using System.Text.Json;

namespace AgentLogbook.Instructions;

/// <summary>
/// Compares the version of an installed Local plugin folder with the tool version. The check only reads. It never rewrites the folder:
/// the person runs <c>agent-logbook plugin install</c> again to update it.
/// </summary>
public static class PluginVersionCheck
{
	/// <summary>
	/// Returns a warning when the plugin folder holds a plugin of another version than <paramref name="toolVersion"/>, else null.
	/// A folder that does not exist, or that holds no readable plugin manifest, gives no warning: the plugin may come from another place.
	/// </summary>
	public static string? Warning(string pluginFolder, string toolVersion)
	{
		ArgumentException.ThrowIfNullOrEmpty(pluginFolder);
		ArgumentException.ThrowIfNullOrEmpty(toolVersion);

		var installed = InstalledVersion(pluginFolder);
		return installed is null || installed == toolVersion
			? null
			: $"The Agent Logbook plugin in '{pluginFolder}' has version {installed}, but the tool has version {toolVersion}. Run 'agent-logbook plugin install' to update the plugin.";
	}

	private static string? InstalledVersion(string pluginFolder)
	{
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(pluginFolder, "plugin.json")));
			var root = document.RootElement;
			return root.ValueKind == JsonValueKind.Object
				&& root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == PluginPackage.PluginName
				&& root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
					? version.GetString()
					: null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			return null;
		}
	}
}
