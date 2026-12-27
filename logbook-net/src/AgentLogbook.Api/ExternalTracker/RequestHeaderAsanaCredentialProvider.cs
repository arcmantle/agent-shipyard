using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.ExternalTracker;

/// <summary>
/// The Asana credential of a hosted API: the token that the current request brings in <see cref="RpcWire.AsanaAccessTokenHeader"/>.
/// It reads no file and no environment variable of the server, and it keeps no token after the request.
/// </summary>
internal sealed class RequestHeaderAsanaCredentialProvider(IHttpContextAccessor requests) : IAsanaCredentialProvider
{
	public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
		ReadToken() is { } token
			? Task.FromResult(token)
			: Task.FromException<string>(new AsanaCredentialException(
				"No Asana Personal Access Token came with this request (header X-Asana-Access-Token). Set your own token in Project settings of the web app. For the CLI and MCP, run `alog asana token set` on your computer."));

	public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default)
	{
		var configured = ReadToken() is not null;
		return Task.FromResult(new AsanaCredentialStatus(
			configured,
			configured ? AsanaCredentialSource.RequestHeader : AsanaCredentialSource.None,
			EnvironmentConfigured: false,
			LocalFileConfigured: false,
			LocalFilePath: string.Empty));
	}

	/// <summary>The one token of the request, or null when there is none or it is not a single word of visible ASCII.</summary>
	private string? ReadToken()
	{
		var values = requests.HttpContext?.Request.Headers[RpcWire.AsanaAccessTokenHeader] ?? default;
		var token = values.Count == 1 ? values[0]?.Trim() : null;
		return !string.IsNullOrEmpty(token) && token.All(character => character is > ' ' and < '\u007f') ? token : null;
	}
}
