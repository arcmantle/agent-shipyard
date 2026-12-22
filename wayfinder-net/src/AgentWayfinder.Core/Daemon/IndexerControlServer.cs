using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AgentWayfinder.Core.Daemon;

public static class IndexerControlCommands
{
	public const string Status = "status";
	public const string Stop = "stop";
	public const string Enqueue = "enqueue";
}

public sealed class IndexerControlServer : IAsyncDisposable
{
	public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(5);

	private readonly IIndexerCoordinator _coordinator;
	private readonly TimeSpan _idleTimeout;
	private readonly TimeProvider _timeProvider;
	private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

	private Socket? _listener;
	private CancellationTokenSource? _serverCts;
	private Task? _acceptLoopTask;
	private long _lastActivityTimestamp;
	private int _socketUnlinked;
	private bool _disposed;

	public IndexerControlServer(
		IIndexerCoordinator coordinator,
		TimeSpan? idleTimeout = null,
		TimeProvider? timeProvider = null)
	{
		ArgumentNullException.ThrowIfNull(coordinator);

		var resolvedIdle = idleTimeout ?? DefaultIdleTimeout;
		if (resolvedIdle <= TimeSpan.Zero && resolvedIdle != Timeout.InfiniteTimeSpan)
		{
			throw new ArgumentOutOfRangeException(nameof(idleTimeout), "Idle timeout must be positive or Timeout.InfiniteTimeSpan.");
		}

		_coordinator = coordinator;
		_idleTimeout = resolvedIdle;
		_timeProvider = timeProvider ?? TimeProvider.System;
	}

	public string Endpoint { get; private set; } = string.Empty;

	public async ValueTask StartAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (_acceptLoopTask is not null && !_acceptLoopTask.IsCompleted)
			{
				return;
			}

			await _coordinator.StartAsync(cancellationToken).ConfigureAwait(false);
			var status = await _coordinator.GetStatusAsync(cancellationToken).ConfigureAwait(false);
			var endpoint = status.Endpoint;
			if (string.IsNullOrEmpty(endpoint))
			{
				await _coordinator.StopAsync(CancellationToken.None).ConfigureAwait(false);
				throw new InvalidOperationException("Coordinator did not expose a control socket endpoint.");
			}

			var directory = Path.GetDirectoryName(endpoint);
			if (!string.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}

			TryDeleteSocketFile(endpoint);

			Socket? listener = null;
			CancellationTokenSource? serverCts = null;
			try
			{
				listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
				listener.Bind(new UnixDomainSocketEndPoint(endpoint));
				listener.Listen(16);
				serverCts = new CancellationTokenSource();

				Endpoint = endpoint;
				Interlocked.Exchange(ref _socketUnlinked, 0);
				Interlocked.Exchange(ref _lastActivityTimestamp, _timeProvider.GetTimestamp());
				_listener = listener;
				_serverCts = serverCts;

				var boundListener = listener;
				var loopToken = serverCts.Token;
				_acceptLoopTask = Task.Run(() => AcceptLoopAsync(boundListener, endpoint, loopToken), CancellationToken.None);

				listener = null;
				serverCts = null;
			}
			catch
			{
				listener?.Dispose();
				serverCts?.Dispose();
				TryDeleteSocketFile(endpoint);
				await _coordinator.StopAsync(CancellationToken.None).ConfigureAwait(false);
				throw;
			}
		}
		finally
		{
			_lifecycleGate.Release();
		}
	}

	public async Task RunAsync(CancellationToken cancellationToken)
	{
		await StartAsync(cancellationToken).ConfigureAwait(false);

		using var registration = cancellationToken.Register(
			static state => TryCancel((CancellationTokenSource?)state),
			_serverCts);

		var loopTask = _acceptLoopTask;
		if (loopTask is not null)
		{
			await loopTask.ConfigureAwait(false);
		}
	}

	public async ValueTask StopAsync(CancellationToken cancellationToken)
	{
		if (_disposed)
		{
			return;
		}

		await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await StopCoreAsync().ConfigureAwait(false);
		}
		finally
		{
			_lifecycleGate.Release();
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (_disposed)
		{
			return;
		}

		await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
		try
		{
			if (_disposed)
			{
				return;
			}
			await StopCoreAsync().ConfigureAwait(false);
			_disposed = true;
		}
		finally
		{
			_lifecycleGate.Release();
		}

		_lifecycleGate.Dispose();
	}

	private async Task AcceptLoopAsync(Socket listener, string endpoint, CancellationToken loopToken)
	{
		try
		{
			while (!loopToken.IsCancellationRequested)
			{
				CancellationTokenSource? idleCts = null;
				CancellationTokenSource? linkedCts = null;
				var acceptToken = loopToken;

				if (_idleTimeout != Timeout.InfiniteTimeSpan)
				{
					var lastActivity = Interlocked.Read(ref _lastActivityTimestamp);
					var elapsed = _timeProvider.GetElapsedTime(lastActivity, _timeProvider.GetTimestamp());
					var remaining = _idleTimeout - elapsed;
					if (remaining <= TimeSpan.Zero)
					{
						break;
					}

					idleCts = new CancellationTokenSource(remaining, _timeProvider);
					linkedCts = CancellationTokenSource.CreateLinkedTokenSource(loopToken, idleCts.Token);
					acceptToken = linkedCts.Token;
				}

				Socket client;
				try
				{
					client = await listener.AcceptAsync(acceptToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (loopToken.IsCancellationRequested)
				{
					break;
				}
				catch (OperationCanceledException)
				{
					// Idle timer elapsed; verify whether activity occurred concurrently.
					var lastActivity = Interlocked.Read(ref _lastActivityTimestamp);
					if (_timeProvider.GetElapsedTime(lastActivity, _timeProvider.GetTimestamp()) >= _idleTimeout)
					{
						break;
					}
					continue;
				}
				catch (SocketException) when (loopToken.IsCancellationRequested)
				{
					break;
				}
				catch (ObjectDisposedException)
				{
					break;
				}
				finally
				{
					linkedCts?.Dispose();
					idleCts?.Dispose();
				}

				var shouldStop = await HandleConnectionAsync(client, listener, endpoint, loopToken).ConfigureAwait(false);
				if (shouldStop)
				{
					break;
				}
			}
		}
		finally
		{
			CloseListener(listener, endpoint);
			await _coordinator.StopAsync(CancellationToken.None).ConfigureAwait(false);
		}
	}

	private async Task<bool> HandleConnectionAsync(
		Socket client,
		Socket listener,
		string endpoint,
		CancellationToken cancellationToken)
	{
		using (client)
		{
			await using var stream = new NetworkStream(client, ownsSocket: false);
			using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
			await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true);

			string? line;
			try
			{
				line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (IOException)
			{
				return false;
			}
			catch (OperationCanceledException)
			{
				return false;
			}

			if (string.IsNullOrWhiteSpace(line))
			{
				await WriteResponseAsync(writer, new ControlResponse { Error = "empty control request" }, cancellationToken).ConfigureAwait(false);
				return false;
			}

			ControlRequest? request;
			try
			{
				request = JsonSerializer.Deserialize(line, DaemonJsonContext.Default.ControlRequest);
			}
			catch (JsonException ex)
			{
				await WriteResponseAsync(writer, new ControlResponse { Error = $"decode control request: {ex.Message}" }, cancellationToken).ConfigureAwait(false);
				return false;
			}

			if (request is null || string.IsNullOrEmpty(request.Command))
			{
				await WriteResponseAsync(writer, new ControlResponse { Error = "control command is required" }, cancellationToken).ConfigureAwait(false);
				return false;
			}

			Interlocked.Exchange(ref _lastActivityTimestamp, _timeProvider.GetTimestamp());

			switch (request.Command)
			{
				case IndexerControlCommands.Status:
				{
					var status = await _coordinator.GetStatusAsync(cancellationToken).ConfigureAwait(false);
					await WriteResponseAsync(writer, new ControlResponse { Status = status }, cancellationToken).ConfigureAwait(false);
					return false;
				}
				case IndexerControlCommands.Enqueue:
				{
					try
					{
						var paths = request.Paths ?? [];
						if (paths.Count > 0)
						{
							await _coordinator.EnqueueChangedPathsAsync(paths, cancellationToken).ConfigureAwait(false);
						}
						var status = await _coordinator.GetStatusAsync(cancellationToken).ConfigureAwait(false);
						await WriteResponseAsync(writer, new ControlResponse { Status = status }, cancellationToken).ConfigureAwait(false);
					}
					catch (ArgumentException ex)
					{
						await WriteResponseAsync(writer, new ControlResponse { Error = ex.Message }, cancellationToken).ConfigureAwait(false);
					}
					catch (InvalidOperationException ex)
					{
						await WriteResponseAsync(writer, new ControlResponse { Error = ex.Message }, cancellationToken).ConfigureAwait(false);
					}
					return false;
				}
				case IndexerControlCommands.Stop:
				{
					CloseListener(listener, endpoint);
					await _coordinator.StopAsync(CancellationToken.None).ConfigureAwait(false);
					var stoppedStatus = await _coordinator.GetStatusAsync(CancellationToken.None).ConfigureAwait(false);
					await WriteResponseAsync(writer, new ControlResponse { Status = stoppedStatus }, CancellationToken.None).ConfigureAwait(false);
					return true;
				}
				default:
				{
					await WriteResponseAsync(
						writer,
						new ControlResponse { Error = $"unsupported control command \"{request.Command}\"" },
						cancellationToken).ConfigureAwait(false);
					return false;
				}
			}
		}
	}

	private async ValueTask StopCoreAsync()
	{
		var serverCts = _serverCts;
		_serverCts = null;
		var listener = _listener;
		_listener = null;
		var acceptLoopTask = _acceptLoopTask;
		_acceptLoopTask = null;

		if (serverCts is not null)
		{
			await serverCts.CancelAsync().ConfigureAwait(false);
		}

		if (listener is not null)
		{
			CloseListener(listener, Endpoint);
		}

		if (acceptLoopTask is not null)
		{
			try
			{
				await acceptLoopTask.ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				// Expected on shutdown.
			}
		}

		serverCts?.Dispose();
		if (!string.IsNullOrEmpty(Endpoint))
		{
			UnlinkSocketOnce(Endpoint);
		}
		await _coordinator.StopAsync(CancellationToken.None).ConfigureAwait(false);
	}

	private static async ValueTask WriteResponseAsync(
		StreamWriter writer,
		ControlResponse response,
		CancellationToken cancellationToken)
	{
		try
		{
			var json = JsonSerializer.Serialize(response, DaemonJsonContext.Default.ControlResponse);
			await writer.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
			await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (IOException)
		{
			// Client disconnected before reading the response.
		}
		catch (SocketException)
		{
			// Client disconnected before reading the response.
		}
	}

	private static void TryCancel(CancellationTokenSource? cts)
	{
		if (cts is null)
		{
			return;
		}

		try
		{
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// Already disposed during shutdown.
		}
	}

	private void CloseListener(Socket listener, string endpoint)
	{
		try
		{
			listener.Dispose();
		}
		catch (ObjectDisposedException)
		{
			// Already closed.
		}

		UnlinkSocketOnce(endpoint);
	}

	private void UnlinkSocketOnce(string endpoint)
	{
		if (Interlocked.Exchange(ref _socketUnlinked, 1) == 0)
		{
			TryDeleteSocketFile(endpoint);
		}
	}

	internal static void TryDeleteSocketFile(string endpoint)
	{
		if (string.IsNullOrEmpty(endpoint))
		{
			return;
		}

		try
		{
			if (File.Exists(endpoint))
			{
				File.Delete(endpoint);
			}
		}
		catch (IOException)
		{
			// Best-effort socket cleanup.
		}
		catch (UnauthorizedAccessException)
		{
			// Best-effort socket cleanup.
		}
	}
}
