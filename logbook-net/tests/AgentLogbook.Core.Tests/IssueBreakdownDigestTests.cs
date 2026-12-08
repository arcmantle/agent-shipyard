using System.Text.Json.Nodes;
using AgentLogbook.Core.Entities;

namespace AgentLogbook.Core.Tests;

/// <summary>The expected values come from <c>computeProposedIssueBreakdownSnapshotDigest</c> of the TypeScript release.</summary>
public class IssueBreakdownDigestTests
{
	[Test]
	public async Task The_digest_is_the_sha256_of_the_compact_json_in_the_key_order_of_the_input()
	{
		var issues = JsonNode.Parse("[{\"key\":\"a\",\"title\":\"T\\u00eftle \\\"q\\\" \\u2028 \\n\",\"scope\":[\"x\"],\"relationReferences\":[{\"relationType\":\"blocks\",\"targetKey\":\"b\"}],\"extra\":{\"n\":[1,2.5,null,true]}}]")!.AsArray();

		var digest = IssueBreakdownDigest.Compute("11111111-1111-4111-8111-111111111111", "INIT_REF", issues);

		await Assert.That(digest).IsEqualTo("03793b34e492eb68c03c14130f2d1b54f9d3c4372b2cf572c8bb289837ae4389");
	}

	[Test]
	public async Task A_different_key_order_gives_a_different_digest()
	{
		var first = JsonNode.Parse("""[{"key":"a","title":"A"}]""")!.AsArray();
		var second = JsonNode.Parse("""[{"title":"A","key":"a"}]""")!.AsArray();

		await Assert.That(IssueBreakdownDigest.Compute("id", "REF", first)).IsNotEqualTo(IssueBreakdownDigest.Compute("id", "REF", second));
	}
}
