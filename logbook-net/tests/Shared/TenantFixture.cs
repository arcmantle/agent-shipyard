using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Testing;

/// <summary>Tenant-level data (themes, canvas scripts, background images, project groups, a shared context with a term, a user) for the tests of the Git mirror and its restore.</summary>
internal static class TenantFixture
{
	public const string Secret = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";
	public const string OlderSecret = "ghp_zyxwvutsrqponmlkjihgfedcba9876543210";
	public const string ScriptId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0001";
	public const string ImageId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0002";
	public const string ThemeId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0003";
	public const string ContextId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0004";
	public const string TermId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0005";
	public const string UserId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0006";
	public const string GroupId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0007";
	public const string GroupProjectIdA = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0008";
	public const string GroupProjectIdB = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0009";
	public const string Stamp = "2026-12-10T01:23:19.741Z";

	public static readonly byte[] ImageBytes = [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80];

	private static CanonicalDelta Delta(string id, int revision, JsonObjectPair pair, RevisionPatchRecordKind kind)
	{
		var patch = ReverseFieldPatch.Create(pair.Newer, pair.Older, ReversePatchRegistry.For(kind));
		return new CanonicalDelta(id, revision, UserId, Stamp, patch.PatchFormat, patch.ReversePatch);
	}

	private readonly record struct JsonObjectPair(System.Text.Json.Nodes.JsonObject Newer, System.Text.Json.Nodes.JsonObject Older);

	/// <summary>A shared context. With <paramref name="olderTitle"/> it has two revisions, and the first one has that title and summary.</summary>
	public static CanonicalContextChain Context(string title, string summary, string? olderTitle = null, string? olderSummary = null)
	{
		var head = new CanonicalContextHead(ContextId, "CTX_SHARED", null, UserId, UserId, "shared", null, title, summary, olderTitle is null ? 1 : 2, "", Stamp, Stamp);
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var first = olderTitle is null ? head : head with { Title = olderTitle, Summary = olderSummary ?? summary, Revision = 1 };
		var deltas = new List<CanonicalDelta> { Delta("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0010", 1, new(ProjectBundle.ContextState(first), ProjectBundle.ContextState(first)), RevisionPatchRecordKind.Context) };
		if (olderTitle is not null)
		{
			deltas.Add(Delta("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0011", 2, new(ProjectBundle.ContextState(head), ProjectBundle.ContextState(first)), RevisionPatchRecordKind.Context));
		}

		return new CanonicalContextChain(head, deltas);
	}

	/// <summary>A term of the shared context. With <paramref name="olderDefinition"/> it has two revisions.</summary>
	public static CanonicalContextTermChain Term(string term, string definition, string? olderDefinition = null)
	{
		var head = new CanonicalContextTermHead(TermId, "TERM_SHARED", null, UserId, UserId, "shared", term, definition, ["backup"], false, olderDefinition is null ? 1 : 2, "", Stamp, Stamp);
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var first = olderDefinition is null ? head : head with { Definition = olderDefinition, Revision = 1 };
		var deltas = new List<CanonicalDelta> { Delta("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0020", 1, new(ProjectBundle.TermState(first), ProjectBundle.TermState(first)), RevisionPatchRecordKind.ContextTerm) };
		if (olderDefinition is not null)
		{
			deltas.Add(Delta("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0021", 2, new(ProjectBundle.TermState(head), ProjectBundle.TermState(first)), RevisionPatchRecordKind.ContextTerm));
		}

		return new CanonicalContextTermChain(head, deltas);
	}

	/// <summary>One of each: a theme that uses the canvas script and the image, the script, the image, a shared context with one term, its author, and a project group. It holds no secret.</summary>
	public static TenantArchiveContent Clean(string themeName = "Night") => new(
		[new ArchiveTheme(ThemeId, themeName, "night", "dark", false, true, """{"--accent":"#112233"}""", "image", ImageId, ScriptId, """{"speed":2}""", 0.5, 4, 0.9, 8, Stamp, Stamp, "tile", """{"x":0.1,"y":0.2,"width":0.5,"height":0.5}""")],
		[new ArchiveCanvasScript(ScriptId, "Waves", "waves", "A script.", "export default () => {};\n", false, Stamp, Stamp)],
		[new ArchiveBackgroundImage(ImageId, "sky.png", "image/png", Stamp, ImageBytes)],
		[Context("Shared glossary", "Shared terms.")],
		[Term("Mirror", "A copy in git.")],
		[new UserDirectoryRecord(UserId, "subject-1", "A user", Stamp)],
		[new ProjectGroupRecord(GroupId, "Shipyard", "Umbrella group.", "blue", "ship", 1, [GroupProjectIdA, GroupProjectIdB], Stamp, Stamp)]);

	/// <summary>
	/// The same content with a secret in every text of the section that a detector can read: the theme name, slug, tokens (key and value) and canvas script parameters;
	/// the script name, slug, description and source; the image file name; the project group name and description; the context title and summary, the term and its definition (the older revision of the
	/// context and of the term holds <see cref="OlderSecret"/>); the display name of the user.
	/// </summary>
	public static TenantArchiveContent WithSecrets() => new(
		[new ArchiveTheme(ThemeId, $"Night {Secret}", $"night-{Secret}", "dark", false, true, $$"""{"--accent":"#112233","note {{Secret}}":"value {{Secret}}"}""", "image", ImageId, ScriptId, $$"""{"speed":2,"token":"{{Secret}}"}""", 0.5, 4, 0.9, 8, Stamp, Stamp)],
		[new ArchiveCanvasScript(ScriptId, $"Waves {Secret}", $"waves-{Secret}", $"A script {Secret}.", $"// {Secret}\nexport default () => {{}};\n", false, Stamp, Stamp)],
		[new ArchiveBackgroundImage(ImageId, $"sky-{Secret}.png", "image/png", Stamp, ImageBytes)],
		[Context($"Shared {Secret}", $"Terms {Secret}.", $"Older {OlderSecret}", $"Older terms {OlderSecret}.")],
		[Term($"Mirror {Secret}", $"A copy {Secret}.", $"An older copy {OlderSecret}.")],
		[new UserDirectoryRecord(UserId, "subject-1", $"User {Secret}", Stamp)],
		[new ProjectGroupRecord(GroupId, $"Shipyard {Secret}", $"Umbrella {Secret}.", "blue", "ship", 1, [GroupProjectIdA, GroupProjectIdB], Stamp, Stamp)]);
}
