using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>Instruction values for the tests of the handlers and routes, so that a fake store has something to answer with.</summary>
internal static class InstructionFixtures
{
	public const string Version = "2.0.0";

	public const string DemoFrontmatter = "---\nname: demo\ndescription: Demo.\n---\n";

	public static InstructionSource Source(string type = "default", int revision = 1) => new(type, revision, "hash-" + revision, Version);

	public static InstructionSourceDocument Document(string key, string body, string type = "default", int revision = 1, string frontmatter = "") =>
		new(key, key.StartsWith("fragment/", StringComparison.Ordinal) ? "fragment" : "skill", frontmatter, body, Source(type, revision), Version);

	public static InstructionResetAllInspection ResetAllInspection(string user, params InstructionExpectedRevision[] revisions) =>
		new(Version, new InstructionOwner("cloud", "local-" + user, user), [], [], [], revisions);
}
