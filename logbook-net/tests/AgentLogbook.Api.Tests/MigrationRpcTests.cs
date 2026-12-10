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
