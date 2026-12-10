using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the database snapshot. The method <c>getSnapshotSignature</c> is in <see cref="ProjectReadRpc"/>.</summary>
public static class SnapshotRpc
{
	public const string GetDatabaseSnapshotMethod = "getDatabaseSnapshot";
}

/// <summary>The glossaries of a snapshot: the shared glossary and the glossary of each initiative.</summary>
public sealed record SnapshotContexts(ContextDetails Shared, IReadOnlyList<ContextDetails> Initiatives);

/// <summary>
/// The whole project data of a tenant, or of one project, for the website and for export. <see cref="IssueComments"/> has the newest page
/// of the comments of each issue, by issue ID.
/// </summary>
public sealed record DatabaseSnapshot(
	string GeneratedAt,
	IReadOnlyList<UserDirectoryRecord> Users,
	IReadOnlyDictionary<string, IssueCommentPage> IssueComments,
	IReadOnlyList<PlanEntryRecord> PlanEntries,
	IReadOnlyList<EntityRecord> Entities,
	IReadOnlyList<RelationRecord> Relations,
	IReadOnlyList<EntityRecord> Orphans,
	IReadOnlyList<EntityRecord> ProjectAdrs,
	IReadOnlyList<InitiativeBundle> Initiatives,
	SnapshotContexts Contexts);

/// <summary>The result of a snapshot of one project. <see cref="Kind"/> is <c>available</c> with the snapshot, or <c>unavailable</c> for a project that does not exist.</summary>
public sealed record ProjectSnapshot(string Kind)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DatabaseSnapshot? Snapshot { get; init; }
}
