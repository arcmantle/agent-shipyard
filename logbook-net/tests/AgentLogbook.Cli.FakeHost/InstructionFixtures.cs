using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>Fixed instruction records for a test host. The text of an instruction is a short fixed body.</summary>
public static class InstructionFixtures
{
	public const string SkillKey = "skill/domain-modeling";
	public const string FragmentKey = "fragment/agent-logbook-language";

	public static InstructionSource DefaultSource(int revision = 1) => new("default", revision, "hash-" + revision);

	public static InstructionSource OverrideSource(int revision = 1, string defaultVersion = "1.0.0") => new("override", revision, "hash-override-" + revision, defaultVersion);

	public static InstructionSourceDocument Document(string key, string body = "Body.\n", string frontmatter = "---\nname: x\n---\n", string version = "1.0.0", InstructionSource? source = null) =>
		new(key, key.StartsWith("fragment/", StringComparison.Ordinal) ? "fragment" : "skill", frontmatter, body, source ?? DefaultSource(), version);

	public static RetrievedInstruction Retrieved(string key, string body, string version, params string[] fragmentKeys) =>
		new(key, "skill", body, DefaultSource(), version, [.. fragmentKeys.Select(fragment => new InstructionFragmentSource(fragment, DefaultSource()))]);
}
