using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>Small builders of the fixed records that a test host answers with.</summary>
public static class Fixtures
{
	public const string Timestamp = "2026-01-01T00:00:00.000Z";

	/// <summary>The record of an entity. The reference is <c>ISS_</c>-style from the kind and the serial number.</summary>
	public static EntityRecord Record(
		string kind,
		string title,
		string status = "todo",
		string body = "",
		int serial = 1,
		string? priority = null,
		string? category = null,
		string? type = null,
		int revision = 1)
	{
		var prefix = kind switch
		{
			"initiative" => "INIT",
			"issue" => "ISS",
			"prd" => "PRD",
			"adr" => "ADR",
			"project" => "PRJ",
			"epic" => "EPIC",
			_ => kind.ToUpperInvariant(),
		};
		var reference = $"{prefix}_{serial:D26}"[..(prefix.Length + 27)];
		return new EntityRecord(
			Id: $"00000000-0000-0000-0000-{serial:D12}",
			Reference: reference,
			ShortReference: $"{prefix}_{serial:D6}",
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Kind: kind,
			Title: title,
			Status: status,
			Body: body,
			BodySource: "authored",
			Category: category,
			Priority: priority,
			Type: type,
			Revision: revision,
			ContentHash: ContentHash.ForEntity(title, body),
			CreatedAt: Timestamp,
			UpdatedAt: Timestamp);
	}

	public static EntitySummary Summary(string kind, string title, string status = "todo", int serial = 1) =>
		Record(kind, title, status, serial: serial).ToSummary();

	public static EntityDetails Details(EntityRecord entity, IReadOnlyList<EntityRelationLink>? incoming = null, IReadOnlyList<EntityRelationLink>? outgoing = null) =>
		new(entity, incoming ?? [], outgoing ?? [], [], [], null, [])
		{
			Comments = entity.Kind == "issue" ? new IssueCommentPage([], [], 0, null) : null,
		};
}
