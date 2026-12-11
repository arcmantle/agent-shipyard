using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Rpc;
using static AgentLogbook.Api.Tests.InstructionFixtures;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The <c>/api/instructions</c> routes through real HTTP requests on fake stores. The routes send the frontmatter and the body apart, answer a refusal as <c>{ error, data }</c>,
/// and ask the store for the release of the tool and the owner of the login. What the store writes is checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class SiteInstructionRoutesTests
{
	private const string Version = InstructionFixtures.Version;

	private const string User = "edit-owner";

	private static FakeStores Store()
	{
		var stores = new FakeStores();
		stores.Instruction
			.Returns("ListAsync", new InstructionCatalog(Version, [new InstructionManagedItem("skill/demo", "skill", "Whole text.", Source())]))
			.On("ReadSourceAsync", arguments => (string)arguments[3]! == "skill/missing"
				? throw new InstructionRpcException("Instruction not found for release 2.0.0: skill/missing")
				: Document("skill/demo", "\nIntro.\n", frontmatter: DemoFrontmatter))
			.On("SaveAsync", arguments => ((SaveInstructionSourceRequest)arguments[2]!).ExpectedRevision switch
			{
				1 => Document("skill/demo", ((SaveInstructionSourceRequest)arguments[2]!).Body!, "override", 2, DemoFrontmatter),
				2 => throw new InstructionWriteException("Instruction revision conflict.", "revision-conflict", Document("skill/demo", "\nMine.\n", "override", 2, DemoFrontmatter)),
				_ => throw new InstructionWriteException("Instruction include rules broken.", "invalid-source", Document("skill/demo", "\nIntro.\n", frontmatter: DemoFrontmatter)),
			})
			.Returns("PreviewAsync", new InstructionPreview("skill/demo", "skill", DemoFrontmatter, "\nPending.\nInner text.\n", Source(), Version, [], true, ["skill/demo"]))
			.Returns("ListHistoryAsync", new InstructionHistory(Version, "skill/demo", [Document("skill/demo", "\nMine.\n", "override", 2)]))
			.Returns("ReadRevisionAsync", Document("skill/demo", "\nMine.\n", "override", 2))
			.Returns("CompareAsync", new InstructionComparison(Version, "skill/demo", Document("skill/demo", "\nMine.\n", "override", 2), Document("skill/demo", "\nIntro.\n"), true, []))
			.Returns("InspectDependenciesAsync", new InstructionDependencyInspection(Version, "skill/demo", Source(), [], [], []))
			.Returns("RestoreRevisionAsync", Document("skill/demo", "\nMine.\n", "override", 4))
			.Returns("InspectResetAsync", new InstructionResetInspection(Version, "skill/demo", Document("skill/demo", "\nMine.\n", "override", 2), Document("skill/demo", "\nIntro.\n", "default", 3), [], []))
			.Returns("ResetSourceAsync", Document("skill/demo", "\nIntro.\n", "default", 3))
			.Returns("CommitChangesAsync", new InstructionChangesResult(Version, [new InstructionChangeResult("save", Document("skill/demo", "\nUses it.\n", "override", 2))]))
			.On("CreateFragmentAsync", _ => Document("fragment/mine", "Mine.\n", "personal"))
			.On("RemoveFragmentAsync", _ => throw new InstructionFragmentException("Instruction fragment is referenced.", "referenced", Document("fragment/mine", "Mine.\n", "personal"), ["skill/demo"]));
		return stores;
	}

	private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body) =>
		client.PostAsync(path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

	private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonElement.Parse(await response.Content.ReadAsStringAsync());

	private static async Task<(RunningApiHost Host, HttpClient Client)> StartAsync(FakeStores stores)
	{
		var host = await TestApi.StartAsync(stores, User, toolVersion: Version);
		return (host, new HttpClient { BaseAddress = host.Url });
	}

	[Test]
	public async Task The_catalog_and_a_source_read_give_the_frontmatter_apart_from_the_body_and_the_owner_of_the_login()
	{
		var stores = Store();
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;

		using var catalogResponse = await client.GetAsync("/api/instructions/catalog");
		var catalog = await JsonAsync(catalogResponse);
		var source = await JsonAsync(await client.GetAsync("/api/instructions/source?key=skill/demo"));

		await Assert.That(catalogResponse.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(catalog.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(catalog.GetProperty("items").GetArrayLength()).IsEqualTo(1);
		await Assert.That(catalog.GetProperty("owner").GetProperty("type").GetString()).IsEqualTo("cloud");
		await Assert.That(catalog.GetProperty("owner").GetProperty("userId").GetString()).IsEqualTo(User);
		await Assert.That(source.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(source.GetProperty("body").GetString()).StartsWith("\nIntro.");
		await Assert.That(source.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(stores.Instruction.Single("ListAsync").Texts.Take(3)).IsEquivalentTo(["local-" + User, User, Version]);
	}

	[Test]
	public async Task A_save_keeps_the_frontmatter_read_only_and_answers_a_refusal_of_the_store_with_error_data()
	{
		var stores = Store();
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;

		var changedFrontmatter = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = "---\nname: other\n---\n", body = "x", expectedRevision = 1 });
		var saved = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMine.\n", expectedRevision = 1 });
		var stale = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nAgain.\n", expectedRevision = 2 });
		var broken = await PostAsync(client, "/api/instructions/source", new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\n<!-- include:fragment/missing -->\n", expectedRevision = 3 });
		var refusal = await JsonAsync(stale);
		var invalid = await JsonAsync(broken);

		await Assert.That(changedFrontmatter.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await changedFrontmatter.Content.ReadAsStringAsync()).IsEqualTo("Plugin frontmatter is read-only.");
		await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await JsonAsync(saved)).GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(stale.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(stale.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
		await Assert.That(refusal.GetProperty("error").GetString()).IsEqualTo("Instruction revision conflict.");
		await Assert.That(refusal.GetProperty("data").GetProperty("instructionWriteError").GetBoolean()).IsTrue();
		await Assert.That(refusal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(refusal.GetProperty("data").GetProperty("currentSource").GetProperty("body").GetString()).IsEqualTo("\nMine.\n");
		await Assert.That(broken.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(invalid.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		var saves = stores.Instruction.CallsTo("SaveAsync").Select(call => (SaveInstructionSourceRequest)call.Arguments[2]!).ToList();
		await Assert.That(saves[0].Version).IsEqualTo(Version);
		await Assert.That(saves[0].Frontmatter).IsEqualTo(DemoFrontmatter);
		await Assert.That(saves[0].Body).IsEqualTo("\nMine.\n");
	}

	[Test]
	public async Task The_read_and_write_routes_call_their_store_method_with_the_key_and_revisions_of_the_request()
	{
		var stores = Store();
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;

		var preview = await JsonAsync(await PostAsync(client, "/api/instructions/preview", new { key = "skill/demo", changes = new[] { new { key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nPending.\n<!-- include:fragment/inner -->\n" } } }));
		var history = await JsonAsync(await client.GetAsync("/api/instructions/history?key=skill/demo"));
		var revision = await JsonAsync(await client.GetAsync("/api/instructions/revision?key=skill/demo&revision=2"));
		var compare = await JsonAsync(await client.GetAsync("/api/instructions/compare?key=skill/demo"));
		var dependencies = await JsonAsync(await client.GetAsync("/api/instructions/dependencies?key=skill/demo"));
		var restored = await JsonAsync(await PostAsync(client, "/api/instructions/restore", new { key = "skill/demo", revision = 2, expectedRevision = 3 }));
		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset/inspect?key=skill/demo"));
		var reset = await JsonAsync(await PostAsync(client, "/api/instructions/reset", new { key = "skill/demo", expectedRevision = 2 }));
		var committed = await JsonAsync(await PostAsync(client, "/api/instructions/changes", new
		{
			changes = new object[] { new { operation = "save", key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nUses it.\n", expectedRevision = 1 } },
		}));

		await Assert.That(preview.GetProperty("pending").GetBoolean()).IsTrue();
		await Assert.That(preview.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(history.GetProperty("revisions").GetArrayLength()).IsEqualTo(1);
		await Assert.That(revision.GetProperty("key").GetString()).IsEqualTo("skill/demo");
		await Assert.That(compare.GetProperty("different").GetBoolean()).IsTrue();
		await Assert.That(dependencies.GetProperty("key").GetString()).IsEqualTo("skill/demo");
		await Assert.That(restored.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(4);
		await Assert.That(inspection.GetProperty("proposedSource").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(reset.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(committed.GetProperty("changes").GetArrayLength()).IsEqualTo(1);
		foreach (var method in new[] { "ListHistoryAsync", "CompareAsync", "InspectDependenciesAsync", "InspectResetAsync" })
		{
			await Assert.That(stores.Instruction.Single(method).Texts.Skip(2).Take(2)).IsEquivalentTo([Version, "skill/demo"]);
		}

		var previewed = (IReadOnlyList<PreviewInstructionChange?>)stores.Instruction.Single("PreviewAsync").Arguments[4]!;
		await Assert.That(previewed[0]!.Body).Contains("fragment/inner");
		await Assert.That(stores.Instruction.Single("ReadRevisionAsync").Arguments[4]).IsEqualTo(2L);
		var restore = (RestoreInstructionRevisionRequest)stores.Instruction.Single("RestoreRevisionAsync").Arguments[2]!;
		await Assert.That((restore.Revision, restore.ExpectedRevision)).IsEqualTo((2L, 3L));
		await Assert.That(((ResetInstructionSourceRequest)stores.Instruction.Single("ResetSourceAsync").Arguments[2]!).ExpectedRevision).IsEqualTo(2L);
		var change = ((CommitInstructionChangesRequest)stores.Instruction.Single("CommitChangesAsync").Arguments[2]!).Changes!.Single()!;
		await Assert.That((change.Operation, change.Key, change.ExpectedRevision)).IsEqualTo(("save", "skill/demo", 1L));
	}

	[Test]
	public async Task A_fragment_create_passes_its_key_and_a_referenced_fragment_answers_its_references()
	{
		var stores = Store();
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;

		var created = await JsonAsync(await PostAsync(client, "/api/instructions/fragments/create", new { key = "fragment/mine", frontmatter = "", body = "Mine.\n" }));
		var referenced = await PostAsync(client, "/api/instructions/fragments/remove", new { key = "fragment/mine", expectedRevision = 1 });
		var refusal = await JsonAsync(referenced);
		var notFragment = await PostAsync(client, "/api/instructions/fragments/create", new { key = "skill/mine", body = "x" });

		await Assert.That(created.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("personal");
		await Assert.That(referenced.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(refusal.GetProperty("data").GetProperty("instructionFragmentError").GetBoolean()).IsTrue();
		await Assert.That(refusal.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("referenced");
		await Assert.That(refusal.GetProperty("data").GetProperty("affectedReferences").EnumerateArray().Select(item => item.GetString())).Contains("skill/demo");
		await Assert.That(notFragment.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await notFragment.Content.ReadAsStringAsync()).IsEqualTo("Invalid fragment request.");
		await Assert.That(stores.Instruction.CallsTo("CreateFragmentAsync").Count).IsEqualTo(1);
	}

	[Test]
	public async Task Reset_All_needs_the_token_of_its_inspection_and_the_token_works_once()
	{
		var stores = Store();
		var inspected = ResetAllInspection(User, new InstructionExpectedRevision("skill/demo", "override", 2));
		stores.Instruction.Returns("InspectResetAllAsync", inspected).Returns("ResetAllAsync", inspected);
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;

		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset-all/inspect"));
		var token = inspection.GetProperty("confirmationToken").GetString();
		var withoutToken = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = Array.Empty<object>() });
		var unknownToken = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = "unknown" });
		var done = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = token });
		var again = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = token });

		await Assert.That(inspection.GetProperty("expiresAt").GetString()).IsNotEmpty();
		await Assert.That(inspection.GetProperty("owner").GetProperty("type").GetString()).IsEqualTo("cloud");
		await Assert.That(withoutToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await unknownToken.Content.ReadAsStringAsync()).IsEqualTo("Invalid confirmation token.");
		await Assert.That(done.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await again.Content.ReadAsStringAsync()).IsEqualTo("Invalid confirmation token.");
		var request = (ResetInstructionAllRequest)stores.Instruction.Single("ResetAllAsync").Arguments[2]!;
		await Assert.That(request.ExpectedRevisions!.Single()!.ExpectedRevision).IsEqualTo(2L);
	}

	[Test]
	public async Task A_Reset_All_after_the_inspected_impact_changed_needs_a_new_inspection()
	{
		var stores = Store();
		var impact = ResetAllInspection(User, new InstructionExpectedRevision("skill/demo", "override", 2));
		stores.Instruction.On("InspectResetAllAsync", _ => impact);
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;
		var inspection = await JsonAsync(await client.GetAsync("/api/instructions/reset-all/inspect"));

		// A newer save changed the impact, so the confirmation of the old inspection no longer matches.
		impact = ResetAllInspection(User, new InstructionExpectedRevision("skill/demo", "override", 3));
		var stale = await PostAsync(client, "/api/instructions/reset-all", new { expectedRevisions = inspection.GetProperty("expectedRevisions"), confirmationToken = inspection.GetProperty("confirmationToken").GetString() });

		await Assert.That(stale.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await stale.Content.ReadAsStringAsync()).IsEqualTo("Confirmation token does not authorize this request.");
		await Assert.That(stores.Instruction.CallsTo("ResetAllAsync")).IsEmpty();
	}

	[Test]
	public async Task A_Reset_All_that_the_store_refuses_for_stale_revisions_answers_409_with_the_current_inspection()
	{
		var stores = Store();
		var impact = ResetAllInspection(User, new InstructionExpectedRevision("skill/demo", "override", 2));
		stores.Instruction.Returns("InspectResetAllAsync", impact).On("ResetAllAsync", _ => throw new InstructionResetAllException("Reset All revisions are stale.", "revision-conflict", impact));
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
		using var clientScope = client;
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
		var stores = Store();
		var (host, client) = await StartAsync(stores);
		await using var hostScope = host;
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
