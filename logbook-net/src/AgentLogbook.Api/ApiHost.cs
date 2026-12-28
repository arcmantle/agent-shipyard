using System.Net;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api;

/// <summary>The shared API host. The production host and the Local API host both start it.</summary>
public static class ApiHost
{
	public const string DiscoveryPath = "/.well-known/agent-logbook";
	public const string LivePath = "/health/live";
	public const string ReadyPath = "/health/ready";

	private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromSeconds(5);

	/// <summary>
	/// Starts the API on the configured address and returns when it accepts requests. The host reads no URL setting
	/// from the environment or from files, so only <see cref="ApiHostOptions"/> decides where it listens.
	/// </summary>
	public static async Task<RunningApiHost> StartAsync(ApiHostOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();

		var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
		builder.WebHost.UseKestrelCore().UseSockets().ConfigureKestrel(kestrel =>
		{
			kestrel.AddServerHeader = false;
			kestrel.Limits.MaxRequestBodySize = RpcEndpoint.MaxBodyBytes;
			kestrel.Listen(options.ListenAddress, options.ListenPort);
		});
		builder.Services.AddRoutingCore();
		// A hosted request reads the Asana token of its user from its own headers.
		builder.Services.AddHttpContextAccessor();
		builder.Services.AddSingleton<Site.ChangeEventBroadcaster>();
		builder.Services.AddSingleton(options.ResolveThemeStore());
		if (options.AuthProvider is LocalNoAuthProvider && !string.IsNullOrWhiteSpace(options.CanvasScriptsFolder))
		{
			builder.Services.AddSingleton(services => options.TenantRouter is LocalTenantRouter tenantRouter
				? new Arcmantle.ThemeStudio.CanvasScriptEditorBridge(
					tenantRouter.ThemeStore.Resolve,
					options.CanvasEditorLauncher ?? new Arcmantle.ThemeStudio.ProcessCanvasEditorLauncher(),
					options.CanvasScriptsFolder,
					Site.SiteRoutes.CanvasScriptSavedPublisher(services.GetRequiredService<Site.ChangeEventBroadcaster>()))
				: new Arcmantle.ThemeStudio.CanvasScriptEditorBridge(
					services.GetRequiredService<Arcmantle.ThemeStudio.IThemeStore>(),
					options.CanvasEditorLauncher ?? new Arcmantle.ThemeStudio.ProcessCanvasEditorLauncher(),
					options.CanvasScriptsFolder,
					Site.SiteRoutes.CanvasScriptSavedPublisher(services.GetRequiredService<Site.ChangeEventBroadcaster>())));
		}
		if (options.AuthProvider is LocalNoAuthProvider && options.GitMirror is { } gitMirror)
		{
			// Only the Local API host in no-auth mode mirrors to Git. A production or cloud host has no scheduler.
			builder.Services.AddSingleton<IHostedService>(services => new Mirror.GitMirrorScheduler(
				gitMirror,
				services.GetRequiredService<ILoggerFactory>().CreateLogger<Mirror.GitMirrorScheduler>()));
		}

		builder.Logging.AddConsole();
		builder.Logging.SetMinimumLevel(LogLevel.Warning);

		var app = builder.Build();
		if (options.TenantRouter is { } activeRouter)
		{
			UseTenantRouting(app, activeRouter, options.AuthProvider);
		}

		MapEndpoints(app, options);

		try
		{
			await app.StartAsync(cancellationToken);
			var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
			return new RunningApiHost(app, new Uri(address));
		}
		catch
		{
			await app.DisposeAsync();
			throw;
		}
	}

	internal static void MapEndpoints(IEndpointRouteBuilder endpoints, ApiHostOptions options)
	{
		endpoints.MapGet(DiscoveryPath, () => Results.Json(
			new { auth = options.AuthProvider.Metadata, version = options.ToolVersion },
			statusCode: StatusCodes.Status200OK));

		var asanaCredentials = options.ResolveAsanaCredentialProvider();
		var asanaClient = options.AsanaClient ?? (options.AsanaHttpClient is { } asanaHttp ? new Core.Asana.AsanaApiClient(asanaCredentials, asanaHttp) : null);
		var registry = options.Rpc ?? RpcMethodRegistry.CreateDefault(asanaClient, asanaCredentials);
		if (options.TenantAdministration is { } administration)
		{
			Tenants.TenantManagementRpcHandlers.AddTenantManagementMethods(registry, administration);
			Tenants.TenantMembershipRpcHandlers.AddTenantMembershipMethods(registry, administration.Control);
		}

		var stores = options.ResolveStores();
		var changeEvents = Site.ChangeEventBroadcaster.From(endpoints);
		// Only the local router has tenant names that the endpoints must know. The hosted router puts its tenant in the identity.
		var localRouter = options.TenantRouter as LocalTenantRouter;
		var login = options.TenantRouter is null ? options.AuthProvider : new Tenants.RoutedAuthProvider(options.AuthProvider);
		endpoints.MapPost(RpcWire.Path, (HttpContext context, ILoggerFactory loggers) =>
			RpcEndpoint.HandleAsync(context, login, stores, registry, changeEvents, loggers.CreateLogger("AgentLogbook.Api.Rpc"), localRouter));

		Site.SiteRoutes.Map(endpoints, login, stores, registry, options.ToolVersion, localRouter);
		if (options.TenantAdministration is not null)
		{
			Site.SiteRoutes.MapTenantManagement(endpoints, login, stores, registry);
		}
		Site.SiteRoutes.MapThemes(endpoints, login, endpoints.ServiceProvider.GetService<Arcmantle.ThemeStudio.IThemeStore>() ?? options.ResolveThemeStore());
		if (options.AuthProvider is LocalNoAuthProvider && endpoints.ServiceProvider.GetService<Arcmantle.ThemeStudio.CanvasScriptEditorBridge>() is { } editorBridge)
		{
			Site.SiteRoutes.MapCanvasScriptEditor(endpoints, login, editorBridge, localRouter);
		}

		Site.SiteRoutes.MapHosting(endpoints, login, stores, registry, localRouter);

		// Only the explicit local no-auth provider gets the direct query endpoint. A deployment has no such route,
		// whatever role a user has, because the route does not exist.
		if (options.AuthProvider is LocalNoAuthProvider && options.ResolveDirectQueryStore() is { } directQueryStore)
		{
			DirectQuery.Map(endpoints, directQueryStore);
		}

		if (options.AuthProvider is LocalNoAuthProvider localAuth && localRouter is not null)
		{
			LocalHostControl.MapTenants(endpoints, localRouter, localAuth.Identity);
		}

		if (options.AuthProvider is LocalNoAuthProvider && options.OnStopRequested is { } requestStop)
		{
			LocalHostControl.Map(endpoints, options.ToolVersion, requestStop);
		}

		endpoints.MapGet(LivePath, () => Results.Json(new { status = "live" }));

		var stopping = endpoints.ServiceProvider.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
		endpoints.MapGet(ReadyPath, async (HttpContext context) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (stopping.IsCancellationRequested)
			{
				return Results.Json(new { status = "not-ready" }, statusCode: StatusCodes.Status503ServiceUnavailable);
			}

			try
			{
				using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
				timeout.CancelAfter(ReadinessTimeout);
				if (options.ReadinessCheck is { } check)
				{
					await check(timeout.Token);
				}
				else if (options.DataSource is { } readinessSource)
				{
					await using var command = readinessSource.CreateCommand("SELECT 1");
					await command.ExecuteScalarAsync(timeout.Token);
				}

				return Results.Json(new { status = "ready" });
			}
			catch (Exception exception) when (exception is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested)
			{
				return Results.Json(new { status = "not-ready" }, statusCode: StatusCodes.Status503ServiceUnavailable);
			}
		});
	}

	private static void UseTenantRouting(WebApplication app, Tenants.ITenantRouter router, IAuthProvider login)
	{
		app.Use(async (context, next) =>
		{
			var path = Tenants.TenantRequest.PathOf(context.Request);
			var decision = await router.RouteAsync(context, path, login);
			if (decision.Rejection is { } rejection)
			{
				await WriteTenantErrorAsync(context, path == Tenants.TenantPath.DirectQuery, rejection.StatusCode, rejection.Message);
				return;
			}

			if (decision.Route is not { } route)
			{
				await next();
				return;
			}

			context.Features.Set(route);
			using (AgentLogbook.Storage.TenantRouteContext.Enter(route.Key))
			{
				await next();
			}
		});
	}

	private static Task WriteTenantErrorAsync(HttpContext context, bool isDirectQuery, int statusCode, string message)
	{
		context.Response.Headers.CacheControl = "no-store";
		return isDirectQuery
			? Results.Json(new { error = new { message, sqlState = (string?)null } }, statusCode: statusCode).ExecuteAsync(context)
			: Results.Json(new { error = message }, statusCode: statusCode).ExecuteAsync(context);
	}
}

/// <summary>A started API host.</summary>
public sealed class RunningApiHost(WebApplication app, Uri url) : IAsyncDisposable
{
	public Uri Url { get; } = url;

	public int Port => Url.Port;

	/// <summary>The services of the host. A test reads them to see what the host registered.</summary>
	internal IServiceProvider Services => app.Services;

	/// <summary>Stops accepting requests and waits for the active requests to finish.</summary>
	public Task StopAsync(CancellationToken cancellationToken = default) => app.StopAsync(cancellationToken);

	public ValueTask DisposeAsync() => app.DisposeAsync();
}
