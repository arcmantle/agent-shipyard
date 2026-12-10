using AgentLogbook.Client;

namespace AgentLogbook.Client.Tests;

public class BodyBackfillTests
{
	[Test]
	public async Task No_kind_selects_all_kinds_and_named_kinds_lose_duplicates()
	{
		await Assert.That(BodyBackfill.ParseKinds([])).IsEquivalentTo(BodyBackfill.Kinds);
		await Assert.That(BodyBackfill.ParseKinds(["issue", "adr", "issue"])).IsEquivalentTo(["issue", "adr"]);
	}

	[Test]
	public async Task An_unknown_kind_is_refused_with_the_list_of_kinds()
	{
		var exception = Assert.Throws<BackfillKindException>(() => BodyBackfill.ParseKinds(["issue", "nope", "x"]));

		await Assert.That(exception.Message).IsEqualTo(
			"Unsupported backfill kinds: nope, x. Supported kinds: project, epic, version, initiative, issue, prd, userStory, adr.");
	}
}
