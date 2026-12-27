using AgentLogbook.Api.Auth;

namespace AgentLogbook.Api.Rpc;

/// <summary>The level of access that an RPC method needs. A deployment login has the highest level that its app roles grant.</summary>
public enum RpcAccess
{
	Read = 0,
	Write = 1,
	Admin = 2,
}

/// <summary>
/// The access level of each RPC method. A method that is not in the
/// table needs <see cref="RpcAccess.Admin"/>, so a new method is never open by mistake.
/// </summary>
public static class RpcMethodAccess
{
	public const string ReaderRole = "Logbook.Reader";
	public const string WriterRole = "Logbook.Writer";
	public const string AdminRole = "Logbook.Admin";

	private static readonly Dictionary<string, RpcAccess> Levels = new(StringComparer.Ordinal)
	{
		// The .NET host creates the project record of a workspace with it.
		["initializeWorkspace"] = RpcAccess.Write,
		["createProject"] = RpcAccess.Write,
		["createEntity"] = RpcAccess.Write,
		["applyRelations"] = RpcAccess.Write,
		["updateEntityStatus"] = RpcAccess.Write,
		["updateEntity"] = RpcAccess.Write,
		["setEntityBody"] = RpcAccess.Write,
		["restoreEntityRevision"] = RpcAccess.Write,
		["archiveEntity"] = RpcAccess.Write,
		["deleteEntity"] = RpcAccess.Write,
		["moveEntity"] = RpcAccess.Write,
		["linkEntities"] = RpcAccess.Write,
		["unlinkEntities"] = RpcAccess.Write,
		["getEntityDetails"] = RpcAccess.Read,
		["getInitiativeBundle"] = RpcAccess.Read,
		["getInitiativeDetail"] = RpcAccess.Read,
		["getInitiativeTab"] = RpcAccess.Read,
		["getDatabaseSnapshot"] = RpcAccess.Read,
		["getProjectDiscovery"] = RpcAccess.Read,
		["getProjectSummary"] = RpcAccess.Read,
		["getSnapshotSignature"] = RpcAccess.Read,
		["listAllRelations"] = RpcAccess.Read,
		["listEntities"] = RpcAccess.Read,
		["listEntityHistory"] = RpcAccess.Read,
		["listOrphans"] = RpcAccess.Read,
		["listProjectAdrs"] = RpcAccess.Read,
		["materializeEntityRevision"] = RpcAccess.Read,
		["queryEntities"] = RpcAccess.Read,
		["queryEntityRelations"] = RpcAccess.Read,
		["createIssueComment"] = RpcAccess.Write,
		["updateIssueComment"] = RpcAccess.Write,
		["deleteIssueComment"] = RpcAccess.Write,
		["listIssueComments"] = RpcAccess.Read,
		["listIssueCommentHistory"] = RpcAccess.Read,
		["confirmPlan"] = RpcAccess.Write,
		["createPlanEntry"] = RpcAccess.Write,
		["updatePlanEntry"] = RpcAccess.Write,
		["deletePlanEntry"] = RpcAccess.Write,
		["linkPlanEntryEntity"] = RpcAccess.Write,
		["unlinkPlanEntryEntity"] = RpcAccess.Write,
		["getPlanEntry"] = RpcAccess.Read,
		["listPlanEntries"] = RpcAccess.Read,
		["listPlanEntryHistory"] = RpcAccess.Read,
		["listPlanEntryPage"] = RpcAccess.Read,
		["createIssueBreakdownDraft"] = RpcAccess.Write,
		["approveIssueBreakdownDraft"] = RpcAccess.Write,
		["getIssueBreakdownDraft"] = RpcAccess.Read,
		["getLatestIssueBreakdownDraft"] = RpcAccess.Read,
		["upsertContext"] = RpcAccess.Write,
		["defineContextTerm"] = RpcAccess.Write,
		["forgetContextTerm"] = RpcAccess.Write,
		["restoreContextRevision"] = RpcAccess.Write,
		["restoreContextTermRevision"] = RpcAccess.Write,
		["getContextDetails"] = RpcAccess.Read,
		["getContextDirectory"] = RpcAccess.Read,
		["listContexts"] = RpcAccess.Read,
		["materializeContextRevision"] = RpcAccess.Read,
		["materializeContextTermRevision"] = RpcAccess.Read,
		["queryContextDirectory"] = RpcAccess.Read,
		["setProspectorSettings"] = RpcAccess.Write,
		["getProspectorSettings"] = RpcAccess.Read,
		["getProjectSettings"] = RpcAccess.Read,
		["upsertProjectSettings"] = RpcAccess.Write,
		["setProjectSettingsAsana"] = RpcAccess.Write,
		["clearProjectSettingsProvider"] = RpcAccess.Write,
		["listProjectGroups"] = RpcAccess.Read,
		["createProjectGroup"] = RpcAccess.Write,
		["editProjectGroup"] = RpcAccess.Write,
		["deleteProjectGroup"] = RpcAccess.Write,
		["assignProjectGroup"] = RpcAccess.Write,
		["unassignProjectGroup"] = RpcAccess.Write,
		["search"] = RpcAccess.Read,
		["getSearchCapability"] = RpcAccess.Read,
		["getSearchDiagnostics"] = RpcAccess.Read,
		["importCanonicalChains"] = RpcAccess.Write,
		["exportCanonicalChains"] = RpcAccess.Read,
		["importMigrationBundle"] = RpcAccess.Admin,
		["restoreProjectBundle"] = RpcAccess.Admin,
		["copyMigrationBundle"] = RpcAccess.Admin,
		["exportMigrationBundle"] = RpcAccess.Read,
		["exportTenantMigrationBundle"] = RpcAccess.Read,
		["countMigrationRecords"] = RpcAccess.Read,
		["exportTenantContent"] = RpcAccess.Read,
		["checkTenantContent"] = RpcAccess.Admin,
		["restoreTenantContent"] = RpcAccess.Admin,
		["getHistoryDiagnostics"] = RpcAccess.Read,
		["saveInstructionSource"] = RpcAccess.Admin,
		["restoreInstructionRevision"] = RpcAccess.Admin,
		["resetInstructionSource"] = RpcAccess.Admin,
		["resetInstructionAll"] = RpcAccess.Admin,
		["commitInstructionChanges"] = RpcAccess.Admin,
		["createInstructionFragment"] = RpcAccess.Admin,
		["removeInstructionFragment"] = RpcAccess.Admin,
		["retrieveInstruction"] = RpcAccess.Read,
		["previewInstruction"] = RpcAccess.Read,
		["listInstructionSources"] = RpcAccess.Read,
		["readInstructionSource"] = RpcAccess.Read,
		["compareInstructionSource"] = RpcAccess.Read,
		["inspectInstructionDependencies"] = RpcAccess.Read,
		["listInstructionHistory"] = RpcAccess.Read,
		["readInstructionRevision"] = RpcAccess.Read,
		["inspectInstructionReset"] = RpcAccess.Read,
		["inspectInstructionResetAll"] = RpcAccess.Read,
		["upsertUser"] = RpcAccess.Admin,
		["listUsers"] = RpcAccess.Read,
		["listTenants"] = RpcAccess.Read,
		["deleteTenant"] = RpcAccess.Admin,
		["renameTenant"] = RpcAccess.Admin,
		["inspectProjectDelete"] = RpcAccess.Read,
		["deleteProject"] = RpcAccess.Admin,
		["inspectInitiativeMove"] = RpcAccess.Read,
		["moveInitiatives"] = RpcAccess.Write,
		["startOrchestrationRun"] = RpcAccess.Write,
		["updateOrchestrationRun"] = RpcAccess.Write,
		["finishOrchestrationRun"] = RpcAccess.Write,
		["stopOrchestrationRun"] = RpcAccess.Write,
		["startOrchestrationSubRun"] = RpcAccess.Write,
		["finishOrchestrationSubRun"] = RpcAccess.Write,
		["getOrchestrationRun"] = RpcAccess.Read,
		["listOrchestrationRuns"] = RpcAccess.Read,
		["linkExternalTracker"] = RpcAccess.Write,
		["relinkExternalTracker"] = RpcAccess.Write,
		["getExternalTrackerLink"] = RpcAccess.Read,
		["unlinkExternalTracker"] = RpcAccess.Write,
		["previewExternalTrackerProgress"] = RpcAccess.Read,
		["pushExternalTrackerProgress"] = RpcAccess.Write,
		["pushExternalTrackerToBoard"] = RpcAccess.Write,
		["getExternalTrackerCredentialStatus"] = RpcAccess.Read,
		["listExternalTrackerBoards"] = RpcAccess.Read,
		["listExternalTrackerSections"] = RpcAccess.Read,
		["withAuthenticatedIdentity"] = RpcAccess.Read,
		["close"] = RpcAccess.Read,
	};

	/// <summary>The method names that the table classifies.</summary>
	public static IReadOnlyCollection<string> ClassifiedMethods => Levels.Keys;

	public static RpcAccess For(string method) => Levels.GetValueOrDefault(method, RpcAccess.Admin);

	/// <summary>The access that the app roles of a login grant. A login without a Logbook role can read.</summary>
	public static RpcAccess Granted(IReadOnlyCollection<string> roles) =>
		roles.Contains(AdminRole) ? RpcAccess.Admin : roles.Contains(WriterRole) ? RpcAccess.Write : RpcAccess.Read;

	/// <summary>Throws when the login of the call has app roles that do not grant what the method needs. A login without a role list is not limited.</summary>
	internal static void Require(ApiIdentity identity, string method)
	{
		if (identity.Roles is null)
		{
			return;
		}

		var needed = For(method);
		if (needed > Granted(identity.Roles))
		{
			throw new RpcAccessDeniedException($"This change requires the {(needed == RpcAccess.Admin ? AdminRole : WriterRole)} role.");
		}
	}
}

/// <summary>The login does not have the app role that the method needs. The message names the role.</summary>
public sealed class RpcAccessDeniedException(string message) : AgentLogbook.Core.Rpc.RpcDomainException(message);
