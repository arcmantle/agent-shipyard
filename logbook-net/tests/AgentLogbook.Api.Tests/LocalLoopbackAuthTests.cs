using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Setup;
using AgentLogbook.Api.Tenants;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// Covers <see cref="LocalLoopbackAuthProvider"/> and the shared two-database <see cref="DatabaseSetup"/> +
/// <see cref="HostedTenantRouter"/> setup seam.
/// </summary>
public class LocalLoopbackAuthTests
{
	private static DefaultHttpContext Context(IPAddress? remoteIp = null, params (string Key, string Value)[] headers)
	{
		var context = new DefaultHttpContext();
		context.Connection.RemoteIpAddress = remoteIp ?? IPAddress.Loopback;
		foreach (var (key, value) in headers)
		{
			context.Request.Headers.Append(key, value);
		}

		return context;
	}

	[Test]
	public async Task Enable_rejects_empty_os_user_name()
	{
		await Assert.That(() => LocalLoopbackAuthProvider.Enable("")).Throws<ArgumentException>();
		await Assert.That(() => LocalLoopbackAuthProvider.Enable("   ")).Throws<ArgumentException>();
	}

	[Test]
	public async Task Loopback_request_without_dev_user_header_authenticates_as_os_user_with_instance_admin()
	{
		var provider = LocalLoopbackAuthProvider.Enable("Developer");

		var first = await provider.AuthenticateAsync(Context(IPAddress.Loopback));
		var ipv6 = await provider.AuthenticateAsync(Context(IPAddress.IPv6Loopback));
		var mapped = await provider.AuthenticateAsync(Context(IPAddress.Loopback.MapToIPv6()));

		await Assert.That(provider.RequiresLoopback).IsTrue();
		await Assert.That(first).IsNotNull();
		await Assert.That(first!.DisplayName).IsEqualTo("Developer");
		await Assert.That(first.IsInstanceAdmin).IsTrue();
		await Assert.That(Guid.TryParseExact(first.UserName, "D", out _)).IsTrue();
		await Assert.That(ipv6).IsEqualTo(first);
		await Assert.That(mapped).IsEqualTo(first);
	}

	[Test]
	public async Task Non_loopback_or_missing_remote_ip_is_rejected_even_with_dev_user_header()
	{
		var provider = LocalLoopbackAuthProvider.Enable("developer");
		var missingRemoteIp = new DefaultHttpContext();

		var defaultAttempt = await provider.AuthenticateAsync(Context(IPAddress.Parse("10.0.0.42")));
		var devUserAttempt = await provider.AuthenticateAsync(Context(IPAddress.Parse("192.168.1.5"), (RpcWire.DevUserHeader, "alice")));
		var missingAttempt = await provider.AuthenticateAsync(missingRemoteIp);

		await Assert.That(defaultAttempt).IsNull();
		await Assert.That(devUserAttempt).IsNull();
		await Assert.That(missingAttempt).IsNull();
	}

	[Test]
	public async Task Dev_user_header_authenticates_built_in_and_custom_personas_with_deterministic_non_admin_oids()
	{
		var provider = LocalLoopbackAuthProvider.Enable("alice");

		var osUser = await provider.AuthenticateAsync(Context());
		var alice = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "alice")));
		var aliceUpper = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "  ALICE  ")));
		var bob = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "bob")));
		var custom = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "QA Reviewer")));
		var customAgain = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "qa reviewer")));

		await Assert.That(alice).IsNotNull();
		await Assert.That(alice!.DisplayName).IsEqualTo("Alice");
		await Assert.That(alice.IsInstanceAdmin).IsFalse();
		await Assert.That(Guid.TryParseExact(alice.UserName, "D", out _)).IsTrue();
		await Assert.That(aliceUpper).IsEqualTo(alice);
		// A Dev user named after the OS user still has a separate non-admin oid and email/UPN and cannot elevate to Logbook.Admin.
		await Assert.That(alice.UserName).IsNotEqualTo(osUser!.UserName);
		await Assert.That(alice.Email).IsNotEqualTo(osUser.Email);
		await Assert.That(alice.Upn).IsNotEqualTo(osUser.Upn);

		await Assert.That(bob).IsNotNull();
		await Assert.That(bob!.DisplayName).IsEqualTo("Bob");
		await Assert.That(bob.IsInstanceAdmin).IsFalse();
		await Assert.That(bob.UserName).IsNotEqualTo(alice.UserName);

		await Assert.That(custom).IsNotNull();
		await Assert.That(custom!.DisplayName).IsEqualTo("QA Reviewer");
		await Assert.That(custom.IsInstanceAdmin).IsFalse();
		await Assert.That(Guid.TryParseExact(custom.UserName, "D", out _)).IsTrue();
		await Assert.That(customAgain!.UserName).IsEqualTo(custom.UserName);
		await Assert.That(custom.UserName).IsNotEqualTo(alice.UserName);
		await Assert.That(custom.UserName).IsNotEqualTo(bob.UserName);
	}

	[Test]
	public async Task Invalid_dev_user_header_fails_closed_instead_of_falling_back_to_os_user()
	{
		var provider = LocalLoopbackAuthProvider.Enable("developer");

		var blank = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "   ")));
		var repeated = await provider.AuthenticateAsync(Context(headers: [(RpcWire.DevUserHeader, "alice"), (RpcWire.DevUserHeader, "bob")]));
		var controlChar = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, "alice\0admin")));
		var tooLong = await provider.AuthenticateAsync(Context(headers: (RpcWire.DevUserHeader, new string('a', 129))));

		await Assert.That(blank).IsNull();
		await Assert.That(repeated).IsNull();
		await Assert.That(controlChar).IsNull();
		await Assert.That(tooLong).IsNull();
	}

	[Test]
	public async Task Api_host_rejects_local_loopback_auth_on_a_non_loopback_address()
	{
		var options = new ApiHostOptions
		{
			AuthProvider = LocalLoopbackAuthProvider.Enable("developer"),
			Stores = new FakeStores(),
			ToolVersion = "0.1.0",
			ListenAddress = IPAddress.Any,
		};

		await Assert.That(async () => await ApiHost.StartAsync(options)).Throws<InvalidOperationException>();
	}

	[Test]
	public async Task Shared_two_database_setup_and_hosted_tenant_router_serve_local_loopback_os_user_and_dev_users_with_forced_rls()
	{
		var container = await RealDatabaseServer.Server.Value;
		var suffix = Guid.NewGuid().ToString("N")[..10];
		var controlDb = $"local_ctl_{suffix}";
		var dataDb = $"local_data_{suffix}";
		var ownerRole = $"owner_{suffix}";
		var runtimeRole = $"runtime_{suffix}";
		var migrationRole = $"migration_{suffix}";
		var runtimePassword = new DatabasePassword($"rt-{suffix}-secret");
		var migrationPassword = new DatabasePassword($"mig-{suffix}-secret");

		await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
		{
			await admin.CreateCommand($"CREATE DATABASE {controlDb} TEMPLATE template0").ExecuteNonQueryAsync();
			await admin.CreateCommand($"CREATE DATABASE {dataDb} TEMPLATE template0").ExecuteNonQueryAsync();
		}

		var port = container.GetMappedPublicPort(5432);
		var setupTarget = new DatabaseTarget(container.Hostname, port, dataDb, "", SslMode.Disable);
		var setupConfig = new DatabaseSetupConfiguration(
			setupTarget,
			controlDb,
			TenantId: null,
			ownerRole,
			Setup: new DatabaseIdentity(null, null, PostgreSqlBuilder.DefaultUsername, new DatabasePassword(PostgreSqlBuilder.DefaultPassword)),
			Runtime: new DatabaseIdentity(null, null, runtimeRole, runtimePassword),
			Migration: new DatabaseIdentity(null, null, migrationRole, migrationPassword));

		var warning = await DatabaseSetup.RunAsync(setupConfig, new DatabaseSetupOptions { DatabaseSslMode = SslMode.Disable, ToolVersion = "0.1.0" }, CancellationToken.None);
		await Assert.That(warning).IsNull();

		var runtimeDataTarget = new DatabaseTarget(container.Hostname, port, dataDb, runtimeRole, SslMode.Disable);
		var runtimeControlTarget = new DatabaseTarget(container.Hostname, port, controlDb, runtimeRole, SslMode.Disable);
		await using var runtimeData = HostedDatabase.Create(runtimeDataTarget, setupConfig.Runtime);
		await using var runtimeControl = HostedDatabase.Create(runtimeControlTarget, setupConfig.Runtime);

		// Confirm the shared DatabaseSetup applied NOCREATEDB, NOBYPASSRLS, and forced PostgreSQL RLS.
		await Assert.That(await PostgresRuntimeRole.IsRestrictedAsync(runtimeData)).IsTrue();
		await Assert.That(await PostgresControlRuntimeRole.IsRestrictedAsync(runtimeControl)).IsTrue();

		var auth = LocalLoopbackAuthProvider.Enable("local-owner");
		var control = new PostgresControlStore(
			runtimeControl,
			dataDb,
			new ControlStoreOptions(AccessApprovalMode.Auto, BootstrapAdminSubject: auth.DefaultIdentity.UserName));
		var registration = new DedicatedTenantRegistration(
			control,
			runtimeData,
			controlDb,
			dataDb,
			db => HostedDatabase.Create(runtimeDataTarget with { Database = db }, setupConfig.Runtime));
		await using var router = new HostedTenantRouter(
			control,
			TenantDatabase.On(runtimeData),
			db => TenantDatabase.On(HostedDatabase.Create(runtimeDataTarget with { Database = db }, setupConfig.Runtime)));

		await using var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = auth,
			TenantRouter = router,
			TenantAdministration = new HostedTenantAdministration(control, registration.RegisterAsync),
			DataSource = runtimeData,
			Stores = router.Routed.Stores,
			ThemeStore = router.Routed.ThemeStore,
			ToolVersion = "0.1.0",
			ListenAddress = IPAddress.Loopback,
			ListenPort = 0,
		});

		using var client = new HttpClient { BaseAddress = host.Url };

		// 1. Loopback without header authenticates as OS user with Logbook.Admin and gets an automatic personal tenant.
		var ownerCreatePersonalProject = await RpcAsync(client, "createProject", new { }, project: "owner-personal");
		await Assert.That(ownerCreatePersonalProject.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ownerCreatePersonalProject.Error).IsNull();

		// 2. Built-in (alice, bob) and custom (charlie) Dev users each get their own isolated personal tenant and non-admin instance role.
		var aliceCreatePersonal = await RpcAsync(client, "createProject", new { }, devUser: "alice", project: "alice-personal");
		var charlieCreatePersonal = await RpcAsync(client, "createProject", new { }, devUser: "charlie", project: "charlie-personal");
		await Assert.That(aliceCreatePersonal.Error).IsNull();
		await Assert.That(charlieCreatePersonal.Error).IsNull();

		var ownerProjects = await RpcAsync(client, "getProjectDiscovery", new { });
		var aliceProjects = await RpcAsync(client, "getProjectDiscovery", new { }, devUser: "alice");
		await Assert.That(ownerProjects.Body).Contains("owner-personal").And.DoesNotContain("alice-personal").And.DoesNotContain("charlie-personal");
		await Assert.That(aliceProjects.Body).Contains("alice-personal").And.DoesNotContain("owner-personal").And.DoesNotContain("charlie-personal");

		// 3. Only the OS user (Logbook.Admin) can create a shared tenant; Dev users are non-admin and get 403.
		var aliceCreateShared = await PostJsonAsync(client, "/api/tenants/create", new { slug = "forbidden-team", displayName = "Forbidden" }, devUser: "alice");
		await Assert.That(aliceCreateShared.Status).IsEqualTo(HttpStatusCode.Forbidden);

		var ownerCreateShared = await PostJsonAsync(client, "/api/tenants/create", new { slug = "shared-team", displayName = "Shared Team" });
		await Assert.That(ownerCreateShared.Status).IsEqualTo(HttpStatusCode.OK).Because(ownerCreateShared.Body);
		var sharedTenantId = JsonElement.Parse(ownerCreateShared.Body).GetProperty("id").GetString()!;

		// 4. OS user adds alice as reader and bob as writer; HostedTenantRouter enforces per-tenant roles.
		var addAlice = await PostJsonAsync(client, "/api/tenants/members/add", new { tenant = sharedTenantId, role = "reader", member = new { emailOrUpn = "alice@dev.local.agent-logbook" } });
		var addBob = await PostJsonAsync(client, "/api/tenants/members/add", new { tenant = sharedTenantId, role = "writer", member = new { emailOrUpn = "bob@dev.local.agent-logbook" } });
		await Assert.That(addAlice.Status).IsEqualTo(HttpStatusCode.OK).Because(addAlice.Body);
		await Assert.That(addBob.Status).IsEqualTo(HttpStatusCode.OK).Because(addBob.Body);

		var bobWrite = await RpcAsync(client, "createProject", new { }, devUser: "bob", tenant: "shared-team", project: "shared-proj");
		var aliceRead = await RpcAsync(client, "getProjectDiscovery", new { }, devUser: "alice", tenant: "shared-team");
		var aliceWrite = await RpcAsync(client, "createProject", new { }, devUser: "alice", tenant: "shared-team", project: "nope");
		var charlieRead = await RpcAsync(client, "getProjectDiscovery", new { }, devUser: "charlie", tenant: "shared-team");

		await Assert.That(bobWrite.Error).IsNull();
		await Assert.That(aliceRead.Body).Contains("shared-proj");
		await Assert.That(aliceWrite.Error).IsEqualTo("This change requires the writer role in this tenant.");
		await Assert.That(charlieRead.Status).IsEqualTo(HttpStatusCode.Forbidden);
	}

	private static async Task<(HttpStatusCode Status, string Body, string? Error)> RpcAsync(
		HttpClient client, string method, object parameters, string? devUser = null, string? tenant = null, string? project = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = new StringContent(
				JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
				Encoding.UTF8,
				"application/json"),
		};
		if (devUser is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.DevUserHeader, devUser);
		}

		if (tenant is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, tenant);
		}

		if (project is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.ProjectIdentityHeader, project);
		}

		using var response = await client.SendAsync(request);
		var body = await response.Content.ReadAsStringAsync();
		string? error = null;
		if (response.StatusCode == HttpStatusCode.OK)
		{
			using var doc = JsonDocument.Parse(body);
			if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
			{
				error = err.GetProperty("message").GetString();
			}
		}

		return (response.StatusCode, body, error);
	}

	private static async Task<(HttpStatusCode Status, string Body)> PostJsonAsync(
		HttpClient client, string path, object payload, string? devUser = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, path)
		{
			Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
		};
		if (devUser is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.DevUserHeader, devUser);
		}

		using var response = await client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}
}
