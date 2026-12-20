using System.Text.Json.Serialization;
using AgentLogbook.Core.ProjectGroups;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of the project and initiative reads, the bulk relation methods and the user directory.</summary>
public static class ProjectReadRpc
{
	public const string ListAllRelationsMethod = "listAllRelations";
	public const string ApplyRelationsMethod = "applyRelations";
	public const string ListProjectAdrsMethod = "listProjectAdrs";
	public const string GetProjectDiscoveryMethod = "getProjectDiscovery";
	public const string GetProjectSummaryMethod = "getProjectSummary";
	public const string GetInitiativeDetailMethod = "getInitiativeDetail";
	public const string GetInitiativeTabMethod = "getInitiativeTab";
	public const string GetSnapshotSignatureMethod = "getSnapshotSignature";
	public const string ListUsersMethod = "listUsers";
	public const string UpsertUserMethod = "upsertUser";

	/// <summary>The tabs of an initiative page.</summary>
	public static IReadOnlyList<string> InitiativeTabs { get; } =
		["overview", "issues", "plans", "prds", "adrs", "context", "userStories", "debt", "graph"];
}

/// <summary>The parameters of <see cref="ProjectReadRpc.ApplyRelationsMethod"/>.</summary>
public sealed record ApplyRelationsRequest(IReadOnlyList<RelationRecord>? Relations);

/// <summary>The result of <see cref="ProjectReadRpc.ApplyRelationsMethod"/>: how many relations were new.</summary>
public sealed record ApplyRelationsResult(int Inserted);

/// <summary>The parameters of <see cref="ProjectReadRpc.GetProjectDiscoveryMethod"/> and <see cref="ProjectReadRpc.GetProjectSummaryMethod"/>.</summary>
public sealed record ProjectIdRequest(string? ProjectId);

/// <summary>A project with the number of its epics and initiatives, plus its assigned project group ID when grouped.</summary>
public sealed record ProjectRollup(
	EntityRecord Project,
	int EpicCount,
	int InitiativeCount,
	int CompletedInitiativeCount,
	string? GroupId = null);

/// <summary>The result of project discovery. <see cref="Kind"/> is <c>available</c> with the projects and groups, or <c>unavailable</c> for a project that does not exist.</summary>
public sealed record ProjectDiscovery(string Kind)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<ProjectRollup>? Projects { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<ProjectGroupRecord>? Groups { get; init; }
}

/// <summary>The counts of one initiative, for the project summary and the overview tab.</summary>
public sealed record InitiativeRollup(
	EntitySummary Initiative,
	int AdrCount,
	int ContextTermCount,
	int DebtCount,
	int IssueCount,
	int TotalIssueCount,
	int CompletedIssueCount,
	int PlanCount,
	int PrdCount,
	int UserStoryCount);

/// <summary>An epic with the rollups of its initiatives.</summary>
public sealed record EpicRollup(EntitySummary Epic, IReadOnlyList<InitiativeRollup> Initiatives);

/// <summary>The totals of a project summary.</summary>
public sealed record ProjectSummaryCounts(int Epics, int Initiatives, int CompletedInitiatives);

/// <summary>The result of the project summary. <see cref="Kind"/> is <c>available</c> with the other fields, or <c>unavailable</c>.</summary>
public sealed record ProjectSummary(string Kind)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public EntitySummary? Project { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<EpicRollup>? Epics { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ProjectSummaryCounts? Counts { get; init; }
}

/// <summary>The parameters of <see cref="ProjectReadRpc.GetInitiativeDetailMethod"/>.</summary>
public sealed record GetInitiativeDetailRequest(string? InitiativeId);

/// <summary>The result of <see cref="ProjectReadRpc.GetInitiativeDetailMethod"/>.</summary>
public sealed record InitiativeDetail(EntityRecord Initiative);

/// <summary>The parameters of <see cref="ProjectReadRpc.GetInitiativeTabMethod"/>.</summary>
public sealed record GetInitiativeTabRequest(string? InitiativeId, string? Tab);

/// <summary>A glossary of a scope. <see cref="Exists"/> is false when nothing is stored: the other fields then have the defaults of the scope.</summary>
public sealed record ContextRecord(
	string? Id,
	string? Reference,
	string? ShortReference,
	string? CreatedBy,
	string? UpdatedBy,
	string Key,
	string ScopeKind,
	string? ScopeEntityId,
	string ScopeLabel,
	string Title,
	string Summary,
	int Revision,
	string ContentHash,
	string? CreatedAt,
	string? UpdatedAt,
	bool Exists);

/// <summary>One term of a glossary.</summary>
public sealed record ContextTermRecord(
	string Id,
	string Reference,
	string ShortReference,
	string CreatedBy,
	string UpdatedBy,
	string Term,
	string Definition,
	IReadOnlyList<string> Avoid,
	int Revision,
	string ContentHash,
	string CreatedAt,
	string UpdatedAt);

/// <summary>A glossary with its terms.</summary>
public sealed record ContextDetails(ContextRecord Context, IReadOnlyList<ContextTermRecord> Terms);

/// <summary>The result of <see cref="ProjectReadRpc.GetInitiativeTabMethod"/>. A tab sets the fields that it needs.</summary>
public sealed record InitiativeTabData(string Tab, IReadOnlyList<EntityRecord> Records, IReadOnlyList<RelationRecord> Relations)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public InitiativeRollup? Rollup { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ContextDetails? Context { get; init; }
}

/// <summary>A user of the tenant. <see cref="Id"/> derives from the authentication subject.</summary>
public sealed record UserDirectoryRecord(string Id, string AuthenticationSubject, string? DisplayName, string UpdatedAt);

/// <summary>The parameters of <see cref="ProjectReadRpc.UpsertUserMethod"/>.</summary>
public sealed record UpsertUserRequest(string? AuthenticationSubject, string? DisplayName);
