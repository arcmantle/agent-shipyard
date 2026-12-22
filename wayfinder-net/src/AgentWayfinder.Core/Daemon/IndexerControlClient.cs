using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AgentWayfinder.Core.Daemon;

public static class IndexerControlClient
{
	public static ValueTask<IndexerStatus> GetStatusAsync(
		string workspaceRoot,
		CancellationToken cancellationToken = default) =>
		SendCommandAsync(workspaceRoot, IndexerControlCommands.Status, paths: null, endpointOverride: null, cancellationToken);

	public static ValueTask<IndexerStatus> GetStatusAsync(
		string workspaceRoot,
		string? endpointOverride,
		CancellationToken cancellationToken = default) =>
		SendCommandAsync(workspaceRoot, IndexerControlCommands.Status, paths: null, endpointOverride, cancellationToken);

	public static ValueTask<IndexerStatus> StopAsync(
		string workspaceRoot,
		CancellationToken cancellationToken = default) =>
		SendCommandAsync(workspaceRoot, IndexerControlCommands.Stop, paths: null, endpointOverride: null, cancellationToken);

	public static ValueTask<IndexerStatus> StopAsync(
		string workspaceRoot,
		string? endpointOverride,
		CancellationToken cancellationToken = default) =>
		SendCommandAsync(workspaceRoot, IndexerControlCommands.Stop, paths: null, endpointOverride, cancellationToken);

	public static ValueTask<IndexerStatus> EnqueueAsync(
		string workspaceRoot,
		IReadOnlyList<string> paths,
		CancellationToken cancellationToken = default) =>
		SendCommandAsync(workspaceRoot, IndexerControlCommands.Enqueue, paths, endpointOverride: null, cancellationToken);

	public static ValueTask<IndexerStatus> EnqueueAsync(
		string workspaceRoot,
		IReadOnlyList<string> paths,
		string? endpointOverride,
		CancellationToken cancellationToken = default) =>
		SendCommandAsync(workspaceRoot, IndexerControlCommands.Enqueue, paths, endpointOverride, cancellationToken);

	public static async ValueTask<IndexerStatus> SendCommandAsync(
		string workspaceRoot,
		string command,
		IReadOnlyList<string>? paths = null,
		string? endpointOverride = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		ArgumentException.ThrowIfNullOrEmpty(command);

		var endpoint = IndexerSocketPath.ResolveClientEndpoint(workspaceRoot, endpointOverride);
		using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), cancellationToken).ConfigureAwait(false);

		await using var stream = new NetworkStream(socket, ownsSocket: false);
		using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
		await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true);

		var request = new ControlRequest
		{
			Command = command,
			Paths = paths,
		};
		var payload = JsonSerializer.Serialize(request, DaemonJsonContext.Default.ControlRequest);
		await writer.WriteLineAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
		await writer.FlushAsync(cancellationToken).ConfigureAwait(false);

		var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
		if (string.IsNullOrWhiteSpace(line))
		{
			throw new IOException("Workspace indexer control endpoint closed without returning a response.");
		}

		var response = JsonSerializer.Deserialize(line, DaemonJsonContext.Default.ControlResponse)
			?? throw new InvalidDataException("Workspace indexer control response was null.");

		if (!string.IsNullOrEmpty(response.Error))
		{
			throw new InvalidOperationException($"request workspace indexer: {response.Error}");
		}

		return response.Status
			?? throw new InvalidDataException("Workspace indexer control response did not include status.");
	}
}
