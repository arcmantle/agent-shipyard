using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.ProjectSettings;

/// <summary>Non-secret Asana board and default column settings cached for one project.</summary>
public sealed record AsanaProjectSettings
{
	public string? WorkspaceGid { get; init; }

	public string? WorkspaceName { get; init; }

	public string BoardGid { get; init; } = "";

	public string? BoardName { get; init; }

	public string? DefaultColumnGid { get; init; }

	public string? DefaultColumnName { get; init; }

	public bool AutoPush { get; init; }
}

/// <summary>Typed external-tracker settings keyed by provider name.</summary>
public sealed record ProjectExternalTrackersSettings
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AsanaProjectSettings? Asana { get; init; }
}

/// <summary>Generic non-secret settings document stored for one project.</summary>
public sealed record ProjectSettingsDocument
{
	public static ProjectSettingsDocument Empty { get; } = new();

	public ProjectExternalTrackersSettings ExternalTrackers { get; init; } = new();
}

/// <summary>Stored Project settings with revision and update metadata for one project.</summary>
public sealed record ProjectSettingsRecord(
	string ProjectId,
	ProjectSettingsDocument Settings,
	int Revision,
	string? UpdatedAt);

/// <summary>A Project settings request that the rules or data do not allow. The message is safe to show to the caller.</summary>
public sealed class ProjectSettingsException(string message) : RpcDomainException(message);

/// <summary>Normalization, validation, and secret rejection rules for generic Project settings.</summary>
public static class ProjectSettingsContract
{
	public const string StoredInvalidMessage = "Stored Project settings are invalid.";

	private static readonly HashSet<string> ForbiddenSecretKeys = new(StringComparer.Ordinal)
	{
		"token",
		"accesstoken",
		"personalaccesstoken",
		"pat",
		"secret",
		"password",
		"apikey",
		"credential",
		"credentials",
		"authorization",
		"privatekey",
		"clientsecret",
		"refreshtoken",
		"bearertoken",
	};

	/// <summary>Validates and normalizes a Project settings document.</summary>
	/// <exception cref="ProjectSettingsException">The document or one of its provider sections is invalid.</exception>
	public static ProjectSettingsDocument Normalize(ProjectSettingsDocument? settings)
	{
		if (settings is null)
		{
			return ProjectSettingsDocument.Empty;
		}

		var trackers = settings.ExternalTrackers;
		var asana = trackers?.Asana is null ? null : NormalizeAsana(trackers.Asana);
		return new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = asana,
			},
		};
	}

	/// <summary>Normalizes a provider key for external-tracker settings.</summary>
	/// <exception cref="ProjectSettingsException">The provider key is missing or blank.</exception>
	public static string NormalizeProvider(string? provider)
	{
		if (string.IsNullOrWhiteSpace(provider))
		{
			throw new ProjectSettingsException("Provider is required.");
		}

		return provider.Trim().ToLowerInvariant();
	}

	/// <summary>Rejects any JSON payload that contains secret-bearing property names at any depth.</summary>
	/// <exception cref="ProjectSettingsException">A forbidden secret key is present.</exception>
	public static void RejectSecrets(JsonElement element)
	{
		switch (element.ValueKind)
		{
			case JsonValueKind.Object:
				foreach (var property in element.EnumerateObject())
				{
					var normalizedKey = property.Name
						.Replace("_", "", StringComparison.Ordinal)
						.Replace("-", "", StringComparison.Ordinal)
						.ToLowerInvariant();
					if (ForbiddenSecretKeys.Contains(normalizedKey))
					{
						throw new ProjectSettingsException($"Project settings must not contain secrets (rejected field '{property.Name}').");
					}

					RejectSecrets(property.Value);
				}

				break;
			case JsonValueKind.Array:
				foreach (var item in element.EnumerateArray())
				{
					RejectSecrets(item);
				}

				break;
		}
	}

	/// <summary>Parses and normalizes stored JSONB text into a typed Project settings document.</summary>
	/// <exception cref="ProjectSettingsException">The stored JSON is not a valid Project settings document.</exception>
	public static ProjectSettingsDocument ParseStored(string json)
	{
		try
		{
			using var document = JsonDocument.Parse(json);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				throw new ProjectSettingsException(StoredInvalidMessage);
			}

			RejectSecrets(document.RootElement);
			var parsed = JsonTypes.Deserialize<ProjectSettingsDocument>(document.RootElement, RpcWire.JsonOptions);
			return Normalize(parsed);
		}
		catch (Exception exception) when (exception is JsonException or ProjectSettingsException)
		{
			throw new ProjectSettingsException(StoredInvalidMessage);
		}
	}

	public static string Serialize(ProjectSettingsDocument settings) =>
		JsonTypes.Serialize(Normalize(settings), RpcWire.JsonOptions);

	private static AsanaProjectSettings NormalizeAsana(AsanaProjectSettings asana)
	{
		if (string.IsNullOrWhiteSpace(asana.BoardGid))
		{
			throw new ProjectSettingsException("Asana boardGid is required.");
		}

		return new AsanaProjectSettings
		{
			WorkspaceGid = NormalizeOptional(asana.WorkspaceGid),
			WorkspaceName = NormalizeOptional(asana.WorkspaceName),
			BoardGid = asana.BoardGid.Trim(),
			BoardName = NormalizeOptional(asana.BoardName),
			DefaultColumnGid = NormalizeOptional(asana.DefaultColumnGid),
			DefaultColumnName = NormalizeOptional(asana.DefaultColumnName),
			AutoPush = asana.AutoPush,
		};
	}

	private static string? NormalizeOptional(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
