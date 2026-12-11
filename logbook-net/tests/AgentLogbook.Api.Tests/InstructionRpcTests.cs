using AgentLogbook.Core.Rpc;
using static AgentLogbook.Api.Tests.InstructionFixtures;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The instruction read methods through real HTTP requests on fake stores. The tests check the request that the host passes, the wire shape of the answers and the error data
/// and text of a refusal. What a database stores for an owner and a release is checked in <c>AgentLogbook.Storage.Postgres.Tests</c>, and the expansion of includes in
/// <c>AgentLogbook.Instructions.Tests</c>.
/// </summary>
public class InstructionRpcTests
{
	private const string Version = InstructionFixtures.Version;

	private const string Owner = "instruction-owner";

	private const string SkillText = "---\nname: demo\ndescription: Demo.\n---\n\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n";

	private static FakeStores Store()
	{
		var stores = new FakeStores();
		stores.Instruction
			.Returns("RetrieveAsync", new RetrievedInstruction("skill/demo", "skill", "Expanded text.\n", Source(), Version,
				[new InstructionFragmentSource("fragment/outer", Source()), new InstructionFragmentSource("fragment/inner", Source("override", 3))]))
			.Returns("ListAsync", new InstructionCatalog(Version,
				[
					new InstructionManagedItem("fragment/mine", "fragment", "Mine.", Source("personal", 2)),
					new InstructionManagedItem("skill/demo", "skill", SkillText, Source()),
				]))
			.On("ReadSourceAsync", arguments => (string)arguments[3]! switch
			{
				"skill/demo" => Document("skill/demo", "\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n", frontmatter: DemoFrontmatter),
				"fragment/outer" => Document("fragment/outer", "Mine outer.\n", "override", 2) with
				{
					ReleaseChanges = new InstructionReleaseChanges(Version, true, true, new InstructionDependencyChanges(["fragment/inner"], [], [])),
				},
				var other => throw new InstructionRpcException($"Instruction not found for release {Version}: {other}"),
			})
			.On("PreviewAsync", arguments => ((IReadOnlyList<PreviewInstructionChange?>?)arguments[4]) switch
			{
				null or { Count: 0 } => throw new InstructionRpcException("Instruction preview requires pending changes."),
				[{ Key: "fragment/nothing" }] => throw new InstructionRpcException("Instruction fragment not found: fragment/nothing", InstructionRpc.InvalidSourceReason, "skill/demo"),
				{ } changes => new InstructionPreview("skill/demo", "skill", changes[0]!.Frontmatter ?? DemoFrontmatter, "Pending " + changes[0]!.Body, Source(), Version, [], true, [changes[0]!.Key!]),
			});
		return stores;
	}

	[Test]
	public async Task A_retrieval_passes_the_login_as_owner_and_answers_the_body_the_source_and_each_fragment_with_its_source()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var result = await TestApi.ResultAsync(host, InstructionRpc.RetrieveMethod, new { version = Version, key = "skill/demo" });

		await Assert.That(result.GetProperty("body").GetString()).IsEqualTo("Expanded text.\n");
		await Assert.That(result.GetProperty("version").GetString()).IsEqualTo(Version);
		await Assert.That(result.GetProperty("kind").GetString()).IsEqualTo("skill");
		await Assert.That(result.GetProperty("source").GetProperty("type").GetString()).IsEqualTo("default");
		await Assert.That(result.GetProperty("fragments").EnumerateArray().Select(fragment => fragment.GetProperty("key").GetString()!)).IsEquivalentTo(["fragment/outer", "fragment/inner"]);
		await Assert.That(result.GetProperty("fragments")[1].GetProperty("source").GetProperty("revision").GetInt32()).IsEqualTo(3);
		await Assert.That(stores.Instruction.Single("RetrieveAsync").Texts.Take(4)).IsEquivalentTo(["local-" + Owner, Owner, Version, "skill/demo"]);
	}

	[Test]
	public async Task The_source_has_the_frontmatter_and_the_body_apart_and_the_catalog_keeps_the_whole_text()
	{
		await using var host = await TestApi.StartAsync(Store(), Owner, toolVersion: Version);

		var source = await TestApi.ResultAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "skill/demo" });
		var listed = await TestApi.ResultAsync(host, InstructionRpc.ListSourcesMethod, new { version = Version });

		await Assert.That(source.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(source.GetProperty("body").GetString()).IsEqualTo("\nIntro.\n<!-- include:fragment/outer -->\nEnd.\n");
		await Assert.That(source.TryGetProperty("releaseChanges", out _)).IsFalse();
		var item = listed.GetProperty("items").EnumerateArray().Single(candidate => candidate.GetProperty("key").GetString() == "skill/demo");
		await Assert.That(item.GetProperty("body").GetString()).IsEqualTo(SkillText);
		await Assert.That(item.TryGetProperty("frontmatter", out _)).IsFalse();
		await Assert.That(listed.GetProperty("items").EnumerateArray().Single(candidate => candidate.GetProperty("key").GetString() == "fragment/mine").GetProperty("source").GetProperty("type").GetString()).IsEqualTo("personal");
	}

	[Test]
	public async Task A_source_that_names_release_changes_keeps_them_in_the_answer()
	{
		await using var host = await TestApi.StartAsync(Store(), Owner, toolVersion: Version);

		var source = await TestApi.ResultAsync(host, InstructionRpc.ReadSourceMethod, new { version = Version, key = "fragment/outer" });

		var changes = source.GetProperty("releaseChanges");
		await Assert.That(changes.GetProperty("defaultVersion").GetString()).IsEqualTo(Version);
		await Assert.That(changes.GetProperty("newerDefaultAvailable").GetBoolean()).IsTrue();
		await Assert.That(changes.GetProperty("defaultChanged").GetBoolean()).IsTrue();
		await Assert.That(changes.GetProperty("dependencies").GetProperty("added").EnumerateArray().Select(key => key.GetString()!)).IsEquivalentTo(["fragment/inner"]);
		await Assert.That(changes.GetProperty("dependencies").GetProperty("removed").GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task A_preview_passes_the_pending_changes_with_or_without_frontmatter_and_answers_what_the_store_gives()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		var whole = await TestApi.ResultAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "fragment/inner", body = "Pending inner.\n" } },
		});
		var apart = await TestApi.ResultAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "skill/demo", frontmatter = "---\nname: edited\n---\n", body = "Edited\n" } },
		});

		await Assert.That(whole.GetProperty("pending").GetBoolean()).IsTrue();
		await Assert.That(whole.GetProperty("pendingKeys").EnumerateArray().Select(key => key.GetString()!)).IsEquivalentTo(["fragment/inner"]);
		await Assert.That(whole.GetProperty("frontmatter").GetString()).IsEqualTo(DemoFrontmatter);
		await Assert.That(apart.GetProperty("frontmatter").GetString()).IsEqualTo("---\nname: edited\n---\n");
		var changes = stores.Instruction.CallsTo("PreviewAsync").Select(call => (IReadOnlyList<PreviewInstructionChange?>)call.Arguments[4]!).ToList();
		await Assert.That(changes[0][0]!.Frontmatter).IsNull();
		await Assert.That(changes[1][0]!.Frontmatter).IsEqualTo("---\nname: edited\n---\n");
	}

	[Test]
	public async Task A_preview_that_breaks_the_include_rules_fails_with_structured_error_data()
	{
		await using var host = await TestApi.StartAsync(Store(), Owner, toolVersion: Version);

		var missing = (await TestApi.CallAsync(host, InstructionRpc.PreviewMethod, new
		{
			version = Version,
			key = "skill/demo",
			changes = new object[] { new { key = "fragment/nothing", body = "<!-- include:fragment/nothing -->" } },
		})).GetProperty("error");

		await Assert.That(missing.GetProperty("message").GetString()).IsEqualTo("Instruction fragment not found: fragment/nothing");
		await Assert.That(missing.GetProperty("data").GetProperty("instructionError").GetBoolean()).IsTrue();
		await Assert.That(missing.GetProperty("data").GetProperty("reason").GetString()).IsEqualTo(InstructionRpc.InvalidSourceReason);
		await Assert.That(missing.GetProperty("data").GetProperty("key").GetString()).IsEqualTo("skill/demo");
	}

	[Test]
	public async Task The_requests_that_name_nothing_usable_fail_with_the_message_of_the_TypeScript_host()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, Owner, toolVersion: Version);

		async Task<string> MessageAsync(string method, object parameters) =>
			(await TestApi.CallAsync(host, method, parameters)).GetProperty("error").GetProperty("message").GetString()!;

		await Assert.That(await MessageAsync(InstructionRpc.ReadSourceMethod, new { version = Version, key = "skill/none" })).IsEqualTo("Instruction not found for release 2.0.0: skill/none");
		await Assert.That(await MessageAsync(InstructionRpc.PreviewMethod, new { version = Version, key = "skill/demo", changes = Array.Empty<object>() })).IsEqualTo("Instruction preview requires pending changes.");
		await Assert.That(await MessageAsync(InstructionRpc.RetrieveMethod, new { version = Version })).IsEqualTo("Instruction request needs key.");
		await Assert.That(await MessageAsync(InstructionRpc.ListSourcesMethod, new { key = "skill/demo" })).IsEqualTo("Instruction request needs version.");
		await Assert.That(stores.Instruction.CallsTo("RetrieveAsync")).IsEmpty();
		await Assert.That(stores.Instruction.CallsTo("ListAsync")).IsEmpty();
	}
}
