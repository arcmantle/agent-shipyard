using System.Text.Json.Serialization;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>The wire contract of the migration bundle, the project restore, and the tenant-level data of the Git mirror.</summary>
public static class MigrationRpc
{
	public const string ExportMigrationBundleMethod = "exportMigrationBundle";
	public const string ExportTenantMigrationBundleMethod = "exportTenantMigrationBundle";
	public const string ImportMigrationBundleMethod = "importMigrationBundle";
	public const string RestoreProjectBundleMethod = "restoreProjectBundle";
	public const string CopyMigrationBundleMethod = "copyMigrationBundle";
	public const string CountMigrationRecordsMethod = "countMigrationRecords";
	/// <summary>Asks whether an import of a whole-tenant bundle would find the tenant empty. It only reads.</summary>
	public const string CheckMigrationTargetMethod = "checkMigrationTarget";
	public const string ExportTenantContentMethod = "exportTenantContent";
	public const string CheckTenantContentMethod = "checkTenantContent";
	public const string RestoreTenantContentMethod = "restoreTenantContent";
}

/// <summary>A stored issue-breakdown draft row. The snapshot stays opaque JSON text.</summary>
public sealed record MigrationIssueBreakdownDraft(
	string Id,
	string TargetId,
	string Status,
	string SnapshotJson,
	string SnapshotDigest,
	string? ApprovedAt,
	string CreatedIssueReferences,
	string CreatedAt,
	string UpdatedAt);

/// <summary>The settings of one project. The Prospector settings and typed Project settings stay JSON text.</summary>
public sealed record MigrationProjectSettings(
	string ProjectId,
	string ProspectorSettings,
	string Settings = "{}",
	int Revision = 0,
	string? UpdatedAt = null);

public sealed record MigrationInstructionOverride(string ItemKey, string Kind, string Body, int Revision, string ContentHash, string DefaultVersion);

public sealed record MigrationInstructionFragment(string ItemKey, int Revision, string Body, string ContentHash, bool Removed);

public sealed record MigrationInstructionHistoryEntry(string ItemKey, int Revision, string Kind, string Body, string ContentHash, string DefaultVersion, bool IsDefault);

/// <summary>One owner's personal instruction state. The importer becomes the owner.</summary>
public sealed record MigrationInstructions(
	IReadOnlyList<MigrationInstructionOverride> Overrides,
	IReadOnlyList<MigrationInstructionFragment> PersonalFragments,
	IReadOnlyList<MigrationInstructionHistoryEntry> History)
{
	public static MigrationInstructions Empty { get; } = new([], [], []);

	[System.Text.Json.Serialization.JsonIgnore]
	public int Count => Overrides.Count + PersonalFragments.Count + History.Count;
}

/// <summary>A stored External-tracker link of one initiative.</summary>
public sealed record MigrationExternalTrackerLink(
	string Id,
	string ProjectId,
	string InitiativeId,
	string Provider,
	string ParentExternalId,
	string? ManagedSubtaskId,
	string? LastPushAt,
	string? LastPushHash,
	string CreatedAt,
	string UpdatedAt);

/// <summary>The time at which a project joined its group. The members of a group are read in this order.</summary>
public sealed record MigrationProjectGroupMember(string ProjectId, string CreatedAt);

/// <summary>
/// The records that only a whole-tenant migration carries: the project groups with their members and custom icons, the External-tracker links, and
/// the Theme Studio rows of the login. The importer becomes the owner of the Theme Studio rows.
/// </summary>
public sealed record MigrationTenantData(
	IReadOnlyList<ProjectGroupRecord> ProjectGroups,
	IReadOnlyList<ArchiveProjectGroupCustomIcon> ProjectGroupCustomIcons,
	IReadOnlyList<MigrationProjectGroupMember> ProjectGroupMembers,
	IReadOnlyList<MigrationExternalTrackerLink> ExternalTrackerLinks,
	IReadOnlyList<ArchiveTheme> Themes,
	IReadOnlyList<ArchiveCanvasScript> CanvasScripts,
	IReadOnlyList<ArchiveBackgroundImage> BackgroundImages);

/// <summary>Everything that a one-time migration, or a project archive, carries for one tenant.</summary>
public sealed record MigrationBundle(
	CanonicalChainBundle Chains,
	IReadOnlyList<RelationRecord> Relations,
	IReadOnlyList<MigrationIssueBreakdownDraft> IssueBreakdownDrafts,
	IReadOnlyList<MigrationProjectSettings> ProjectSettings,
	MigrationInstructions Instructions,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MigrationTenantData? TenantData = null);

/// <summary>The request of <see cref="MigrationRpc.ImportMigrationBundleMethod"/> and <see cref="MigrationRpc.RestoreProjectBundleMethod"/>.</summary>
public sealed record MigrationBundleRequest(MigrationBundle? Bundle);

/// <summary>The answer of <see cref="MigrationRpc.CheckMigrationTargetMethod"/>. <paramref name="Empty"/> is false when the import would refuse the tenant.</summary>
public sealed record MigrationTargetCheck(bool Empty);

/// <summary>The record counts of each migrated feature. A migration compares the counts of the source and of the destination.</summary>
public sealed record MigrationRecordCounts(
	int Entities,
	int Relations,
	int Contexts,
	int ContextTerms,
	int IssueComments,
	int PlanEntries,
	int CompletionObservations,
	int RevisionEntries,
	int IssueBreakdownDrafts,
	int ProjectSettings,
	int InstructionOverrides,
	int InstructionPersonalFragments,
	int InstructionHistory,
	// The counts of the tenant data (MigrationTenantData). Null when an operation does not carry that data, as a project restore or a tenant copy.
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ProjectGroups = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ProjectGroupMembers = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExternalTrackerLinks = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Themes = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CanvasScripts = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BackgroundImages = null)
{
	/// <summary>The counts of the records that a bundle holds. A revision entry is one delta of any chain.</summary>
	public static MigrationRecordCounts Of(MigrationBundle bundle) => new(
		bundle.Chains.Entities.Count,
		bundle.Relations.Count,
		bundle.Chains.Contexts.Count,
		bundle.Chains.ContextTerms.Count,
		bundle.Chains.IssueComments.Count,
		bundle.Chains.PlanEntries.Count,
		bundle.Chains.CompletionObservations?.Count ?? 0,
		bundle.Chains.Entities.Sum(chain => chain.Deltas.Count) + bundle.Chains.Contexts.Sum(chain => chain.Deltas.Count) + bundle.Chains.ContextTerms.Sum(chain => chain.Deltas.Count)
			+ bundle.Chains.IssueComments.Sum(chain => chain.Deltas.Count) + bundle.Chains.PlanEntries.Sum(chain => chain.Deltas.Count),
		bundle.IssueBreakdownDrafts.Count,
		bundle.ProjectSettings.Count,
		bundle.Instructions.Overrides.Count,
		bundle.Instructions.PersonalFragments.Count,
		bundle.Instructions.History.Count,
		bundle.TenantData?.ProjectGroups.Count,
		bundle.TenantData?.ProjectGroups.Sum(group => group.ProjectIds.Count),
		bundle.TenantData?.ExternalTrackerLinks.Count,
		bundle.TenantData?.Themes.Count,
		bundle.TenantData?.CanvasScripts.Count,
		bundle.TenantData?.BackgroundImages.Count);

	/// <summary>The names (as on the wire) of the features whose counts differ.</summary>
	public static IReadOnlyList<string> Differences(MigrationRecordCounts source, MigrationRecordCounts destination)
	{
		var names = new List<string>();
		void Compare(string name, int left, int right)
		{
			if (left != right)
			{
				names.Add(name);
			}
		}

		Compare("entities", source.Entities, destination.Entities);
		Compare("relations", source.Relations, destination.Relations);
		Compare("contexts", source.Contexts, destination.Contexts);
		Compare("contextTerms", source.ContextTerms, destination.ContextTerms);
		Compare("issueComments", source.IssueComments, destination.IssueComments);
		Compare("planEntries", source.PlanEntries, destination.PlanEntries);
		Compare("completionObservations", source.CompletionObservations, destination.CompletionObservations);
		Compare("revisionEntries", source.RevisionEntries, destination.RevisionEntries);
		Compare("issueBreakdownDrafts", source.IssueBreakdownDrafts, destination.IssueBreakdownDrafts);
		Compare("projectSettings", source.ProjectSettings, destination.ProjectSettings);
		Compare("instructionOverrides", source.InstructionOverrides, destination.InstructionOverrides);
		Compare("instructionPersonalFragments", source.InstructionPersonalFragments, destination.InstructionPersonalFragments);
		Compare("instructionHistory", source.InstructionHistory, destination.InstructionHistory);

		// A source that does not carry the tenant data has nothing to compare. A destination that gives no count holds none of it.
		void CompareCarried(string name, int? left, int? right)
		{
			if (left is { } carried)
			{
				Compare(name, carried, right ?? 0);
			}
		}

		CompareCarried("projectGroups", source.ProjectGroups, destination.ProjectGroups);
		CompareCarried("projectGroupMembers", source.ProjectGroupMembers, destination.ProjectGroupMembers);
		CompareCarried("externalTrackerLinks", source.ExternalTrackerLinks, destination.ExternalTrackerLinks);
		CompareCarried("themes", source.Themes, destination.Themes);
		CompareCarried("canvasScripts", source.CanvasScripts, destination.CanvasScripts);
		CompareCarried("backgroundImages", source.BackgroundImages, destination.BackgroundImages);
		return names;
	}
}

public static class MigrationBundles
{
	/// <summary>The author of a record that an old store wrote before it had users.</summary>
	public const string ReservedSystemAuthor = "system";

	/// <summary>Checks that every section of a decoded bundle is present.</summary>
	/// <exception cref="SynchronizeException">A section is missing.</exception>
	public static MigrationBundle Require(MigrationBundle? bundle)
	{
		if (bundle is null || bundle.Chains is null)
		{
			throw new SynchronizeException("Invalid migration bundle: chains must be an object.");
		}

		var chains = bundle.Chains;
		foreach (var (name, section) in new (string, object?)[]
		{
			("entities", chains.Entities), ("contexts", chains.Contexts), ("contextTerms", chains.ContextTerms), ("issueComments", chains.IssueComments),
			("planEntries", chains.PlanEntries), ("users", chains.Users),
		})
		{
			if (section is null)
			{
				throw new SynchronizeException($"Invalid canonical chain bundle: {name} must be an array.");
			}
		}

		foreach (var (name, section) in new (string, object?)[]
		{
			("relations", bundle.Relations), ("issueBreakdownDrafts", bundle.IssueBreakdownDrafts), ("projectSettings", bundle.ProjectSettings),
		})
		{
			if (section is null)
			{
				throw new SynchronizeException($"Invalid migration bundle: {name} must be an array.");
			}
		}

		var instructions = bundle.Instructions;
		foreach (var (name, section) in new (string, object?)[]
		{
			("overrides", instructions?.Overrides), ("personalFragments", instructions?.PersonalFragments), ("history", instructions?.History),
		})
		{
			if (section is null)
			{
				throw new SynchronizeException($"Invalid migration bundle: instructions.{name} must be an array.");
			}
		}

		if (bundle.TenantData is { } tenant)
		{
			foreach (var (name, section) in new (string, object?)[]
			{
				("projectGroups", tenant.ProjectGroups), ("projectGroupCustomIcons", tenant.ProjectGroupCustomIcons), ("projectGroupMembers", tenant.ProjectGroupMembers),
				("externalTrackerLinks", tenant.ExternalTrackerLinks), ("themes", tenant.Themes), ("canvasScripts", tenant.CanvasScripts), ("backgroundImages", tenant.BackgroundImages),
			})
			{
				if (section is null)
				{
					throw new SynchronizeException($"Invalid migration bundle: tenantData.{name} must be an array.");
				}
			}
		}

		return bundle;
	}

	/// <summary>
	/// Gives the records of local users to the signed-in owner and replaces the legacy <c>system</c> author with the system user ID. Content
	/// and patch hashes do not cover authors, so every chain stays valid.
	/// </summary>
	public static MigrationBundle AssignAuthorship(MigrationBundle bundle, UserIdentity? owner = null, string? ownerDisplayName = null, string? now = null)
	{
		var replacements = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[ReservedSystemAuthor] = StableIdentity.DeriveUser(StableIdentity.SystemAuthenticationSubject).Id,
		};
		var users = bundle.Chains.Users;
		if (owner is not null)
		{
			foreach (var user in users)
			{
				if (user.AuthenticationSubject.StartsWith("local:", StringComparison.Ordinal))
				{
					replacements[user.Id] = owner.Id;
				}
			}

			users = [.. users.Where(user => !replacements.ContainsKey(user.Id))];
			if (!users.Any(user => user.Id == owner.Id))
			{
				users = [.. users, new UserDirectoryRecord(owner.Id, owner.AuthenticationSubject, ownerDisplayName, now ?? DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture))];
			}
		}

		string? Author(string? value) => value is not null && replacements.TryGetValue(value, out var replacement) ? replacement : value;
		string AuthorOrSame(string value) => Author(value)!;
		IReadOnlyList<CanonicalDelta> Deltas(IReadOnlyList<CanonicalDelta> deltas) => [.. deltas.Select(delta => delta with { Author = AuthorOrSame(delta.Author) })];

		var chains = bundle.Chains;
		return bundle with
		{
			Chains = chains with
			{
				Entities = [.. chains.Entities.Select(chain => new CanonicalEntityChain(chain.Head with { CreatedBy = Author(chain.Head.CreatedBy), UpdatedBy = Author(chain.Head.UpdatedBy) }, Deltas(chain.Deltas)))],
				Contexts = [.. chains.Contexts.Select(chain => new CanonicalContextChain(chain.Head with { CreatedBy = Author(chain.Head.CreatedBy), UpdatedBy = Author(chain.Head.UpdatedBy) }, Deltas(chain.Deltas)))],
				ContextTerms = [.. chains.ContextTerms.Select(chain => new CanonicalContextTermChain(chain.Head with { CreatedBy = Author(chain.Head.CreatedBy), UpdatedBy = Author(chain.Head.UpdatedBy) }, Deltas(chain.Deltas)))],
				IssueComments = [.. chains.IssueComments.Select(chain => new CanonicalIssueCommentChain(chain.Head with { CreatedBy = AuthorOrSame(chain.Head.CreatedBy), UpdatedBy = AuthorOrSame(chain.Head.UpdatedBy) }, Deltas(chain.Deltas)))],
				PlanEntries = [.. chains.PlanEntries.Select(chain => new CanonicalPlanEntryChain(chain.Head with { CreatedBy = AuthorOrSame(chain.Head.CreatedBy), UpdatedBy = AuthorOrSame(chain.Head.UpdatedBy) }, Deltas(chain.Deltas)))],
				Users = users,
			},
			Relations = [.. bundle.Relations.Select(relation => relation with { CreatedBy = AuthorOrSame(relation.CreatedBy) })],
		};
	}
}
