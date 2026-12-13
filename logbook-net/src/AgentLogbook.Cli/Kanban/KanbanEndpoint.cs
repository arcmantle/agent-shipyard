using System.Net;
using System.Net.Sockets;

namespace AgentLogbook.Cli.Kanban;

/// <summary>Where a Kanban server listens.</summary>
internal sealed record KanbanServerInfo(string Host, int Port, string Url);

/// <summary>What a stop request found at a port.</summary>
internal sealed record StopKanbanServerResult(string Host, int Port, bool Reachable, bool Stopped, string Url);

/// <summary>A Kanban server that runs in this process. <c>kanban --serve</c> runs it until a stop request or a termination signal ends it.</summary>
internal interface IKanbanServer : IAsyncDisposable
{
	/// <summary>Completes when a client posts to the stop path.</summary>
	Task StopRequested { get; }

	Task StopHostAsync(CancellationToken cancellationToken);
}

/// <summary>The address and the control paths of the Kanban server, and the client side of them: stop it and check that it answers.</summary>
internal static class KanbanEndpoint
{
	public const string Host = "127.0.0.1";
	public const int DefaultPort = 4174;

	public const string HealthPath = "/__agent_logbook/kanban/health";
	public const string StopPath = "/__agent_logbook/kanban/stop";
	public const string DiscoveryPath = "/__agent_logbook/kanban/discovery";

	private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

	/// <summary>
	/// Asks the Kanban server at a port to stop. A refused or reset connection means that no server runs there.
	/// A server that does not answer in time, or that answers something other than 200, is reachable but not stopped.
	/// </summary>
	public static async Task<StopKanbanServerResult> StopAsync(int port, CancellationToken cancellationToken = default)
	{
		var url = $"http://{Host}:{port}";
		using var client = new HttpClient { Timeout = StopTimeout };
		try
		{
			using var response = await client.PostAsync(url + StopPath, content: null, cancellationToken);
			return new StopKanbanServerResult(Host, port, true, response.StatusCode == HttpStatusCode.OK, url);
		}
		catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return new StopKanbanServerResult(Host, port, true, false, url);
		}
		catch (HttpRequestException exception) when (IsConnectionRefused(exception))
		{
			return new StopKanbanServerResult(Host, port, false, false, url);
		}
	}

	/// <summary>Checks the health path. Used by the command that starts a background server.</summary>
	public static async Task<bool> IsHealthyAsync(HttpClient client, string url, CancellationToken cancellationToken)
	{
		try
		{
			using var response = await client.GetAsync(url + HealthPath, cancellationToken);
			return response.StatusCode == HttpStatusCode.OK;
		}
		catch (Exception exception) when (exception is HttpRequestException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			// The background server has not bound its port yet, or it did not answer in time.
			return false;
		}
	}

	private static bool IsConnectionRefused(HttpRequestException exception)
	{
		for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
		{
			if (inner is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.ConnectionReset or SocketError.Shutdown })
			{
				return true;
			}
		}

		return exception.InnerException is IOException;
	}
}
