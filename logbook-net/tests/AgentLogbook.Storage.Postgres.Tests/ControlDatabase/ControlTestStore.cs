using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

/// <summary>A control store on its own initialized control database, connected as the least-privilege runtime role.</summary>
internal sealed record ControlTestStore(TestDatabase Database, PostgresControlStore Store)
{
	internal static async Task<ControlTestStore> CreateAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await using (var migration = database.Migration())
		{
			await PostgresControlSchemaInitializer.InitializeAsync(migration, PostgresFixture.Roles);
		}

		return new ControlTestStore(database, new PostgresControlStore(database.Runtime()));
	}

	internal async Task<ControlUser> SignInAsync(string name) =>
		(await Store.SignInAsync(Identity(name))).User;

	internal static SignInIdentity Identity(string name) =>
		new($"oid-{name}", name, $"{name}@example.com", $"{name}@upn.example.com");
}
