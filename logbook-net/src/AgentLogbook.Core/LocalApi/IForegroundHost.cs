namespace AgentLogbook.Core.LocalApi;

/// <summary>A Local API host that runs in this process. The command <c>start --foreground</c> serves it until a stop request or a termination signal ends it.</summary>
public interface IForegroundHost : IAsyncDisposable
{
	/// <summary>What this host published for the clients that find it.</summary>
	LocalApiDiscovery Discovery { get; }

	/// <summary>Is cancelled when a client asks this host to stop through the local control path.</summary>
	CancellationToken StopRequested { get; }

	Task StopAsync(CancellationToken cancellationToken = default);
}
