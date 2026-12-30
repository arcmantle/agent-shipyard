using System.Collections.Concurrent;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The two-database tenant router shared by local and hosted deployments. The control database decides the tenant and the role of every
/// request, so a change there applies to the next request. A request never gets another tenant than the one that it names, or than the
/// personal tenant of its user when it names none. Standard tenants share one data database. A dedicated tenant database is opened on the
/// first request of its tenant, and one that fails affects that tenant only.
/// </summary>
internal sealed partial class HostedTenantRouter : ITenantRouter, IAsyncDisposable
{
	private readonly IControlStore control;
	private readonly TenantDatabase shared;
	private readonly Func<string, TenantDatabase> openDedicated;
	private readonly ConcurrentDictionary<string, Lazy<TenantDatabase>> dedicated = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, bool> restrictedDedicated = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, TenantDatabase> databaseOfTenant = new(StringComparer.Ordinal);

	/// <param name="control">The control database.</param>
	/// <param name="shared">The shared data database.</param>
	/// <param name="openDedicated">Opens a dedicated tenant database by name, as the runtime role. It does not connect yet.</param>
	public HostedTenantRouter(IControlStore control, TenantDatabase shared, Func<string, TenantDatabase> openDedicated)
	{
		this.control = control;
		this.shared = Hosted(shared);
		this.openDedicated = openDedicated;
		Routed = new TenantRoutedStores(key => databaseOfTenant.TryGetValue(key, out var database)
			? database
			: throw new InvalidOperationException("The request has no routed tenant."));
	}

	/// <summary>The stores that the endpoints of the host use.</summary>
	public TenantRoutedStores Routed { get; }

	/// <summary>
	/// Ensures that the data database of <paramref name="tenant"/> is open and mapped under <see cref="ControlTenant.DataTenantId"/>
	/// so background services (such as the loopback Git mirror scheduler) can read its routed stores outside an HTTP request.
	/// </summary>
	public async Task EnsureDatabaseAsync(ControlTenant tenant, ILogger logger, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(tenant);
		var database = tenant.DedicatedDatabase is { } name ? await DedicatedAsync(name, logger, cancellationToken) : shared;
		if (database is null)
		{
			throw new InvalidOperationException($"The database of the tenant '{tenant.Slug}' is not available.");
		}

		databaseOfTenant[tenant.DataTenantId] = database;
	}

	public async ValueTask<TenantDecision> RouteAsync(HttpContext context, TenantPath path, IAuthProvider login)
	{
		// A request without a login gets no route: the endpoint answers it.
		if (path == TenantPath.Other || await login.AuthenticateAsync(context) is not { } identity)
		{
			return default;
		}

		var cancellationToken = context.RequestAborted;
		var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentLogbook.Api.Tenants");
		var requestedTenant = TenantRequest.ReadTenant(context.Request, path);
		ControlUser user;
		ControlTenant? personalTenant;
		try
		{
			var signIn = await control.SignInAsync(
				new SignInIdentity(identity.Issuer ?? "default", identity.UserName, identity.DisplayName, identity.Email, identity.Upn),
				cancellationToken);
			(user, personalTenant) = (signIn.User, signIn.PersonalTenant);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogControlDatabaseFailed(logger, exception);
			return TenantDecision.Reject(StatusCodes.Status503ServiceUnavailable, "The control database is not available.");
		}

		// Self-service access-request status and note routes touch only the control database and work for Pending,
		// Denied, and Approved users when no explicit tenant header is sent.
		if (requestedTenant is null && TenantRequest.IsAccessRequestSelfServiceRequest(context.Request))
		{
			return ControlOnlyRoute(identity, user, personalTenant, access: null);
		}

		if (user.ApprovalStatus != ApprovalStatus.Approved)
		{
			if (requestedTenant is null
				&& path == TenantPath.Rpc
				&& await IsControlOnlyRpcMethodAsync(context.Request, IsSelfServiceAccessRequestRpc, cancellationToken))
			{
				return ControlOnlyRoute(identity, user, personalTenant, access: null);
			}

			var approvalStatus = TenantWire.Text(user.ApprovalStatus);
			var message = user.ApprovalStatus == ApprovalStatus.Pending
				? "Your access request is pending approval by an instance administrator."
				: "Your access request has been denied by an instance administrator.";
			return TenantDecision.Reject(StatusCodes.Status403Forbidden, message, approvalStatus);
		}

		TenantAccess? access;
		try
		{
			access = await control.ResolveAccessAsync(user.Id, requestedTenant, cancellationToken);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogControlDatabaseFailed(logger, exception);
			return TenantDecision.Reject(StatusCodes.Status503ServiceUnavailable, "The control database is not available.");
		}

		// Listing accessible tenants without an explicit tenant header reads only the control database, so it works even
		// when the user's personal tenant is archived and without opening a data database.
		if (requestedTenant is null && TenantRequest.IsAccessibleTenantsRequest(context.Request))
		{
			return ControlOnlyRoute(identity, user, personalTenant, access);
		}

		if (access is null)
		{
			if (requestedTenant is null
				&& path == TenantPath.Rpc
				&& await IsControlOnlyRpcMethodAsync(
					context.Request,
					static method => method == HostedTenantRpc.ListAccessibleMethod || IsSelfServiceAccessRequestRpc(method),
					cancellationToken))
			{
				return ControlOnlyRoute(identity, user, personalTenant, access: null);
			}

			// One answer for an unknown, an archived and a foreign tenant, so it does not say which tenants exist.
			return TenantDecision.Reject(StatusCodes.Status403Forbidden, "The tenant does not exist, or you do not have access to it.");
		}

		var tenant = access.Tenant;
		var database = tenant.DedicatedDatabase is { } name ? await DedicatedAsync(name, logger, cancellationToken) : shared;
		if (database is null)
		{
			return TenantDecision.Reject(StatusCodes.Status503ServiceUnavailable, $"The database of the tenant '{tenant.Slug}' is not available.");
		}

		databaseOfTenant[tenant.DataTenantId] = database;
		var routed = identity with
		{
			TenantId = tenant.DataTenantId,
			Role = access.Role,
			IsInstanceAdmin = user.IsInstanceAdmin,
			Tenant = tenant,
			ControlUserId = user.Id,
			ControlUser = user,
			PersonalTenantId = personalTenant?.Id,
		};
		return TenantDecision.To(new TenantRoute(tenant.DataTenantId, routed, token => IsStillAllowedAsync(user.Id, tenant.DataTenantId, logger, token)));
	}

	public async ValueTask DisposeAsync()
	{
		foreach (var database in dedicated.Values)
		{
			if (database.IsValueCreated && database.Value.DataSource is { } source)
			{
				await source.DisposeAsync();
			}
		}
	}

	private async ValueTask<bool> IsStillAllowedAsync(Guid userId, string tenantId, ILogger logger, CancellationToken cancellationToken)
	{
		try
		{
			return await control.ResolveAccessAsync(userId, tenantId, cancellationToken) is not null;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogControlDatabaseFailed(logger, exception);
			return false;
		}
	}

	/// <summary>
	/// The dedicated database <paramref name="name"/>, or null when it cannot serve. Each request asks it, so a database that
	/// stops fails its requests with HTTP 503 and serves again after a repair. Until it first answers with the restricted
	/// runtime role, and again after a failure, the question is the whole role check.
	/// </summary>
	private async Task<TenantDatabase?> DedicatedAsync(string name, ILogger logger, CancellationToken cancellationToken)
	{
		var database = dedicated.GetOrAdd(name, key => new Lazy<TenantDatabase>(() => Hosted(openDedicated(key)))).Value;
		if (database.DataSource is not { } source)
		{
			return database;
		}

		try
		{
			if (restrictedDedicated.ContainsKey(name))
			{
				await using var ping = source.CreateCommand("SELECT 1");
				await ping.ExecuteScalarAsync(cancellationToken);
			}
			else if (await PostgresRuntimeRole.IsRestrictedAsync(source, cancellationToken))
			{
				restrictedDedicated[name] = true;
			}
			else
			{
				LogDedicatedDatabaseNotRestricted(logger, name);
				return null;
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			restrictedDedicated.TryRemove(name, out _);
			LogDedicatedDatabaseFailed(logger, exception, name);
			return null;
		}

		return database;
	}

	private static TenantDecision ControlOnlyRoute(ApiIdentity identity, ControlUser user, ControlTenant? personalTenant, TenantAccess? access) =>
		TenantDecision.To(new TenantRoute(string.Empty, identity with
		{
			TenantId = access?.Tenant.DataTenantId ?? string.Empty,
			Role = access?.Role ?? TenantRole.Reader,
			IsInstanceAdmin = user.IsInstanceAdmin,
			Tenant = access?.Tenant,
			ControlUserId = user.Id,
			ControlUser = user,
			PersonalTenantId = personalTenant?.Id,
		}));

	private const int MaxControlOnlyRpcBytes = 4096;

	private static bool IsSelfServiceAccessRequestRpc(string method) =>
		method is HostedTenantRpc.GetAccessRequestStatusMethod or HostedTenantRpc.UpdateAccessRequestNoteMethod;

	private static async Task<bool> IsControlOnlyRpcMethodAsync(
		HttpRequest request, Func<string, bool> matches, CancellationToken cancellationToken)
	{
		if (!HttpMethods.IsPost(request.Method) || request.ContentLength > MaxControlOnlyRpcBytes)
		{
			return false;
		}

		request.EnableBuffering(bufferThreshold: MaxControlOnlyRpcBytes + 1, bufferLimit: MaxControlOnlyRpcBytes + 1);
		try
		{
			var buffer = new byte[MaxControlOnlyRpcBytes + 1];
			var total = 0;
			while (total < buffer.Length)
			{
				var read = await request.Body.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
				if (read == 0)
				{
					break;
				}

				total += read;
			}

			if (total == 0 || total > MaxControlOnlyRpcBytes)
			{
				return false;
			}

			using var document = JsonDocument.Parse(buffer.AsMemory(0, total));
			var root = document.RootElement;
			return root.ValueKind == JsonValueKind.Object
				&& root.TryGetProperty("jsonrpc", out var version)
				&& version.ValueKind == JsonValueKind.String
				&& version.GetString() == RpcWire.Version
				&& root.TryGetProperty("method", out var method)
				&& method.ValueKind == JsonValueKind.String
				&& method.GetString() is { } methodName
				&& matches(methodName);
		}
		catch (Exception exception) when (exception is JsonException or IOException)
		{
			return false;
		}
		finally
		{
			if (request.Body.CanSeek)
			{
				request.Body.Position = 0;
			}
		}
	}

	private static TenantDatabase Hosted(TenantDatabase database) => database with { Stores = new HostedLogbookStores(database.Stores) };

	[LoggerMessage(Level = LogLevel.Error, Message = "The control database request failed.")]
	private static partial void LogControlDatabaseFailed(ILogger logger, Exception exception);

	[LoggerMessage(Level = LogLevel.Error, Message = "The dedicated tenant database {Database} does not answer.")]
	private static partial void LogDedicatedDatabaseFailed(ILogger logger, Exception exception, string database);

	[LoggerMessage(Level = LogLevel.Error, Message = "The database role of the API is not restricted on the dedicated tenant database {Database}.")]
	private static partial void LogDedicatedDatabaseNotRestricted(ILogger logger, string database);
}
