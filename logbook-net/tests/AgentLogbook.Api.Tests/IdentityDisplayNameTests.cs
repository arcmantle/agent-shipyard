using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>A provider that knows the display name of the user gets the name into the user directory of the tenant.</summary>
public class IdentityDisplayNameTests
{
	private sealed class NamedProvider(string? displayName) : IAuthProvider
	{
		public object Metadata => new { provider = "test" };

		public bool RequiresLoopback => true;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) =>
			ValueTask.FromResult<ApiIdentity?>(new ApiIdentity("tenant-a", "entra:alice", displayName));
	}

	[Test]
	[Arguments("Alice", "Alice")]
	[Arguments(null, null)]
	[Arguments("   ", null)]
	public async Task The_display_name_of_the_identity_reaches_the_user_directory(string? displayName, string? expected)
	{
		var container = await ApiPostgresServer.Container();
		var database = $"display_name_{Guid.NewGuid():N}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
			await create.ExecuteNonQueryAsync();
		}

		await using var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = database });
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		await using var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = new NamedProvider(displayName),
			DataSource = dataSource,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});

		using var client = new HttpClient { BaseAddress = host.Url };
		using var response = await client.PostAsJsonAsync(
			RpcWire.Path,
			new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = ProjectReadRpc.ListUsersMethod, ["params"] = null });
		var users = JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("result");

		if (expected is null)
		{
			await Assert.That(users.GetArrayLength()).IsEqualTo(0);
			return;
		}

		await Assert.That(users.GetArrayLength()).IsEqualTo(1);
		await Assert.That(users[0].GetProperty("authenticationSubject").GetString()).IsEqualTo("entra:alice");
		await Assert.That(users[0].GetProperty("displayName").GetString()).IsEqualTo(expected);
	}
}
