using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.Output;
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
		[Description("Async JavaScript body to execute inside the read-only Code Mode sandbox. Use await and Promise.all with read-only logbook.* APIs and return the final value.")]
		string code,
		CancellationToken cancellationToken,
		[Range(1, 120_000)]
		[Description("Optional execution timeout in milliseconds (1 to 120000). Default: 30000.")]
		int? timeoutMs = null) =>
		ExecuteCodeModeAsync(server, "run_code_read", code, timeoutMs, allowWrites: false, cancellationToken);

	public Task<CallToolResult> RunCodeWriteAsync(
		McpServer server,
		[NonEmpty]
		[Description("Async JavaScript body to execute inside the read-and-write Code Mode sandbox. Use await and Promise.all with read and write logbook.* APIs and return the final value.")]
		string code,
		CancellationToken cancellationToken,
		[Range(1, 120_000)]
		[Description("Optional execution timeout in milliseconds (1 to 120000). Default: 30000.")]
		int? timeoutMs = null) =>
		ExecuteCodeModeAsync(server, "run_code_write", code, timeoutMs, allowWrites: true, cancellationToken);

	private async Task<CallToolResult> ExecuteCodeModeAsync(
		McpServer server,
		string toolName,
		string code,
		int? timeoutMs,
		bool allowWrites,
		CancellationToken cancellationToken)
	{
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
				toolName);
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
					toolName);
			}
		}

		using var context = new CodeModeRunContext(this, server, options);
		var execution = await CodeModeSandboxRunner.ExecuteAsync(
			code,
			(operation, arguments, ct) => DispatchCodeModeOperationAsync(context, operation, arguments, allowWrites, ct),
			new CodeModeExecutionOptions(
				Timeout: timeout,
				GetEnvironmentVariable: options.GetEnvironmentVariable,
				Operations: allowWrites ? CodeModeApiCatalog.AllOperationNames : CodeModeApiCatalog.ReadOperationNames),
			cancellationToken);

		return FormatCodeModeResult(execution, toolName);
	}

	private CallToolResult FormatCodeModeResult(CodeModeExecutionResult execution, string toolName)
	{
		var callsNode = JsonTypes.SerializeToNode(execution.Calls, Json) ?? new JsonArray();
		var consoleNode = JsonTypes.SerializeToNode(execution.Console, Json) ?? new JsonArray();

		if (execution.Ok)
		{
			var payload = new JsonObject { ["ok"] = true };
			var valueJson = execution.Value?.ToJsonString(Json) ?? "null";
			if (ResultFile.WriteIfLarge(resultRoot, toolName, valueJson, "json") is { } file)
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
