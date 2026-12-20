using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Tests;

/// <summary>One call that a store received: the method name and its arguments in the order of the interface.</summary>
internal sealed record RecordedCall(string Method, object?[] Arguments)
{
	/// <summary>The arguments as text, for a comparison. A null argument is an empty text.</summary>
	public IReadOnlyList<string> Texts => [.. Arguments.Select(argument => argument?.ToString() ?? string.Empty)];
}

/// <summary>The proxy behind <see cref="StoreScript{T}"/>. A call that the test did not script fails, so a handler that reaches past its own store fails the test.</summary>
#pragma warning disable CA1852 // DispatchProxy creates a subclass, so the type cannot be sealed.
internal class ScriptProxy : DispatchProxy
{
	internal Dictionary<string, Func<object?[], object?>> Handlers { get; } = [];

	internal List<RecordedCall> Calls { get; } = [];

	protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
	{
		var method = targetMethod!;
		var arguments = args ?? [];
		lock (Calls)
		{
			Calls.Add(new RecordedCall(method.Name, arguments));
		}

		var resultType = method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)
			? method.ReturnType.GetGenericArguments()[0]
			: throw new NotSupportedException($"{method.Name} must return Task<T>.");
		try
		{
			if (!Handlers.TryGetValue(method.Name, out var handler))
			{
				throw new InvalidOperationException($"{method.DeclaringType?.Name}.{method.Name} is not part of this test.");
			}

			var value = handler(arguments);
			return value is Task ? value : typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, [value]);
		}
		catch (Exception exception)
		{
			return typeof(Task).GetMethods().First(candidate => candidate.Name == nameof(Task.FromException) && candidate.IsGenericMethodDefinition)
				.MakeGenericMethod(resultType).Invoke(null, [exception]);
		}
	}
}

#pragma warning restore CA1852

/// <summary>A store interface with scripted answers. <see cref="Calls"/> holds what the handler asked.</summary>
internal sealed class StoreScript<T>
	where T : class
{
	private readonly ScriptProxy proxy;

	public StoreScript()
	{
		var created = DispatchProxy.Create<T, ScriptProxy>();
		proxy = (ScriptProxy)(object)created;
		Store = created;
	}

	public T Store { get; }

	public IReadOnlyList<RecordedCall> Calls
	{
		get
		{
			lock (proxy.Calls)
			{
				return [.. proxy.Calls];
			}
		}
	}

	/// <summary>Answers a method with the result of <paramref name="handler"/>. The handler gets the arguments of the call. A thrown exception fails the call.</summary>
	public StoreScript<T> On(string method, Func<object?[], object?> handler)
	{
		proxy.Handlers[method] = handler;
		return this;
	}

	public StoreScript<T> Returns(string method, object? value) => On(method, _ => value);

	public IReadOnlyList<RecordedCall> CallsTo(string method) => [.. Calls.Where(call => call.Method == method)];

	public RecordedCall Single(string method) =>
		CallsTo(method) is [var only] ? only : throw new InvalidOperationException($"{method} was called {CallsTo(method).Count} times, not once.");
}

/// <summary>The stores of a host for a test: each store is a script that answers only what the test scripts.</summary>
internal sealed class FakeStores : ILogbookStores
{
	public StoreScript<IEntityStore> Entity { get; } = new();

	public StoreScript<ICanonicalChainStore> Chains { get; } = new();

	public StoreScript<IMigrationBundleStore> Migration { get; } = new();

	public StoreScript<IWorkspaceInitializer> Workspace { get; } = new();

	public StoreScript<IProspectorSettingsStore> Settings { get; } = new();

	public StoreScript<IProjectSettingsStore> ProjectSettings { get; } = new();

	public StoreScript<IProjectGroupStore> ProjectGroups { get; } = new();

	public StoreScript<IInstructionStore> Instruction { get; } = new();

	public StoreScript<ITenantAdmin> Tenant { get; } = new();

	public StoreScript<IOrchestrationStore> Orchestration { get; } = new();

	public StoreScript<IExternalTrackerLinkStore> ExternalTrackerLink { get; } = new();

	IEntityStore ILogbookStores.Entities => Entity.Store;

	ICanonicalChainStore ILogbookStores.CanonicalChains => Chains.Store;

	IMigrationBundleStore ILogbookStores.Migrations => Migration.Store;

	IWorkspaceInitializer ILogbookStores.Workspaces => Workspace.Store;

	IProspectorSettingsStore ILogbookStores.ProspectorSettings => Settings.Store;

	IProjectSettingsStore ILogbookStores.ProjectSettings => ProjectSettings.Store;

	IProjectGroupStore ILogbookStores.ProjectGroups => ProjectGroups.Store;

	IInstructionStore ILogbookStores.Instructions => Instruction.Store;

	ITenantAdmin ILogbookStores.Tenants => Tenant.Store;

	IOrchestrationStore ILogbookStores.Orchestrations => Orchestration.Store;

	IExternalTrackerLinkStore ILogbookStores.ExternalTrackerLinks => ExternalTrackerLink.Store;
}

/// <summary>Reads a value of the wire from JSON. A member that the JSON leaves out has its default, so a test names only the members that it needs.</summary>
internal static class Wire
{
	public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, RpcWire.JsonOptions)!;
}

/// <summary>Starts a host on fake stores and makes JSON-RPC calls to it.</summary>
internal static class TestApi
{
	public const string ToolVersion = "9.9.9";

	public static Task<RunningApiHost> StartAsync(
		FakeStores stores,
		string user = "tester",
		IAuthProvider? auth = null,
		string toolVersion = ToolVersion,
		RpcMethodRegistry? rpc = null,
		Func<CancellationToken, Task>? readiness = null,
		AgentLogbook.Core.Asana.IAsanaApiClient? asanaClient = null,
		AgentLogbook.Core.Asana.IAsanaCredentialProvider? asanaCredentialProvider = null) =>
		ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = auth ?? LocalNoAuthProvider.Enable(user),
			Stores = stores,
			ToolVersion = toolVersion,
			ListenAddress = IPAddress.Loopback,
			Rpc = rpc,
			AsanaClient = asanaClient,
			AsanaCredentialProvider = asanaCredentialProvider,
			ReadinessCheck = readiness,
		});

	/// <summary>One JSON-RPC call. The answer is the whole envelope: <c>result</c> or <c>error</c>.</summary>
	public static async Task<JsonElement> CallAsync(RunningApiHost host, string method, object? parameters = null, string? projectIdentity = null)
	{
		using var client = new HttpClient { BaseAddress = host.Url };
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }),
		};
		if (projectIdentity is not null)
		{
			request.Headers.Add(RpcWire.ProjectIdentityHeader, projectIdentity);
		}

		using var response = await client.SendAsync(request);
		return JsonElement.Parse(await response.Content.ReadAsStringAsync());
	}

	/// <summary>The <c>result</c> of a call. The call fails the test when the answer is an error.</summary>
	public static async Task<JsonElement> ResultAsync(RunningApiHost host, string method, object? parameters = null, string? projectIdentity = null)
	{
		var answer = await CallAsync(host, method, parameters, projectIdentity);
		await Assert.That(answer.TryGetProperty("error", out var error) ? error.ToString() : null).IsNull();
		return answer.GetProperty("result");
	}
}
