using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.ProjectSettings;

/// <summary>The wire contract of the Prospector settings of a project, and the rule that keeps their stored form.</summary>
public static class ProspectorSettingsRpc
{
	public const string GetMethod = "getProspectorSettings";
	public const string SetMethod = "setProspectorSettings";

	public const string StoredInvalidMessage = "Stored Prospector settings are invalid.";

	/// <summary>
	/// Keeps the five known settings in a fixed order and drops every other key, as the TypeScript store does. A setting that the caller
	/// leaves out stays out. A <c>commitBumpPatterns</c> value of null becomes an empty object, because TypeScript spreads null to nothing.
	/// </summary>
	/// <exception cref="EntityException">The value is not an object, or a list or object setting has another type.</exception>
	public static JsonObject Normalize(JsonNode? settings, string method)
	{
		if (settings is not JsonObject source)
		{
			throw new EntityException($"Invalid parameters for {method}.");
		}

		var result = new JsonObject();
		if (source.TryGetPropertyValue("trunkBranches", out var trunkBranches))
		{
			result["trunkBranches"] = trunkBranches is JsonArray ? trunkBranches.DeepClone() : throw new EntityException($"Invalid parameters for {method}.");
		}

		Copy(source, result, "tagPrefix");
		Copy(source, result, "enableCommitBumps");
		if (source.TryGetPropertyValue("commitBumpPatterns", out var patterns))
		{
			result["commitBumpPatterns"] = patterns switch
			{
				null => new JsonObject(),
				JsonObject => patterns.DeepClone(),
				_ => throw new EntityException($"Invalid parameters for {method}."),
			};
		}

		Copy(source, result, "maxCommitScan");
		return result;
	}

	/// <summary>The stored text as normalized settings.</summary>
	/// <exception cref="EntityException">The stored text is not valid settings.</exception>
	public static JsonObject ParseStored(string text)
	{
		try
		{
			return Normalize(JsonNode.Parse(text), GetMethod);
		}
		catch (Exception exception) when (exception is JsonException or EntityException)
		{
			throw new EntityException(StoredInvalidMessage);
		}
	}

	public static string Serialize(JsonObject settings) => settings.ToJsonString(RpcWire.JsonOptions);

	private static void Copy(JsonObject source, JsonObject target, string name)
	{
		if (source.TryGetPropertyValue(name, out var value))
		{
			target[name] = value?.DeepClone();
		}
	}
}
