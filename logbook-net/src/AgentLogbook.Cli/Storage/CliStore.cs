using AgentLogbook.Cli.Rendering;
using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Export;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Serve;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Storage;

/// <summary>
/// What every command that reads or writes records shares: it routes to the API host, opens an <see cref="HttpStore"/> for the workspace
/// of the current folder, and reports the failures that a user can fix as one line on stderr with exit code 1.
/// </summary>
internal static class CliStore
{
	/// <summary>Opens the store of the current workspace. <paramref name="projectIdentity"/> or else the <c>--project-identity</c> option replaces the identity of the workspace. The caller disposes it.</summary>
	public static async Task<HttpStore> OpenAsync(CliRuntime runtime, CancellationToken cancellationToken, string? projectIdentity = null)
	{
		return await WorkspaceStore.OpenAsync(runtime.WorkingDirectory, runtime.GetEnvironmentVariable, projectIdentity ?? runtime.ProjectIdentity, cancellationToken: cancellationToken, localApiLaunch: ServeLaunch.Current());
	}

	/// <summary>The failures of routing, transport and the API host. Anything else is a defect and is not hidden.</summary>
	public static bool IsReportable(Exception exception) => exception is ShipyardDataFolderException or InvalidBackendRouteException
		or LocalApiUnavailableException or HttpStoreTransportException or HttpStoreStatusException or HttpStoreProtocolException
		or DirectQueryException or DirectQueryUnavailableException or RpcException or NextWorkException or BackfillKindException or JsonException or UriFormatException
		or ArchiveException or SynchronizeException or SavedLoginException;

	/// <summary>Prints a failure and returns the exit code: <c>{"error":"..."}</c> with <c>--json</c>, else <c>agent-logbook &lt;command&gt;: ...</c>.</summary>
	public static int Fail(CliInvocation invocation, string command, string message)
	{
		HumanConsole.Emit(
			invocation.Runtime.Stderr,
			invocation.Json,
			() => CliJson.Serialize(new ErrorOutput(message), pretty: false),
			() => $"{CliApp.CommandName} {command}: {message}");
		return 1;
	}

	private sealed record ErrorOutput(string Error);
}
