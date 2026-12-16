using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentLogbook.Cli.Hook;

/// <summary>
/// Scans a conversation JSONL transcript for orchestration runs that were started in that conversation
/// without a matching close call (<c>orchestration_run</c> <c>finish</c> or <c>alog orchestration stop</c>).
/// Only real <c>tool_use</c> calls and their correlated <c>tool_result</c> entries count; quoted text in
/// user messages or unrelated tool results never matches.
/// </summary>
internal static partial class OrchestrationTranscript
{
	private sealed record TrackedRun(string Reference, string? Id);

	public static IReadOnlyList<string> FindUnclosedRuns(string transcriptPath)
	{
		var pendingStarts = new HashSet<string>(StringComparer.Ordinal);
		var pendingCloses = new Dictionary<string, List<TrackedRun>>(StringComparer.Ordinal);
		var openRuns = new List<TrackedRun>();

		using var stream = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);

		while (reader.ReadLine() is { } line)
		{
			if (line.Length == 0 || line[0] != '{')
			{
				continue;
			}

			try
			{
				using var entry = JsonDocument.Parse(line);
				Visit(entry.RootElement, pendingStarts, pendingCloses, openRuns);
			}
			catch (JsonException)
			{
				// Ignore partial or non-JSON lines.
			}
		}

		return [.. openRuns.Select(run => run.Reference)];
	}

	private static void Visit(JsonElement element, HashSet<string> pendingStarts, Dictionary<string, List<TrackedRun>> pendingCloses, List<TrackedRun> openRuns)
	{
		switch (element.ValueKind)
		{
			case JsonValueKind.Array:
				foreach (var item in element.EnumerateArray())
				{
					Visit(item, pendingStarts, pendingCloses, openRuns);
				}

				break;

			case JsonValueKind.Object:
				if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
				{
					var typeName = type.GetString();
					if (typeName == "tool_use" && element.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object)
					{
						HandleToolUse(element, input, pendingStarts, pendingCloses, openRuns);
						return;
					}

					if (typeName == "tool_result")
					{
						HandleToolResult(element, pendingStarts, pendingCloses, openRuns);
						return;
					}
				}

				foreach (var property in element.EnumerateObject())
				{
					Visit(property.Value, pendingStarts, pendingCloses, openRuns);
				}

				break;
		}
	}

	private static void HandleToolUse(JsonElement element, JsonElement input, HashSet<string> pendingStarts, Dictionary<string, List<TrackedRun>> pendingCloses, List<TrackedRun> openRuns)
	{
		var callId = StringProperty(element, "id");
		var name = StringProperty(element, "name") ?? string.Empty;

		if (name.EndsWith("orchestration_run", StringComparison.Ordinal))
		{
			HandleOrchestrationRunInput(input, callId, pendingStarts, pendingCloses, openRuns);
		}
		else if (input.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
		{
			foreach (var action in ShellCommands.OrchestrationActions(command.GetString() ?? string.Empty))
			{
				ApplyAction(action.Action, action.RunId, callId, pendingStarts, pendingCloses, openRuns);
			}
		}
	}

	private static void HandleOrchestrationRunInput(JsonElement input, string? callId, HashSet<string> pendingStarts, Dictionary<string, List<TrackedRun>> pendingCloses, List<TrackedRun> openRuns)
	{
		var payload = input.TryGetProperty("request", out var request) && request.ValueKind == JsonValueKind.Object
			? request
			: input;

		ApplyAction(StringProperty(payload, "action"), StringProperty(payload, "runId"), callId, pendingStarts, pendingCloses, openRuns);
	}

	private static void ApplyAction(string? action, string? runId, string? callId, HashSet<string> pendingStarts, Dictionary<string, List<TrackedRun>> pendingCloses, List<TrackedRun> openRuns)
	{
		if (action == "start")
		{
			if (!string.IsNullOrEmpty(callId))
			{
				pendingStarts.Add(callId);
			}
		}
		else if (action is "finish" or "stop" && !string.IsNullOrWhiteSpace(runId))
		{
			var removed = RemoveMatchingRuns(openRuns, runId);
			if (!string.IsNullOrEmpty(callId) && removed.Count > 0)
			{
				if (!pendingCloses.TryGetValue(callId, out var list))
				{
					list = [];
					pendingCloses[callId] = list;
				}

				list.AddRange(removed);
			}
		}
	}

	private static void HandleToolResult(JsonElement element, HashSet<string> pendingStarts, Dictionary<string, List<TrackedRun>> pendingCloses, List<TrackedRun> openRuns)
	{
		var toolUseId = StringProperty(element, "tool_use_id") ?? StringProperty(element, "toolUseId");
		if (string.IsNullOrEmpty(toolUseId))
		{
			return;
		}

		var failed = IsErrorResult(element);
		if (pendingCloses.Remove(toolUseId, out var closedRuns))
		{
			if (failed)
			{
				foreach (var run in closedRuns)
				{
					AddOrReplace(openRuns, run);
				}
			}

			return;
		}

		if (!pendingStarts.Remove(toolUseId) || failed || !element.TryGetProperty("content", out var content))
		{
			return;
		}

		if (ExtractRun(content) is { } started)
		{
			AddOrReplace(openRuns, started);
		}
	}

	private static bool IsErrorResult(JsonElement element) =>
		(element.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True) ||
		(element.TryGetProperty("isError", out var isErrorCamel) && isErrorCamel.ValueKind == JsonValueKind.True);

	private static void AddOrReplace(List<TrackedRun> openRuns, TrackedRun run)
	{
		RemoveMatchingRuns(openRuns, run.Reference);
		if (run.Id is not null)
		{
			RemoveMatchingRuns(openRuns, run.Id);
		}

		openRuns.Add(run);
	}

	private static List<TrackedRun> RemoveMatchingRuns(List<TrackedRun> openRuns, string runId)
	{
		var removed = new List<TrackedRun>();
		for (var i = openRuns.Count - 1; i >= 0; i--)
		{
			var run = openRuns[i];
			if (string.Equals(run.Reference, runId, StringComparison.OrdinalIgnoreCase) ||
				(run.Id is not null && string.Equals(run.Id, runId, StringComparison.OrdinalIgnoreCase)))
			{
				removed.Add(run);
				openRuns.RemoveAt(i);
			}
		}

		removed.Reverse();
		return removed;
	}

	private static TrackedRun? ExtractRun(JsonElement content)
	{
		switch (content.ValueKind)
		{
			case JsonValueKind.String:
				return ExtractRunFromText(content.GetString());

			case JsonValueKind.Object:
				return ExtractRunFromObject(content);

			case JsonValueKind.Array:
				foreach (var item in content.EnumerateArray())
				{
					if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
					{
						if (ExtractRunFromText(text.GetString()) is { } found)
						{
							return found;
						}
					}
					else if (ExtractRun(item) is { } nested)
					{
						return nested;
					}
				}

				return null;

			default:
				return null;
		}
	}

	private static TrackedRun? ExtractRunFromText(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		try
		{
			using var document = JsonDocument.Parse(text);
			if (ExtractRunFromObject(document.RootElement) is { } parsed)
			{
				return parsed;
			}
		}
		catch (JsonException)
		{
			// Fall back to canonical ORUN_ reference extraction when CLI output wraps JSON or prints text.
		}

		var match = RunReferencePattern().Match(text);
		return match.Success ? new TrackedRun(match.Value, null) : null;
	}

	private static TrackedRun? ExtractRunFromObject(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object)
		{
			return null;
		}

		var target = element.TryGetProperty("run", out var run) && run.ValueKind == JsonValueKind.Object
			? run
			: element;

		var reference = StringProperty(target, "reference");
		var id = StringProperty(target, "id");
		if (!string.IsNullOrWhiteSpace(reference) && reference.StartsWith("ORUN_", StringComparison.Ordinal))
		{
			return new TrackedRun(reference, id);
		}

		if (element.TryGetProperty("run", out _) && !string.IsNullOrWhiteSpace(id))
		{
			return new TrackedRun(id, id);
		}

		return null;
	}

	private static string? StringProperty(JsonElement element, string name) =>
		element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	[GeneratedRegex(@"\bORUN_[A-Z0-9]+\b", RegexOptions.CultureInvariant)]
	private static partial Regex RunReferencePattern();
}
