using System.Text;
using System.Text.RegularExpressions;

namespace AgentLogbook.Core.Rpc;

/// <summary>The wire contract of tenant administration. A host acts only on the tenant of the login, never on another one.</summary>
public static partial class TenantAdminRpc
{
	public const string ListMethod = "listTenants";
	public const string DeleteMethod = "deleteTenant";
	public const string RenameMethod = "renameTenant";
	public const string InspectProjectDeleteMethod = "inspectProjectDelete";
	public const string DeleteProjectMethod = "deleteProject";
	public const string InspectInitiativeMoveMethod = "inspectInitiativeMove";
	public const string MoveInitiativesMethod = "moveInitiatives";

	/// <summary>The display name of a tenant ID: the 12-digit hash suffix is dropped and each word starts with an upper-case letter.</summary>
	public static string FormatDisplayName(string tenantId)
	{
		ArgumentNullException.ThrowIfNull(tenantId);
		var result = new StringBuilder();
		foreach (var segment in SeparatorPattern().Split(HashSuffixPattern().Replace(tenantId, "")))
		{
			if (segment.Length == 0)
			{
				continue;
			}

			if (result.Length > 0)
			{
				result.Append(' ');
			}

			result.Append(char.ToUpperInvariant(segment[0])).Append(segment, 1, segment.Length - 1);
		}

		return result.ToString();
	}

	[GeneratedRegex("-[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex HashSuffixPattern();

	[GeneratedRegex("[-_]+", RegexOptions.CultureInvariant)]
	private static partial Regex SeparatorPattern();
}

public sealed record TenantRecordCounts(int Contexts, int ContextTerms, int Entities, int HistoryEntries, int Relations)
{
	public bool IsEmpty() => Contexts == 0 && ContextTerms == 0 && Entities == 0 && HistoryEntries == 0 && Relations == 0;
}

public sealed record TenantSummary(TenantRecordCounts Counts, string DisplayName, string Id);

public sealed record DeleteTenantRequest(string? TenantId);

public sealed record DeleteTenantResult(int Counters, TenantRecordCounts Counts, string DisplayName, bool Removed, string TenantId);

public sealed record RenameTenantRequest(string? PreviousTenantId, string? NewTenantId);

public sealed record RenameTenantResult(
	int Counters,
	TenantRecordCounts Counts,
	string NewDisplayName,
	string NewTenantId,
	string PreviousDisplayName,
	string PreviousTenantId,
	bool Renamed);

public sealed record ProjectDeleteCounts(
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
	int OrchestrationRuns)
{
	public int Total =>
		Entities + Relations + Contexts + ContextTerms + IssueComments + PlanEntries + CompletionObservations
		+ RevisionEntries + IssueBreakdownDrafts + ProjectSettings + OrchestrationRuns;
}

public sealed record ProjectDeletePreview(
	string ProjectId,
	string ProjectReference,
	string ProjectTitle,
	ProjectDeleteCounts Counts);

public sealed record InspectProjectDeleteRequest(string? Project);

public sealed record InspectProjectDeleteResult(
	string ProjectId,
	string ProjectReference,
	string ProjectTitle,
	ProjectDeleteCounts Counts,
	string ConfirmationToken,
	string ExpiresAt);

public sealed record DeleteProjectRequest(string? Project, string? ConfirmationToken);

public sealed record DeleteProjectResult(
	string ProjectId,
	string ProjectReference,
	string ProjectTitle,
	ProjectDeleteCounts Counts,
	bool Removed);

public sealed record InitiativeMoveItem(
	string InitiativeId,
	string InitiativeReference,
	string? InitiativeShortReference,
	string InitiativeTitle,
	string SourceProjectId,
	string SourceProjectTitle,
	int DescendantCount,
	int HandoffCount,
	int ContextCount,
	int OrchestrationRunCount,
	int CrossProjectRelationCount,
	bool AlreadyInTarget);

public sealed record InspectInitiativeMoveRequest(
	IReadOnlyList<string>? Initiatives,
	string? TargetProject,
	bool CreateProject = false);

public sealed record InspectInitiativeMoveResult(
	string? TargetProjectId,
	string? TargetProjectReference,
	string TargetProjectTitle,
	string? TargetEpicId,
	bool TargetProjectExists,
	bool WillCreateProject,
	IReadOnlyList<InitiativeMoveItem> Items,
	int TotalEntitiesToMove,
	int TotalContextsToMove,
	int TotalOrchestrationRunsToMove,
	int TotalRevisionEntriesToMove);

public sealed record MoveInitiativesRequest(
	IReadOnlyList<string>? Initiatives,
	string? TargetProject,
	bool CreateProject = false);

public sealed record MoveInitiativesResult(
	string TargetProjectId,
	string TargetProjectReference,
	string TargetProjectTitle,
	string TargetEpicId,
	bool CreatedProject,
	IReadOnlyList<InitiativeMoveItem> Items,
	int MovedInitiativeCount,
	int MovedEntityCount,
	int MovedOrchestrationRunCount,
	int MovedRevisionEntryCount);

/// <summary>A tenant-administration request that the rules refuse. The message is safe to show to the caller.</summary>
public sealed class TenantAdminException(string message) : RpcDomainException(message);
