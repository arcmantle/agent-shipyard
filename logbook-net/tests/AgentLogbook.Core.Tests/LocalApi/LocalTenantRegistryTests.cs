using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.Tests.LocalApi;

public class LocalTenantRegistryTests
{
	private static ShipyardLogbookFolder FolderIn(string shipyard) =>
		ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? shipyard : null, shipyard).EnsureExists();

	private static ShipyardLogbookFolder NewFolder() => FolderIn(Directory.CreateTempSubdirectory("logbook-tenant-reg-").FullName);

	[Test]
	public async Task Missing_settings_file_or_missing_tenants_property_contains_only_default()
	{
		var noFile = NewFolder();
		var noTenants = NewFolder();
		File.WriteAllText(noTenants.SettingsFile, """{ "postgresUrl": "postgres://u:p@127.0.0.1:5432/base_db" }""");

		foreach (var folder in new[] { noFile, noTenants })
		{
			var registry = LocalTenantRegistry.Read(folder, "base_db");

			await Assert.That(registry.Tenants.Count).IsEqualTo(1);
			await Assert.That(registry.Default).IsEqualTo(new LocalTenantEntry(LocalTenantRegistry.DefaultTenantName, "base_db"));
			await Assert.That(registry.TryGet("default", out var found)).IsTrue();
			await Assert.That(found!.Database).IsEqualTo("base_db");
			await Assert.That(registry.TryGet("work", out _)).IsFalse();
		}
	}

	[Test]
	public async Task Valid_tenants_list_registers_each_tenant_alongside_default()
	{
		var folder = NewFolder();
		File.WriteAllText(folder.SettingsFile, """
			{
				"tenants": [
					{ "name": "work", "database": "agent_logbook_work" },
					{ "name": "team-2", "database": "agent_logbook_team_2" }
				]
			}
			""");

		var registry = LocalTenantRegistry.Read(folder, "agent_logbook");

		await Assert.That(registry.Tenants).IsEquivalentTo([
			new LocalTenantEntry("default", "agent_logbook"),
			new LocalTenantEntry("work", "agent_logbook_work"),
			new LocalTenantEntry("team-2", "agent_logbook_team_2"),
		]);
		await Assert.That(registry.TryGet("work", out var work)).IsTrue();
		await Assert.That(work!.Database).IsEqualTo("agent_logbook_work");
	}

	[Test]
	[Arguments("""{ "tenants": "work" }""")]
	[Arguments("""{ "tenants": [ 1 ] }""")]
	[Arguments("""{ "tenants": [ { "name": "", "database": "db" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "work", "database": "" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "default", "database": "other_db" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "Work", "database": "db" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "my_work", "database": "db" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "my work", "database": "db" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "abcdefghijklmnopqrstuvwxyz0123456", "database": "db" } ] }""")]
	[Arguments("""{ "tenants": [ { "name": "work", "database": "db1" }, { "name": "work", "database": "db2" } ] }""")]
	public async Task Invalid_tenants_configuration_throws_settings_exception(string json)
	{
		var folder = NewFolder();
		File.WriteAllText(folder.SettingsFile, json);

		var exception = await Assert.That(() => LocalTenantRegistry.Read(folder, "agent_logbook"))
			.Throws<LocalPostgresSettingsException>();

		await Assert.That(exception!.Message).Contains(folder.SettingsFile);
	}

	[Test]
	public async Task WithDatabase_keeps_server_and_credentials_and_changes_only_the_database()
	{
		var baseConnection = LocalPostgresConnection.Parse("postgres://u:pw@127.0.0.1:54329/agent_logbook");

		var other = baseConnection.WithDatabase("agent_logbook_work");

		await Assert.That(other.Host).IsEqualTo("127.0.0.1");
		await Assert.That(other.Port).IsEqualTo(54329);
		await Assert.That(other.Username).IsEqualTo("u");
		await Assert.That(other.Password).IsEqualTo("pw");
		await Assert.That(other.Database).IsEqualTo("agent_logbook_work");
		await Assert.That(() => baseConnection.WithDatabase("  ")).Throws<ArgumentException>();
	}

	[Test]
	[Arguments("work", true, null)]
	[Arguments("team-2", true, null)]
	[Arguments("a1234567890123456789012345678901", true, null)]
	[Arguments("", false, "empty")]
	[Arguments("default", false, "reserved")]
	[Arguments("Work", false, "lowercase")]
	[Arguments("my_work", false, "lowercase")]
	[Arguments("abcdefghijklmnopqrstuvwxyz0123456", false, "32")]
	public async Task TryValidateTenantName_checks_format_length_and_reserved_default(string name, bool expectedValid, string? expectedMessageFragment)
	{
		var valid = LocalTenantRegistry.TryValidateTenantName(name, out var error);

		await Assert.That(valid).IsEqualTo(expectedValid);
		if (expectedValid)
		{
			await Assert.That(error).IsNull();
			await Assert.That(LocalTenantRegistry.DatabaseNameFor(name)).IsEqualTo($"agent_logbook_{name}");
		}
		else
		{
			await Assert.That(error).IsNotNull();
			await Assert.That(error!).Contains(expectedMessageFragment!);
		}
	}

	[Test]
	public async Task Add_persists_entry_preserves_other_settings_and_rejects_duplicate()
	{
		var folder = NewFolder();
		File.WriteAllText(folder.SettingsFile, """{ "postgresUrl": "postgres://u:p@127.0.0.1:5432/base_db" }""");

		LocalTenantRegistry.Add(folder, new LocalTenantEntry("work", "agent_logbook_work"));
		LocalTenantRegistry.Add(folder, new LocalTenantEntry("team-2", "agent_logbook_team-2"));

		var selection = LocalPostgresSelection.Select(_ => null, folder);
		var registry = LocalTenantRegistry.Read(folder, selection.Connection.Database);

		await Assert.That(selection.Connection.Database).IsEqualTo("base_db");
		await Assert.That(registry.Tenants).IsEquivalentTo([
			new LocalTenantEntry("default", "base_db"),
			new LocalTenantEntry("work", "agent_logbook_work"),
			new LocalTenantEntry("team-2", "agent_logbook_team-2"),
		]);

		await Assert.That(() => LocalTenantRegistry.Add(folder, new LocalTenantEntry("work", "agent_logbook_work")))
			.Throws<LocalPostgresSettingsException>();
	}

	[Test]
	public async Task Remove_unregisters_tenant_preserves_other_settings_and_refuses_default_or_missing()
	{
		var folder = NewFolder();
		File.WriteAllText(folder.SettingsFile, """{ "postgresUrl": "postgres://u:p@127.0.0.1:5432/base_db" }""");
		LocalTenantRegistry.Add(folder, new LocalTenantEntry("work", "agent_logbook_work"));
		LocalTenantRegistry.Add(folder, new LocalTenantEntry("team-2", "agent_logbook_team-2"));

		var removed = LocalTenantRegistry.Remove(folder, "work");

		await Assert.That(removed).IsEqualTo(new LocalTenantEntry("work", "agent_logbook_work"));
		var selection = LocalPostgresSelection.Select(_ => null, folder);
		var registry = LocalTenantRegistry.Read(folder, selection.Connection.Database);
		await Assert.That(selection.Connection.Database).IsEqualTo("base_db");
		await Assert.That(registry.Tenants).IsEquivalentTo([
			new LocalTenantEntry("default", "base_db"),
			new LocalTenantEntry("team-2", "agent_logbook_team-2"),
		]);

		await Assert.That(() => LocalTenantRegistry.Remove(folder, "default"))
			.Throws<LocalPostgresSettingsException>();
		await Assert.That(() => LocalTenantRegistry.Remove(folder, "work"))
			.Throws<LocalPostgresSettingsException>();
	}
}
