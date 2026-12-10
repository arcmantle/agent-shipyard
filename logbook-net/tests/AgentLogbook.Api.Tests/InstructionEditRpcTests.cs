using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The instruction editing methods through real HTTP requests against a real API host and PostgreSQL.</summary>
public class InstructionEditRpcTests
{
	private const string Owner = "edit-owner";
	internal const string Version = "2.0.0";
	private const string SkillText = "---\nname: demo\ndescription: Demo.\n---\n\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n";

	private static int databaseCounter;

	private static InstructionBundle Bundle() => new(Version,
	[
		new InstructionItem("fragment/inner", InstructionKind.Fragment, "Inner text.\n"),
		new InstructionItem("fragment/outer", InstructionKind.Fragment, "Outer start.\n<!-- include:fragment/inner -->\nOuter end.\n"),
		new InstructionItem("skill/demo", InstructionKind.Skill, SkillText),
	]);

	internal static async Task<(NpgsqlDataSource DataSource, string ConnectionString)> CreateDatabaseAsync(string prefix)
	{
		var container = await ApiPostgresServer.Container();
		var name = $"{prefix}_{Interlocked.Increment(ref databaseCounter)}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await create.ExecuteNonQueryAsync();
		}

		var connectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name }.ConnectionString;
		var dataSource = NpgsqlDataSource.Create(connectionString);
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		return (dataSource, connectionString);
	}

	internal static async Task<RunningApiHost> StartHostAsync(NpgsqlDataSource dataSource, string owner) =>
		await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable(owner),
			DataSource = dataSource,
			ToolVersion = Version,
			ListenAddress = IPAddress.Loopback,
		});

	internal static async Task<JsonElement> CallAsync(RunningApiHost host, string method, object? parameters = null)
	{
		using var client = new HttpClient { BaseAddress = host.Url };
		using var response = await client.PostAsJsonAsync(
			RpcWire.Path, new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters });
		return JsonElement.Parse(await response.Content.ReadAsStringAsync());
	}

	internal static async Task<(RunningApiHost Host, NpgsqlDataSource DataSource)> StartAsync()
	{
		var (dataSource, _) = await CreateDatabaseAsync("instruction_edit_rpc");
		await InstructionDefaultsStore.ImportAsync(dataSource, Bundle());
		return (await StartHostAsync(dataSource, Owner), dataSource);
	}

	[Test]
	public async Task A_save_with_separate_frontmatter_and_body_stores_their_join_and_a_stale_revision_names_the_current_source()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var saved = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "skill/demo", frontmatter = "---\nname: demo\ndescription: Mine.\n---\n", body = "\nMy text.\n", expectedRevision = 1,
		})).GetProperty("result");
		var stale = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "skill/demo", body = "Again.\n", expectedRevision = 1,
		})).GetProperty("error");
		var retrieved = (await CallAsync(host, InstructionRpc.RetrieveMethod, new { version = Version, key = "skill/demo" })).GetProperty("result");

		await Assert.That(saved.GetProperty("frontmatter").GetString()).IsEqualTo("---\nname: demo\ndescription: Mine.\n---\n");
		await Assert.That(saved.GetProperty("body").GetString()).IsEqualTo("\nMy text.\n");
		await Assert.That(saved.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(saved.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(saved.GetProperty("source").GetProperty("defaultVersion").GetString()).IsEqualTo(Version);
		await Assert.That(retrieved.GetProperty("body").GetString()).IsEqualTo("---\nname: demo\ndescription: Mine.\n---\n\nMy text.\n");
		await Assert.That(stale.GetProperty("message").GetString()).StartsWith("Instruction revision conflict: {\"key\":\"skill/demo\"");
		var data = stale.GetProperty("data");
		await Assert.That(data.GetProperty("instructionWriteError").GetBoolean()).IsTrue();
		await Assert.That(data.GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(data.GetProperty("currentSource").GetProperty("frontmatter").GetString()).IsEqualTo("---\nname: demo\ndescription: Mine.\n---\n");
		await Assert.That(data.GetProperty("currentSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
	}

	[Test]
	public async Task A_save_that_breaks_the_include_rules_is_refused_and_changes_nothing()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var refused = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "fragment/outer", body = "<!-- include:fragment/outer -->\n", expectedRevision = 1,
		})).GetProperty("error");
		var missingRevision = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x" })).GetProperty("error");
		var stored = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/outer" })).GetProperty("result");

		await Assert.That(refused.GetProperty("message").GetString()).IsEqualTo("Instruction fragment cycle: fragment/outer -> fragment/outer");
		await Assert.That(refused.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(refused.GetProperty("data").GetProperty("currentSource").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(missingRevision.GetProperty("message").GetString()).IsEqualTo("Invalid instruction save.");
		await Assert.That(stored.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
	}

	[Test]
	public async Task Edits_of_one_owner_stay_invisible_to_another_owner()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await using var other = await StartHostAsync(dataSource, "other-owner");

		await CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Mine.\n", expectedRevision = 1 });
		await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine only.\n" });

		var theirInner = (await CallAsync(other, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var theirMine = (await CallAsync(other, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/mine" })).GetProperty("error");
		var theirSave = (await CallAsync(other, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Theirs.\n", expectedRevision = 1 })).GetProperty("result");

		await Assert.That(theirInner.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(theirMine.GetProperty("message").GetString()).IsEqualTo("Instruction not found for release 2.0.0: fragment/mine");
		await Assert.That(theirSave.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		var mineInner = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		await Assert.That(mineInner.GetProperty("body").GetString()).IsEqualTo("Mine.\n");
	}

	[Test]
	public async Task A_personal_fragment_is_created_protected_while_referenced_removed_and_created_again_with_the_next_revision()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var created = (await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine.\n" })).GetProperty("result");
		var duplicate = (await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Again.\n" })).GetProperty("error");
		var badKey = (await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "skill/mine", body = "x" })).GetProperty("error");
		await CallAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "skill/demo", body = "---\nname: demo\ndescription: Demo.\n---\n\n<!-- include:fragment/mine -->\n", expectedRevision = 1,
		});
		var referenced = (await CallAsync(host, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1 })).GetProperty("error");
		var notPersonal = (await CallAsync(host, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/inner", expectedRevision = 1 })).GetProperty("error");
		await CallAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "skill/demo", body = "---\nname: demo\ndescription: Demo.\n---\n\nNone.\n", expectedRevision = 2,
		});
		var removed = (await CallAsync(host, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1 })).GetProperty("result");
		var again = (await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Back.\n" })).GetProperty("result");

		await Assert.That(created.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("personal");
		await Assert.That(created.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(1);
		await Assert.That(duplicate.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("already-exists");
		await Assert.That(duplicate.GetProperty("data").GetProperty("currentSource").GetProperty("body").GetString()).IsEqualTo("Mine.\n");
		await Assert.That(badKey.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(badKey.GetProperty("data").GetProperty("affectedReferences").GetArrayLength()).IsEqualTo(0);
		await Assert.That(referenced.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("referenced");
		await Assert.That(referenced.GetProperty("data").GetProperty("affectedReferences")[0].GetString()).IsEqualTo("skill/demo");
		await Assert.That(notPersonal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("not-personal");
		await Assert.That(removed.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(again.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(3);
	}

	[Test]
	public async Task A_commit_writes_every_change_or_none()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;

		var refused = (await CallAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version,
			changes = new object[]
			{
				new { operation = "save", key = "fragment/inner", body = "Committed.\n", expectedRevision = 1 },
				new { operation = "save", key = "fragment/outer", body = "Stale.\n", expectedRevision = 7 },
			},
		})).GetProperty("error");
		var afterRefusal = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var committed = (await CallAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version,
			changes = new object[]
			{
				new { operation = "save", key = "fragment/inner", frontmatter = "", body = "Committed.\n", expectedRevision = 1 },
				new { operation = "save", key = "fragment/outer", body = "Plain outer.\n", expectedRevision = 1 },
			},
		})).GetProperty("result");
		var invalid = (await CallAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version, changes = new object[] { new { operation = "rename", key = "fragment/inner" } },
		})).GetProperty("error");

		await Assert.That(refused.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(afterRefusal.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(committed.GetProperty("changes").GetArrayLength()).IsEqualTo(2);
		await Assert.That(committed.GetProperty("changes")[0].GetProperty("operation").GetString()).IsEqualTo("save");
		await Assert.That(committed.GetProperty("changes")[1].GetProperty("source").GetProperty("body").GetString()).IsEqualTo("Plain outer.\n");
		await Assert.That(invalid.GetProperty("message").GetString()).IsEqualTo("Invalid instruction change or duplicate key.");
	}

	[Test]
	public async Task Compare_and_dependency_inspection_follow_the_saved_sources()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/outer", body = "My outer.\n", expectedRevision = 1 });

		var compared = (await CallAsync(host, InstructionRpc.CompareSourceMethod, new { version = Version, key = "fragment/outer" })).GetProperty("result");
		var dependencies = (await CallAsync(host, InstructionRpc.InspectDependenciesMethod, new { version = Version, key = "skill/demo" })).GetProperty("result");
		var inner = (await CallAsync(host, InstructionRpc.InspectDependenciesMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");

		await Assert.That(compared.GetProperty("different").GetBoolean()).IsTrue();
		await Assert.That(compared.GetProperty("currentSource").GetProperty("body").GetString()).IsEqualTo("My outer.\n");
		await Assert.That(compared.GetProperty("defaultSource").GetProperty("body").GetString()).IsEqualTo("Outer start.\n<!-- include:fragment/inner -->\nOuter end.\n");
		await Assert.That(compared.GetProperty("newerDefaultVersions").GetArrayLength()).IsEqualTo(0);
		await Assert.That(dependencies.GetProperty("dependencies").GetArrayLength()).IsEqualTo(1);
		await Assert.That(dependencies.GetProperty("dependencies")[0].GetProperty("key").GetString()).IsEqualTo("fragment/outer");
		await Assert.That(dependencies.GetProperty("modifiedFragments")[0].GetString()).IsEqualTo("fragment/outer");
		await Assert.That(inner.GetProperty("affectedInstructions").GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task A_revision_that_is_not_a_whole_number_is_refused_as_an_invalid_save()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine.\n" });

		var fraction = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x", expectedRevision = 1.5 })).GetProperty("error");
		var text = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x", expectedRevision = "1" })).GetProperty("error");
		var tooLarge = (await CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x", expectedRevision = 1e300 })).GetProperty("error");
		var removal = (await CallAsync(host, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1.5 })).GetProperty("error");
		var commit = (await CallAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version, changes = new object[] { new { operation = "save", key = "fragment/inner", body = "x", expectedRevision = 1.5 } },
		})).GetProperty("error");

		await Assert.That(fraction.GetProperty("message").GetString()).IsEqualTo("Invalid instruction save.");
		await Assert.That(fraction.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(fraction.GetProperty("data").GetProperty("currentSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(1);
		await Assert.That(text.GetProperty("message").GetString()).IsEqualTo("Invalid instruction save.");
		await Assert.That(tooLarge.GetProperty("message").GetString()).IsEqualTo("Invalid instruction save.");
		await Assert.That(removal.GetProperty("message").GetString()).IsEqualTo("Invalid fragment removal revision.");
		await Assert.That(removal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(commit.GetProperty("message").GetString()).IsEqualTo("Invalid instruction save.");
	}

	[Test]
	public async Task A_removal_and_a_commit_work_on_the_rows_of_their_owner_only()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await using var other = await StartHostAsync(dataSource, "other-owner");
		await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine only.\n" });

		var theirRemoval = (await CallAsync(other, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1 })).GetProperty("error");
		var theirCommitRemoval = (await CallAsync(other, InstructionRpc.CommitChangesMethod, new
		{
			version = Version, changes = new object[] { new { operation = "remove", key = "fragment/mine", expectedRevision = 1 } },
		})).GetProperty("error");
		var theirCommit = (await CallAsync(other, InstructionRpc.CommitChangesMethod, new
		{
			version = Version, changes = new object[] { new { operation = "save", key = "fragment/inner", body = "Theirs.\n", expectedRevision = 1 } },
		})).GetProperty("result");
		var mine = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/mine" })).GetProperty("result");
		var myInner = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var theirInner = (await CallAsync(other, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");

		await Assert.That(theirRemoval.GetProperty("message").GetString()).IsEqualTo("Instruction not found for release 2.0.0: fragment/mine");
		await Assert.That(theirCommitRemoval.GetProperty("message").GetString()).IsEqualTo("Instruction not found for release 2.0.0: fragment/mine");
		await Assert.That(theirCommit.GetProperty("changes").GetArrayLength()).IsEqualTo(1);
		await Assert.That(mine.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(1);
		await Assert.That(myInner.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(theirInner.GetProperty("body").GetString()).IsEqualTo("Theirs.\n");
	}

	[Test]
	public async Task A_commit_whose_later_write_fails_rolls_back_its_first_write()
	{
		var (host, dataSource) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		await CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine.\n" });
		// The first change is an override write that succeeds. The second change is a fragment write that the database refuses.
		await using (var constraint = dataSource.CreateCommand("ALTER TABLE instruction_personal_fragments ADD CONSTRAINT refuse_boom CHECK (body <> 'boom')"))
		{
			await constraint.ExecuteNonQueryAsync();
		}

		var failed = (await CallAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version,
			changes = new object[]
			{
				new { operation = "save", key = "fragment/inner", body = "Committed.\n", expectedRevision = 1 },
				new { operation = "save", key = "fragment/mine", body = "boom", expectedRevision = 1 },
			},
		})).GetProperty("error");
		var inner = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");
		var mine = (await CallAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/mine" })).GetProperty("result");
		var history = (await CallAsync(host, InstructionRpc.ListHistoryMethod, new { version = Version, key = "fragment/inner" })).GetProperty("result");

		await Assert.That(failed.TryGetProperty("message", out _)).IsTrue();
		await Assert.That(inner.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(inner.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(1);
		await Assert.That(mine.GetProperty("body").GetString()).IsEqualTo("Mine.\n");
		await Assert.That(history.GetProperty("revisions").GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task The_development_host_installs_a_development_release_so_a_persistent_database_survives_a_changed_text()
	{
		var (dataSource, connectionString) = await CreateDatabaseAsync("instruction_dev_host");
		await using var dataScope = dataSource;
		var port = FreePort();
		var home = Path.Combine(Path.GetTempPath(), "instruction-dev-host-" + Guid.NewGuid().ToString("N"));
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			DevelopmentApiHost.ConnectionStringVariable => connectionString,
			DevelopmentApiHost.PortVariable => port.ToString(System.Globalization.CultureInfo.InvariantCulture),
			_ => null,
		};

		try
		{
			// An older build of the same tool version left other items under the plain version. A release name would fail the start.
			await InstructionDefaultsStore.ImportAsync(dataSource, new InstructionBundle("0.1.0", [new InstructionItem("fragment/old", InstructionKind.Fragment, "Old.\n")]));
			await using var first = await DevelopmentApiHost.StartAsync("0.1.0", Environment, "tester");
			await first.StopAsync(CancellationToken.None);
			await using var second = await DevelopmentApiHost.StartAsync("0.1.0", Environment, "tester");

			var expected = EmbeddedInstructions.CreateBundle("0.1.0", development: true).Version;
			await using var command = dataSource.CreateCommand("SELECT version FROM instruction_bundles WHERE version LIKE '0.1.0-dev.%'");
			await using var reader = await command.ExecuteReaderAsync();
			var versions = new List<string>();
			while (await reader.ReadAsync())
			{
				versions.Add(reader.GetString(0));
			}

			await Assert.That(expected).StartsWith("0.1.0-dev.");
			await Assert.That(versions).IsEquivalentTo([expected]);
			var retrieved = (await CallAsync(second, InstructionRpc.RetrieveMethod, new { version = expected, key = "skill/tdd" })).GetProperty("result");
			await Assert.That(retrieved.GetProperty("version").GetString()).IsEqualTo(expected);
		}
		finally
		{
			if (Directory.Exists(home))
			{
				Directory.Delete(home, recursive: true);
			}
		}
	}

	private static int FreePort()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}
}
