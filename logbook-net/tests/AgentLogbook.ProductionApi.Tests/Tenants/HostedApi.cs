using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>One answer of the hosted API.</summary>
internal sealed record Answer(HttpStatusCode Status, string Body)
{
	/// <summary>The error message of a JSON-RPC answer, or null when the call succeeded.</summary>
	public string? Error
	{
		get
		{
			using var document = JsonDocument.Parse(Body);
			return document.RootElement.TryGetProperty("error", out var error)
				? error.ValueKind == JsonValueKind.Object ? error.GetProperty("message").GetString() : error.GetString()
				: null;
		}
	}
}

/// <summary>One signed-in user of the hosted API, who sends the tenant header only when a call names a tenant.</summary>
internal sealed class HostedUser(HttpClient client, Uri url, string token, string objectId)
{
	public string ObjectId => objectId;

	public string Token => token;

	public async Task<Answer> SendAsync(
		HttpMethod method, string path, string? tenant = null, HttpContent? content = null, string? project = null, CancellationToken cancellationToken = default)
	{
		using var request = Request(method, path, tenant);
		request.Content = content;
		if (project is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.ProjectIdentityHeader, project);
		}

		using var response = await client.SendAsync(request, cancellationToken);
		return new Answer(response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
	}

	public HttpRequestMessage Request(HttpMethod method, string path, string? tenant = null)
	{
		var request = new HttpRequestMessage(method, new Uri(url, path));
		request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		if (tenant is not null)
		{
			request.Headers.TryAddWithoutValidation(RpcWire.TenantHeader, tenant);
		}

		return request;
	}

	public Task<Answer> RpcAsync(string method, string parameters = "{}", string? tenant = null, string? project = null) =>
		SendAsync(HttpMethod.Post, "/rpc", tenant, Json($$"""{"jsonrpc":"2.0","method":"{{method}}","params":{{parameters}},"id":1}"""), project);

	/// <summary>Creates a project, which is the smallest write of tracker data.</summary>
	public Task<Answer> CreateProjectAsync(string name, string? tenant = null) => RpcAsync("createProject", tenant: tenant, project: name);

	/// <summary>Every project of the tenant.</summary>
	public Task<Answer> ListProjectsAsync(string? tenant = null) => RpcAsync("getProjectDiscovery", tenant: tenant);

	public static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
}

/// <summary>A started production host on real control and data databases, with the control store that arranges tenants.</summary>
internal sealed class HostedApi : IAsyncDisposable
{
	private readonly HttpClient client = new();

	private HostedApi(TestDeployment deployment, ProductionHost host)
	{
		Deployment = deployment;
		Host = host;
	}

	public TestDeployment Deployment { get; }

	public ProductionHost Host { get; private set; }

	public PostgresControlStore Control => new(Deployment.ControlAdmin, Deployment.Database, new ControlStoreOptions(AccessApprovalMode.Auto));

	public static async Task<HostedApi> StartAsync(params (string Name, string? Value)[] overrides)
	{
		var deployment = await TestDeployment.CreateAsync();
		return new HostedApi(deployment, await deployment.StartAsync(overrides));
	}

	/// <summary>Starts the host again, so the startup setup sees the tenants that the control database lists now.</summary>
	public async Task RestartAsync()
	{
		await Host.DisposeAsync();
		Host = await Deployment.StartAsync();
	}

	/// <summary>A user with a token of the deployment. <paramref name="number"/> makes the subject ID.</summary>
	public HostedUser User(
		int number,
		string[]? roles = null,
		string? email = null,
		string? preferredUsername = null,
		string? upn = null,
		string? xmsEdov = null,
		object? emailVerified = null)
	{
		var objectId = $"00000000-0000-4000-8000-{number:D12}";
		var token = Deployment.Signing.Token(
			roles,
			user: objectId,
			email: email,
			preferredUsername: preferredUsername,
			upn: upn,
			xmsEdov: xmsEdov,
			emailVerified: emailVerified);
		return new HostedUser(client, Host.Url, token, objectId);
	}

	/// <summary>Creates and promotes a user to Instance admin in the Control database.</summary>
	public async Task<HostedUser> InstanceAdminAsync(
		int number = 1,
		string? email = null,
		string? preferredUsername = null,
		string? upn = null,
		string? xmsEdov = null,
		object? emailVerified = null)
	{
		var user = User(number, email: email, preferredUsername: preferredUsername, upn: upn, xmsEdov: xmsEdov, emailVerified: emailVerified);
		var signIn = await Control.SignInAsync(new SignInIdentity(TestIds.Issuer, user.ObjectId, "Test User", email, upn ?? preferredUsername));
		await Control.SetInstanceAdminAsync(signIn.User.Id, isInstanceAdmin: true);
		return user;
	}

	/// <summary>The personal tenant of a user, who must have made one request.</summary>
	public async Task<ControlTenant> PersonalTenantAsync(HostedUser user)
	{
		var known = (await Control.ListUsersAsync()).Single(candidate => candidate.Subject == user.ObjectId);
		return (await Control.ListTenantsForUserAsync(known.Id)).Single(access => access.Tenant.Kind == TenantKind.Personal).Tenant;
	}

	/// <summary>A shared tenant whose first admin is <paramref name="admin"/>.</summary>
	public Task<ControlTenant> SharedTenantAsync(string slug, HostedUser admin) =>
		Control.CreateSharedTenantAsync(new NewTenant(slug, $"Team {slug}", new MemberSelector(MemberKey.ObjectId, admin.ObjectId)));

	public Task<MemberGrant> AddMemberAsync(ControlTenant tenant, HostedUser member, TenantRole role) =>
		Control.AddMemberAsync(tenant.Id, new MemberSelector(MemberKey.ObjectId, member.ObjectId), role);

	public async ValueTask DisposeAsync()
	{
		client.Dispose();
		await Host.DisposeAsync();
		await Deployment.DisposeAsync();
	}
}
