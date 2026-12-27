using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Entities;
using AgentLogbook.Api.ExternalTracker;
using AgentLogbook.Api.Instructions;
using AgentLogbook.Api.Orchestration;
using AgentLogbook.Api.Workspaces;
using AgentLogbook.Core.Asana;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Rpc;

/// <summary>What one JSON-RPC method gets: who calls, the project identity header, the raw params, and the stores.</summary>
public sealed record RpcCall(
	ApiIdentity Identity,
	string? ProjectIdentity,
	JsonElement? Params,
	ILogbookStores Stores,
	CancellationToken CancellationToken);

/// <summary>
/// The JSON-RPC methods that this release implements, by name. A feature slice adds its methods here. A method that
/// is not registered answers <c>Method not found</c>.
/// </summary>
public sealed class RpcMethodRegistry
{
	private readonly Dictionary<string, Func<RpcCall, Task<object?>>> methods = new(StringComparer.Ordinal);

	public RpcMethodRegistry Add(string name, Func<RpcCall, Task<object?>> handler)
	{
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(handler);
		if (!methods.TryAdd(name, call => RunAsync(name, handler, call)))
		{
			throw new ArgumentException($"The RPC method '{name}' is registered twice.", nameof(name));
		}

		return this;
	}

	private static Task<object?> RunAsync(string name, Func<RpcCall, Task<object?>> handler, RpcCall call)
	{
		// One check for every path that calls a method: the RPC endpoint and the site routes.
		RpcMethodAccess.Require(call.Identity, name);
		return handler(call);
	}

	/// <summary>The names of the registered methods.</summary>
	internal IReadOnlyCollection<string> Names => methods.Keys;

	public bool TryGet(string name, out Func<RpcCall, Task<object?>> handler) => methods.TryGetValue(name, out handler!);

	/// <summary>The registry of this release. Without a credential provider, a method takes the Asana token only from the request.</summary>
	public static RpcMethodRegistry CreateDefault(
		IAsanaApiClient? asanaClient = null,
		IAsanaCredentialProvider? asanaCredentialProvider = null)
	{
		var credentialProvider = asanaCredentialProvider ?? new RequestHeaderAsanaCredentialProvider(new Microsoft.AspNetCore.Http.HttpContextAccessor());
		IAsanaCredentialProvider ResolveCredentialProvider() => credentialProvider;
		var defaultAsanaClient = new Lazy<IAsanaApiClient>(() => new AsanaApiClient(ResolveCredentialProvider()));
		IAsanaApiClient ResolveAsanaClient() => asanaClient ?? defaultAsanaClient.Value;

		return new RpcMethodRegistry()
			.AddWorkspaceMethods()
			.AddEntityMethods(ResolveAsanaClient)
			.AddEntityLifecycleMethods(ResolveAsanaClient)
			.AddRelationMethods()
			.AddProjectReadMethods()
			.AddProjectGroupMethods()
			.AddPlanEntryMethods()
			.AddContextMethods()
			.AddIssueCommentMethods()
			.AddIssueBreakdownMethods()
			.AddSearchMethods()
			.AddTenantAdminMethods()
			.AddSynchronizeMethods()
			.AddMigrationMethods()
			.AddProspectorSettingsMethods()
			.AddProjectSettingsMethods(ResolveAsanaClient)
			.AddInstructionMethods()
			.AddOrchestrationMethods()
			.AddExternalTrackerLinkMethods(ResolveAsanaClient, ResolveCredentialProvider);
	}
}
