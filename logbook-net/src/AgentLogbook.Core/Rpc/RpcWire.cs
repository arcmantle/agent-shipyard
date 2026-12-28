using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentLogbook.Core.Rpc;

/// <summary>The constants and JSON settings of the JSON-RPC 2.0 wire contract of <c>POST /rpc</c>.</summary>
public static class RpcWire
{
	public const string Path = "/rpc";
	public const string Version = "2.0";

	/// <summary>The method does not exist.</summary>
	public const int MethodNotFoundCode = -32601;

	/// <summary>Every other failure of a method.</summary>
	public const int ServerErrorCode = -32000;

	/// <summary>The request header that carries the resolved project identity.</summary>
	public const string ProjectIdentityHeader = "x-agent-logbook-project-identity";

	/// <summary>The request header that carries the workspace root.</summary>
	public const string WorkspaceRootHeader = "x-agent-logbook-workspace-root";

	/// <summary>The request header that correlates a write with the browser cache update that started it.</summary>
	public const string CorrelationIdHeader = "x-agent-logbook-correlation-id";

	/// <summary>The request header that selects the tenant.</summary>
	public const string TenantHeader = "x-agent-logbook-tenant";

	/// <summary>The reserved tenant alias that selects the caller's personal tenant.</summary>
	public const string DefaultTenantName = "default";

	/// <summary>The loopback-only request header that selects a local Dev user persona. Ignored under Entra ID authentication.</summary>
	public const string DevUserHeader = "x-agent-logbook-dev-user";

	/// <summary>The request header that carries the caller's own Asana Personal Access Token to a hosted API. The host never stores or logs it.</summary>
	public const string AsanaAccessTokenHeader = "x-asana-access-token";

	/// <summary>
	/// Settings for the typed parameters and results: camelCase names, and a null stays a JSON <c>null</c>
	/// (the wire contract has fields such as <c>category: null</c>).
	/// </summary>
	public static JsonSerializerOptions JsonOptions { get; } = CreateOptions();

	/// <summary>The generated metadata of <see cref="AgentLogbook.Core.Json.CoreJsonContext"/> comes first. A host that allows reflection falls back to it for a type that the context does not list.</summary>
	private static JsonSerializerOptions CreateOptions()
	{
		var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
		{
			DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		};
		return AgentLogbook.Core.Json.JsonTypes.WithMetadata(options, AgentLogbook.Core.Json.CoreJsonContext.Default);
	}
}
