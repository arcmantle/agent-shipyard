using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Json;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Client;

/// <summary>The settings of an <see cref="HttpStore"/>.</summary>
public sealed class HttpStoreOptions
{
	/// <summary>The API base URL, with or without a trailing slash.</summary>
	public required Uri BaseUrl { get; init; }

	/// <summary>The bearer token for every request. Null sends no <c>Authorization</c> header, as the local login does.</summary>
	public string? BearerToken { get; init; }

	public string? ProjectIdentity { get; init; }

	public string? WorkspaceRoot { get; init; }

	public string? CorrelationId { get; init; }

	/// <summary>The tenant sent in <see cref="RpcWire.TenantHeader"/>: a local tenant name, or a hosted tenant slug or ID. Null leaves the header out.</summary>
	public string? Tenant { get; init; }

	/// <summary>The loopback-only local Dev user persona sent in <see cref="RpcWire.DevUserHeader"/>. Null leaves the header out.</summary>
	public string? DevUser { get; init; }

	/// <summary>The client to use. The store does not dispose a client that the caller supplies.</summary>
	public HttpClient? HttpClient { get; init; }

	/// <summary>
	/// The user's own Asana credential, for a remote API host only: the store sends its token in <see cref="RpcWire.AsanaAccessTokenHeader"/>
	/// with the methods that can call Asana there. Null sends no such header. A caller that sets this and <see cref="HttpClient"/> turns
	/// the redirects of that client off, so the token stays with the configured host.
	/// </summary>
	public IAsanaCredentialProvider? AsanaCredentials { get; init; }
}

/// <summary>
/// The client of the API host: every call is one JSON-RPC 2.0 request to <c>POST /rpc</c>. A JSON-RPC error response becomes
/// an <see cref="RpcException"/>, a missing or failed HTTP answer becomes a transport or status exception. The store holds no
/// connection, but it refuses a call after <see cref="Dispose"/>. Typed methods sit next to <see cref="CallAsync"/>.
/// </summary>
public sealed class HttpStore : IDisposable
{
	private readonly HttpStoreOptions options;
	private readonly HttpClient client;
	private readonly bool ownsClient;
	private readonly Uri rpcUrl;
	private bool closed;

	public HttpStore(HttpStoreOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		this.options = options;
		// .NET drops the authorization header on a redirect, but not other headers. With an Asana token the client follows none.
		client = options.HttpClient
			?? (options.AsanaCredentials is null ? new HttpClient() : new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }));
		ownsClient = options.HttpClient is null;
		rpcUrl = new Uri(options.BaseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/') + RpcWire.Path);
	}

	/// <summary>The External-tracker methods that reach Asana, and the writes after which the host can push to Asana by itself.</summary>
	private static readonly HashSet<string> MethodsThatCanCallAsana = new(StringComparer.Ordinal)
	{
		ExternalTrackerLinkRpc.LinkMethod,
		ExternalTrackerLinkRpc.RelinkMethod,
		ExternalTrackerLinkRpc.PushMethod,
		ExternalTrackerLinkRpc.PushToBoardMethod,
		ExternalTrackerLinkRpc.GetCredentialStatusMethod,
		ExternalTrackerLinkRpc.ListBoardsMethod,
		ExternalTrackerLinkRpc.ListSectionsMethod,
		ProjectSettingsRpc.SetAsanaMethod,
		EntityRpc.CreateMethod,
		EntityLifecycleRpc.UpdateStatusMethod,
		EntityLifecycleRpc.ArchiveMethod,
	};

	/// <summary>The token, or null without a usable one. The host then says that the request has none, and a write still succeeds.</summary>
	private static async Task<string?> ReadAsanaTokenAsync(IAsanaCredentialProvider credentials, CancellationToken cancellationToken)
	{
		try
		{
			var token = await credentials.GetAccessTokenAsync(cancellationToken);
			return token.All(character => character is > ' ' and < '\u007f') ? token : null;
		}
		catch (AsanaCredentialException)
		{
			return null;
		}
	}

	/// <summary>The API base URL of this store, as it was given.</summary>
	public Uri BaseUrl => options.BaseUrl;

	/// <summary>The tenant that each request names, or null when it names none.</summary>
	public string? Tenant => options.Tenant;

	/// <summary>
	/// Calls a method. <paramref name="parameters"/> null leaves out <c>params</c>; a JSON <c>null</c> element sends <c>"params":null</c>.
	/// The result is the <c>result</c> member as it came, so a JSON <c>null</c> stays <see cref="JsonValueKind.Null"/>.
	/// A response without <c>result</c> gives a default element (<see cref="JsonValueKind.Undefined"/>).
	/// </summary>
	public async Task<JsonElement> CallAsync(string method, JsonElement? parameters = null, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrEmpty(method);
		if (closed)
		{
			throw new InvalidOperationException("HttpStore is closed; open a new store instead of reusing a closed one.");
		}

		using var request = new HttpRequestMessage(HttpMethod.Post, rpcUrl) { Content = BuildBody(method, parameters) };
		if (options.BearerToken is not null)
		{
			request.Headers.TryAddWithoutValidation("authorization", $"Bearer {options.BearerToken}");
		}

		AddHeader(request, RpcWire.ProjectIdentityHeader, options.ProjectIdentity);
		AddHeader(request, RpcWire.CorrelationIdHeader, options.CorrelationId);
		AddHeader(request, RpcWire.WorkspaceRootHeader, options.WorkspaceRoot);
		AddHeader(request, RpcWire.TenantHeader, options.Tenant);
		AddHeader(request, RpcWire.DevUserHeader, options.DevUser);
		if (options.AsanaCredentials is { } asana && MethodsThatCanCallAsana.Contains(method))
		{
			AddHeader(request, RpcWire.AsanaAccessTokenHeader, await ReadAsanaTokenAsync(asana, cancellationToken));
		}

		HttpResponseMessage response;
		try
		{
			response = await client.SendAsync(request, cancellationToken);
		}
		catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
		{
			throw new HttpStoreTransportException(method, rpcUrl, exception);
		}

		using (response)
		{
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpStoreStatusException(method, (int)response.StatusCode, await ReadRefusalAsync(response, cancellationToken));
			}

			try
			{
				return await ReadResponseAsync(method, response, cancellationToken);
			}
			catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
			{
				throw new HttpStoreTransportException(method, rpcUrl, exception);
			}
		}
	}

	/// <summary>Calls a method with typed parameters and a typed result. Null fields stay JSON <c>null</c> on the wire.</summary>
	public async Task<TResult?> CallAsync<TResult>(string method, object? parameters = null, CancellationToken cancellationToken = default)
	{
		JsonElement? element = parameters is null ? null : JsonTypes.SerializeToElement(parameters, RpcWire.JsonOptions);
		var result = await CallAsync(method, element, cancellationToken);
		return result.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
			? default
			: JsonTypes.Deserialize<TResult>(result, RpcWire.JsonOptions);
	}

	/// <summary>Opens the workspace of this store: its tenant and its project identity. Calling it again returns the same workspace.</summary>
	public async Task<InitializedWorkspace> InitializeWorkspaceAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<InitializedWorkspace>(WorkspaceRpc.InitializeMethod, cancellationToken: cancellationToken)
		?? throw new HttpStoreProtocolException(WorkspaceRpc.InitializeMethod, "the result is empty.");

	/// <summary>Makes the project of this store, or opens it when it exists. The only call that makes a project; every other call fails for a name that matches no project.</summary>
	public async Task<InitializedWorkspace> CreateProjectAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<InitializedWorkspace>(WorkspaceRpc.CreateProjectMethod, cancellationToken: cancellationToken)
		?? throw new HttpStoreProtocolException(WorkspaceRpc.CreateProjectMethod, "the result is empty.");

	/// <summary>Creates an entity, optionally under a structural parent. The result has the stored status, not the derived one.</summary>
	public async Task<EntitySummary> CreateEntityAsync(CreateEntityRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<EntitySummary>(EntityRpc.CreateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(EntityRpc.CreateMethod, "the result is empty.");

	/// <summary>Reads an entity by stable ID, reference or short reference, with the relations around it.</summary>
	public async Task<EntityDetails> GetEntityDetailsAsync(string entityId, CancellationToken cancellationToken = default) =>
		await CallAsync<EntityDetails>(EntityRpc.GetDetailsMethod, new GetEntityDetailsRequest(entityId), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityRpc.GetDetailsMethod, "the result is empty.");

	/// <summary>Lists the entities of one kind in the workspace, by ID.</summary>
	public async Task<IReadOnlyList<EntitySummary>> ListEntitiesAsync(string kind, CancellationToken cancellationToken = default) =>
		await CallAsync<List<EntitySummary>>(EntityRpc.ListMethod, new ListEntitiesRequest(kind), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityRpc.ListMethod, "the result is empty.");

	/// <summary>Lists the entities of one kind that match the filters, with the total before the limit.</summary>
	public async Task<QueryEntitiesResult> QueryEntitiesAsync(QueryEntitiesRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<QueryEntitiesResult>(EntityRpc.QueryMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(EntityRpc.QueryMethod, "the result is empty.");

	/// <summary>Reads an initiative with everything it reaches through relations.</summary>
	public async Task<InitiativeBundle> GetInitiativeBundleAsync(string initiativeId, CancellationToken cancellationToken = default) =>
		await CallAsync<InitiativeBundle>(EntityRpc.GetInitiativeBundleMethod, new GetInitiativeBundleRequest(initiativeId), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityRpc.GetInitiativeBundleMethod, "the result is empty.");

	/// <summary>Lists the entities that no initiative reaches. An empty <paramref name="kind"/> lists every kind.</summary>
	public async Task<IReadOnlyList<EntityRecord>> ListOrphansAsync(string? kind, CancellationToken cancellationToken = default) =>
		await CallAsync<List<EntityRecord>>(EntityRpc.ListOrphansMethod, string.IsNullOrEmpty(kind) ? null : new ListOrphansRequest(kind), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityRpc.ListOrphansMethod, "the result is empty.");

	/// <summary>Every canonical chain of the tenant.</summary>
	public async Task<CanonicalChainBundle> ExportCanonicalChainsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<CanonicalChainBundle>(SynchronizeRpc.ExportCanonicalChainsMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(SynchronizeRpc.ExportCanonicalChainsMethod, "the result is empty.");

	/// <summary>Imports a bundle of canonical chains in one transaction.</summary>
	/// <exception cref="SynchronizeConflictException">A record is divergent from, or older than, the stored one.</exception>
	public async Task<CanonicalChainImportResult> ImportCanonicalChainsAsync(CanonicalChainBundle bundle, CancellationToken cancellationToken = default) =>
		await CallAsync<CanonicalChainImportResult>(SynchronizeRpc.ImportCanonicalChainsMethod, new ImportCanonicalChainsRequest(bundle), cancellationToken)
		?? throw new HttpStoreProtocolException(SynchronizeRpc.ImportCanonicalChainsMethod, "the result is empty.");

	/// <summary>Every record of the tenant: the chains, the relations, the drafts and the project settings.</summary>
	public async Task<MigrationBundle> ExportMigrationBundleAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationBundle>(MigrationRpc.ExportMigrationBundleMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.ExportMigrationBundleMethod, "the result is empty.");

	/// <summary><see cref="ExportMigrationBundleAsync"/> with the project groups, External-tracker links and Theme Studio rows of a whole-tenant migration.</summary>
	public async Task<MigrationBundle> ExportTenantMigrationBundleAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationBundle>(MigrationRpc.ExportTenantMigrationBundleMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.ExportTenantMigrationBundleMethod, "the result is empty.");

	/// <summary>Imports a migration bundle into an empty tenant and returns the record counts.</summary>
	public async Task<MigrationRecordCounts> ImportMigrationBundleAsync(MigrationBundle bundle, CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationRecordCounts>(MigrationRpc.ImportMigrationBundleMethod, new MigrationBundleRequest(bundle), cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.ImportMigrationBundleMethod, "the result is empty.");

	/// <summary>Restores one project bundle into an empty tenant and returns the record counts.</summary>
	public async Task<MigrationRecordCounts> RestoreProjectBundleAsync(MigrationBundle bundle, CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationRecordCounts>(MigrationRpc.RestoreProjectBundleMethod, new MigrationBundleRequest(bundle), cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.RestoreProjectBundleMethod, "the result is empty.");

	public async Task<MigrationRecordCounts> CopyMigrationBundleAsync(MigrationBundle bundle, CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationRecordCounts>(MigrationRpc.CopyMigrationBundleMethod, new MigrationBundleRequest(bundle), cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.CopyMigrationBundleMethod, "the result is empty.");

	/// <summary>The tenant-level data of the Git mirror: themes, canvas scripts, background images, and the tenant-level contexts with their terms.</summary>
	public async Task<TenantArchiveContent> ExportTenantContentAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<TenantArchiveContent>(MigrationRpc.ExportTenantContentMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.ExportTenantContentMethod, "the result is empty.");

	/// <summary>A dry run of the restore of the tenant-level data: the same checks and writes, rolled back. It throws the error that the restore would throw.</summary>
	public async Task<TenantContentCounts> CheckTenantContentAsync(TenantArchiveContent tenant, CancellationToken cancellationToken = default) =>
		await CallAsync<TenantContentCounts>(MigrationRpc.CheckTenantContentMethod, new TenantContentRequest(tenant), cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.CheckTenantContentMethod, "the result is empty.");

	/// <summary>Restores the tenant-level data into a tenant that has none and returns the counts.</summary>
	public async Task<TenantContentCounts> RestoreTenantContentAsync(TenantArchiveContent tenant, CancellationToken cancellationToken = default) =>
		await CallAsync<TenantContentCounts>(MigrationRpc.RestoreTenantContentMethod, new TenantContentRequest(tenant), cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.RestoreTenantContentMethod, "the result is empty.");

	/// <summary>Asks the service if an import of a whole-tenant bundle would find the tenant empty. It writes nothing.</summary>
	public async Task<MigrationTargetCheck> CheckMigrationTargetAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationTargetCheck>(MigrationRpc.CheckMigrationTargetMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.CheckMigrationTargetMethod, "the result is empty.");

	/// <summary>The record count of every feature.</summary>
	public async Task<MigrationRecordCounts> CountMigrationRecordsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<MigrationRecordCounts>(MigrationRpc.CountMigrationRecordsMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(MigrationRpc.CountMigrationRecordsMethod, "the result is empty.");

	/// <summary>The Prospector settings of the current project. A project without settings has an empty object.</summary>
	public async Task<JsonObject> GetProspectorSettingsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<JsonObject>(ProspectorSettingsRpc.GetMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(ProspectorSettingsRpc.GetMethod, "the result is empty.");

	/// <summary>Replaces the Prospector settings of the current project and returns what the host stored.</summary>
	public async Task<JsonObject> SetProspectorSettingsAsync(JsonObject settings, CancellationToken cancellationToken = default) =>
		await CallAsync<JsonObject>(ProspectorSettingsRpc.SetMethod, settings, cancellationToken)
		?? throw new HttpStoreProtocolException(ProspectorSettingsRpc.SetMethod, "the result is empty.");

	/// <summary>The size and length of the histories, and the deepest reconstruction of the host process.</summary>
	public async Task<HistoryDiagnostics> GetHistoryDiagnosticsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<HistoryDiagnostics>(SynchronizeRpc.GetHistoryDiagnosticsMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(SynchronizeRpc.GetHistoryDiagnosticsMethod, "the result is empty.");

	/// <summary>Lists every relation of the current project.</summary>
	public async Task<IReadOnlyList<RelationRecord>> ListAllRelationsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<List<RelationRecord>>(ProjectReadRpc.ListAllRelationsMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.ListAllRelationsMethod, "the result is empty.");

	/// <summary>Adds the relations that the project does not have yet. The result counts the new ones.</summary>
	public async Task<ApplyRelationsResult> ApplyRelationsAsync(IReadOnlyList<RelationRecord> relations, CancellationToken cancellationToken = default) =>
		await CallAsync<ApplyRelationsResult>(ProjectReadRpc.ApplyRelationsMethod, new ApplyRelationsRequest(relations), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.ApplyRelationsMethod, "the result is empty.");

	/// <summary>Lists the ADRs of the current project that no initiative records.</summary>
	public async Task<IReadOnlyList<EntityRecord>> ListProjectAdrsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<List<EntityRecord>>(ProjectReadRpc.ListProjectAdrsMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.ListProjectAdrsMethod, "the result is empty.");

	/// <summary>Lists the projects of the tenant with their counts. A <paramref name="projectId"/> that is not a project reports <c>unavailable</c>.</summary>
	public async Task<ProjectDiscovery> GetProjectDiscoveryAsync(string? projectId = null, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectDiscovery>(ProjectReadRpc.GetProjectDiscoveryMethod, projectId is null ? null : new ProjectIdRequest(projectId), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.GetProjectDiscoveryMethod, "the result is empty.");

	/// <summary>Reads the epics of a project with the counts of their initiatives.</summary>
	public async Task<ProjectSummary> GetProjectSummaryAsync(string projectId, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectSummary>(ProjectReadRpc.GetProjectSummaryMethod, new ProjectIdRequest(projectId), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.GetProjectSummaryMethod, "the result is empty.");

	/// <summary>Reads one initiative.</summary>
	public async Task<InitiativeDetail> GetInitiativeDetailAsync(string initiativeId, CancellationToken cancellationToken = default) =>
		await CallAsync<InitiativeDetail>(ProjectReadRpc.GetInitiativeDetailMethod, new GetInitiativeDetailRequest(initiativeId), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.GetInitiativeDetailMethod, "the result is empty.");

	/// <summary>Reads the records of one tab of an initiative page.</summary>
	public async Task<InitiativeTabData> GetInitiativeTabAsync(string initiativeId, string tab, CancellationToken cancellationToken = default) =>
		await CallAsync<InitiativeTabData>(ProjectReadRpc.GetInitiativeTabMethod, new GetInitiativeTabRequest(initiativeId, tab), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.GetInitiativeTabMethod, "the result is empty.");

	/// <summary>Reads a text that changes when the data of the tenant changes.</summary>
	public async Task<string> GetSnapshotSignatureAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<string>(ProjectReadRpc.GetSnapshotSignatureMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.GetSnapshotSignatureMethod, "the result is empty.");

	/// <summary>Reads the data of the current project, for the website and for export.</summary>
	public async Task<DatabaseSnapshot> GetDatabaseSnapshotAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<DatabaseSnapshot>(SnapshotRpc.GetDatabaseSnapshotMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(SnapshotRpc.GetDatabaseSnapshotMethod, "the result is empty.");

	/// <summary>Reads the data that one project reaches along structural relations. A project that does not exist is <c>unavailable</c>.</summary>
	public async Task<ProjectSnapshot> GetDatabaseSnapshotAsync(string projectId, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectSnapshot>(SnapshotRpc.GetDatabaseSnapshotMethod, new ProjectIdRequest(projectId), cancellationToken)
		?? throw new HttpStoreProtocolException(SnapshotRpc.GetDatabaseSnapshotMethod, "the result is empty.");

	/// <summary>Lists the users of the tenant.</summary>
	public async Task<IReadOnlyList<UserDirectoryRecord>> ListUsersAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<List<UserDirectoryRecord>>(ProjectReadRpc.ListUsersMethod, null, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.ListUsersMethod, "the result is empty.");

	/// <summary>Registers a user, or changes the display name of a known user.</summary>
	public async Task<UserDirectoryRecord> UpsertUserAsync(string authenticationSubject, string? displayName = null, CancellationToken cancellationToken = default) =>
		await CallAsync<UserDirectoryRecord>(ProjectReadRpc.UpsertUserMethod, new UpsertUserRequest(authenticationSubject, displayName), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectReadRpc.UpsertUserMethod, "the result is empty.");

	/// <summary>Sets the status of an entity. The result has the stored status and the status it had before.</summary>
	public async Task<StatusUpdateResult> UpdateEntityStatusAsync(string entityId, string status, CancellationToken cancellationToken = default) =>
		await CallAsync<StatusUpdateResult>(EntityLifecycleRpc.UpdateStatusMethod, new UpdateEntityStatusRequest(entityId, status), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.UpdateStatusMethod, "the result is empty.");

	/// <summary>Sets the status that ends the life of the entity kind.</summary>
	public async Task<StatusUpdateResult> ArchiveEntityAsync(string entityId, CancellationToken cancellationToken = default) =>
		await CallAsync<StatusUpdateResult>(EntityLifecycleRpc.ArchiveMethod, new EntityIdRequest(entityId), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.ArchiveMethod, "the result is empty.");

	/// <summary>Edits an entity. The request carries the revision and content hash that the caller read.</summary>
	/// <exception cref="EntityConflictException">The revision or the content hash is stale.</exception>
	public async Task<EntityRecord> UpdateEntityAsync(UpdateEntityRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<EntityRecord>(EntityLifecycleRpc.UpdateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.UpdateMethod, "the result is empty.");

	/// <summary>Replaces the body of an entity.</summary>
	/// <exception cref="EntityConflictException">The revision or the content hash is stale.</exception>
	public async Task<EntityRecord> SetEntityBodyAsync(SetEntityBodyRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<EntityRecord>(EntityLifecycleRpc.SetBodyMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.SetBodyMethod, "the result is empty.");

	/// <summary>Moves an entity under another structural parent.</summary>
	public async Task<MoveResult> MoveEntityAsync(string entityId, string newParentId, CancellationToken cancellationToken = default) =>
		await CallAsync<MoveResult>(EntityLifecycleRpc.MoveMethod, new MoveEntityRequest(entityId, newParentId), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.MoveMethod, "the result is empty.");

	/// <summary>Removes an entity. Its history stays readable.</summary>
	public async Task<DeleteResult> DeleteEntityAsync(string entityId, CancellationToken cancellationToken = default) =>
		await CallAsync<DeleteResult>(EntityLifecycleRpc.DeleteMethod, new EntityIdRequest(entityId), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.DeleteMethod, "the result is empty.");

	/// <summary>Every revision of an entity, oldest first.</summary>
	public async Task<IReadOnlyList<HistoryEntryRecord>> ListEntityHistoryAsync(string entityId, CancellationToken cancellationToken = default) =>
		await CallAsync<List<HistoryEntryRecord>>(EntityLifecycleRpc.ListHistoryMethod, new EntityIdRequest(entityId), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.ListHistoryMethod, "the result is empty.");

	/// <summary>An entity as it was at one revision.</summary>
	/// <exception cref="EntityRevisionException">The entity does not exist, the revision is out of range, or the chain is broken.</exception>
	public async Task<MaterializedEntityRevision> MaterializeEntityRevisionAsync(string entityId, int revision, CancellationToken cancellationToken = default) =>
		await CallAsync<MaterializedEntityRevision>(EntityLifecycleRpc.MaterializeMethod, new MaterializeEntityRevisionRequest(entityId, revision), cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.MaterializeMethod, "the result is empty.");

	/// <summary>Writes an earlier revision as a new head revision.</summary>
	/// <exception cref="EntityConflictException">The revision or the content hash is stale.</exception>
	public async Task<MaterializedEntityRevision> RestoreEntityRevisionAsync(RestoreEntityRevisionRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<MaterializedEntityRevision>(EntityLifecycleRpc.RestoreMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(EntityLifecycleRpc.RestoreMethod, "the result is empty.");

	/// <summary>Creates a relation between two entities.</summary>
	public async Task<LinkResult> LinkEntitiesAsync(string fromId, string toId, string relationType, CancellationToken cancellationToken = default) =>
		await CallAsync<LinkResult>(RelationRpc.LinkMethod, new RelationRequest(fromId, toId, relationType), cancellationToken)
		?? throw new HttpStoreProtocolException(RelationRpc.LinkMethod, "the result is empty.");

	/// <summary>Removes a relation between two entities.</summary>
	public async Task<UnlinkResult> UnlinkEntitiesAsync(string fromId, string toId, string relationType, CancellationToken cancellationToken = default) =>
		await CallAsync<UnlinkResult>(RelationRpc.UnlinkMethod, new RelationRequest(fromId, toId, relationType), cancellationToken)
		?? throw new HttpStoreProtocolException(RelationRpc.UnlinkMethod, "the result is empty.");

	/// <summary>Adds a comment to an issue. The result has no body.</summary>
	public async Task<IssueCommentSummary> CreateIssueCommentAsync(CreateIssueCommentRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueCommentSummary>(IssueCommentRpc.CreateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(IssueCommentRpc.CreateMethod, "the result is empty.");

	/// <summary>Replaces the body of a comment.</summary>
	/// <exception cref="IssueCommentConflictException">The revision or the content hash is stale.</exception>
	public async Task<IssueCommentRecord> UpdateIssueCommentAsync(UpdateIssueCommentRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueCommentRecord>(IssueCommentRpc.UpdateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(IssueCommentRpc.UpdateMethod, "the result is empty.");

	/// <summary>Deletes a comment. It stays as a placeholder.</summary>
	/// <exception cref="IssueCommentConflictException">The revision or the content hash is stale.</exception>
	public async Task<IssueCommentRecord> DeleteIssueCommentAsync(DeleteIssueCommentRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueCommentRecord>(IssueCommentRpc.DeleteMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(IssueCommentRpc.DeleteMethod, "the result is empty.");

	/// <summary>One page of the comments of an issue, oldest first, or all of them.</summary>
	public async Task<IssueCommentPage> ListIssueCommentsAsync(ListIssueCommentsRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueCommentPage>(IssueCommentRpc.ListMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(IssueCommentRpc.ListMethod, "the result is empty.");

	/// <summary>Every revision of a comment, oldest first.</summary>
	public async Task<IReadOnlyList<IssueCommentHistoryEntry>> ListIssueCommentHistoryAsync(string commentId, CancellationToken cancellationToken = default) =>
		await CallAsync<IReadOnlyList<IssueCommentHistoryEntry>>(IssueCommentRpc.ListHistoryMethod, new ListIssueCommentHistoryRequest(commentId), cancellationToken)
		?? throw new HttpStoreProtocolException(IssueCommentRpc.ListHistoryMethod, "the result is empty.");

	/// <summary>One instruction of a release with its includes expanded. The release is the version of the instruction defaults.</summary>
	public Task<RetrievedInstruction> RetrieveInstructionAsync(string version, string key, CancellationToken cancellationToken = default) =>
		RetrieveInstructionAsync(version, key, omitFragments: null, cancellationToken);

	/// <summary>One instruction of a release with its includes expanded, optionally omitting shared fragments already included earlier in a batch.</summary>
	public async Task<RetrievedInstruction> RetrieveInstructionAsync(string version, string key, IReadOnlyList<string>? omitFragments, CancellationToken cancellationToken = default) =>
		await CallAsync<RetrievedInstruction>(InstructionRpc.RetrieveMethod, new RetrieveInstructionRequest { Version = version, Key = key, OmitFragments = omitFragments is { Count: > 0 } ? omitFragments : null }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.RetrieveMethod, "the result is empty.");

	/// <summary>
	/// An instruction with pending changes, includes expanded. A change without <c>Frontmatter</c> holds the complete text in <c>Body</c>;
	/// with it, the text is <c>Frontmatter + Body</c>. The result splits the expanded text into frontmatter and body.
	/// </summary>
	public async Task<InstructionPreview> PreviewInstructionAsync(string version, string key, IReadOnlyList<PreviewInstructionChange> changes, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionPreview>(InstructionRpc.PreviewMethod, new PreviewInstructionRequest { Version = version, Key = key, Changes = [.. changes] }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.PreviewMethod, "the result is empty.");

	/// <summary>Every instruction of a release with its source.</summary>
	public async Task<InstructionCatalog> ListInstructionSourcesAsync(string version, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionCatalog>(InstructionRpc.ListSourcesMethod, new ListInstructionSourcesRequest { Version = version }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.ListSourcesMethod, "the result is empty.");

	/// <summary>The source of one instruction, with the frontmatter and the body apart.</summary>
	public async Task<InstructionSourceDocument> ReadInstructionSourceAsync(string version, string key, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(InstructionRpc.ReadSourceMethod, new RetrieveInstructionRequest { Version = version, Key = key }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.ReadSourceMethod, "the result is empty.");

	/// <summary>
	/// Saves the text of an instruction at a known revision. Without <paramref name="frontmatter"/>, <paramref name="body"/> is the complete text.
	/// A stale revision or a source that breaks the include rules fails with <see cref="InstructionWriteRpcException"/>.
	/// </summary>
	public async Task<InstructionSourceDocument> SaveInstructionSourceAsync(string version, string key, string? frontmatter, string body, long expectedRevision, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(
			InstructionRpc.SaveSourceMethod,
			new SaveInstructionSourceRequest { Version = version, Key = key, Frontmatter = frontmatter, Body = body, ExpectedRevision = expectedRevision },
			cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.SaveSourceMethod, "the result is empty.");

	/// <summary>The source of an instruction beside its default of the release, and the newer releases that have it.</summary>
	public async Task<InstructionComparison> CompareInstructionSourceAsync(string version, string key, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionComparison>(InstructionRpc.CompareSourceMethod, new RetrieveInstructionRequest { Version = version, Key = key }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.CompareSourceMethod, "the result is empty.");

	/// <summary>The fragments that an instruction includes and the instructions that a change of it affects.</summary>
	public async Task<InstructionDependencyInspection> InspectInstructionDependenciesAsync(string version, string key, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionDependencyInspection>(InstructionRpc.InspectDependenciesMethod, new RetrieveInstructionRequest { Version = version, Key = key }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.InspectDependenciesMethod, "the result is empty.");

	/// <summary>Creates a personal fragment. A known key fails with <see cref="InstructionFragmentRpcException"/> (<c>already-exists</c>).</summary>
	public async Task<InstructionSourceDocument> CreateInstructionFragmentAsync(string version, string key, string? frontmatter, string body, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(
			InstructionRpc.CreateFragmentMethod,
			new CreateInstructionFragmentRequest { Version = version, Key = key, Frontmatter = frontmatter, Body = body },
			cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.CreateFragmentMethod, "the result is empty.");

	/// <summary>Removes a personal fragment that no saved instruction includes.</summary>
	public async Task<InstructionSourceDocument> RemoveInstructionFragmentAsync(string version, string key, long expectedRevision, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(
			InstructionRpc.RemoveFragmentMethod,
			new RemoveInstructionFragmentRequest { Version = version, Key = key, ExpectedRevision = expectedRevision },
			cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.RemoveFragmentMethod, "the result is empty.");

	/// <summary>Saves and removes several instructions as one unit. Nothing is written when one change fails.</summary>
	public async Task<InstructionChangesResult> CommitInstructionChangesAsync(string version, IReadOnlyList<InstructionChangeRequest> changes, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionChangesResult>(InstructionRpc.CommitChangesMethod, new CommitInstructionChangesRequest { Version = version, Changes = [.. changes] }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.CommitChangesMethod, "the result is empty.");

	/// <summary>The stored revisions of an instruction, newest first.</summary>
	public async Task<InstructionHistory> ListInstructionHistoryAsync(string version, string key, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionHistory>(InstructionRpc.ListHistoryMethod, new RetrieveInstructionRequest { Version = version, Key = key }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.ListHistoryMethod, "the result is empty.");

	/// <summary>One stored revision of an instruction.</summary>
	public async Task<InstructionSourceDocument> ReadInstructionRevisionAsync(string version, string key, long revision, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(InstructionRpc.ReadRevisionMethod, new ReadInstructionRevisionRequest { Version = version, Key = key, Revision = revision }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.ReadRevisionMethod, "the result is empty.");

	/// <summary>Saves the text of an older revision as the next revision. A refusal fails with <see cref="InstructionWriteRpcException"/>.</summary>
	public async Task<InstructionSourceDocument> RestoreInstructionRevisionAsync(string version, string key, long revision, long expectedRevision, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(
			InstructionRpc.RestoreRevisionMethod,
			new RestoreInstructionRevisionRequest { Version = version, Key = key, Revision = revision, ExpectedRevision = expectedRevision },
			cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.RestoreRevisionMethod, "the result is empty.");

	/// <summary>Resets an instruction to the default of the release. A refusal fails with <see cref="InstructionWriteRpcException"/>.</summary>
	public async Task<InstructionSourceDocument> ResetInstructionSourceAsync(string version, string key, long expectedRevision, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionSourceDocument>(
			InstructionRpc.ResetSourceMethod, new ResetInstructionSourceRequest { Version = version, Key = key, ExpectedRevision = expectedRevision }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.ResetSourceMethod, "the result is empty.");

	/// <summary>What a reset of one instruction would write. Nothing is written.</summary>
	public async Task<InstructionResetInspection> InspectInstructionResetAsync(string version, string key, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionResetInspection>(InstructionRpc.InspectResetMethod, new RetrieveInstructionRequest { Version = version, Key = key }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.InspectResetMethod, "the result is empty.");

	/// <summary>The complete set that Reset All would change, with the revisions that a confirmation must send.</summary>
	public async Task<InstructionResetAllInspection> InspectInstructionResetAllAsync(string version, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionResetAllInspection>(InstructionRpc.InspectResetAllMethod, new ListInstructionSourcesRequest { Version = version }, cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.InspectResetAllMethod, "the result is empty.");

	/// <summary>Resets every override and removes every personal fragment of the owner. A stale or invalid set fails with <see cref="InstructionResetAllRpcException"/>.</summary>
	public async Task<InstructionResetAllInspection> ResetInstructionAllAsync(string version, IReadOnlyList<InstructionExpectedRevision> expectedRevisions, CancellationToken cancellationToken = default) =>
		await CallAsync<InstructionResetAllInspection>(
			InstructionRpc.ResetAllMethod,
			new ResetInstructionAllRequest
			{
				Version = version,
				ExpectedRevisions = [.. expectedRevisions.Select(item => new ResetInstructionAllRevision { Key = item.Key, SourceType = item.SourceType, ExpectedRevision = item.ExpectedRevision })],
			},
			cancellationToken)
		?? throw new HttpStoreProtocolException(InstructionRpc.ResetAllMethod, "the result is empty.");

	/// <summary>Stores a proposed issue graph for a target. The issues keep the JSON of the input.</summary>
	public async Task<IssueBreakdownDraft> CreateIssueBreakdownDraftAsync(string targetId, System.Text.Json.Nodes.JsonArray issues, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueBreakdownDraft>(IssueBreakdownRpc.CreateMethod, new CreateIssueBreakdownDraftRequest(targetId, issues), cancellationToken)
		?? throw new HttpStoreProtocolException(IssueBreakdownRpc.CreateMethod, "the result is empty.");

	/// <summary>A draft by its ID.</summary>
	public async Task<IssueBreakdownDraft> GetIssueBreakdownDraftAsync(string draftId, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueBreakdownDraft>(IssueBreakdownRpc.GetMethod, new GetIssueBreakdownDraftRequest(draftId), cancellationToken)
		?? throw new HttpStoreProtocolException(IssueBreakdownRpc.GetMethod, "the result is empty.");

	/// <summary>The active draft of a target.</summary>
	public async Task<IssueBreakdownDraft> GetLatestIssueBreakdownDraftAsync(string targetId, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueBreakdownDraft>(IssueBreakdownRpc.GetLatestMethod, new GetLatestIssueBreakdownDraftRequest(targetId), cancellationToken)
		?? throw new HttpStoreProtocolException(IssueBreakdownRpc.GetLatestMethod, "the result is empty.");

	/// <summary>Creates the issue graph of a draft, or returns the current draft when the digest is stale.</summary>
	public async Task<IssueBreakdownApprovalResult> ApproveIssueBreakdownDraftAsync(string draftId, string snapshotDigest, CancellationToken cancellationToken = default) =>
		await CallAsync<IssueBreakdownApprovalResult>(IssueBreakdownRpc.ApproveMethod, new ApproveIssueBreakdownDraftRequest(draftId, snapshotDigest), cancellationToken)
		?? throw new HttpStoreProtocolException(IssueBreakdownRpc.ApproveMethod, "the result is empty.");

	/// <summary>Adds an entry to a Plan.</summary>
	public async Task<PlanEntrySummary> CreatePlanEntryAsync(CreatePlanEntryRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<PlanEntrySummary>(PlanEntryRpc.CreateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.CreateMethod, "the result is empty.");

	/// <summary>A Plan entry with its body.</summary>
	public async Task<PlanEntryRecord> GetPlanEntryAsync(string entryId, CancellationToken cancellationToken = default) =>
		await CallAsync<PlanEntryRecord>(PlanEntryRpc.GetMethod, new GetPlanEntryRequest(entryId), cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.GetMethod, "the result is empty.");

	/// <summary>Replaces the body of a Plan entry.</summary>
	/// <exception cref="PlanEntryConflictException">The revision or the content hash is stale.</exception>
	public async Task<PlanEntryRecord> UpdatePlanEntryAsync(UpdatePlanEntryRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<PlanEntryRecord>(PlanEntryRpc.UpdateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.UpdateMethod, "the result is empty.");

	/// <summary>Deletes a Plan entry.</summary>
	/// <exception cref="PlanEntryConflictException">The revision or the content hash is stale.</exception>
	public async Task<PlanEntryRecord> DeletePlanEntryAsync(DeletePlanEntryRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<PlanEntryRecord>(PlanEntryRpc.DeleteMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.DeleteMethod, "the result is empty.");

	/// <summary>Makes a Plan entry reference an entity.</summary>
	public async Task<LinkResult> LinkPlanEntryEntityAsync(string entryId, string targetId, CancellationToken cancellationToken = default) =>
		await CallAsync<LinkResult>(PlanEntryRpc.LinkMethod, new PlanEntryLinkRequest(entryId, targetId), cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.LinkMethod, "the result is empty.");

	/// <summary>Removes the reference of a Plan entry to an entity.</summary>
	public async Task<UnlinkResult> UnlinkPlanEntryEntityAsync(string entryId, string targetId, CancellationToken cancellationToken = default) =>
		await CallAsync<UnlinkResult>(PlanEntryRpc.UnlinkMethod, new PlanEntryLinkRequest(entryId, targetId), cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.UnlinkMethod, "the result is empty.");

	/// <summary>Every entry of a Plan, oldest first.</summary>
	public async Task<IReadOnlyList<PlanEntryRecord>> ListPlanEntriesAsync(string planId, CancellationToken cancellationToken = default) =>
		await CallAsync<List<PlanEntryRecord>>(PlanEntryRpc.ListMethod, new ListPlanEntriesRequest(planId), cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.ListMethod, "the result is empty.");

	/// <summary>One page of the entries of a Plan.</summary>
	public async Task<PlanEntryPage> ListPlanEntryPageAsync(ListPlanEntryPageRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<PlanEntryPage>(PlanEntryRpc.ListPageMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.ListPageMethod, "the result is empty.");

	/// <summary>Every revision of a Plan entry, oldest first.</summary>
	public async Task<IReadOnlyList<PlanEntryHistoryEntry>> ListPlanEntryHistoryAsync(string entryId, CancellationToken cancellationToken = default) =>
		await CallAsync<List<PlanEntryHistoryEntry>>(PlanEntryRpc.ListHistoryMethod, new ListPlanEntryHistoryRequest(entryId), cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.ListHistoryMethod, "the result is empty.");

	/// <summary>Confirms a Plan when the digest matches its current state.</summary>
	public async Task<PlanConfirmationResult> ConfirmPlanAsync(string planId, string snapshotDigest, CancellationToken cancellationToken = default) =>
		await CallAsync<PlanConfirmationResult>(PlanEntryRpc.ConfirmPlanMethod, new ConfirmPlanRequest(planId, snapshotDigest), cancellationToken)
		?? throw new HttpStoreProtocolException(PlanEntryRpc.ConfirmPlanMethod, "the result is empty.");

	/// <summary>The relations around an entity, by direction and type.</summary>
	public async Task<EntityRelations> QueryEntityRelationsAsync(QueryEntityRelationsRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<EntityRelations>(RelationRpc.QueryMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(RelationRpc.QueryMethod, "the result is empty.");

	/// <summary>Links an initiative to a verified external parent task.</summary>
	public async Task<ExternalTrackerLinkResult> LinkExternalTrackerAsync(LinkExternalTrackerRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerLinkResult>(ExternalTrackerLinkRpc.LinkMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.LinkMethod, "the result is empty.");

	/// <summary>Explicitly relinks an already linked initiative to a new verified external parent task.</summary>
	public async Task<ExternalTrackerLinkResult> RelinkExternalTrackerAsync(RelinkExternalTrackerRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerLinkResult>(ExternalTrackerLinkRpc.RelinkMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.RelinkMethod, "the result is empty.");

	/// <summary>Shows the current External-tracker link for an initiative and provider.</summary>
	public async Task<ExternalTrackerLinkShowResult> GetExternalTrackerLinkAsync(GetExternalTrackerLinkRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerLinkShowResult>(ExternalTrackerLinkRpc.GetMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.GetMethod, "the result is empty.");

	/// <summary>Removes only the External-tracker link record in Logbook without modifying the external tracker.</summary>
	public async Task<ExternalTrackerUnlinkResult> UnlinkExternalTrackerAsync(UnlinkExternalTrackerRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerUnlinkResult>(ExternalTrackerLinkRpc.UnlinkMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.UnlinkMethod, "the result is empty.");

	/// <summary>Previews the projected Progress summary and html_notes for an initiative in dry-run mode without writing to the external tracker.</summary>
	public async Task<ExternalTrackerProgressPreviewResult> PreviewExternalTrackerProgressAsync(PreviewExternalTrackerProgressRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerProgressPreviewResult>(ExternalTrackerLinkRpc.PreviewMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.PreviewMethod, "the result is empty.");

	/// <summary>Pushes an initiative's Progress summary on demand to its Managed tracker subtask in the external tracker.</summary>
	public async Task<ExternalTrackerProgressPushResult> PushExternalTrackerProgressAsync(PushExternalTrackerProgressRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerProgressPushResult>(ExternalTrackerLinkRpc.PushMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.PushMethod, "the result is empty.");

	public async Task<ExternalTrackerPushToBoardResult> PushExternalTrackerToBoardAsync(PushExternalTrackerToBoardRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerPushToBoardResult>(ExternalTrackerLinkRpc.PushToBoardMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.PushToBoardMethod, "the result is empty.");

	/// <summary>Reads non-secret credential configuration status for an external tracker provider without exposing any token value.</summary>
	public async Task<ExternalTrackerCredentialStatusResult> GetExternalTrackerCredentialStatusAsync(GetExternalTrackerCredentialStatusRequest? request = null, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerCredentialStatusResult>(ExternalTrackerLinkRpc.GetCredentialStatusMethod, request ?? new GetExternalTrackerCredentialStatusRequest(), cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.GetCredentialStatusMethod, "the result is empty.");

	/// <summary>Lists live boards accessible to the configured external tracker credential.</summary>
	public async Task<ExternalTrackerBoardsResult> ListExternalTrackerBoardsAsync(ListExternalTrackerBoardsRequest? request = null, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerBoardsResult>(ExternalTrackerLinkRpc.ListBoardsMethod, request ?? new ListExternalTrackerBoardsRequest(), cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.ListBoardsMethod, "the result is empty.");

	/// <summary>Resolves an external tracker board URL or GID and lists its live sections (columns).</summary>
	public async Task<ExternalTrackerSectionsResult> ListExternalTrackerSectionsAsync(ListExternalTrackerSectionsRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ExternalTrackerSectionsResult>(ExternalTrackerLinkRpc.ListSectionsMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ExternalTrackerLinkRpc.ListSectionsMethod, "the result is empty.");

	/// <summary>Reads the generic non-secret Project settings for the current project.</summary>
	public async Task<ProjectSettingsRecord> GetProjectSettingsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectSettingsRecord>(ProjectSettingsRpc.GetMethod, cancellationToken: cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectSettingsRpc.GetMethod, "the result is empty.");

	/// <summary>Replaces the generic non-secret Project settings for the current project.</summary>
	public async Task<ProjectSettingsRecord> UpsertProjectSettingsAsync(UpsertProjectSettingsRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectSettingsRecord>(ProjectSettingsRpc.UpsertMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectSettingsRpc.UpsertMethod, "the result is empty.");

	/// <summary>Validates an Asana board URL/GID and optional default column and saves cached Project settings defaults.</summary>
	public async Task<ProjectSettingsRecord> SetProjectSettingsAsanaAsync(SetProjectSettingsAsanaRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectSettingsRecord>(ProjectSettingsRpc.SetAsanaMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectSettingsRpc.SetAsanaMethod, "the result is empty.");

	/// <summary>Removes one external-tracker provider section from Project settings without removing other sections.</summary>
	public async Task<ProjectSettingsRecord> ClearProjectSettingsProviderAsync(ClearProjectSettingsProviderRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectSettingsRecord>(ProjectSettingsRpc.ClearProviderMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectSettingsRpc.ClearProviderMethod, "the result is empty.");

	/// <summary>Lists all tenant-scoped project groups ordered by sort order and name.</summary>
	public async Task<IReadOnlyList<ProjectGroupRecord>> ListProjectGroupsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<List<ProjectGroupRecord>>(ProjectGroupRpc.ListMethod, cancellationToken: cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectGroupRpc.ListMethod, "the result is empty.");

	/// <summary>Creates a tenant-scoped project group.</summary>
	public async Task<ProjectGroupRecord> CreateProjectGroupAsync(CreateProjectGroupRpcRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectGroupRecord>(ProjectGroupRpc.CreateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectGroupRpc.CreateMethod, "the result is empty.");

	/// <summary>Edits an existing tenant-scoped project group.</summary>
	public async Task<ProjectGroupRecord> EditProjectGroupAsync(EditProjectGroupRpcRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectGroupRecord>(ProjectGroupRpc.EditMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectGroupRpc.EditMethod, "the result is empty.");

	/// <summary>Deletes a tenant-scoped project group and unassigns its member projects.</summary>
	public async Task<DeleteProjectGroupResult> DeleteProjectGroupAsync(string groupId, CancellationToken cancellationToken = default) =>
		await CallAsync<DeleteProjectGroupResult>(ProjectGroupRpc.DeleteMethod, new DeleteProjectGroupRpcRequest(groupId), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectGroupRpc.DeleteMethod, "the result is empty.");

	/// <summary>Assigns a project to a tenant-scoped project group, moving it from any previous group.</summary>
	public async Task<ProjectGroupRecord> AssignProjectGroupAsync(string groupId, string projectId, CancellationToken cancellationToken = default) =>
		await CallAsync<ProjectGroupRecord>(ProjectGroupRpc.AssignMethod, new AssignProjectGroupRpcRequest(groupId, projectId), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectGroupRpc.AssignMethod, "the result is empty.");

	/// <summary>Unassigns a project from its current project group.</summary>
	public async Task<UnassignProjectGroupResult> UnassignProjectGroupAsync(string projectId, CancellationToken cancellationToken = default) =>
		await CallAsync<UnassignProjectGroupResult>(ProjectGroupRpc.UnassignMethod, new UnassignProjectGroupRpcRequest(projectId), cancellationToken)
		?? throw new HttpStoreProtocolException(ProjectGroupRpc.UnassignMethod, "the result is empty.");

	public void Dispose()
	{
		closed = true;
		if (ownsClient)
		{
			client.Dispose();
		}
	}

	private static ByteArrayContent BuildBody(string method, JsonElement? parameters)
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = RpcWire.JsonOptions.Encoder }))
		{
			writer.WriteStartObject();
			writer.WriteString("jsonrpc", RpcWire.Version);
			writer.WriteString("id", Guid.NewGuid().ToString());
			writer.WriteString("method", method);
			if (parameters is { } value)
			{
				writer.WritePropertyName("params");
				value.WriteTo(writer);
			}

			writer.WriteEndObject();
		}

		var content = new ByteArrayContent(stream.ToArray());
		content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
		return content;
	}

	/// <summary>
	/// Runs one read-only statement through the direct query endpoint (<c>POST /direct-query</c>) of the Local API host and returns the rows
	/// as JSON objects. A deployment host does not map the endpoint, so the answer is HTTP 404 and this method throws
	/// <see cref="DirectQueryUnavailableException"/>. A statement that PostgreSQL refuses throws <see cref="DirectQueryException"/>.
	/// </summary>
	public async Task<IReadOnlyList<JsonElement>> DirectQueryAsync(string statement, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(statement);
		if (closed)
		{
			throw new InvalidOperationException("HttpStore is closed; open a new store instead of reusing a closed one.");
		}

		var url = new Uri(options.BaseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/direct-query");
		using var request = new HttpRequestMessage(HttpMethod.Post, url)
		{
			Content = new StringContent(JsonSerializer.Serialize(new DirectQueryRequest(statement), ClientJson.Default.DirectQueryRequest), Encoding.UTF8, "application/json"),
		};
		if (options.BearerToken is not null)
		{
			request.Headers.TryAddWithoutValidation("authorization", $"Bearer {options.BearerToken}");
		}

		AddHeader(request, RpcWire.TenantHeader, options.Tenant);
		AddHeader(request, RpcWire.DevUserHeader, options.DevUser);

		HttpResponseMessage response;
		try
		{
			response = await client.SendAsync(request, cancellationToken);
		}
		catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
		{
			throw new HttpStoreTransportException("directQuery", url, exception);
		}

		using (response)
		{
			JsonDocument body;
			try
			{
				await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
				body = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
			}
			catch (JsonException)
			{
				if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
				{
					throw new DirectQueryUnavailableException();
				}

				if (response.IsSuccessStatusCode)
				{
					throw new HttpStoreProtocolException("directQuery", "the body is not JSON.");
				}

				throw new HttpStoreStatusException("directQuery", (int)response.StatusCode);
			}
			catch (Exception exception) when ((exception is HttpRequestException or IOException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
			{
				throw new HttpStoreTransportException("directQuery", url, exception);
			}

			using (body)
			{
				var root = body.RootElement;
				if (response.IsSuccessStatusCode)
				{
					return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array
						? rows.EnumerateArray().Select(row => row.Clone()).ToList()
						: throw new HttpStoreProtocolException("directQuery", "the body has no rows array.");
				}

				if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
					&& error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
				{
					throw new DirectQueryException(message.GetString()!, error.TryGetProperty("sqlState", out var state) && state.ValueKind == JsonValueKind.String ? state.GetString() : null);
				}

				if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
				{
					throw new DirectQueryUnavailableException();
				}

				throw new HttpStoreStatusException("directQuery", (int)response.StatusCode);
			}
		}
	}

	/// <summary>
	/// The <c>error</c> text of a refusal that the host gives before it reads the call, such as a tenant that the login cannot use.
	/// Null for another status or body: the status says enough then.
	/// </summary>
	private static async Task<string?> ReadRefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
	{
		if (response.StatusCode != System.Net.HttpStatusCode.Forbidden)
		{
			return null;
		}

		try
		{
			await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
			using var body = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
			return body.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
				? error.GetString()
				: null;
		}
		catch (Exception exception) when (exception is JsonException or HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
		{
			return null;
		}
	}

	private static void AddHeader(HttpRequestMessage request, string name, string? value)
	{
		if (value is not null)
		{
			request.Headers.TryAddWithoutValidation(name, value);
		}
	}

	private static async Task<JsonElement> ReadResponseAsync(string method, HttpResponseMessage response, CancellationToken cancellationToken)
	{
		RpcResponse parsed;
		try
		{
			await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
			parsed = await JsonTypes.DeserializeAsync<RpcResponse>(body, RpcWire.JsonOptions, cancellationToken);
		}
		catch (JsonException exception)
		{
			throw new HttpStoreProtocolException(method, "the body is not a JSON-RPC response object.", exception);
		}

		return parsed switch
		{
			RpcFailure failure => throw RpcErrorMapper.Map(failure.Error),
			RpcSuccess { Result: JsonElement result } => result,
			_ => default,
		};
	}

	/// <summary>Every glossary of the project: the shared one and one for each initiative.</summary>
	public async Task<ContextListResult> ListContextsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<ContextListResult>(ContextRpc.ListMethod, new System.Text.Json.Nodes.JsonObject(), cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.ListMethod, "the result is empty.");

	/// <summary>The glossary of a scope with its terms.</summary>
	public async Task<ContextDetails> GetContextDetailsAsync(GetContextDetailsRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ContextDetails>(ContextRpc.GetDetailsMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.GetDetailsMethod, "the result is empty.");

	/// <summary>The shared glossary, the initiative glossaries and the merged terms.</summary>
	public async Task<ContextDirectory> GetContextDirectoryAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<ContextDirectory>(ContextRpc.GetDirectoryMethod, new System.Text.Json.Nodes.JsonObject(), cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.GetDirectoryMethod, "the result is empty.");

	/// <summary>The directory filtered by a query, a view and the conflicts-only flag.</summary>
	public async Task<QueryContextDirectoryResult> QueryContextDirectoryAsync(QueryContextDirectoryRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<QueryContextDirectoryResult>(ContextRpc.QueryDirectoryMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.QueryDirectoryMethod, "the result is empty.");

	/// <summary>Saves the title and the summary of a glossary.</summary>
	public async Task<ContextWriteResult> UpsertContextAsync(UpsertContextRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ContextWriteResult>(ContextRpc.UpsertMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.UpsertMethod, "the result is empty.");

	/// <summary>Defines or changes a term.</summary>
	public async Task<DefineContextTermAcknowledgement> DefineContextTermAsync(DefineContextTermRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<DefineContextTermAcknowledgement>(ContextRpc.DefineTermMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.DefineTermMethod, "the result is empty.");

	/// <summary>Removes a term. The term stays as a tombstone.</summary>
	public async Task<ForgetContextTermResult> ForgetContextTermAsync(ForgetContextTermRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ForgetContextTermResult>(ContextRpc.ForgetTermMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.ForgetTermMethod, "the result is empty.");

	/// <summary>A glossary at one revision.</summary>
	public async Task<MaterializedContextRevision> MaterializeContextRevisionAsync(MaterializeContextRevisionRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<MaterializedContextRevision>(ContextRpc.MaterializeMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.MaterializeMethod, "the result is empty.");

	/// <summary>A term at one revision.</summary>
	public async Task<MaterializedContextTermRevision> MaterializeContextTermRevisionAsync(MaterializeContextTermRevisionRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<MaterializedContextTermRevision>(ContextRpc.MaterializeTermMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.MaterializeTermMethod, "the result is empty.");

	/// <summary>Restores a revision of a glossary as a new head.</summary>
	public async Task<MaterializedContextRevision> RestoreContextRevisionAsync(RestoreContextRevisionRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<MaterializedContextRevision>(ContextRpc.RestoreMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.RestoreMethod, "the result is empty.");

	/// <summary>Restores a revision of a term as a new head.</summary>
	public async Task<MaterializedContextTermRevision> RestoreContextTermRevisionAsync(RestoreContextTermRevisionRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<MaterializedContextTermRevision>(ContextRpc.RestoreTermMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(ContextRpc.RestoreTermMethod, "the result is empty.");


	/// <summary>The tenant of the login with its record counts. A tenant with no rows is not listed.</summary>
	public async Task<IReadOnlyList<TenantSummary>> ListTenantsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<List<TenantSummary>>(TenantAdminRpc.ListMethod, cancellationToken: cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.ListMethod, "the result is empty.");

	/// <summary>Deletes every row of the tenant of the login. The host refuses another tenant ID.</summary>
	public async Task<DeleteTenantResult> DeleteTenantAsync(string tenantId, CancellationToken cancellationToken = default) =>
		await CallAsync<DeleteTenantResult>(TenantAdminRpc.DeleteMethod, new DeleteTenantRequest(tenantId), cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.DeleteMethod, "the result is empty.");

	/// <summary>Moves every row of the tenant of the login to an empty tenant ID. The host refuses another previous tenant ID.</summary>
	public async Task<RenameTenantResult> RenameTenantAsync(string previousTenantId, string newTenantId, CancellationToken cancellationToken = default) =>
		await CallAsync<RenameTenantResult>(TenantAdminRpc.RenameMethod, new RenameTenantRequest(previousTenantId, newTenantId), cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.RenameMethod, "the result is empty.");

	public async Task<InspectProjectDeleteResult> InspectProjectDeleteAsync(string project, CancellationToken cancellationToken = default) =>
		await CallAsync<InspectProjectDeleteResult>(TenantAdminRpc.InspectProjectDeleteMethod, new InspectProjectDeleteRequest(project), cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.InspectProjectDeleteMethod, "the result is empty.");

	public async Task<DeleteProjectResult> DeleteProjectAsync(string project, string confirmationToken, CancellationToken cancellationToken = default) =>
		await CallAsync<DeleteProjectResult>(TenantAdminRpc.DeleteProjectMethod, new DeleteProjectRequest(project, confirmationToken), cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.DeleteProjectMethod, "the result is empty.");

	public async Task<InspectInitiativeMoveResult> InspectInitiativeMoveAsync(InspectInitiativeMoveRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<InspectInitiativeMoveResult>(TenantAdminRpc.InspectInitiativeMoveMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.InspectInitiativeMoveMethod, "the result is empty.");

	public async Task<MoveInitiativesResult> MoveInitiativesAsync(MoveInitiativesRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<MoveInitiativesResult>(TenantAdminRpc.MoveInitiativesMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(TenantAdminRpc.MoveInitiativesMethod, "the result is empty.");

	// Hosted tenant and membership management. Only a host with a control database serves these methods.

	/// <summary>The active tenants of the login.</summary>
	public async Task<AccessibleTenantsResult> ListAccessibleTenantsAsync(CancellationToken cancellationToken = default) =>
		await CallAsync<AccessibleTenantsResult>(HostedTenantRpc.ListAccessibleMethod, cancellationToken: cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ListAccessibleMethod, "the result is empty.");

	/// <summary>Every tenant of the instance, or those with one status. Instance admin.</summary>
	public async Task<IReadOnlyList<HostedTenantRecord>> ListInstanceTenantsAsync(string? status = null, CancellationToken cancellationToken = default) =>
		await CallAsync<List<HostedTenantRecord>>(HostedTenantRpc.ListInstanceMethod, new ListInstanceTenantsRequest(status), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ListInstanceMethod, "the result is empty.");

	/// <summary>Instance admin.</summary>
	public async Task<HostedTenantRecord> CreateSharedTenantAsync(CreateSharedTenantRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<HostedTenantRecord>(HostedTenantRpc.CreateSharedMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.CreateSharedMethod, "the result is empty.");

	/// <summary>Registers a database that an operator created. Instance admin.</summary>
	public async Task<HostedTenantRecord> RegisterDedicatedTenantAsync(RegisterDedicatedTenantRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<HostedTenantRecord>(HostedTenantRpc.RegisterDedicatedMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.RegisterDedicatedMethod, "the result is empty.");

	/// <summary>Instance admin.</summary>
	public async Task<HostedTenantRecord> ArchiveHostedTenantAsync(string tenant, CancellationToken cancellationToken = default) =>
		await CallAsync<HostedTenantRecord>(HostedTenantRpc.ArchiveMethod, new TenantTargetRequest(tenant), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ArchiveMethod, "the result is empty.");

	/// <summary>Instance admin.</summary>
	public async Task<HostedTenantRecord> ReenableHostedTenantAsync(string tenant, CancellationToken cancellationToken = default) =>
		await CallAsync<HostedTenantRecord>(HostedTenantRpc.ReenableMethod, new TenantTargetRequest(tenant), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ReenableMethod, "the result is empty.");

	/// <summary>Instance admin, or admin of the target active tenant.</summary>
	public async Task<HostedTenantRecord> UpdateHostedTenantAsync(UpdateTenantRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<HostedTenantRecord>(HostedTenantRpc.UpdateMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.UpdateMethod, "the result is empty.");

	/// <summary>Every user who has signed in. Instance admin, or admin of a shared tenant.</summary>
	public async Task<IReadOnlyList<KnownUserRecord>> ListKnownUsersAsync(string? tenant = null, CancellationToken cancellationToken = default) =>
		await CallAsync<List<KnownUserRecord>>(
			HostedTenantRpc.ListKnownUsersMethod,
			tenant is null ? null : new TenantTargetRequest(tenant),
			cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ListKnownUsersMethod, "the result is empty.");

	/// <summary>The members and pre-assignments of a tenant. Admin of that tenant, or instance admin on an active shared tenant.</summary>
	public async Task<TenantMembersResult> ListTenantMembersAsync(string? tenant = null, CancellationToken cancellationToken = default) =>
		await CallAsync<TenantMembersResult>(
			HostedTenantRpc.ListMembersMethod,
			tenant is null ? null : new TenantTargetRequest(tenant),
			cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ListMembersMethod, "the result is empty.");

	/// <summary>Adds a known user, or pre-assigns another one. Admin of the target tenant, or instance admin on an active shared tenant.</summary>
	public async Task<AddTenantMemberResult> AddTenantMemberAsync(AddTenantMemberRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<AddTenantMemberResult>(HostedTenantRpc.AddMemberMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.AddMemberMethod, "the result is empty.");

	/// <summary>Admin of the target tenant, or instance admin on an active shared tenant.</summary>
	public async Task<TenantMemberRoleResult> SetTenantMemberRoleAsync(SetTenantMemberRoleRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<TenantMemberRoleResult>(HostedTenantRpc.SetMemberRoleMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.SetMemberRoleMethod, "the result is empty.");

	/// <summary>Admin of the target tenant.</summary>
	public async Task<TenantRemovalResult> RemoveTenantMemberAsync(string userId, string? tenant = null, CancellationToken cancellationToken = default) =>
		await CallAsync<TenantRemovalResult>(HostedTenantRpc.RemoveMemberMethod, new RemoveTenantMemberRequest(userId, tenant), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.RemoveMemberMethod, "the result is empty.");

	/// <summary>Admin of the target tenant.</summary>
	public async Task<TenantRemovalResult> RemoveTenantPreassignmentAsync(string preassignmentId, string? tenant = null, CancellationToken cancellationToken = default) =>
		await CallAsync<TenantRemovalResult>(HostedTenantRpc.RemovePreassignmentMethod, new RemoveTenantPreassignmentRequest(preassignmentId, tenant), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.RemovePreassignmentMethod, "the result is empty.");

	/// <summary>Lists pending and/or denied access requests. Instance admin.</summary>
	public async Task<IReadOnlyList<AccessRequestRecord>> ListAccessRequestsAsync(string? status = null, CancellationToken cancellationToken = default) =>
		await CallAsync<List<AccessRequestRecord>>(HostedTenantRpc.ListAccessRequestsMethod, new ListAccessRequestsRequest(status), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ListAccessRequestsMethod, "the result is empty.");

	/// <summary>Approves a pending or denied user, creating their personal tenant and optional shared-tenant membership. Instance admin.</summary>
	public async Task<ApproveUserResult> ApproveUserAsync(ApproveUserRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<ApproveUserResult>(HostedTenantRpc.ApproveUserMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.ApproveUserMethod, "the result is empty.");

	/// <summary>Denies a pending access request without creating a personal tenant. Instance admin.</summary>
	public async Task<AccessRequestRecord> DenyUserAsync(string userId, CancellationToken cancellationToken = default) =>
		await CallAsync<AccessRequestRecord>(HostedTenantRpc.DenyUserMethod, new DenyUserRequest(userId), cancellationToken)
		?? throw new HttpStoreProtocolException(HostedTenantRpc.DenyUserMethod, "the result is empty.");

	/// <summary>Starts an orchestration run for an initiative.</summary>
	/// <exception cref="OrchestrationConflictRpcException">A fresh running orchestration run already exists for the initiative and <c>Force</c> is false.</exception>
	public async Task<OrchestrationRunRecord> StartOrchestrationRunAsync(StartOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationRunRecord>(OrchestrationRpc.StartRunMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.StartRunMethod, "the result is empty.");

	/// <summary>Updates the phase, wave, or summary of a running orchestration run.</summary>
	/// <exception cref="OrchestrationRunClosedRpcException">The orchestration run is already closed.</exception>
	public async Task<OrchestrationRunRecord> UpdateOrchestrationRunAsync(UpdateOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationRunRecord>(OrchestrationRpc.UpdateRunMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.UpdateRunMethod, "the result is empty.");

	/// <summary>Finishes an orchestration run with a terminal status.</summary>
	/// <exception cref="OrchestrationRunClosedRpcException">The orchestration run is already closed.</exception>
	public async Task<OrchestrationRunRecord> FinishOrchestrationRunAsync(FinishOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationRunRecord>(OrchestrationRpc.FinishRunMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.FinishRunMethod, "the result is empty.");

	/// <summary>Performs a tracker-only stop on an orchestration run and cancels open sub-runs.</summary>
	/// <exception cref="OrchestrationRunClosedRpcException">The orchestration run is already closed and <c>Idempotent</c> is false.</exception>
	public async Task<OrchestrationRunRecord> StopOrchestrationRunAsync(StopOrchestrationRunRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationRunRecord>(OrchestrationRpc.StopRunMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.StopRunMethod, "the result is empty.");

	/// <summary>Starts an orchestration sub-run inside an active orchestration run.</summary>
	/// <exception cref="OrchestrationRunClosedRpcException">The parent orchestration run is already closed.</exception>
	public async Task<OrchestrationSubRunRecord> StartOrchestrationSubRunAsync(StartOrchestrationSubRunRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationSubRunRecord>(OrchestrationRpc.StartSubRunMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.StartSubRunMethod, "the result is empty.");

	/// <summary>Finishes an orchestration sub-run with a terminal status.</summary>
	/// <exception cref="OrchestrationRunClosedRpcException">The parent orchestration run is already closed.</exception>
	public async Task<OrchestrationSubRunRecord> FinishOrchestrationSubRunAsync(FinishOrchestrationSubRunRequest request, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationSubRunRecord>(OrchestrationRpc.FinishSubRunMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.FinishSubRunMethod, "the result is empty.");

	/// <summary>Reads one orchestration run with its sub-runs by ID or reference.</summary>
	public async Task<OrchestrationRunRecord> GetOrchestrationRunAsync(string runId, CancellationToken cancellationToken = default) =>
		await CallAsync<OrchestrationRunRecord>(OrchestrationRpc.GetRunMethod, new OrchestrationRunIdRequest(runId), cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.GetRunMethod, "the result is empty.");

	/// <summary>Lists orchestration runs in the current project, optionally filtered by initiative, status, or limit.</summary>
	public async Task<IReadOnlyList<OrchestrationRunRecord>> ListOrchestrationRunsAsync(ListOrchestrationRunsRequest? request = null, CancellationToken cancellationToken = default) =>
		await CallAsync<List<OrchestrationRunRecord>>(OrchestrationRpc.ListRunsMethod, request, cancellationToken)
		?? throw new HttpStoreProtocolException(OrchestrationRpc.ListRunsMethod, "the result is empty.");
}
