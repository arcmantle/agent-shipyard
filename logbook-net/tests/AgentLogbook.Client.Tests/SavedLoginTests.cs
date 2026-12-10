using System.Net;
using System.Text;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Testing;

namespace AgentLogbook.Client.Tests;

public class SavedLoginTests
{
	private const string Token = "secret-access-token-1";

	private static ShipyardLogbookFolder NewFolder()
	{
		var home = Directory.CreateTempSubdirectory("saved-logins-").FullName;
		return ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home);
	}

	private static RemoteSavedLogin Login(string name = "work", string expiresAt = "2099-01-01T00:00:00.000Z", EntraRefreshState? refresh = null) =>
		new(name, "https://logbook.example.test", "tenant-1", "user-1", "Ada", Token, expiresAt, refresh);

	private sealed class MemoryCredentials : ICredentialStore
	{
		public Dictionary<string, string> Secrets { get; } = [];

		public Task SetAsync(string service, string account, string secret, CancellationToken cancellationToken = default)
		{
			Secrets[$"{service}/{account}"] = secret;
			return Task.CompletedTask;
		}

		public Task<string?> GetAsync(string service, string account, CancellationToken cancellationToken = default) =>
			Task.FromResult(Secrets.GetValueOrDefault($"{service}/{account}"));

		public Task DeleteAsync(string service, string account, CancellationToken cancellationToken = default)
		{
			Secrets.Remove($"{service}/{account}");
			return Task.CompletedTask;
		}
	}

	private sealed class FakeEntra(Func<EntraRefreshState, RefreshedEntraSession>? refresh = null) : IEntraSessionClient
	{
		public int Refreshes { get; private set; }

		public Task<DeviceCodeLoginResult> LoginWithDeviceCodeAsync(string tenantId, string clientId, Action<string> onDeviceCode, CancellationToken cancellationToken) =>
			throw new NotSupportedException();

		public Task<RefreshedEntraSession> RefreshAsync(EntraRefreshState state, CancellationToken cancellationToken)
		{
			Refreshes++;
			return Task.FromResult((refresh ?? throw new SavedLoginException("The refresh token is not valid."))(state));
		}
	}

	private sealed class FixedClock(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;
	}

	private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
	{
		public List<Uri> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add(request.RequestUri!);
			return Task.FromResult(answer(request));
		}
	}

	private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
		new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

	[Test]
	public async Task A_user_without_a_saved_login_file_has_the_local_login_and_no_command_reads_the_credential_store()
	{
		var credentials = new MemoryCredentials();
		var store = new SavedLoginStore(NewFolder(), credentials);

		await Assert.That(await store.ListAsync()).IsEquivalentTo([SavedLoginView.Local]);
		await Assert.That(await store.GetActiveAsync()).IsEqualTo(SavedLoginView.Local);
		await Assert.That(await store.LoadActiveRemoteAsync()).IsNull();
		await Assert.That(credentials.Secrets).IsEmpty();
	}

	[Test]
	public async Task Saving_a_login_keeps_the_token_in_the_credential_store_only_and_makes_the_login_active()
	{
		var folder = NewFolder();
		var credentials = new MemoryCredentials();
		var store = new SavedLoginStore(folder, credentials);
		var refresh = new EntraRefreshState("client", "tenant", "home", "cache-with-refresh-token");

		await store.SaveAsync(Login(refresh: refresh));

		var file = await File.ReadAllTextAsync(Path.Combine(folder.Path, SavedLoginStore.FileName));
		await Assert.That(file).DoesNotContain(Token);
		await Assert.That(file).DoesNotContain("cache-with-refresh-token");
		await Assert.That(credentials.Secrets.Single().Value).Contains(Token);
		var active = await store.GetActiveAsync();
		await Assert.That(active.Name).IsEqualTo("work");
		await Assert.That(active.ServiceUrl).IsEqualTo("https://logbook.example.test");
		await Assert.That(await store.LoadActiveRemoteAsync()).IsEqualTo(Login(refresh: refresh));
	}

	[Test]
	public async Task Saving_the_name_local_is_refused()
	{
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());

		var exception = await Assert.That(async () => await store.SaveAsync(Login("local"))).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).IsEqualTo("Saved-login name \"local\" is reserved.");
	}

	[Test]
	public async Task A_login_that_is_saved_again_keeps_its_place_and_the_next_login_wraps_through_the_order()
	{
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());
		await store.SaveAsync(Login("a"));
		await store.SaveAsync(Login("b"));
		await store.SaveAsync(Login("a", expiresAt: "2100-01-01T00:00:00.000Z"));

		await Assert.That((await store.ListAsync()).Select(login => login.Name)).IsEquivalentTo(["local", "a", "b"]);
		await Assert.That((await store.GetActiveAsync()).ExpiresAt).IsEqualTo("2100-01-01T00:00:00.000Z");

		await store.SetActiveAsync("local");
		await Assert.That((await store.GetActiveAsync()).IsLocal).IsTrue();
		await Assert.That(async () => await store.SetActiveAsync("nobody")).Throws<SavedLoginException>();
	}

	[Test]
	public async Task Removing_the_active_login_activates_local_and_deletes_the_secret()
	{
		var credentials = new MemoryCredentials();
		var store = new SavedLoginStore(NewFolder(), credentials);
		await store.SaveAsync(Login("a"));
		await store.SaveAsync(Login("b"));

		await store.RemoveAsync("b");

		await Assert.That((await store.GetActiveAsync()).IsLocal).IsTrue();
		await Assert.That((await store.ListAsync()).Select(login => login.Name)).IsEquivalentTo(["local", "a"]);
		await Assert.That(credentials.Secrets.Count).IsEqualTo(1);
		var local = await Assert.That(async () => await store.RemoveAsync("local")).Throws<SavedLoginException>();
		await Assert.That(local!.Message).IsEqualTo("The local saved login cannot be removed.");
		var missing = await Assert.That(async () => await store.RemoveAsync("b")).Throws<SavedLoginException>();
		await Assert.That(missing!.Message).IsEqualTo("No saved login named \"b\".");
	}

	[Test]
	public async Task An_active_login_without_a_secret_is_an_error_that_names_the_fix_and_no_token()
	{
		var credentials = new MemoryCredentials();
		var store = new SavedLoginStore(NewFolder(), credentials);
		await store.SaveAsync(Login());
		credentials.Secrets.Clear();

		var exception = await Assert.That(async () => await store.LoadActiveRemoteAsync()).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).Contains("agent-logbook auth login --name work --url https://logbook.example.test");
	}

	[Test]
	public async Task A_saved_login_file_that_is_not_valid_is_an_error_and_is_not_replaced()
	{
		var folder = NewFolder();
		folder.EnsureExists();
		var path = Path.Combine(folder.Path, SavedLoginStore.FileName);
		await File.WriteAllTextAsync(path, "{ not json");

		var exception = await Assert.That(async () => await new SavedLoginStore(folder, new MemoryCredentials()).ListAsync()).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).Contains("is not valid");
		await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo("{ not json");
	}

	[Test]
	public async Task A_token_that_is_valid_for_longer_than_the_margin_is_used_as_it_is()
	{
		var entra = new FakeEntra();
		var routing = new SavedLoginRouting(new SavedLoginStore(NewFolder(), new MemoryCredentials()), entra, new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		var login = Login(expiresAt: "2030-01-01T00:06:00.000Z", refresh: new EntraRefreshState("c", "t", "h", "cache"));

		await Assert.That(await SavedLoginRefresh.EnsureFreshAsync(login, routing)).IsEqualTo(login);
		await Assert.That(entra.Refreshes).IsEqualTo(0);
	}

	[Test]
	public async Task A_token_near_its_end_is_renewed_and_saved()
	{
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());
		var entra = new FakeEntra(state => new RefreshedEntraSession("renewed-token", "2030-01-01T01:00:00.000Z", state with { TokenCache = "new-cache" }));
		var routing = new SavedLoginRouting(store, entra, new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		var login = Login(expiresAt: "2030-01-01T00:04:00.000Z", refresh: new EntraRefreshState("c", "t", "h", "cache"));
		await store.SaveAsync(login);

		var fresh = await SavedLoginRefresh.EnsureFreshAsync(login, routing);

		await Assert.That(fresh.AccessToken).IsEqualTo("renewed-token");
		await Assert.That(fresh.EntraRefresh!.TokenCache).IsEqualTo("new-cache");
		await Assert.That(await store.LoadActiveRemoteAsync()).IsEqualTo(fresh);
	}

	[Test]
	public async Task A_renewal_does_not_undo_a_switch_or_bring_back_a_removed_login()
	{
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());
		var entra = new FakeEntra(state => new RefreshedEntraSession("renewed-token", "2030-01-01T01:00:00.000Z", state));
		var routing = new SavedLoginRouting(store, entra, new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		var login = Login(expiresAt: "2030-01-01T00:04:00.000Z", refresh: new EntraRefreshState("c", "t", "h", "cache"));
		await store.SaveAsync(login);
		await store.SetActiveAsync("local");

		await SavedLoginRefresh.EnsureFreshAsync(login, routing);
		await Assert.That((await store.GetActiveAsync()).IsLocal).IsTrue();

		await store.RemoveAsync("work");
		await SavedLoginRefresh.EnsureFreshAsync(login, routing);
		await Assert.That((await store.ListAsync()).Count).IsEqualTo(1);
	}

	[Test]
	public async Task A_token_that_cannot_be_renewed_or_has_ended_without_refresh_state_tells_the_user_to_log_in_again()
	{
		var clock = new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());
		var failing = new SavedLoginRouting(store, new FakeEntra(), clock);
		var withRefresh = Login(expiresAt: "2029-01-01T00:00:00.000Z", refresh: new EntraRefreshState("c", "t", "h", "cache"));
		var without = Login(expiresAt: "2029-01-01T00:00:00.000Z");

		var first = await Assert.That(async () => await SavedLoginRefresh.EnsureFreshAsync(withRefresh, failing)).Throws<SavedLoginException>();
		var second = await Assert.That(async () => await SavedLoginRefresh.EnsureFreshAsync(without, failing)).Throws<SavedLoginException>();

		const string expected = "Saved login \"work\" has expired. Run \"agent-logbook auth login --name work --url https://logbook.example.test\" to refresh it.";
		await Assert.That(first!.Message).IsEqualTo(expected);
		await Assert.That(second!.Message).IsEqualTo(expected);
	}

	[Test]
	public async Task The_router_sends_the_active_remote_login_to_its_service_with_its_token_and_the_override_still_wins()
	{
		var folder = NewFolder();
		var routing = new SavedLoginRouting(new SavedLoginStore(folder, new MemoryCredentials()), new FakeEntra(), new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		await routing.Store.SaveAsync(Login(expiresAt: "2099-01-01T00:00:00.000Z"));

		var route = await BackendRouter.ResolveAsync(_ => null, folder, savedLogins: routing);
		var overridden = await BackendRouter.ResolveAsync(
			name => name == BackendRouter.ApiUrlVariable ? "http://127.0.0.1:6000" : null, folder, savedLogins: routing);

		await Assert.That(route).IsEqualTo(new BackendRoute(new Uri("https://logbook.example.test"), Token, BackendRouteSource.SavedLogin));
		await Assert.That(overridden).IsEqualTo(new BackendRoute(new Uri("http://127.0.0.1:6000"), null, BackendRouteSource.ProcessOverride));
	}

	[Test]
	public async Task The_router_uses_the_local_login_after_the_remote_login_is_removed()
	{
		var folder = NewFolder();
		var routing = new SavedLoginRouting(new SavedLoginStore(folder, new MemoryCredentials()), new FakeEntra());
		await routing.Store.SaveAsync(Login());
		await routing.Store.RemoveAsync("work");

		var exception = await Assert.That(async () => await BackendRouter.ResolveAsync(_ => null, folder, savedLogins: routing)).Throws<LocalApiUnavailableException>();

		await Assert.That(exception!.Message).Contains("No Local API host is running");
	}

	[Test]
	public async Task Discovery_normalizes_the_url_and_reads_the_entra_tenant_and_client()
	{
		var handler = new StubHandler(_ => Json("""{"auth":{"provider":"entra","tenantId":"t-1","clientId":"c-1"},"version":"1"}"""));
		using var client = new HttpClient(handler);

		var found = await ServiceDiscovery.DiscoverAsync(" https://Logbook.example.test/base/?x=1#y ", client);

		await Assert.That(found).IsEqualTo(new DiscoveredServiceAuth("https://logbook.example.test/base", "t-1", "c-1"));
		await Assert.That(handler.Requests.Single().ToString()).IsEqualTo("https://logbook.example.test/base/.well-known/agent-logbook");
	}

	[Test]
	[Arguments("""{"auth":{"provider":"local-no-auth","tenant":"x"}}""", "Unsupported service authentication provider: \"local-no-auth\".")]
	[Arguments("""{"auth":{"provider":"entra","tenantId":"t"}}""", "Service returned malformed agent-logbook auth metadata.")]
	[Arguments("""{"version":"1"}""", "Service returned malformed agent-logbook auth metadata.")]
	[Arguments("not json", "Service returned malformed agent-logbook auth metadata.")]
	public async Task Discovery_refuses_an_answer_that_is_not_entra_metadata(string body, string message)
	{
		using var client = new HttpClient(new StubHandler(_ => Json(body)));

		var exception = await Assert.That(async () => await ServiceDiscovery.DiscoverAsync("https://logbook.example.test", client)).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).IsEqualTo(message);
	}

	[Test]
	[Arguments("ftp://logbook.example.test", "Unsupported service URL protocol: ftp:")]
	[Arguments("https://user:pw@logbook.example.test", "Service URL must not contain embedded credentials.")]
	[Arguments("not a url", "Invalid service URL: not a url")]
	public async Task Discovery_refuses_a_service_url_that_is_not_safe(string url, string message)
	{
		using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("The service must not be called.")));

		var exception = await Assert.That(async () => await ServiceDiscovery.DiscoverAsync(url, client)).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).IsEqualTo(message);
	}

	[Test]
	public async Task Discovery_reports_a_failed_status_with_the_discovery_url()
	{
		using var client = new HttpClient(new StubHandler(_ => Json("{}", HttpStatusCode.NotFound)));

		var exception = await Assert.That(async () => await ServiceDiscovery.DiscoverAsync("https://logbook.example.test", client)).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).IsEqualTo("Service discovery failed with HTTP 404 at https://logbook.example.test/.well-known/agent-logbook.");
	}

	[Test]
	public async Task The_credential_store_writes_reads_and_deletes_through_the_tools_in_the_given_path()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		using var tools = new FakeCredentialTools();
		var store = new OsCredentialStore(name => name == "PATH" ? tools.BinFolder : null);

		await Assert.That(await store.GetAsync("svc", "acct")).IsNull();
		await store.SetAsync("svc", "acct", "{\"a\":\"line one\"}");
		await Assert.That(await store.GetAsync("svc", "acct")).IsEqualTo("{\"a\":\"line one\"}");
		await store.DeleteAsync("svc", "acct");
		await store.DeleteAsync("svc", "acct");
		await Assert.That(await store.GetAsync("svc", "acct")).IsNull();
		await Assert.That(tools.StoredSecrets).IsEmpty();
	}

	[Test]
	public async Task The_credential_store_reports_a_missing_tool_and_never_looks_outside_the_given_path()
	{
		var store = new OsCredentialStore(_ => null);

		var exception = await Assert.That(async () => await store.GetAsync("svc", "acct")).Throws<CredentialToolUnavailableException>();

		await Assert.That(exception!.Message).Contains("native OS credential tool is not available");
	}
}
