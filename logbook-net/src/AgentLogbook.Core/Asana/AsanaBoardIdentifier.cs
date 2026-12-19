using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Asana;

/// <summary>Parses and validates Asana board (project) identifiers from raw numeric GIDs or Asana project/board URLs.</summary>
public static class AsanaBoardIdentifier
{
	private const string AsanaHost = "app.asana.com";

	private static readonly HashSet<string> ClassicProjectViews = new(StringComparer.OrdinalIgnoreCase)
	{
		"board",
		"list",
		"overview",
		"timeline",
		"calendar",
		"dashboard",
		"messages",
		"files",
		"workflow",
		"gantt",
		"forms",
	};

	/// <summary>
	/// Extracts the canonical numeric Asana board (project) GID from a raw GID or an Asana board/project URL.
	/// Throws <see cref="ExternalTrackerLinkException"/> when the input is empty or not a recognized Asana board identifier.
	/// </summary>
	public static string ParseBoardGid(string? input)
	{
		if (TryParseBoardGid(input, out var gid, out var error))
		{
			return gid;
		}

		throw new ExternalTrackerLinkException(error ?? "Invalid Asana board URL or GID.");
	}

	/// <summary>
	/// Attempts to extract the canonical numeric Asana board (project) GID from a raw GID or an Asana board/project URL.
	/// </summary>
	public static bool TryParseBoardGid(string? input, out string boardGid, out string? error)
	{
		boardGid = string.Empty;
		error = null;

		if (string.IsNullOrWhiteSpace(input))
		{
			error = "Asana board URL or GID is required.";
			return false;
		}

		var trimmed = input.Trim();
		if (trimmed.Any(char.IsControl))
		{
			error = "Asana board URL or GID contains invalid control characters.";
			return false;
		}

		if (IsValidNumericGid(trimmed))
		{
			boardGid = trimmed;
			return true;
		}

		if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
			|| (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
		{
			error = $"Invalid Asana board URL or GID '{trimmed}'. Supply a numeric Asana board GID or an https://app.asana.com/... project URL.";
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
			boardGid = extracted;
			return true;
		}

		error = $"Could not extract an Asana board GID from URL '{trimmed}'.";
		return false;
	}

	/// <summary>
	/// Validates a raw numeric Asana GID (such as a workspace or section GID).
	/// </summary>
	internal static string ParseNumericGid(string? input, string kindLabel)
	{
		if (string.IsNullOrWhiteSpace(input))
		{
			throw new ExternalTrackerLinkException($"Asana {kindLabel} GID is required.");
		}

		var trimmed = input.Trim();
		if (trimmed.Any(char.IsControl) || !IsValidNumericGid(trimmed))
		{
			throw new ExternalTrackerLinkException($"Invalid Asana {kindLabel} GID '{trimmed}'. Supply a numeric Asana GID.");
		}

		return trimmed;
	}

	private static bool TryExtractFromSegments(string[] segments, out string boardGid)
	{
		boardGid = string.Empty;
		if (segments.Length == 0)
		{
			return false;
		}

		// Modern Asana v1 URLs:
		// /1/<workspace_gid>/project/<project_gid>[/<view>[/<view_gid>]]
		for (var i = 0; i < segments.Length - 1; i++)
		{
			if (!string.Equals(segments[i], "project", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			if (!IsValidNumericGid(segments[i + 1]))
			{
				return false;
			}

			// Reject task URLs nested under a project (for example /project/<project_gid>/task/<task_gid>).
			for (var j = i + 2; j < segments.Length; j++)
			{
				if (string.Equals(segments[j], "task", StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
			}

			boardGid = segments[i + 1];
			return true;
		}

		// Classic Asana v0 URLs:
		// /0/<project_gid>
		// /0/<project_gid>/<view> (board, list, overview, timeline, ...)
		if (string.Equals(segments[0], "0", StringComparison.Ordinal)
			&& segments.Length >= 2
			&& IsValidNumericGid(segments[1]))
		{
			if (segments.Length == 2 || ClassicProjectViews.Contains(segments[2]))
			{
				boardGid = segments[1];
				return true;
			}
		}

		return false;
	}

	private static bool IsValidNumericGid(string value)
	{
		if (value.Length == 0 || string.Equals(value, "0", StringComparison.Ordinal))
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
