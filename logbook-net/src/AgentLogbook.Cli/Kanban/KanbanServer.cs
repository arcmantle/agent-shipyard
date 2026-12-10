using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentLogbook.Kanban.Assets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentLogbook.Cli.Kanban;

/// <summary>Where a Kanban server listens.</summary>
internal sealed record KanbanServerInfo(string Host, int Port, string Url);

/// <summary>What a stop request found at a port.</summary>
internal sealed record StopKanbanServerResult(string Host, int Port, bool Reachable, bool Stopped, string Url);

/// <summary>
/// The Kanban server: the embedded Kanban web client, the discovery document that lists the projects and boards, and the local control paths
/// (health and stop). It listens on one address and holds no data store. The client reads the Logbook data from the API host that it is served for.
/// </summary>
internal sealed class KanbanServer : IAsyncDisposable
{
	public const string Host = "127.0.0.1";
	public const int DefaultPort = 4174;

	public const string HealthPath = "/__agent_logbook/kanban/health";
	public const string StopPath = "/__agent_logbook/kanban/stop";
	public const string DiscoveryPath = "/__agent_logbook/kanban/discovery";

	private static readonly TimeSpan StopTimeout = TimeSpan.FromMilliseconds(500);

	private const string DiscoveryJson = """{"projects":[{"id":"agent-logbook","name":"Agent Logbook","boards":[{"id":"active-work","name":"Active work"}]}]}""";

	private readonly WebApplication _app;
	private readonly TaskCompletionSource _stopRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private KanbanServer(WebApplication app, KanbanServerInfo info)
	{
		_app = app;
		Info = info;
	}

	public KanbanServerInfo Info { get; }

	/// <summary>Completes when a client posts to the stop path.</summary>
	public Task StopRequested => _stopRequested.Task;

	/// <summary>Starts a server on the loopback address. A port of 0 takes any free port.</summary>
	public static async Task<KanbanServer> StartAsync(int port, CancellationToken cancellationToken = default)
	{
		var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
		builder.WebHost.UseKestrelCore().UseSockets().ConfigureKestrel(kestrel =>
		{
			kestrel.AddServerHeader = false;
			kestrel.Listen(IPAddress.Loopback, port);
		});
		// No logging provider: the background server has no console to write to.

		var app = builder.Build();
		KanbanServer? server = null;
		app.Run(context => server!.HandleAsync(context));
		try
		{
			await app.StartAsync(cancellationToken);
			var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
			server = new KanbanServer(app, new KanbanServerInfo(Host, address.Port, $"http://{Host}:{address.Port}"));
			return server;
		}
		catch
		{
			await app.DisposeAsync();
			throw;
		}
	}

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

	public async ValueTask DisposeAsync() => await _app.DisposeAsync();

	public Task StopHostAsync(CancellationToken cancellationToken) => _app.StopAsync(cancellationToken);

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

	private async Task HandleAsync(HttpContext context)
	{
		var request = context.Request;
		var response = context.Response;
		var path = request.Path.Value ?? "/";
		var method = request.Method;

		if (path == StopPath)
		{
			if (!HttpMethods.IsPost(method))
			{
				await WriteTextAsync(response, StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
				return;
			}

			await WriteTextAsync(response, StatusCodes.Status200OK, "Stopping Kanban server");
			_stopRequested.TrySetResult();
			return;
		}

		if (!HttpMethods.IsGet(method))
		{
			await WriteTextAsync(response, StatusCodes.Status405MethodNotAllowed, "Method Not Allowed");
			return;
		}

		switch (path)
		{
			case HealthPath:
				await WriteTextAsync(response, StatusCodes.Status200OK, "Kanban server running");
				return;
			case DiscoveryPath:
				response.StatusCode = StatusCodes.Status200OK;
				response.ContentType = "application/json; charset=utf-8";
				await response.WriteAsync(DiscoveryJson, Encoding.UTF8);
				return;
		}

		// A path that names no file is a route of the single-page client, so it gets the entry point.
		var asset = KanbanAssets.Find(path) ?? KanbanAssets.FindEntryPoint();
		if (asset is null)
		{
			await WriteTextAsync(response, StatusCodes.Status404NotFound, "Not Found");
			return;
		}

		response.StatusCode = StatusCodes.Status200OK;
		response.ContentType = asset.ContentType;
		response.Headers.CacheControl = asset.Path == KanbanAssets.EntryPoint ? "no-store" : "public, max-age=31536000, immutable";
		response.ContentLength = asset.Content.Length;
		await response.Body.WriteAsync(asset.Content);
	}

	private static Task WriteTextAsync(HttpResponse response, int statusCode, string body)
	{
		response.StatusCode = statusCode;
		response.ContentType = "text/plain; charset=utf-8";
		return response.WriteAsync(body, Encoding.UTF8);
	}
}
