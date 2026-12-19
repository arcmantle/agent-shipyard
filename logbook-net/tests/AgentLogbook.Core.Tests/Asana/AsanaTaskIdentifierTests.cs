using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests.Asana;

public class AsanaTaskIdentifierTests
{
	[Test]
	[Arguments("1209876543210987", "1209876543210987")]
	[Arguments("  1209876543210987  ", "1209876543210987")]
	[Arguments("https://app.asana.com/0/1200000000000001/1209876543210987", "1209876543210987")]
	[Arguments("https://app.asana.com/0/1200000000000001/1209876543210987/f", "1209876543210987")]
	[Arguments("https://app.asana.com/0/0/1209876543210987/f", "1209876543210987")]
	[Arguments("https://app.asana.com/0/inbox/1200000000000001/1209876543210987", "1209876543210987")]
	[Arguments("https://app.asana.com/0/search/1200000000000001/1209876543210987/f", "1209876543210987")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002/task/1209876543210987", "1209876543210987")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002/task/1209876543210987/focus?utm_source=copy", "1209876543210987")]
	[Arguments("https://app.asana.com/1/1200000000000001/task/1209876543210987", "1209876543210987")]
	public async Task ParseTaskGid_extracts_canonical_gid_from_raw_gid_and_urls(string input, string expected)
	{
		var gid = AsanaTaskIdentifier.ParseTaskGid(input);
		await Assert.That(gid).IsEqualTo(expected);
	}

	[Test]
	[Arguments("")]
	[Arguments("   ")]
	[Arguments("not-a-gid")]
	[Arguments("123-456")]
	[Arguments("https://example.com/0/1200/1209876543210987")]
	[Arguments("https://app.asana.com/0/1200")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002")]
	[Arguments("https://app.asana.com/1/1200000000000001/task/abc")]
	public async Task ParseTaskGid_rejects_invalid_inputs(string input)
	{
		await Assert.That(() => AsanaTaskIdentifier.ParseTaskGid(input)).Throws<ExternalTrackerLinkException>();
	}
}
