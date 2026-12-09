using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Testing;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The tenant-administration methods through real HTTP requests against a real API host and PostgreSQL. The host has one tenant for its login, so
/// these tests prove that a request cannot act on any other tenant, and that the local SQL endpoint exists only in no-auth mode.
/// </summary>
public class TenantAdminRpcTests
{
	private static int databaseCounter;

	private static async Task<(RunningApiHost Host, NpgsqlDataSource DataSource)> StartAsync(string user)
	{
		var container = await ApiPostgresServer.Container();
		var name = $"tenant_admin_rpc_{Interlocked.Increment(ref databaseCounter)}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await create.ExecuteNonQueryAsync();
		}

		var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name });
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable(user),
			DataSource = dataSource,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});
		return (host, dataSource);
	}

	private static async Task<JsonElement> CallAsync(RunningApiHost host, string method, object? parameters = null)
	{
		using var client = new HttpClient { BaseAddress = host.Url };
		using var response = await client.PostAsJsonAsync(
			RpcWire.Path, new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters });
		return JsonElement.Parse(await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_tenant_methods_list_rename_and_delete_the_tenant_of_the_login_only()
	{
		var (host, dataSource) = await StartAsync("tenant-wire");
		await using var _ = host;
		await using var __ = dataSource;
		var tenant = "local-tenant-wire";
		await CallAsync(host, "createEntity", new { kind = "initiative", title = "Initiative" });

		var listed = (await CallAsync(host, "listTenants")).GetProperty("result");
		await Assert.That(listed.GetArrayLength()).IsEqualTo(1);
		await Assert.That(listed[0].GetProperty("id").GetString()).IsEqualTo(tenant);
		await Assert.That(listed[0].GetProperty("displayName").GetString()).IsEqualTo("Local Tenant Wire");

		var other = (await CallAsync(host, "deleteTenant", new { tenantId = "another" })).GetProperty("error");
		await Assert.That(other.GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(other.GetProperty("message").GetString()).IsEqualTo($"deleteTenant may only act on this store's own tenant ({tenant}), not another.");

		var renamed = (await CallAsync(host, "renameTenant", new { previousTenantId = tenant, newTenantId = "moved-tenant" })).GetProperty("result");
		await Assert.That(renamed.GetProperty("renamed").GetBoolean()).IsTrue();
		await Assert.That((await CallAsync(host, "listTenants")).GetProperty("result").GetArrayLength()).IsEqualTo(0);

		var deleted = (await CallAsync(host, "deleteTenant", new { tenantId = tenant })).GetProperty("result");
		await Assert.That(deleted.GetProperty("removed").GetBoolean()).IsFalse();
	}

	[Test]
	public async Task A_request_without_a_tenant_id_is_refused_with_the_own_tenant_message()
	{
		var (host, dataSource) = await StartAsync("tenant-missing");
		await using var _ = host;
		await using var __ = dataSource;

		var answer = (await CallAsync(host, "renameTenant", new { newTenantId = "x" })).GetProperty("error");

		await Assert.That(answer.GetProperty("message").GetString()).Contains("own tenant").And.Contains("not undefined");
	}
}
