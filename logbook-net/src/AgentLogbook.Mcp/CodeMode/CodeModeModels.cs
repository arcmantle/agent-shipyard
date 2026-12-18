using System.Text.Json.Nodes;

namespace AgentLogbook.Mcp.CodeMode;

/// <summary>Default and maximum execution limits for Code Mode scripts.</summary>
public static class CodeModeLimits
{
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
	public static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(120);
	public const int DefaultMaxCalls = 100;
	public const int DefaultMaxPayloadBytes = 10 * 1024 * 1024;
}

/// <summary>Configuration for one Code Mode script execution.</summary>
public sealed record CodeModeExecutionOptions(
	TimeSpan? Timeout = null,
	int MaxCalls = CodeModeLimits.DefaultMaxCalls,
	int MaxPayloadBytes = CodeModeLimits.DefaultMaxPayloadBytes,
	Func<string, string?>? GetEnvironmentVariable = null,
	CodeModeRuntime? RuntimeOverride = null,
	IReadOnlyList<string>? Operations = null);

/// <summary>Timing and outcome record for one host API call made by a script.</summary>
public sealed record CodeModeCallRecord(
	string Operation,
	bool Ok,
	long DurationMs,
	string? Error = null);

/// <summary>One captured console entry emitted by a script.</summary>
public sealed record CodeModeConsoleEntry(
	string Level,
	string Message);

/// <summary>Structured error returned when a Code Mode script fails.</summary>
public sealed record CodeModeError(
	string Code,
	string Message,
	string? Stack = null);

/// <summary>Outcome, return value or error, and diagnostics from one Code Mode script run.</summary>
public sealed record CodeModeExecutionResult(
	bool Ok,
	JsonNode? Value,
	CodeModeError? Error,
	IReadOnlyList<CodeModeCallRecord> Calls,
	IReadOnlyList<CodeModeConsoleEntry> Console,
	CodeModeRuntimeKind? Runtime);

/// <summary>Handles one host API call invoked by a Code Mode script.</summary>
public delegate Task<JsonNode?> CodeModeHostCallHandler(
	string operation,
	JsonNode? arguments,
	CancellationToken cancellationToken);
