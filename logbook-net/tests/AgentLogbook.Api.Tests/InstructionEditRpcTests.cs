using AgentLogbook.Core.Rpc;
using static AgentLogbook.Api.Tests.InstructionFixtures;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The instruction editing methods through real HTTP requests on fake stores. The tests check what the host reads from the request, the owner and tenant that it passes, and the
/// error data of a refusal. The rules of the instruction store are checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class InstructionEditRpcTests
{
	private const string Version = InstructionFixtures.Version;

	private const string Owner = "edit-owner";

	private static FakeStores Store()
	{
		var stores = new FakeStores();
		stores.Instruction
			.On("SaveAsync", arguments => ((SaveInstructionSourceRequest)arguments[2]!).ExpectedRevision == 1
				? Document("skill/demo", ((SaveInstructionSourceRequest)arguments[2]!).Body!, "override", 2, ((SaveInstructionSourceRequest)arguments[2]!).Frontmatter!)
				: ((SaveInstructionSourceRequest)arguments[2]!).ExpectedRevision == 7
					? throw new InstructionWriteException("Instruction fragment cycle.", "invalid-source", Document("skill/demo", "\nIntro.\n", frontmatter: DemoFrontmatter))
					: throw new InstructionWriteException(
						"Instruction revision conflict: {\"key\":\"skill/demo\"}", "revision-conflict", Document("skill/demo", "\nMy text.\n", "override", 2, DemoFrontmatter)))
			.On("CreateFragmentAsync", arguments => ((CreateInstructionFragmentRequest)arguments[2]!).Key == "fragment/mine"
				? Document("fragment/mine", "Mine.\n", "personal")
				: throw new InstructionFragmentException("Instruction fragment key must start with fragment/.", "invalid-source"))
			.On("RemoveFragmentAsync", arguments => throw new InstructionFragmentException(
				"Instruction fragment is referenced.", "referenced", Document("fragment/mine", "Mine.\n", "personal"), ["skill/demo"]))
			.Returns("CommitChangesAsync", new InstructionChangesResult(Version,
			[
				new InstructionChangeResult("save", Document("fragment/inner", "Committed.\n", "override", 2)),
				new InstructionChangeResult("save", Document("fragment/outer", "Plain outer.\n", "override", 2)),
			]));
		return stores;
	}

	[Test]
	public async Task A_save_passes_the_frontmatter_and_body_apart_with_the_owner_of_the_login_and_a_stale_revision_names_the_current_source()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var saved = await TestApi.ResultAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "skill/demo", frontmatter = DemoFrontmatter, body = "\nMy text.\n", expectedRevision = 1,
		});
		var stale = (await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new
		{
			version = Version, key = "skill/demo", body = "Again.\n", expectedRevision = 2,
		})).GetProperty("error");

		await Assert.That(saved.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(saved.GetProperty("body").GetString()).IsEqualTo("\nMy text.\n");
		await Assert.That(saved.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("override");
		await Assert.That(saved.GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(saved.GetProperty("source").GetProperty("defaultVersion").GetString()).IsEqualTo(Version);
		await Assert.That(stale.GetProperty("message").GetString()).StartsWith("Instruction revision conflict: {\"key\":\"skill/demo\"");
		var data = stale.GetProperty("data");
		await Assert.That(data.GetProperty("instructionWriteError").GetBoolean()).IsTrue();
		await Assert.That(data.GetProperty("reason").GetString()).IsEqualTo("revision-conflict");
		await Assert.That(data.GetProperty("currentSource").GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(data.GetProperty("currentSource").GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(2);
		var broken = (await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "skill/demo", body = "x", expectedRevision = 7 })).GetProperty("error");
		await Assert.That(broken.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(broken.GetProperty("data").GetProperty("currentSource").GetProperty("key").GetString()).IsEqualTo("skill/demo");
		var call = stores.Instruction.CallsTo("SaveAsync")[0].Arguments;
		await Assert.That(call[0]).IsEqualTo("local-" + Owner);
		await Assert.That(call[1]).IsEqualTo(Owner);
	}

	[Test]
	public async Task A_request_without_a_version_or_a_key_is_refused_before_the_store_is_asked()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var noVersion = (await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new { key = "fragment/inner", body = "x", expectedRevision = 1 })).GetProperty("error");
		var noKey = (await TestApi.CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, body = "x" })).GetProperty("error");
		var noCommitVersion = (await TestApi.CallAsync(host, InstructionRpc.CommitChangesMethod, new { changes = Array.Empty<object>() })).GetProperty("error");

		await Assert.That(noVersion.GetProperty("message").GetString()).IsEqualTo("Instruction request needs version.");
		await Assert.That(noKey.GetProperty("message").GetString()).IsEqualTo("Instruction request needs key.");
		await Assert.That(noCommitVersion.GetProperty("message").GetString()).IsEqualTo("Instruction request needs version.");
		await Assert.That(stores.Instruction.Calls).IsEmpty();
	}

	[Test]
	public async Task The_owner_that_the_host_passes_is_the_login_of_each_host()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);
		await using var other = await TestApi.StartAsync(stores, "other-owner", toolVersion: Version);

		await TestApi.ResultAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Mine.\n", expectedRevision = 1 });
		await TestApi.ResultAsync(other, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "Theirs.\n", expectedRevision = 1 });

		var owners = stores.Instruction.CallsTo("SaveAsync").Select(call => (string)call.Arguments[1]!);
		await Assert.That(owners).IsEquivalentTo([Owner, "other-owner"]);
	}

	[Test]
	public async Task A_fragment_refusal_keeps_its_reason_current_source_and_references_in_the_error_data()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var created = await TestApi.ResultAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "fragment/mine", body = "Mine.\n" });
		var badKey = (await TestApi.CallAsync(host, InstructionRpc.CreateFragmentMethod, new { version = Version, key = "skill/mine", body = "x" })).GetProperty("error");
		var referenced = (await TestApi.CallAsync(host, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1 })).GetProperty("error");

		await Assert.That(created.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("personal");
		await Assert.That(badKey.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("invalid-source");
		await Assert.That(badKey.GetProperty("data").GetProperty("affectedReferences").GetArrayLength()).IsEqualTo(0);
		await Assert.That(badKey.GetProperty("data").TryGetProperty("currentSource", out _)).IsFalse();
		await Assert.That(referenced.GetProperty("data").GetProperty("instructionFragmentError").GetBoolean()).IsTrue();
		await Assert.That(referenced.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo("referenced");
		await Assert.That(referenced.GetProperty("data").GetProperty("affectedReferences")[0].GetString()).IsEqualTo("skill/demo");
		await Assert.That(referenced.GetProperty("data").GetProperty("currentSource").GetProperty("body").GetString()).IsEqualTo("Mine.\n");
	}

	[Test]
	public async Task A_commit_passes_every_change_in_order_and_answers_the_result_of_each()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var committed = await TestApi.ResultAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version,
			changes = new object[]
			{
				new { operation = "save", key = "fragment/inner", frontmatter = "", body = "Committed.\n", expectedRevision = 1 },
				new { operation = "remove", key = "fragment/mine", expectedRevision = 3 },
			},
		});

		await Assert.That(committed.GetProperty("changes").GetArrayLength()).IsEqualTo(2);
		await Assert.That(committed.GetProperty("changes")[0].GetProperty("operation").GetString()).IsEqualTo("save");
		await Assert.That(committed.GetProperty("changes")[1].GetProperty("source").GetProperty("body").GetString()).IsEqualTo("Plain outer.\n");
		var request = (CommitInstructionChangesRequest)stores.Instruction.Single("CommitChangesAsync").Arguments[2]!;
		await Assert.That(request.Changes!.Select(change => change!.Operation!)).IsEquivalentTo(["save", "remove"]);
		await Assert.That(request.Changes![0]!.Body).IsEqualTo("Committed.\n");
		await Assert.That(request.Changes![1]!.ExpectedRevision).IsEqualTo(3);
	}

	[Test]
	public async Task Compare_and_dependency_inspection_pass_the_version_and_key_and_answer_the_store_result()
	{
		var stores = new FakeStores();
		stores.Instruction
			.Returns("CompareAsync", new InstructionComparison(Version, "fragment/outer", Document("fragment/outer", "My outer.\n", "override", 2), Document("fragment/outer", "Outer start.\n"), true, []))
			.Returns("InspectDependenciesAsync", new InstructionDependencyInspection(Version, "skill/demo", Source(), [new InstructionDependency("fragment/outer", true, Source("override", 2))], [], ["fragment/outer"]));
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var compared = await TestApi.ResultAsync(host, InstructionRpc.CompareSourceMethod, new { version = Version, key = "fragment/outer" });
		var dependencies = await TestApi.ResultAsync(host, InstructionRpc.InspectDependenciesMethod, new { version = Version, key = "skill/demo" });

		await Assert.That(compared.GetProperty("different").GetBoolean()).IsTrue();
		await Assert.That(compared.GetProperty("currentSource").GetProperty("body").GetString()).IsEqualTo("My outer.\n");
		await Assert.That(compared.GetProperty("defaultSource").GetProperty("body").GetString()).IsEqualTo("Outer start.\n");
		await Assert.That(compared.GetProperty("newerDefaultVersions").GetArrayLength()).IsEqualTo(0);
		await Assert.That(dependencies.GetProperty("dependencies")[0].GetProperty("key").GetString()).IsEqualTo("fragment/outer");
		await Assert.That(dependencies.GetProperty("modifiedFragments")[0].GetString()).IsEqualTo("fragment/outer");
		await Assert.That(stores.Instruction.Single("CompareAsync").Texts.Skip(2).Take(2)).IsEquivalentTo([Version, "fragment/outer"]);
		await Assert.That(stores.Instruction.Single("InspectDependenciesAsync").Texts.Skip(2).Take(2)).IsEquivalentTo([Version, "skill/demo"]);
	}

	[Test]
	public async Task A_revision_that_is_not_a_whole_number_is_read_as_revision_0_so_that_the_store_refuses_it_as_an_invalid_save()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x", expectedRevision = 1.5 });
		await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x", expectedRevision = "1" });
		await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x", expectedRevision = 1e300 });
		await TestApi.CallAsync(host, InstructionRpc.SaveSourceMethod, new { version = Version, key = "fragment/inner", body = "x" });
		await TestApi.CallAsync(host, InstructionRpc.RemoveFragmentMethod, new { version = Version, key = "fragment/mine", expectedRevision = 1.5 });
		await TestApi.CallAsync(host, InstructionRpc.CommitChangesMethod, new
		{
			version = Version, changes = new object[] { new { operation = "save", key = "fragment/inner", body = "x", expectedRevision = 1.5 } },
		});

		var saves = stores.Instruction.CallsTo("SaveAsync").Select(call => ((SaveInstructionSourceRequest)call.Arguments[2]!).ExpectedRevision).ToList();
		await Assert.That(saves).IsEquivalentTo(new long?[] { 0, 0, 0, null });
		await Assert.That(((RemoveInstructionFragmentRequest)stores.Instruction.Single("RemoveFragmentAsync").Arguments[2]!).ExpectedRevision).IsEqualTo(0);
		await Assert.That(((CommitInstructionChangesRequest)stores.Instruction.Single("CommitChangesAsync").Arguments[2]!).Changes![0]!.ExpectedRevision).IsEqualTo(0);
	}
}
