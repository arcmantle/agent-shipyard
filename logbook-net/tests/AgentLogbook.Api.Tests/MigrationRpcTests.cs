using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Testing;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The migration-bundle methods through real HTTP requests against a real API host and PostgreSQL.</summary>
public class MigrationRpcTests
{
	private static int databaseCounter;

	private static async Task<(RunningApiHost Host, NpgsqlDataSource DataSource)> StartAsync()
	{
		var container = await ApiPostgresServer.Container();
		var name = $"migration_rpc_{Interlocked.Increment(ref databaseCounter)}";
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
			AuthProvider = LocalNoAuthProvider.Enable("migration-wire"),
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
	public async Task The_export_has_the_wire_sections_and_the_import_returns_the_counts_of_the_export()
	{
		var (source, sourceData) = await StartAsync();
		var (target, targetData) = await StartAsync();
		await using var sourceScope = source;
		await using var sourceDataScope = sourceData;
		await using var targetScope = target;
		await using var targetDataScope = targetData;
		await CallAsync(source, "createEntity", new { kind = "initiative", title = "Wire", body = "One" });
		var exported = (await CallAsync(source, MigrationRpc.ExportMigrationBundleMethod)).GetProperty("result");
		var counts = (await CallAsync(source, MigrationRpc.CountMigrationRecordsMethod)).GetProperty("result");

		var imported = (await CallAsync(target, MigrationRpc.ImportMigrationBundleMethod, new { bundle = exported })).GetProperty("result");
		var again = await CallAsync(target, MigrationRpc.ImportMigrationBundleMethod, new { bundle = exported });

		await Assert.That(exported.EnumerateObject().Select(property => property.Name).Order().ToArray())
			.IsEquivalentTo(["chains", "instructions", "issueBreakdownDrafts", "projectSettings", "relations"]);
		await Assert.That(exported.GetProperty("instructions").EnumerateObject().Select(property => property.Name).Order().ToArray())
			.IsEquivalentTo(["history", "overrides", "personalFragments"]);
		await Assert.That(imported.GetRawText()).IsEqualTo(counts.GetRawText());
		await Assert.That(counts.GetProperty("entities").GetInt32()).IsGreaterThanOrEqualTo(3);
		await Assert.That(again.GetProperty("error").GetProperty("message").GetString())
			.IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
	}

	[Test]
	public async Task The_personal_instructions_of_the_login_move_with_the_bundle_and_count()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var body = "Use short sentences.\n";
		var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body)));
		var bundle = new
		{
			chains = new { entities = Array.Empty<object>(), contexts = Array.Empty<object>(), contextTerms = Array.Empty<object>(), issueComments = Array.Empty<object>(), planEntries = Array.Empty<object>(), users = Array.Empty<object>() },
			relations = Array.Empty<object>(),
			issueBreakdownDrafts = Array.Empty<object>(),
			projectSettings = Array.Empty<object>(),
			instructions = new
			{
				overrides = new[] { new { itemKey = "skill/example", kind = "skill", body, revision = 2, contentHash = hash, defaultVersion = "1.0.0" } },
				personalFragments = new[] { new { itemKey = "fragment/note", body, revision = 1, contentHash = hash, removed = false } },
				history = new[] { new { itemKey = "skill/example", kind = "skill", body, revision = 2, contentHash = hash, defaultVersion = "1.0.0", isDefault = false } },
			},
		};

		var imported = (await CallAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { bundle })).GetProperty("result");
		var counts = (await CallAsync(host, MigrationRpc.CountMigrationRecordsMethod)).GetProperty("result");
		var exported = (await CallAsync(host, MigrationRpc.ExportMigrationBundleMethod)).GetProperty("result").GetProperty("instructions");
		var again = await CallAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { bundle });

		await Assert.That(imported.GetProperty("instructionOverrides").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("instructionPersonalFragments").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("instructionHistory").GetInt32()).IsEqualTo(1);
		await Assert.That(counts.GetRawText()).IsEqualTo(imported.GetRawText());
		await Assert.That(exported.GetProperty("overrides")[0].GetProperty("body").GetString()).IsEqualTo(body);
		await Assert.That(exported.GetProperty("personalFragments")[0].GetProperty("itemKey").GetString()).IsEqualTo("fragment/note");
		await Assert.That(exported.GetProperty("history").GetArrayLength()).IsEqualTo(1);
		await Assert.That(again.GetProperty("error").GetProperty("message").GetString())
			.IsEqualTo("The migration target already contains records. Migrate only into an empty tenant.");
	}

	[Test]
	public async Task A_missing_bundle_or_section_is_an_invalid_migration_bundle()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var exported = (await CallAsync(host, MigrationRpc.ExportMigrationBundleMethod)).GetProperty("result");
		var withoutRelations = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(exported.GetRawText())!;
		withoutRelations.Remove("relations");

		var missing = await CallAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { });
		var section = await CallAsync(host, MigrationRpc.RestoreProjectBundleMethod, new { bundle = withoutRelations });

		await Assert.That(missing.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid migration bundle: chains must be an object.");
		await Assert.That(section.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid migration bundle: relations must be an array.");
	}
}
