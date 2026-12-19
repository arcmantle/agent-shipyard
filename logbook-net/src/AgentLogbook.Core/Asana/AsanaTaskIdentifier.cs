using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Asana;

/// <summary>Parses and validates Asana task identifiers from either raw numeric GIDs or Asana task URLs.</summary>
public static class AsanaTaskIdentifier
{
	public const string ProviderName = "asana";

	private const string AsanaHost = "app.asana.com";

	/// <summary>
	/// Extracts the canonical numeric Asana task GID from a raw GID or an Asana task URL.
	/// Throws <see cref="ExternalTrackerLinkException"/> when the input is empty or not a recognized Asana task identifier.
	/// </summary>
	public static string ParseTaskGid(string? input)
	{
		if (TryParseTaskGid(input, out var gid, out var error))
		{
			return gid;
		}

		throw new ExternalTrackerLinkException(error ?? "Invalid Asana task URL or GID.");
	}

	/// <summary>
	/// Attempts to extract the canonical numeric Asana task GID from a raw GID or an Asana task URL.
	/// </summary>
	public static bool TryParseTaskGid(string? input, out string taskGid, out string? error)
	{
		taskGid = string.Empty;
		error = null;

		if (string.IsNullOrWhiteSpace(input))
		{
			error = "Asana task URL or GID is required.";
			return false;
		}

		var trimmed = input.Trim();
		if (trimmed.Any(char.IsControl))
		{
			error = "Asana task URL or GID contains invalid control characters.";
			return false;
		}

		if (IsDigitsOnly(trimmed))
		{
			taskGid = trimmed;
			return true;
		}

		if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
			|| (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
		{
			error = $"Invalid Asana task URL or GID '{trimmed}'. Supply a numeric Asana task GID or an https://app.asana.com/... task URL.";
			return false;
		}

		if (!string.Equals(uri.Host, AsanaHost, StringComparison.OrdinalIgnoreCase))
		{
			error = $"Expected an Asana URL on host '{AsanaHost}', but got '{uri.Host}'.";
			return false;
		}

		var segments = uri.AbsolutePath
			.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		if (TryExtractFromSegments(segments, out var extracted))
		{
			taskGid = extracted;
			return true;
		}

		error = $"Could not extract an Asana task GID from URL '{trimmed}'.";
		return false;
	}

	private static bool TryExtractFromSegments(string[] segments, out string taskGid)
	{
		taskGid = string.Empty;
		if (segments.Length == 0)
		{
			return false;
		}

		// Modern Asana v1 URLs:
		// /1/<workspace_gid>/task/<task_gid>[/...]
		// /1/<workspace_gid>/project/<project_gid>/task/<task_gid>[/...]
		for (var i = 0; i < segments.Length - 1; i++)
		{
			if (string.Equals(segments[i], "task", StringComparison.OrdinalIgnoreCase) && IsDigitsOnly(segments[i + 1]))
			{
				taskGid = segments[i + 1];
				return true;
			}
		}

		// Classic Asana v0 URLs:
		// /0/<project_or_0>/<task_gid>[/f]
		// /0/(inbox|home|search)/<container_gid>/<task_gid>[/f]
		if (string.Equals(segments[0], "0", StringComparison.Ordinal))
		{
			if (segments.Length >= 3 && IsDigitsOnly(segments[1]) && IsDigitsOnly(segments[2]))
			{
				taskGid = segments[2];
				return true;
			}

			if (segments.Length >= 4
				&& (string.Equals(segments[1], "inbox", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(segments[1], "home", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(segments[1], "search", StringComparison.OrdinalIgnoreCase))
				&& IsDigitsOnly(segments[2])
				&& IsDigitsOnly(segments[3]))
			{
				taskGid = segments[3];
				return true;
			}
		}

		return false;
	}

	private static bool IsDigitsOnly(string value)
	{
		if (value.Length == 0)
		{
			return false;
		}

		foreach (var ch in value)
		{
			if (ch is < '0' or > '9')
			{
				return false;
			}
		}

		return true;
	}
}
