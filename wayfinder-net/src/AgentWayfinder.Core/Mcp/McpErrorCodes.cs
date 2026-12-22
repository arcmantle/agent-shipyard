namespace AgentWayfinder.Core.Mcp;

public static class McpErrorCodes
{
	// JSON-RPC 2.0 standard error codes
	public const int ParseError = -32700;
	public const int InvalidRequest = -32600;
	public const int MethodNotFound = -32601;
	public const int InvalidParams = -32602;
	public const int InternalError = -32603;

	// Structured MCP tool error codes
	public const string InvalidArgument = "invalid_argument";
	public const string IndexUnavailable = "index_unavailable";
	public const string NodeNotFound = "node_not_found";
	public const string ToolInternalError = "internal_error";
}

public sealed class McpToolException : Exception
{
	public McpToolException()
	{
		Code = McpErrorCodes.ToolInternalError;
	}

	public McpToolException(string message)
		: base(message)
	{
		Code = McpErrorCodes.ToolInternalError;
	}

	public McpToolException(string message, Exception innerException)
		: base(message, innerException)
	{
		Code = McpErrorCodes.ToolInternalError;
	}

	public McpToolException(string code, string message)
		: base(message)
	{
		Code = code;
	}

	public McpToolException(string code, string message, Exception innerException)
		: base(message, innerException)
	{
		Code = code;
	}

	public string Code { get; }
}
