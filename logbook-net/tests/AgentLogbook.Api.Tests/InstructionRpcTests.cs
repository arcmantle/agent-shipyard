using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The instruction read methods through real HTTP requests against a real API host and PostgreSQL.</summary>
public class InstructionRpcTests
{
	private const string Owner = "instruction-owner";
	private const string Version = "2.0.0";
	private const string OldVersion = "1.0.0";

	private const string SkillText = "---\nname: demo\ndescription: Demo.\n---\n\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n";

	private static int databaseCounter;

	private static InstructionBundle Bundle(string version, string outerText) => new(version,
	[
		new InstructionItem("fragment/inner", InstructionKind.Fragment, "Inner text.\n"),
		new InstructionItem("fragment/outer", InstructionKind.Fragment, outerText),
		new InstructionItem("skill/demo", InstructionKind.Skill, SkillText),
	]);

	private static async Task<(RunningApiHost Host, NpgsqlDataSource DataSource)> StartAsync(string owner = Owner)
	{
		var container = await ApiPostgresServer.Container();
		var name = $"instruction_rpc_{Interlocked.Increment(ref databaseCounter)}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await create.ExecuteNonQueryAsync();
		}

		var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name });
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		await InstructionDefaultsStore.ImportAsync(dataSource, Bundle(Version, "Outer start.\n<!-- include:fragment/inner -->\nOuter end.\n"));
		var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable(owner),
			DataSource = dataSource,
			ToolVersion = Version,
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

	/// <summary>Inserts rows as the database owner. The test role is a superuser, so row-level security does not block the setup.</summary>
	private static async Task ExecuteAsync(NpgsqlDataSource dataSource, string sql, params (string Name, object Value)[] parameters)
	{
		await using var command = dataSource.CreateCommand(sql);
		foreach (var (name, value) in parameters)
		{
			command.Parameters.AddWithValue(name, value);
		}

		await command.ExecuteNonQueryAsync();
	}

	[Test]
	public async Task Retrieval_expands_the_includes_recursively_and_lists_each_fragment_once_with_its_source()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var result = (await CallAsync(host, InstructionRpc.RetrieveMethod, new { version = Version, key = "skill/demo" })).GetProperty("result");

		await Assert.That(result.GetProperty("body").GetString()).IsEqualTo(
			"---\nname: demo\ndescription: Demo.\n---\n\nIntro.\nOuter start.\nInner text.\n\nOuter end.\n\nEnd.\n");
		await Assert.That(result.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(result.GetProperty("kind").GetString()).IsEqualTo("skill");
		await Assert.That(result.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(result.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(1);
		var fragments = result.GetProperty("fragments").EnumerateArray().Select(fragment => fragment.GetProperty("key").GetString()!).ToArray();
		await Assert.That(fragments).IsEquivalentTo(["fragment/outer", "fragment/inner"]);
		await Assert.That(result.GetProperty("fragments")[0].GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
	}

	[Test]
	public async Task The_embedded_instructions_are_imported_and_retrieved_with_their_includes_expanded()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await InstructionDefaultsStore.ImportAsync(dataSource, EmbeddedInstructions.CreateBundle("9.9.9"));

		var result = (await CallAsync(host, InstructionRpc.RetrieveMethod, new { version = "9.9.9", key = "skill/tdd" })).GetProperty("result");

		var body = result.GetProperty("body").GetString()!;
		await Assert.That(body).DoesNotContain("<!-- include:");
		await Assert.That(body).Contains("Test-Driven Development");
		var fragments = result.GetProperty("fragments").EnumerateArray().Select(fragment => fragment.GetProperty("key").GetString()!).ToArray();
		await Assert.That(fragments).Contains("fragment/agent-logbook-language");
		await Assert.That(fragments).Contains("fragment/agent-logbook-operating-contract");
	}

	[Test]
	public async Task A_personal_override_and_a_personal_fragment_change_what_the_owner_retrieves_and_nobody_else()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var tenant = "local-" + Owner;
		await ExecuteAsync(dataSource, "INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES (@t, @u, 'fragment/inner', 'fragment', 'My inner.', 3, 'h3', @v)",
			("t", tenant), ("u", Owner), ("v", Version));
		await ExecuteAsync(dataSource, "INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed) VALUES (@t, @u, 'fragment/mine', 2, 'Mine.', 'hm', FALSE)",
			("t", tenant), ("u", Owner));
		await ExecuteAsync(dataSource, "INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed) VALUES (@t, 'someone-else', 'fragment/theirs', 1, 'Theirs.', 'ht', FALSE)",
			("t", tenant));

		var retrieved = (await CallAsync(host, InstructionRpc.RetrieveMethod, new { version = Version, key = "skill/demo" })).GetProperty("result");
		var listed = (await CallAsync(host, InstructionRpc.ListSourcesMethod, new { version = Version })).GetProperty("result");

		await Assert.That(retrieved.GetProperty("body").GetString()).Contains("My inner.");
		var inner = retrieved.GetProperty("fragments").EnumerateArray().Single(fragment => fragment.GetProperty("key").GetString() == "fragment/inner").GetProperty("source");
		await Assert.That(inner.GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(inner.GetProperty("revision").GetInt32()).IsEqualTo(3);
		await Assert.That(inner.GetProperty("defaultVersion").GetString()).IsEqualTo(Version);
		var keys = listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("key").GetString()!).ToArray();
		await Assert.That(keys).IsEquivalentTo(["fragment/inner", "fragment/mine", "fragment/outer", "skill/demo"]);
		var mine = listed.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("key").GetString() == "fragment/mine");
		await Assert.That(mine.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("personal");
	}

	[Test]
	public async Task An_override_of_an_older_release_reports_what_the_requested_release_changed()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		var tenant = "local-" + Owner;
		await InstructionDefaultsStore.ImportAsync(dataSource, Bundle(OldVersion, "Old outer.\n"));
		await ExecuteAsync(dataSource, "INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES (@t, @u, 'fragment/outer', 'fragment', 'Mine outer.', 2, 'h2', @v)",
			("t", tenant), ("u", Owner), ("v", OldVersion));

		var source = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/outer" })).GetProperty("result");

		var changes = source.GetProperty("releaseChanges");
		await Assert.That(changes.GetProperty("defaultVersion").GetString()).IsEqualTo(Version);
		await Assert.That(changes.GetProperty("newerDefaultAvailable").GetBoolean()).IsTrue();
		await Assert.That(changes.GetProperty("defaultChanged").GetBoolean()).IsTrue();
		await Assert.That(changes.GetProperty("dependencies").GetProperty("added").EnumerateArray().Select(key => key.GetString()!).ToArray()).IsEquivalentTo(["fragment/inner"]);
		await Assert.That(changes.GetProperty("dependencies").GetProperty("removed").GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task The_source_has_the_frontmatter_and_the_body_apart_and_the_catalog_keeps_the_whole_text()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var source = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "skill/demo" })).GetProperty("result");
		var listed = (await CallAsync(host, InstructionRpc.ListSourcesMethod, new { version = Version })).GetProperty("result");

		await Assert.That(source.GetProperty("frontmatter").GetString()).IsEqualTo("---\nname: demo\ndescription: Demo.\n---\n");
		await Assert.That(source.GetProperty("body").GetString()).IsEqualTo("\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n");
		await Assert.That(source.TryGetProperty("releaseChanges", out _)).IsFalse();
		var item = listed.GetProperty("items").EnumerateArray().Single(candidate => candidate.GetProperty("key").GetString() == "skill/demo");
		await Assert.That(item.GetProperty("body").GetString()).IsEqualTo(SkillText);
		await Assert.That(item.TryGetProperty("frontmatter", out _)).IsFalse();
	}

	[Test]
	public async Task A_preview_puts_the_pending_text_in_place_and_splits_the_frontmatter_from_the_body()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var whole = (await CallAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "fragment/inner", body = "Pending inner.\n" } },
		})).GetProperty("result");
		var apart = (await CallAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "skill/demo", frontmatter = "---\nname: edited\n---\n", body = "Edited <!-- include:fragment/inner -->\n" } },
		})).GetProperty("result");

		await Assert.That(whole.GetProperty("pending").GetBoolean()).IsTrue();
		await Assert.That(whole.GetProperty("pendingKeys").EnumerateArray().Select(key => key.GetString()!).ToArray()).IsEquivalentTo(["fragment/inner"]);
		await Assert.That(whole.GetProperty("frontmatter").GetString()).IsEqualTo("---\nname: demo\ndescription: Demo.\n---\n");
		await Assert.That(whole.GetProperty("body").GetString()).Contains("Pending inner.");
		await Assert.That(apart.GetProperty("frontmatter").GetString()).IsEqualTo("---\nname: edited\n---\n");
		await Assert.That(apart.GetProperty("body").GetString()).IsEqualTo("Edited Inner text.\n\n");
		// The stored instruction does not change.
		var stored = (await CallAsync(host, InstructionRpc.RetrieveMethod, new { version = Version, key = "skill/demo" })).GetProperty("result");
		await Assert.That(stored.GetProperty("body").GetString()).DoesNotContain("Pending inner.");
	}

	[Test]
	public async Task A_preview_that_breaks_the_include_rules_fails_with_structured_error_data()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var missing = (await CallAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "fragment/inner", body = "<!-- include:fragment/nothing -->" } },
		})).GetProperty("error");
		var cycle = (await CallAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "fragment/inner", body = "<!-- include:fragment/outer -->" } },
		})).GetProperty("error");

		await Assert.That(missing.GetProperty("message").GetString()).IsEqualTo("Instruction fragment not found: fragment/nothing");
		await Assert.That(missing.GetProperty("data").GetProperty("instructionError").GetBoolean()).IsTrue();
		await Assert.That(missing.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo(InstructionRpc.InvalidSourceReason);
		await Assert.That(missing.GetProperty("data").GetProperty("key").GetString()).IsEqualTo("skill/demo");
		await Assert.That(cycle.GetProperty("message").GetString()).IsEqualTo("Instruction fragment cycle: fragment/inner -> fragment/outer -> fragment/inner");
	}

	[Test]
	public async Task The_requests_that_name_nothing_usable_fail_with_the_message_of_the_TypeScript_host()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		async Task<string> MessageAsync(string method, object parameters) =>
			(await CallAsync(host, method, parameters)).GetProperty("error").GetProperty("message").GetString()!;

		await Assert.That(await MessageAsync(InstructionRpc.RetrieveMethod, new { version = Version, key = "skill/none" })).IsEqualTo("Instruction not found for release 2.0.0: skill/none");
		await Assert.That(await MessageAsync(InstructionRpc.RetrieveMethod, new { version = "7.7.7", key = "skill/demo" })).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(await MessageAsync(InstructionRpc.ListSourcesMethod, new { version = "7.7.7" })).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(await MessageAsync(InstructionRpc.ReadSourceMethod, new { version = Version, key = "skill/none" })).IsEqualTo("Instruction not found for release 2.0.0: skill/none");
		await Assert.That(await MessageAsync(InstructionRpc.PreviewMethod, new { version = Version, key = "skill/demo", changes = Array.Empty<object>() })).IsEqualTo("Instruction preview requires pending changes.");
		await Assert.That(await MessageAsync(InstructionRpc.PreviewMethod, new { version = "7.7.7", key = "skill/demo", changes = Array.Empty<object>() })).IsEqualTo("Instruction defaults unavailable for release: 7.7.7");
		await Assert.That(await MessageAsync(InstructionRpc.PreviewMethod, new { version = Version, key = "skill/demo", changes = new object[] { new { key = "skill/none", body = "x" } } })).IsEqualTo("Instruction not found for release 2.0.0: skill/none");
		await Assert.That(await MessageAsync(InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "fragment/inner", body = "a" }, new { key = "fragment/inner", body = "b" } },
		})).IsEqualTo("Invalid instruction preview change or duplicate key.");
	}
}
