using System.Diagnostics;
using AgentLogbook.Api.Setup;

namespace AgentLogbook.ProductionApi.Tests;

public class ProductionSettingsTests
{
	private const string Uuid = "11111111-1111-4111-8111-111111111111";
	private const string Other = "22222222-2222-4222-8222-222222222222";

	private static Dictionary<string, string?> Valid() => new()
	{
		["DATABASE_URL"] = "postgres://agent_logbook_runtime@db.example.postgres.database.azure.com/agent_logbook_data?sslmode=verify-full",
		["CONTROL_DATABASE_URL"] = "postgres://agent_logbook_runtime@db.example.postgres.database.azure.com/agent_logbook_control?sslmode=verify-full",
		["DATABASE_MANAGED_IDENTITY_CLIENT_ID"] = Uuid,
		["OIDC_ISSUER"] = TestIds.Issuer,
		["OIDC_AUDIENCE"] = TestIds.Audience,
		["OIDC_CLIENT_ID"] = TestIds.ClientId,
		["OIDC_SCOPES"] = TestIds.Scopes,
	};

	private static ProductionSettings Parse(Dictionary<string, string?> environment) => ProductionSettings.Parse(name => environment.GetValueOrDefault(name));

	[Test]
	public async Task The_deployment_defaults_are_port_8080_all_addresses_ten_seconds_and_sub_subject_claim()
	{
		var settings = Parse(Valid());

		await Assert.That(settings.Port).IsEqualTo(8080);
		await Assert.That(settings.Host.ToString()).IsEqualTo("0.0.0.0");
		await Assert.That(settings.ShutdownTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
		await Assert.That(settings.Database).IsEqualTo(new DatabaseTarget("db.example.postgres.database.azure.com", 5432, "agent_logbook_data", "agent_logbook_runtime"));
		await Assert.That(settings.ControlDatabase).IsEqualTo(settings.Database with { Database = "agent_logbook_control" });
		await Assert.That(settings.Oidc.Issuer).IsEqualTo(TestIds.Issuer);
		await Assert.That(settings.Oidc.Audience).IsEqualTo(TestIds.Audience);
		await Assert.That(settings.Oidc.ClientId).IsEqualTo(TestIds.ClientId);
		await Assert.That(settings.Oidc.CliClientId).IsNull();
		await Assert.That(settings.Oidc.EffectiveCliClientId).IsEqualTo(TestIds.ClientId);
		await Assert.That(settings.Oidc.Scopes).IsEquivalentTo(["openid", "profile", "email"]);
		await Assert.That(settings.Oidc.SubjectClaim).IsEqualTo("sub");
		await Assert.That(settings.Setup).IsNull();
	}

	[Test]
	public async Task Optional_oidc_cli_client_id_and_subject_claim_override_the_defaults()
	{
		var environment = Valid();
		environment["OIDC_CLI_CLIENT_ID"] = TestIds.CliClientId;
		environment["OIDC_SUBJECT_CLAIM"] = "oid";

		var settings = Parse(environment);

		await Assert.That(settings.Oidc.CliClientId).IsEqualTo(TestIds.CliClientId);
		await Assert.That(settings.Oidc.EffectiveCliClientId).IsEqualTo(TestIds.CliClientId);
		await Assert.That(settings.Oidc.SubjectClaim).IsEqualTo("oid");
	}

	[Test]
	[Arguments("DATABASE_URL")]
	[Arguments("CONTROL_DATABASE_URL")]
	[Arguments("DATABASE_MANAGED_IDENTITY_CLIENT_ID")]
	[Arguments("OIDC_ISSUER")]
	[Arguments("OIDC_AUDIENCE")]
	[Arguments("OIDC_CLIENT_ID")]
	[Arguments("OIDC_SCOPES")]
	public async Task A_missing_required_setting_stops_the_host_and_names_the_setting(string name)
	{
		var environment = Valid();
		environment.Remove(name);

		var error = Assert.Throws<ProductionSettingsException>(() => Parse(environment));

		await Assert.That(error.Setting).IsEqualTo(name);
		await Assert.That(error.Message).IsEqualTo($"Invalid production configuration: {name}");
	}

	[Test]
	[Arguments("DATABASE_URL", "postgres://user:secret@db/agent_logbook?sslmode=verify-full")]
	[Arguments("DATABASE_URL", "postgres://user@db/agent_logbook")]
	[Arguments("DATABASE_URL", "postgres://user@db/agent_logbook?sslmode=require")]
	[Arguments("DATABASE_URL", "postgres://user@db/agent_logbook?sslmode=verify-full&application_name=x")]
	[Arguments("DATABASE_URL", "postgres://db/agent_logbook?sslmode=verify-full")]
	[Arguments("DATABASE_URL", "postgres://user@db?sslmode=verify-full")]
	[Arguments("DATABASE_URL", "mysql://user@db/agent_logbook?sslmode=verify-full")]
	[Arguments("CONTROL_DATABASE_URL", "postgres://agent_logbook_runtime:secret@db.example.postgres.database.azure.com/agent_logbook_control?sslmode=verify-full")]
	[Arguments("CONTROL_DATABASE_URL", "postgres://agent_logbook_runtime@db.example.postgres.database.azure.com/agent_logbook_control?sslmode=require")]
	// The control database is another database on the server of the data database, with the same runtime role.
	[Arguments("CONTROL_DATABASE_URL", "postgres://agent_logbook_runtime@db.example.postgres.database.azure.com/agent_logbook_data?sslmode=verify-full")]
	[Arguments("CONTROL_DATABASE_URL", "postgres://agent_logbook_runtime@other.example.postgres.database.azure.com/agent_logbook_control?sslmode=verify-full")]
	[Arguments("CONTROL_DATABASE_URL", "postgres://agent_logbook_runtime@db.example.postgres.database.azure.com:5433/agent_logbook_control?sslmode=verify-full")]
	[Arguments("CONTROL_DATABASE_URL", "postgres://other_runtime@db.example.postgres.database.azure.com/agent_logbook_control?sslmode=verify-full")]
	[Arguments("DATABASE_MANAGED_IDENTITY_CLIENT_ID", "not-a-guid")]
	[Arguments("OIDC_ISSUER", "")]
	[Arguments("OIDC_ISSUER", "http://auth.example.test")]
	[Arguments("OIDC_ISSUER", "https://auth.example.test?foo=bar")]
	[Arguments("OIDC_ISSUER", "https://auth.example.test#frag")]
	[Arguments("OIDC_ISSUER", "https://user:secret@auth.example.test")]
	[Arguments("OIDC_AUDIENCE", "")]
	[Arguments("OIDC_AUDIENCE", "two words")]
	[Arguments("OIDC_CLIENT_ID", "")]
	[Arguments("OIDC_CLIENT_ID", "bad client")]
	[Arguments("OIDC_CLI_CLIENT_ID", "   ")]
	[Arguments("OIDC_CLI_CLIENT_ID", "bad cli")]
	[Arguments("OIDC_SCOPES", "")]
	[Arguments("OIDC_SCOPES", "   ")]
	[Arguments("OIDC_SUBJECT_CLAIM", "   ")]
	[Arguments("OIDC_SUBJECT_CLAIM", "bad claim")]
	[Arguments("HOST", "example.com")]
	[Arguments("PORT", "65536")]
	[Arguments("PORT", "-1")]
	[Arguments("PORT", "80a")]
	[Arguments("SHUTDOWN_TIMEOUT_MS", "0")]
	[Arguments("SHUTDOWN_TIMEOUT_MS", "30001")]
	[Arguments("SHUTDOWN_TIMEOUT_MS", "soon")]
	[Arguments("DATABASE_SETUP_CONFIG", "not json")]
	[Arguments("DATABASE_SETUP_CONFIG", "[]")]
	[Arguments("DATABASE_SETUP_CONFIG", "{}")]
	public async Task A_wrong_setting_stops_the_host_without_printing_its_value(string name, string value)
	{
		var environment = Valid();
		environment[name] = value;

		var error = Assert.Throws<ProductionSettingsException>(() => Parse(environment));

		await Assert.That(error.Setting).IsEqualTo(name);
		await Assert.That(error.Message).DoesNotContain("secret");
		if (value.Length > 3)
		{
			await Assert.That(error.Message).DoesNotContain(value);
		}
	}

	private static Dictionary<string, string?> ValidPassword(string setupPassword = "\"password\":\"setup-secret\",", string migrationPassword = "") => new()
	{
		["DATABASE_URL"] = "postgres://agent_logbook_runtime@postgres/agent_logbook?sslmode=require",
		["CONTROL_DATABASE_URL"] = "postgres://agent_logbook_runtime@postgres/agent_logbook_control?sslmode=require",
		["DATABASE_PASSWORD"] = "runtime-secret",
		["DATABASE_MIGRATION_PASSWORD"] = "migration-secret",
		["DATABASE_SETUP_CONFIG"] = $$$"""
			{"database_url":"postgres://postgres/agent_logbook?sslmode=disable","owner_role":"agent_logbook_owner",
			"identities":{
			"setup":{{{{setupPassword}}}"role":"postgres"},
			"runtime":{"role":"agent_logbook_runtime"},
			"migration":{{{{migrationPassword}}}"role":"agent_logbook_migration"} }
			}
			""",
		["OIDC_ISSUER"] = TestIds.Issuer,
		["OIDC_AUDIENCE"] = TestIds.Audience,
		["OIDC_CLIENT_ID"] = TestIds.ClientId,
		["OIDC_SCOPES"] = TestIds.Scopes,
	};

	[Test]
	public async Task Password_mode_takes_each_password_from_its_field_or_variable_and_never_prints_one()
	{
		var settings = Parse(ValidPassword());

		await Assert.That(settings.Database.SslMode).IsEqualTo(Npgsql.SslMode.Require);
		await Assert.That(settings.ControlDatabase.Database).IsEqualTo("agent_logbook_control");
		await Assert.That(settings.Setup!.Target.SslMode).IsEqualTo(Npgsql.SslMode.Disable);
		await Assert.That(settings.Setup.ControlTarget).IsEqualTo(settings.Setup.Target with { Database = "agent_logbook_control" });
		await Assert.That(settings.Setup.Setup.Password!.Value).IsEqualTo("setup-secret");
		await Assert.That(settings.Setup.Runtime.Password!.Value).IsEqualTo("runtime-secret");
		await Assert.That(settings.Setup.Migration.Password!.Value).IsEqualTo("migration-secret");
		await Assert.That(settings.ToString()).DoesNotContain("secret");
	}

	[Test]
	[Arguments("DATABASE_PASSWORD", "", "DATABASE_PASSWORD")]
	[Arguments("DATABASE_PASSWORD", null, "DATABASE_PASSWORD")]
	[Arguments("DATABASE_MANAGED_IDENTITY_CLIENT_ID", Uuid, "DATABASE_PASSWORD")]
	[Arguments("DATABASE_URL", "postgres://agent_logbook_runtime:url-secret@postgres/agent_logbook?sslmode=require", "DATABASE_URL")]
	[Arguments("CONTROL_DATABASE_URL", "postgres://agent_logbook_runtime:url-secret@postgres/agent_logbook_control?sslmode=require", "CONTROL_DATABASE_URL")]
	[Arguments("DATABASE_URL", "postgres://agent_logbook_runtime@postgres/agent_logbook?sslmode=prefer", "DATABASE_URL")]
	[Arguments("DATABASE_MIGRATION_PASSWORD", null, "DATABASE_MIGRATION_PASSWORD")]
	[Arguments("DATABASE_MIGRATION_PASSWORD", "runtime-secret", "DATABASE_SETUP_CONFIG")]
	[Arguments("DATABASE_SETUP_PASSWORD", "other-secret", "DATABASE_SETUP_CONFIG")]
	public async Task A_wrong_password_mode_setting_is_named_without_any_password(string name, string? value, string setting)
	{
		var environment = ValidPassword();
		environment[name] = value;

		var error = Assert.Throws<ProductionSettingsException>(() => Parse(environment));

		await Assert.That(error.Message).IsEqualTo($"Invalid production configuration: {setting}");
		await Assert.That(error.ToString()).DoesNotContain("secret");
	}

	[Test]
	public async Task The_setup_configuration_must_match_the_runtime_identity_and_database()
	{
		string Setup(string runtimeRole = "agent_logbook_runtime", string runtimeClient = Uuid, string database = "agent_logbook_data") => $$$"""
			{"database_url":"postgres://db.example.postgres.database.azure.com/{{{database}}}?sslmode=verify-full","tenant_id":"{{{Other}}}","owner_role":"agent_logbook_owner",
			"identities":{
			"setup":{"client_id":"aaaaaaaa-0000-4000-8000-000000000001","principal_id":"aaaaaaaa-0000-4000-8000-000000000002","role":"setup-identity"},
			"runtime":{"client_id":"{{{runtimeClient}}}","principal_id":"aaaaaaaa-0000-4000-8000-000000000003","role":"{{{runtimeRole}}}"},
			"migration":{"client_id":"aaaaaaaa-0000-4000-8000-000000000004","principal_id":"aaaaaaaa-0000-4000-8000-000000000005","role":"agent_logbook_migration"} }
			}
			""";

		var good = Valid();
		good["DATABASE_SETUP_CONFIG"] = Setup();
		await Assert.That(Parse(good).Setup!.Migration.Role).IsEqualTo("agent_logbook_migration");

		foreach (var wrong in new[] { Setup(runtimeRole: "other_runtime"), Setup(runtimeClient: "aaaaaaaa-0000-4000-8000-000000000009"), Setup(database: "logbook") })
		{
			var environment = Valid();
			environment["DATABASE_SETUP_CONFIG"] = wrong;
			Assert.Throws<ProductionSettingsException>(() => Parse(environment));
		}
	}

	[Test]
	public async Task The_executable_exits_with_code_2_on_setup_only_without_a_setup_configuration()
	{
		var environment = Valid();
		environment["PORT"] = "0";

		var (exitCode, _, error) = await ProductionExecutable.RunAsync(environment, "--setup-only");

		await Assert.That(exitCode).IsEqualTo(2);
		await Assert.That(error.Trim()).IsEqualTo("Invalid production configuration: DATABASE_SETUP_CONFIG");
	}

	[Test]
	public async Task The_executable_exits_with_code_2_and_names_the_setting_when_one_is_missing()
	{
		var dll = Path.Combine(AppContext.BaseDirectory, "AgentLogbook.ProductionApi.dll");
		var start = new ProcessStartInfo("dotnet", [dll]) { RedirectStandardError = true, RedirectStandardOutput = true };
		start.Environment.Remove("DATABASE_URL");
		start.Environment.Remove("CONTROL_DATABASE_URL");
		start.Environment["OIDC_ISSUER"] = "https://secret-value.example.test";
		using var process = Process.Start(start)!;
		var error = await process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync();

		await Assert.That(process.ExitCode).IsEqualTo(2);
		await Assert.That(error.Trim()).IsEqualTo("Invalid production configuration: DATABASE_URL");
	}
}
