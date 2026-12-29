using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.Output;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Mcp.CodeMode;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>Code Mode MCP tools: structured API discovery (<c>search_api</c>) and sandboxed script execution (<c>run_code_read</c>, <c>run_code_write</c>).</summary>
internal sealed partial class AgentLogbookTools
{
	public static Task<CallToolResult> SearchApiAsync(
		[Description("Optional keyword filter matched against operation names, descriptions, and TypeScript signatures.")]
		string? query = null,
		[AllowedValues("entities", "plans", "context", "relations", "instructions", "orchestration", null)]
		[Description("Optional namespace filter: entities, plans, context, relations, instructions, or orchestration.")]
		string? @namespace = null,
		[AllowedValues("read", "write", "all", null)]
		[Description("Optional access-mode filter: read, write, or all. Default: all when another filter is set.")]
		string? mode = null)
	{
		try
		{
			var result = CodeModeApiCatalog.Search(query, @namespace, mode);
			return Task.FromResult(ToResult(result));
		}
		catch (ArgumentException exception)
		{
			return Task.FromResult(Failure(exception.Message, "API search failed.", "API search failed."));
		}
	}

	public Task<CallToolResult> RunCodeReadAsync(
		McpServer server,
		[NonEmpty]
		[Description("Required target project map alias or folder path (resolved against the Agent Logbook project map).")]
		string project,
		[NonEmpty]
		[Description("Async JavaScript body to execute inside the read-only Code Mode sandbox. Use await and Promise.all with read-only logbook.* APIs and return the final value.")]
		string code,
		CancellationToken cancellationToken,
		[Range(1, 120_000)]
		[Description("Optional execution timeout in milliseconds (1 to 120000). Default: 30000.")]
		int? timeoutMs = null) =>
		ExecuteCodeModeAsync(server, "run_code_read", project, code, timeoutMs, allowWrites: false, cancellationToken);

	public Task<CallToolResult> RunCodeWriteAsync(
		McpServer server,
		[NonEmpty]
		[Description("Required target project map alias or folder path (resolved against the Agent Logbook project map).")]
		string project,
		[NonEmpty]
		[Description("Async JavaScript body to execute inside the read-and-write Code Mode sandbox. Use await and Promise.all with read and write logbook.* APIs and return the final value.")]
		string code,
		CancellationToken cancellationToken,
		[Range(1, 120_000)]
		[Description("Optional execution timeout in milliseconds (1 to 120000). Default: 30000.")]
		int? timeoutMs = null) =>
		ExecuteCodeModeAsync(server, "run_code_write", project, code, timeoutMs, allowWrites: true, cancellationToken);

	private async Task<CallToolResult> ExecuteCodeModeAsync(
		McpServer server,
		string toolName,
		string project,
		string code,
		int? timeoutMs,
		bool allowWrites,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(project))
		{
			return FormatCodeModeResult(
				new CodeModeExecutionResult(
					Ok: false,
					Value: null,
					Error: new CodeModeError("invalid_input", $"Invalid {toolName} input: project must not be empty."),
					Calls: [],
					Console: [],
					Runtime: null),
				toolName,
				resultRoot);
		}

		if (string.IsNullOrWhiteSpace(code))
		{
			return FormatCodeModeResult(
				new CodeModeExecutionResult(
					Ok: false,
					Value: null,
					Error: new CodeModeError("invalid_input", $"Invalid {toolName} input: code must not be empty."),
					Calls: [],
					Console: [],
					Runtime: null),
				toolName,
				resultRoot);
		}

		TimeSpan? timeout = null;
		if (timeoutMs is { } requestedMs)
		{
			try
			{
				timeout = CodeModeSandboxRunner.ValidateAndResolveTimeout(TimeSpan.FromMilliseconds(requestedMs));
			}
			catch (ArgumentOutOfRangeException exception)
			{
				return FormatCodeModeResult(
					new CodeModeExecutionResult(
						Ok: false,
						Value: null,
						Error: new CodeModeError("invalid_input", exception.Message),
						Calls: [],
						Console: [],
						Runtime: null),
					toolName,
					resultRoot);
			}
		}

		Scope resolvedScope;
		try
		{
			resolvedScope = await ResolveCodeModeScopeAsync(server, project, cancellationToken);
		}
		catch (Exception exception) when (exception is ProjectNotRegisteredException or ProjectMapException)
		{
			return FormatCodeModeResult(
				new CodeModeExecutionResult(
					Ok: false,
					Value: null,
					Error: new CodeModeError("invalid_project", exception.Message),
					Calls: [],
					Console: [],
					Runtime: null),
				toolName,
				resultRoot);
		}

		var outputRoot = resolvedScope.WorkspaceRoot;
		using var context = new CodeModeRunContext(resolvedScope, options);
		var execution = await CodeModeSandboxRunner.ExecuteAsync(
			code,
			(operation, arguments, ct) => DispatchCodeModeOperationAsync(context, operation, arguments, allowWrites, ct),
			new CodeModeExecutionOptions(
				Timeout: timeout,
				GetEnvironmentVariable: options.GetEnvironmentVariable,
				Operations: allowWrites ? CodeModeApiCatalog.AllOperationNames : CodeModeApiCatalog.ReadOperationNames),
			cancellationToken);

		return FormatCodeModeResult(execution, toolName, outputRoot);
	}

	private async Task<Scope> ResolveCodeModeScopeAsync(McpServer server, string project, CancellationToken cancellationToken)
	{
		var trimmed = project.Trim();
		var sessionRoots = await SessionCandidateRootsAsync(server, cancellationToken);
		var map = ProjectIdentityResolver.OpenMap(options.GetEnvironmentVariable);
		var entries = map.LoadEntries();

		// 1. Exact registered project map alias (case-insensitive) in the project map (including folderless aliases).
		foreach (var (alias, entry) in entries)
		{
			if (string.Equals(alias, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				var workspaceRoot = SelectProjectFolder(entry.Paths, sessionRoots);
				return new Scope(entry.Project, workspaceRoot, alias, entry.Login, entry.Tenant);
			}
		}

		// 2. Folder path (absolute or relative to the session's workspace roots) resolved through the project map.
		var pathCandidates = ExpandProjectPathCandidates(trimmed, sessionRoots);
		string? blockedCandidate = null;
		foreach (var candidate in pathCandidates)
		{
			if (map.Find(candidate) is { } match)
			{
				return new Scope(match.Project, match.Path ?? sessionRoots[0], match.Alias, match.Login, match.Tenant);
			}

			if (blockedCandidate is null && map.IsBlocked(candidate))
			{
				blockedCandidate = ProjectMap.Normalize(candidate);
			}
		}

		if (blockedCandidate is not null)
		{
			throw new ProjectBlockedException(
				$"The folder \"{blockedCandidate}\" is blocked: it is never a project.{FormatRegisteredProjects(entries)}");
		}

		// 3. Explicit override (--project / environment variable) when the project is not in the map.
		var overrideIdentity = ExplicitProjectOverride();
		if (overrideIdentity is not null)
		{
			if (string.Equals(overrideIdentity, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				return new Scope(overrideIdentity, sessionRoots[0]);
			}

			foreach (var candidate in pathCandidates)
			{
				if (Directory.Exists(candidate))
				{
					return new Scope(overrideIdentity, ProjectMap.Normalize(candidate));
				}
			}
		}

		throw new ProjectMapException(
			$"Unknown project or unregistered folder \"{trimmed}\". Pass a registered project map alias or a folder path inside a registered project.{FormatRegisteredProjects(entries)}");
	}

	private async Task<List<string>> SessionCandidateRootsAsync(McpServer server, CancellationToken cancellationToken)
	{
		var candidates = (await ClientWorkspaceRootsAsync(server, cancellationToken))
			.Concat([HostWorkspaceFolder()])
			.OfType<string>()
			.DistinctBy(ProjectMap.Normalize)
			.ToList();
		if (candidates.Count == 0)
		{
			candidates.Add(options.WorkspaceRoot);
		}

		return candidates;
	}

	private static string SelectProjectFolder(List<string> projectPaths, List<string> sessionRoots)
	{
		var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		foreach (var root in sessionRoots)
		{
			var normalizedRoot = ProjectMap.Normalize(root);
			foreach (var registered in projectPaths)
			{
				if (string.Equals(normalizedRoot, registered, comparison)
					|| normalizedRoot.StartsWith(registered + Path.DirectorySeparatorChar, comparison))
				{
					return registered;
				}
			}
		}

		return projectPaths.FirstOrDefault(Directory.Exists)
			?? (projectPaths.Count > 0 ? projectPaths[0] : sessionRoots[0]);
	}

	private static List<string> ExpandProjectPathCandidates(string input, List<string> sessionRoots)
	{
		if (input == "~" || input.StartsWith("~/", StringComparison.Ordinal) || input.StartsWith("~\\", StringComparison.Ordinal))
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			if (!string.IsNullOrEmpty(home))
			{
				input = input.Length == 1 ? home : Path.Combine(home, input[2..]);
			}
		}

		if (Path.IsPathRooted(input))
		{
			return [input];
		}

		var results = new List<string>(sessionRoots.Count);
		var seen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
		foreach (var root in sessionRoots)
		{
			try
			{
				var combined = Path.GetFullPath(Path.Combine(root, input));
				if (seen.Add(combined))
				{
					results.Add(combined);
				}
			}
			catch (ArgumentException)
			{
			}
		}

		return results;
	}

	private string? ExplicitProjectOverride()
	{
		if (!string.IsNullOrWhiteSpace(options.ProjectIdentity))
		{
			return options.ProjectIdentity.Trim();
		}

		foreach (var variable in ProjectIdentityResolver.EnvironmentVariables)
		{
			var value = options.GetEnvironmentVariable(variable);
			if (!string.IsNullOrWhiteSpace(value))
			{
				return value.Trim();
			}
		}

		return null;
	}

	private static string FormatRegisteredProjects(IReadOnlyDictionary<string, ProjectMapEntry> entries)
	{
		if (entries.Count == 0)
		{
			return " No projects are registered yet. Register one with `alog project add <alias> [folder]`.";
		}

		var listed = string.Join("; ", entries.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
			.Select(pair => FormatRegisteredEntry(pair.Key, pair.Value)));
		return $" Registered projects: {listed}.";
	}

	private static string FormatRegisteredEntry(string alias, ProjectMapEntry entry)
	{
		var identity = string.Equals(alias, entry.Project, StringComparison.OrdinalIgnoreCase)
			? alias
			: $"{alias} -> {entry.Project}";
		var folders = entry.Paths.Count > 0 ? string.Join(", ", entry.Paths) : "none";
		return $"{identity} (login: {entry.Login}, tenant: {entry.Tenant}, folders: {folders})";
	}

	private static CallToolResult FormatCodeModeResult(CodeModeExecutionResult execution, string toolName, string outputRoot)
	{
		var callsNode = JsonTypes.SerializeToNode(execution.Calls, Json) ?? new JsonArray();
		var consoleNode = JsonTypes.SerializeToNode(execution.Console, Json) ?? new JsonArray();

		if (execution.Ok)
		{
			var payload = new JsonObject { ["ok"] = true };
			var valueJson = execution.Value?.ToJsonString(Json) ?? "null";
			if (ResultFile.WriteIfLarge(outputRoot, toolName, valueJson, "json") is { } file)
			{
				payload["file"] = new JsonObject
				{
					["path"] = file.Path,
					["bytes"] = file.Bytes,
					["lines"] = file.Lines,
					["format"] = file.Format,
				};
			}
			else
			{
				payload["value"] = execution.Value?.DeepClone();
			}

			payload["calls"] = callsNode;
			payload["console"] = consoleNode;
			return ToResult(payload);
		}

		var errorPayload = new JsonObject
		{
			["ok"] = false,
			["error"] = JsonTypes.SerializeToNode(execution.Error ?? new CodeModeError("script_error", "Script execution failed."), Json),
			["calls"] = callsNode,
			["console"] = consoleNode,
		};
		var errorResult = ToResult(errorPayload);
		errorResult.IsError = true;
		return errorResult;
	}
}
