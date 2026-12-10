using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The <c>/api/instructions</c> routes through real HTTP requests against a real API host and PostgreSQL. The routes send the frontmatter and the body apart and answer a refusal as <c>{ error, data }</c>.</summary>
public class SiteInstructionRoutesTests
{
	private const string Version = InstructionEditRpcTests.Version;
	private const string DemoFrontmatter = "---\nname: demo\ndescription: Demo.\n---\n";

	private static async Task<(RunningApiHost Host, NpgsqlDataSource DataSource, HttpClient Client)> StartAsync()
	{
		var (host, dataSource) = await InstructionEditRpcTests.StartAsync();
		return (host, dataSource, new HttpClient { BaseAddress = host.Url });
	}

	private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body) =>
		client.PostAsync(path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

	private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonElement.Parse(await response.Content.ReadAsStringAsync());

	[Test]
	public async Task The_catalog_and_a_source_read_give_the_frontmatter_apart_from_the_body_and_the_owner_of_the_login()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;

		using var catalogResponse = await client.GetAsync("/api/instructions/catalog");
		var catalog = await JsonAsync(catalogResponse);
		var source = await JsonAsync(await client.GetAsync("/api/instructions/source?key=skill/demo"));

		await Assert.That(catalogResponse.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(catalog.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(catalog.GetProperty("items").GetArrayLength()).IsEqualTo(3);
		await Assert.That(catalog.GetProperty("owner").GetProperty("type").GetString()).IsEqualTo("cloud");
		await Assert.That(catalog.GetProperty("owner").GetProperty("userId").GetString()).IsEqualTo("edit-owner");
		await Assert.That(source.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(source.GetProperty("body").GetString()).StartsWith("\nIntro.");
		await Assert.That(source.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
	}

	[Test]
	public async Task A_save_writes_the_body_keeps_the_frontmatter_read_only_and_answers_a_stale_revision_with_error_data()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;

		var changedFrontmatter = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = "---\nname: other\n---\n", body = "x", expectedRevision = 1 });
		var saved = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine.\n", expectedRevision = 1 });
		var stale = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nAgain.\n", expectedRevision = 1 });
		var refusal = await JsonAsync(stale);

		await Assert.That(changedFrontmatter.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await changedFrontmatter.Content.ReadAsStringAsync()).IsEqualTo("Plugin frontmatter is read-only.");
		await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await JsonAsync(saved)).GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(stale.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(stale.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
		await Assert.That(refusal.GetProperty("error").GetString()).IsNotEmpty();
		await Assert.That(refusal.GetProperty("data").GetProperty("instructionWriteError").GetBoolean()).IsTrue();
		await Assert.That(refusal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(refusal.GetProperty("data").GetProperty("currentSource").GetProperty("body").GetString()).IsEqualTo("\nMine.\n");
	}

	[Test]
	public async Task A_save_that_breaks_the_include_rules_answers_the_reason_and_the_key_as_error_data()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;

		var broken = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\n<!-- include:fragment/missing -->\n", expectedRevision = 1 });
		var refusal = await JsonAsync(broken);

		await Assert.That(broken.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(refusal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
	}

	[Test]
	public async Task Preview_history_revision_restore_compare_dependencies_and_reset_follow_the_saved_sources()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;
		(await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine.\n", expectedRevision = 1 })).EnsureSuccessStatusCode();
		(await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine again.\n", expectedRevision = 2 })).EnsureSuccessStatusCode();

		var preview = await JsonAsync(await PostAsync(client, "/api/instructions/preview", new { key = "skill/demo", changes = new[] { new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nPending.\n<!-- include:fragment/inner -->\n" } } }));
		var history = await JsonAsync(await client.GetAsync("/api/instructions/history?key=skill/demo"));
		var revision = await JsonAsync(await client.GetAsync("/api/instructions/revision?key=skill/demo&revision=2"));
		var compare = await JsonAsync(await client.GetAsync("/api/instructions/compare?key=skill/demo"));
		var dependencies = await JsonAsync(await client.GetAsync("/api/instructions/dependencies?key=skill/demo"));
		var restored = await JsonAsync(await PostAsync(client, "/api/instructions/restore", new { key = "skill/demo", revision = 2, expectedRevision = 3 }));
		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset/inspect?key=skill/demo"));
		var reset = await JsonAsync(await PostAsync(client, "/api/instructions/reset", new { key = "skill/demo", expectedRevision = inspection.GetProperty("currentSource").GetProperty("source").GetProperty("revision").GetInt32() }));

		await Assert.That(preview.GetProperty("pending").GetBoolean()).IsTrue();
		await Assert.That(preview.GetProperty("body").GetString()).Contains("Inner text.");
		await Assert.That(preview.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(history.GetProperty("revisions").GetArrayLength()).IsGreaterThanOrEqualTo(1);
		await Assert.That(revision.GetProperty("key").GetString()).IsEqualTo("skill/demo");
		await Assert.That(compare.GetProperty("different").GetBoolean()).IsTrue();
		await Assert.That(dependencies.GetProperty("key").GetString()).IsEqualTo("skill/demo");
		await Assert.That(restored.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(4);
		await Assert.That(inspection.GetProperty("proposedSource").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(reset.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
	}

	[Test]
	public async Task A_commit_and_a_fragment_create_and_remove_work_and_a_referenced_fragment_answers_its_references()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;

		var created = await JsonAsync(await PostAsync(client, "/api/instructions/fragments/create", new { key = "fragment/mine", frontmatter = "", body = "Mine.\n" }));
		var committed = await JsonAsync(await PostAsync(client, "/api/instructions/changes", new
		{
			changes = new object[]
			{
				new { operation = "save", key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nUses it.\n<!-- include:fragment/mine -->\n", expectedRevision = 1 },
			},
		}));
		var referenced = await PostAsync(client, "/api/instructions/fragments/remove", new { key = "fragment/mine", expectedRevision = created.GetProperty("source").GetProperty("revision").GetInt32() });
		var refusal = await JsonAsync(referenced);
		var notFragment = await PostAsync(client, "/api/instructions/fragments/create", new { key = "skill/mine", body = "x" });

		await Assert.That(created.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("personal");
		await Assert.That(committed.GetProperty("changes").GetArrayLength()).IsEqualTo(1);
		await Assert.That(referenced.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(refusal.GetProperty("data").GetProperty("instructionFragmentError").GetBoolean()).IsTrue();
		await Assert.That(refusal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("referenced");
		await Assert.That(refusal.GetProperty("data").GetProperty("affectedReferences").EnumerateArray().Select(item => item.GetString())).Contains("skill/demo");
		await Assert.That(notFragment.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await notFragment.Content.ReadAsStringAsync()).IsEqualTo("Invalid fragment request.");
	}

	[Test]
	public async Task Reset_All_needs_the_token_of_its_inspection_and_the_token_works_once()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;
		(await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine.\n", expectedRevision = 1 })).EnsureSuccessStatusCode();

		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset-all/inspect"));
		var token = inspection.GetProperty("confirmationToken").GetString();
		var withoutToken = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = Array.Empty<object>() });
		var unknownToken = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = "unknown" });
		var done = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = token });
		var again = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = token });
		var source = await JsonAsync(await client.GetAsync("/api/instructions/source?key=skill/demo"));

		await Assert.That(inspection.GetProperty("expiresAt").GetString()).IsNotEmpty();
		await Assert.That(inspection.GetProperty("owner").GetProperty("type").GetString()).IsEqualTo("cloud");
		await Assert.That(withoutToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await unknownToken.Content.ReadAsStringAsync()).IsEqualTo("Invalid confirmation token.");
		await Assert.That(done.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await again.Content.ReadAsStringAsync()).IsEqualTo("Invalid confirmation token.");
		await Assert.That(source.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
	}

	[Test]
	public async Task A_Reset_All_after_a_newer_save_needs_a_new_inspection()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;
		(await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine.\n", expectedRevision = 1 })).EnsureSuccessStatusCode();
		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset-all/inspect"));
		(await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nNewer.\n", expectedRevision = 2 })).EnsureSuccessStatusCode();

		// The text of the instruction changed, so the confirmation of the old inspection no longer matches.
		var stale = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = inspection.GetProperty("confirmationToken").GetString() });

		await Assert.That(stale.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await stale.Content.ReadAsStringAsync()).IsEqualTo("Confirmation token does not authorize this request.");
	}

	[Test]
	public async Task A_Reset_All_with_stale_revisions_answers_409_with_the_current_inspection()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;
		(await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine.\n", expectedRevision = 1 })).EnsureSuccessStatusCode();
		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset-all/inspect"));

		var stale = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = new[] { new { key = "skill/demo", sourceType = "override", expectedRevision = 99 } }, confirmationToken = inspection.GetProperty("confirmationToken").GetString() });
		var refusal = await JsonAsync(stale);

		await Assert.That(stale.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		await Assert.That(refusal.GetProperty("data").GetProperty("instructionResetAllError").GetBoolean()).IsTrue();
		await Assert.That(refusal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(refusal.GetProperty("data").TryGetProperty("currentInspection", out _)).IsTrue();
	}

	[Test]
	public async Task Requests_that_are_not_valid_answer_text_and_other_methods_answer_405()
	{
		var (host, dataSource, client) = await StartAsync();
		await using var hostScope = host;
		await using var dataScope = dataSource;
		using var clientScope = client;

		var noKey = await client.GetAsync("/api/instructions/source");
		var badRevision = await client.GetAsync("/api/instructions/revision?key=skill/demo&revision=0");
		var badJson = await client.PostAsync("/api/instructions/restore", new StringContent("{", Encoding.UTF8, "application/json"));
		var badSave = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "x", expectedRevision = 0 });
		var emptyChanges = await PostAsync(client, "/api/instructions/changes", new { changes = Array.Empty<object>() });
		var wrongMethod = await client.PostAsync("/api/instructions/catalog", new StringContent("{}", Encoding.UTF8, "application/json"));
		var otherTenant = await client.GetAsync("/api/instructions/catalog?tenant=someone-else");
		var missing = await client.GetAsync("/api/instructions/source?key=skill/missing");

		await Assert.That(noKey.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await noKey.Content.ReadAsStringAsync()).IsEqualTo("Instruction key is required.");
		await Assert.That(await badRevision.Content.ReadAsStringAsync()).IsEqualTo("A positive instruction revision is required.");
		await Assert.That(await badJson.Content.ReadAsStringAsync()).IsEqualTo("Invalid instruction restore request.");
		await Assert.That(await badSave.Content.ReadAsStringAsync()).IsEqualTo("Invalid instruction save request.");
		await Assert.That(await emptyChanges.Content.ReadAsStringAsync()).IsEqualTo("Invalid instruction changes request.");
		await Assert.That(wrongMethod.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
		await Assert.That(await wrongMethod.Content.ReadAsStringAsync()).IsEqualTo("Method Not Allowed");
		await Assert.That(otherTenant.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That((await JsonAsync(missing)).GetProperty("error").GetString()).Contains("skill/missing");
	}
}
