using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tests;

/// <summary>A provider that knows the display name of the user makes the host register the name in the user directory of the tenant.</summary>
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
		var stores = new FakeStores();
		stores.Entity
			.On("UpsertUserAsync", _ => Wire.Read<UserDirectoryRecord>("""{"authenticationSubject":"entra:alice"}"""))
			.Returns("ListUsersAsync", Array.Empty<UserDirectoryRecord>());
		await using var host = await TestApi.StartAsync(stores, auth: new NamedProvider(displayName));

		await TestApi.ResultAsync(host, ProjectReadRpc.ListUsersMethod);

		var upserts = stores.Entity.CallsTo("UpsertUserAsync");
		if (expected is null)
		{
			await Assert.That(upserts).IsEmpty();
			return;
		}

		await Assert.That(upserts.Count).IsEqualTo(1);
		await Assert.That(upserts[0].Arguments[0]).IsEqualTo("tenant-a");
		await Assert.That(upserts[0].Arguments[2]).IsEqualTo("entra:alice");
		await Assert.That(upserts[0].Arguments[3]).IsEqualTo(expected);
	}
}
