using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests.Asana;

public class AsanaBoardIdentifierTests
{
	[Test]
	[Arguments("1200000000000002", "1200000000000002")]
	[Arguments("  1200000000000002  ", "1200000000000002")]
	[Arguments("https://app.asana.com/0/1200000000000002", "1200000000000002")]
	[Arguments("https://app.asana.com/0/1200000000000002/", "1200000000000002")]
	[Arguments("https://app.asana.com/0/1200000000000002/board", "1200000000000002")]
	[Arguments("https://app.asana.com/0/1200000000000002/list", "1200000000000002")]
	[Arguments("https://app.asana.com/0/1200000000000002/overview", "1200000000000002")]
	[Arguments("https://app.asana.com/0/1200000000000002/timeline?utm_source=copy", "1200000000000002")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002", "1200000000000002")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002/board", "1200000000000002")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002/board/1200000000000099", "1200000000000002")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002/list/1200000000000099?view=1", "1200000000000002")]
	public async Task ParseBoardGid_extracts_canonical_gid_from_raw_gid_and_urls(string input, string expected)
	{
		var gid = AsanaBoardIdentifier.ParseBoardGid(input);
		await Assert.That(gid).IsEqualTo(expected);
	}

	[Test]
	[Arguments("")]
	[Arguments("   ")]
	[Arguments("0")]
	[Arguments("not-a-gid")]
	[Arguments("123-456")]
	[Arguments("1200\n0002")]
	[Arguments("ftp://app.asana.com/0/1200000000000002/board")]
	[Arguments("https://example.com/0/1200000000000002/board")]
	[Arguments("https://app.asana.com/0/")]
	[Arguments("https://app.asana.com/0/0/1209876543210987/f")]
	[Arguments("https://app.asana.com/0/1200000000000002/1209876543210987")]
	[Arguments("https://app.asana.com/0/1200000000000002/1209876543210987/f")]
	[Arguments("https://app.asana.com/0/inbox/1200000000000001/1209876543210987")]
	[Arguments("https://app.asana.com/0/1200000000000002/unknown-view")]
	[Arguments("https://app.asana.com/1/1200000000000001/task/1209876543210987")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/abc")]
	[Arguments("https://app.asana.com/1/1200000000000001/project/1200000000000002/task/1209876543210987")]
	public async Task ParseBoardGid_rejects_invalid_inputs(string input)
	{
		await Assert.That(() => AsanaBoardIdentifier.ParseBoardGid(input)).Throws<ExternalTrackerLinkException>();
	}
}
