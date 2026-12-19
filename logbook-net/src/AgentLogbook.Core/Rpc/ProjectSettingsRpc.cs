using System.Text.Json.Serialization;
using AgentLogbook.Core.ProjectSettings;

namespace AgentLogbook.Core.Rpc;

/// <summary>The JSON-RPC method names for generic Project settings operations.</summary>
public static class ProjectSettingsRpc
{
	public const string GetMethod = "getProjectSettings";
	public const string UpsertMethod = "upsertProjectSettings";
	public const string SetAsanaMethod = "setProjectSettingsAsana";
	public const string ClearProviderMethod = "clearProjectSettingsProvider";
}

/// <summary>Wire request to replace the non-secret Project settings document for the current project.</summary>
public sealed record UpsertProjectSettingsRequest
{
	public ProjectSettingsDocument? Settings { get; init; }
}

/// <summary>Wire request to resolve and save non-secret Asana board and optional default column defaults for the current project.</summary>
public sealed record SetProjectSettingsAsanaRequest
{
	public string? Board { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? DefaultColumn { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? AutoPush { get; init; }
}

/// <summary>Wire request to remove one external-tracker provider section from Project settings.</summary>
public sealed record ClearProjectSettingsProviderRequest
{
	public string? Provider { get; init; }
}
