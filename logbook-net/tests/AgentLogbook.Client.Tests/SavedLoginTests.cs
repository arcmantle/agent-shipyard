using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Testing;
using TUnit.Assertions.Enums;

namespace AgentLogbook.Client.Tests;

public class SavedLoginTests
{
	private const string Token = "secret-access-token-1";

	private static ShipyardLogbookFolder NewFolder(string? home = null)
	{
		home ??= Directory.CreateTempSubdirectory("saved-logins-").FullName;
		return ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home);
	}

	private static RemoteSavedLogin Login(string name = "work", string expiresAt = "2099-01-01T00:00:00.000Z", OidcRefreshState? refresh = null) =>
		new(name, "https://logbook.example.test", "https://auth.example.test", "user-1", "Ada", Token, expiresAt, refresh);

	private static OidcRefreshState RefreshState(string refreshToken = "refresh-token-1") =>
		new("https://auth.example.test", "cli-client", refreshToken, ["openid", "profile", "email", "offline_access"]);

	internal sealed class MemoryCredentials : ICredentialStore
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

	internal sealed class FakeOidc(Func<OidcRefreshState, RefreshedOidcSession>? refresh = null) : IOidcSessionClient
	{
		public int Refreshes { get; private set; }

		public Task<OidcLoginResult> LoginWithPkceAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken) =>
			throw new NotSupportedException();

		public Task<OidcLoginResult> LoginWithDeviceCodeAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken) =>
			throw new NotSupportedException();

		public Task<RefreshedOidcSession> RefreshAsync(OidcRefreshState state, CancellationToken cancellationToken)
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
		var refresh = RefreshState("secret-refresh-token");

		await store.SaveAsync(Login(refresh: refresh));

		var file = await File.ReadAllTextAsync(Path.Combine(folder.Path, SavedLoginStore.FileName));
		await Assert.That(file).DoesNotContain(Token);
		await Assert.That(file).DoesNotContain("secret-refresh-token");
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

		await Assert.That(exception!.Message).Contains("alog auth login --name work --url https://logbook.example.test");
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
		var oidc = new FakeOidc();
		var routing = new SavedLoginRouting(new SavedLoginStore(NewFolder(), new MemoryCredentials()), oidc, new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		var login = Login(expiresAt: "2030-01-01T00:06:00.000Z", refresh: RefreshState());

		await Assert.That(await SavedLoginRefresh.EnsureFreshAsync(login, routing)).IsEqualTo(login);
		await Assert.That(oidc.Refreshes).IsEqualTo(0);
	}

	[Test]
	public async Task A_token_near_its_end_is_renewed_and_saved()
	{
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());
		var oidc = new FakeOidc(state => new RefreshedOidcSession("renewed-token", "2030-01-01T01:00:00.000Z", state with { RefreshToken = "rotated-refresh" }));
		var routing = new SavedLoginRouting(store, oidc, new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		var login = Login(expiresAt: "2030-01-01T00:04:00.000Z", refresh: RefreshState());
		await store.SaveAsync(login);

		var fresh = await SavedLoginRefresh.EnsureFreshAsync(login, routing);

		await Assert.That(fresh.AccessToken).IsEqualTo("renewed-token");
		await Assert.That(fresh.OidcRefresh!.RefreshToken).IsEqualTo("rotated-refresh");
		await Assert.That(await store.LoadActiveRemoteAsync()).IsEqualTo(fresh);
	}

	[Test]
	public async Task A_renewal_does_not_undo_a_switch_or_bring_back_a_removed_login()
	{
		var store = new SavedLoginStore(NewFolder(), new MemoryCredentials());
		var oidc = new FakeOidc(state => new RefreshedOidcSession("renewed-token", "2030-01-01T01:00:00.000Z", state));
		var routing = new SavedLoginRouting(store, oidc, new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		var login = Login(expiresAt: "2030-01-01T00:04:00.000Z", refresh: RefreshState());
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
		var failing = new SavedLoginRouting(store, new FakeOidc(), clock);
		var withRefresh = Login(expiresAt: "2029-01-01T00:00:00.000Z", refresh: RefreshState());
		var without = Login(expiresAt: "2029-01-01T00:00:00.000Z");

		var first = await Assert.That(async () => await SavedLoginRefresh.EnsureFreshAsync(withRefresh, failing)).Throws<SavedLoginException>();
		var second = await Assert.That(async () => await SavedLoginRefresh.EnsureFreshAsync(without, failing)).Throws<SavedLoginException>();

		const string expected = "Saved login \"work\" has expired. Run \"alog auth login --name work --url https://logbook.example.test\" to refresh it.";
		await Assert.That(first!.Message).IsEqualTo(expected);
		await Assert.That(second!.Message).IsEqualTo(expected);
	}

	[Test]
	public async Task The_router_sends_the_active_remote_login_to_its_service_with_its_token_and_the_override_still_wins()
	{
		var folder = NewFolder();
		var routing = new SavedLoginRouting(new SavedLoginStore(folder, new MemoryCredentials()), new FakeOidc(), new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
		await routing.Store.SaveAsync(Login(expiresAt: "2099-01-01T00:00:00.000Z"));

		var route = await BackendRouter.ResolveAsync(_ => null, folder, savedLogins: routing);
		var overridden = await BackendRouter.ResolveAsync(
			name => name == BackendRouter.ApiUrlVariable ? "http://127.0.0.1:6000" : null, folder, savedLogins: routing);

		await Assert.That(route).IsEqualTo(new BackendRoute(new Uri("https://logbook.example.test"), Token, BackendRouteSource.SavedLogin));
		await Assert.That(overridden).IsEqualTo(new BackendRoute(new Uri("http://127.0.0.1:6000"), null, BackendRouteSource.ProcessOverride));
	}

	[Test]
	public async Task A_remote_login_sends_the_users_Asana_token_to_its_own_service_with_the_methods_that_call_Asana()
	{
		var home = Directory.CreateTempSubdirectory("saved-logins-").FullName;
		var folder = NewFolder(home);
		await new LocalAsanaCredentialProvider(folder, _ => null).SetLocalTokenAsync("pat-of-ada");
		var routing = new SavedLoginRouting(new SavedLoginStore(folder, new MemoryCredentials()), new FakeOidc());
		Func<string, string?> environment = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
		await using var service = await RpcTestServer.StartAsync();
		await using var elsewhere = await RpcTestServer.StartAsync();
		await routing.Store.SaveAsync(Login() with { ServiceUrl = service.Url.OriginalString });

		using var store = await WorkspaceStore.OpenAsync(home, environment, "project", null, routing, CancellationToken.None);
		string[] withToken =
		[
			"linkExternalTracker", "relinkExternalTracker", "pushExternalTrackerProgress", "pushExternalTrackerToBoard",
			"getExternalTrackerCredentialStatus", "listExternalTrackerBoards", "listExternalTrackerSections", "setProjectSettingsAsana",
			// Writes that the host may push to Asana by itself.
			"createEntity", "updateEntityStatus", "archiveEntity",
		];
		foreach (var method in withToken.Append("getEntityDetails").Append("previewExternalTrackerProgress"))
		{
			await store.CallAsync(method);
		}

		service.Answer = _ => (307, new Uri(elsewhere.Url, "/rpc").ToString());
		await Assert.That(async () => await store.CallAsync("createEntity")).Throws<HttpStoreStatusException>();

		var sent = service.Requests.Select(request => request.Headers.GetValueOrDefault(RpcWire.AsanaAccessTokenHeader)).ToList();
		await Assert.That(sent).IsEquivalentTo([.. withToken.Select(_ => "pat-of-ada"), null, null, "pat-of-ada"], CollectionOrdering.Matching);
		// A redirect would take the token to a host that the user did not log in to.
		await Assert.That(elsewhere.Requests).IsEmpty();
	}

	[Test]
	public async Task The_local_login_sends_no_Asana_token()
	{
		var home = Directory.CreateTempSubdirectory("saved-logins-").FullName;
		var folder = NewFolder(home);
		await new LocalAsanaCredentialProvider(folder, _ => null).SetLocalTokenAsync("pat-of-ada");
		await using var host = await RpcTestServer.StartAsync();
		new LocalApiDiscovery(host.Url.GetLeftPart(UriPartial.Authority), host.Url.Port, Environment.ProcessId, "1.0.0", DateTimeOffset.UtcNow)
			.Write(folder);
		Func<string, string?> environment = name => name == ShipyardLogbookFolder.HomeVariable ? home : null;
		var routing = new SavedLoginRouting(new SavedLoginStore(folder, new MemoryCredentials()), new FakeOidc());

		using var store = await WorkspaceStore.OpenAsync(home, environment, "project", null, routing, CancellationToken.None);
		await store.CallAsync("pushExternalTrackerProgress");

		await Assert.That(host.Requests.Single().Headers.ContainsKey(RpcWire.AsanaAccessTokenHeader)).IsFalse();
	}

	[Test]
	public async Task The_router_uses_the_local_login_after_the_remote_login_is_removed()
	{
		var folder = NewFolder();
		var routing = new SavedLoginRouting(new SavedLoginStore(folder, new MemoryCredentials()), new FakeOidc());
		await routing.Store.SaveAsync(Login());
		await routing.Store.RemoveAsync("work");

		var exception = await Assert.That(async () => await BackendRouter.ResolveAsync(_ => null, folder, savedLogins: routing)).Throws<LocalApiUnavailableException>();

		await Assert.That(exception!.Message).Contains("No Local API host is running");
	}

	[Test]
	public async Task Discovery_normalizes_the_url_and_reads_generic_oidc_metadata_with_cliClientId_fallback()
	{
		var handler = new StubHandler(_ => Json("""{"auth":{"provider":"oidc","issuer":"https://auth.example.test/","clientId":"web-client@logbook","cliClientId":"cli-client@logbook","scopes":["openid","profile","email","offline_access"],"audience":"logbook-api"},"version":"1"}"""));
		using var client = new HttpClient(handler);

		var found = await ServiceDiscovery.DiscoverAsync(" https://Logbook.example.test/base/?x=1#y ", client);

		await Assert.That(found).IsEqualTo(new DiscoveredServiceAuth(
			"https://logbook.example.test/base",
			"https://auth.example.test",
			"web-client@logbook",
			["openid", "profile", "email", "offline_access"],
			"cli-client@logbook",
			"logbook-api"));
		await Assert.That(found.EffectiveCliClientId).IsEqualTo("cli-client@logbook");
		await Assert.That(handler.Requests.Single().ToString()).IsEqualTo("https://logbook.example.test/base/.well-known/agent-logbook");

		using var fallbackClient = new HttpClient(new StubHandler(_ => Json("""{"auth":{"provider":"oidc","issuer":"https://auth.example.test","clientId":"shared-client","scopes":["openid","offline_access"]}}""")));
		var fallback = await ServiceDiscovery.DiscoverAsync("https://logbook.example.test", fallbackClient);
		await Assert.That(fallback.EffectiveCliClientId).IsEqualTo("shared-client");
		await Assert.That(fallback.CliClientId).IsNull();
	}

	[Test]
	[Arguments("""{"auth":{"provider":"local-no-auth","tenant":"x"}}""", "Unsupported service authentication provider: \"local-no-auth\".")]
	[Arguments("""{"auth":{"provider":"entra","tenantId":"t","clientId":"c"}}""", "Unsupported service authentication provider: \"entra\".")]
	[Arguments("""{"auth":{"provider":"oidc","issuer":"https://auth.example.test","clientId":"c"}}""", "Service returned malformed alog auth metadata.")]
	[Arguments("""{"auth":{"provider":"oidc","issuer":"http://insecure.example.test","clientId":"c","scopes":["openid"]}}""", "Service returned malformed alog auth metadata.")]
	[Arguments("""{"auth":{"provider":"oidc","issuer":"https://auth.example.test","clientId":"c","scopes":[]}}""", "Service returned malformed alog auth metadata.")]
	[Arguments("""{"version":"1"}""", "Service returned malformed alog auth metadata.")]
	[Arguments("not json", "Service returned malformed alog auth metadata.")]
	public async Task Discovery_refuses_an_answer_that_is_not_valid_oidc_metadata(string body, string message)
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

	private static Func<string, string?> ToolFolder(string folder) => name => name == OsCredentialStore.ToolFolderVariable ? folder : null;

	[Test]
	public async Task The_credential_store_writes_reads_and_deletes_through_the_tools_in_the_tool_folder()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		using var tools = new FakeCredentialTools();
		var store = new OsCredentialStore(ToolFolder(tools.BinFolder));

		await Assert.That(await store.GetAsync("svc", "acct")).IsNull();
		await store.SetAsync("svc", "acct", "{\"a\":\"line one\"}");
		await Assert.That(await store.GetAsync("svc", "acct")).IsEqualTo("{\"a\":\"line one\"}");
		await store.DeleteAsync("svc", "acct");
		await store.DeleteAsync("svc", "acct");
		await Assert.That(await store.GetAsync("svc", "acct")).IsNull();
		await Assert.That(tools.StoredSecrets).IsEmpty();
	}

	[Test]
	public async Task The_credential_store_reports_a_missing_tool_and_never_looks_in_PATH()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		using var tools = new FakeCredentialTools();
		using var emptyFolder = new FakeToolFolder();
		// The fake tools are in PATH here, but the store must not use PATH.
		var store = new OsCredentialStore(name => name == OsCredentialStore.ToolFolderVariable ? emptyFolder.Path : name == "PATH" ? tools.BinFolder : null);

		var exception = await Assert.That(async () => await store.GetAsync("svc", "acct")).Throws<CredentialToolUnavailableException>();

		await Assert.That(exception!.Message).Contains("native OS credential tool is not available");
		await Assert.That(tools.StoredSecrets).IsEmpty();
	}

	[Test]
	public async Task MacOs_hex_decoding_restores_multiline_secrets_and_leaves_plain_hex_untouched()
	{
		const string MultilineJson = "{\n  \"accessToken\": \"tok\"\n}";
		var hex = Convert.ToHexStringLower(System.Text.Encoding.UTF8.GetBytes(MultilineJson));

		await Assert.That(OsCredentialStore.DecodeMacOsSecret(hex)).IsEqualTo(MultilineJson);
		await Assert.That(OsCredentialStore.DecodeMacOsSecret("7b2261227d")).IsEqualTo("7b2261227d");
		await Assert.That(OsCredentialStore.DecodeMacOsSecret("{\"a\":1}")).IsEqualTo("{\"a\":1}");
	}

	[Test]
	public async Task The_Linux_credential_branch_stores_reads_and_clears_through_secret_tool()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		using var tools = new FakeCredentialTools();
		var store = new OsCredentialStore(ToolFolder(tools.BinFolder), OsCredentialStore.OsPlatform.Linux);
		await store.SetAsync("svc", "acct", "top-secret-value");

		await Assert.That(await store.GetAsync("svc", "acct")).IsEqualTo("top-secret-value");
		await Assert.That(tools.StoredSecrets).IsEquivalentTo(["top-secret-value"]);
		await Assert.That(await store.GetAsync("svc", "other")).IsNull();
		await store.DeleteAsync("svc", "acct");
		await store.DeleteAsync("svc", "acct");
		await Assert.That(await store.GetAsync("svc", "acct")).IsNull();
	}

	[Test]
	public async Task The_Linux_credential_branch_gives_the_secret_on_standard_input_and_not_in_the_arguments()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		using var folder = new FakeToolFolder();
		folder.Write("secret-tool", $"#!/bin/sh\nprintf '%s\\n' \"$*\" >> \"{folder.Path}/calls.log\"\ncat > \"{folder.Path}/stdin.txt\"\n");
		var store = new OsCredentialStore(ToolFolder(folder.Path), OsCredentialStore.OsPlatform.Linux);

		await store.SetAsync("svc", "acct", "top-secret-value");

		await Assert.That(folder.Read("calls.log")).IsEqualTo("store --label svc (acct) service svc account acct\n");
		await Assert.That(folder.Read("stdin.txt")).IsEqualTo("top-secret-value");
	}

	[Test]
	public async Task The_Linux_credential_branch_reports_a_failed_store()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			return;
		}

		using var folder = new FakeToolFolder();
		folder.Write("secret-tool", "#!/bin/sh\ncat > /dev/null\necho denied >&2\nexit 7\n");
		var store = new OsCredentialStore(ToolFolder(folder.Path), OsCredentialStore.OsPlatform.Linux);

		var exception = await Assert.That(async () => await store.SetAsync("svc", "acct", "x")).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).IsEqualTo("Failed to store credential \"svc\"/\"acct\": denied");
	}

	[Test]
	public async Task The_Windows_credential_branch_splits_a_large_secret_and_cleans_up_extra_parts()
	{
		var api = new FakeWindowsCredentialApi();
		var store = new OsCredentialStore(_ => null, OsCredentialStore.OsPlatform.Windows, api);
		var secret = string.Concat(Enumerable.Range(0, 5000).Select(index => (char)('a' + (index % 26)))) + "åø \U0001F600";

		await store.SetAsync("svc", "acct", secret);

		await Assert.That(await store.GetAsync("svc", "acct")).IsEqualTo(secret);
		await Assert.That(api.Entries.Count).IsEqualTo(6);
		await Assert.That(Encoding.Unicode.GetString(api.Entries["svc:acct"])).StartsWith("6|");
		await Assert.That(api.Entries.ContainsKey("part5:svc:acct")).IsTrue();

		await store.SetAsync("svc", "acct", "short");

		await Assert.That(await store.GetAsync("svc", "acct")).IsEqualTo("short");
		await Assert.That(api.Entries.Keys).IsEquivalentTo(["svc:acct"]);
		await store.DeleteAsync("svc", "acct");
		await store.DeleteAsync("svc", "acct");
		await Assert.That(await store.GetAsync("svc", "acct")).IsNull();
		await Assert.That(api.Entries).IsEmpty();
	}

	[Test]
	public async Task The_Windows_credential_branch_keeps_a_login_named_like_a_part_apart()
	{
		var api = new FakeWindowsCredentialApi();
		var store = new OsCredentialStore(_ => null, OsCredentialStore.OsPlatform.Windows, api);
		var big = new string('x', 2500);
		await store.SetAsync("svc", "login:x", big);
		await store.SetAsync("svc", "login:x#1", "other");

		await Assert.That(await store.GetAsync("svc", "login:x")).IsEqualTo(big);
		await store.DeleteAsync("svc", "login:x#1");
		await Assert.That(await store.GetAsync("svc", "login:x")).IsEqualTo(big);
	}

	[Test]
	public async Task The_Windows_credential_branch_reports_a_missing_part()
	{
		var api = new FakeWindowsCredentialApi();
		var store = new OsCredentialStore(_ => null, OsCredentialStore.OsPlatform.Windows, api);
		await store.SetAsync("svc", "acct", new string('x', 2500));
		api.Entries.Remove("part2:svc:acct");

		var exception = await Assert.That(async () => await store.GetAsync("svc", "acct")).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).Contains("part 2 of 3 is missing");
	}

	[Test]
	public async Task The_Windows_credential_branch_reports_a_stored_value_without_a_part_header()
	{
		var api = new FakeWindowsCredentialApi();
		api.Entries["svc:acct"] = Encoding.Unicode.GetBytes("raw-value-without-header");
		var store = new OsCredentialStore(_ => null, OsCredentialStore.OsPlatform.Windows, api);

		var exception = await Assert.That(async () => await store.GetAsync("svc", "acct")).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).Contains("the stored value has no part header");
	}

	[Test]
	public async Task The_Windows_credential_branch_reports_win32_failures()
	{
		var api = new FakeWindowsCredentialApi { FailureCode = 5 };
		var store = new OsCredentialStore(_ => null, OsCredentialStore.OsPlatform.Windows, api);

		var setError = await Assert.That(async () => await store.SetAsync("svc", "acct", "secret")).Throws<SavedLoginException>();
		var getError = await Assert.That(async () => await store.GetAsync("svc", "acct")).Throws<SavedLoginException>();
		var deleteError = await Assert.That(async () => await store.DeleteAsync("svc", "acct")).Throws<SavedLoginException>();

		await Assert.That(setError!.Message).StartsWith("Failed to store credential \"svc\"/\"acct\": ");
		await Assert.That(getError!.Message).StartsWith("Failed to read credential \"svc\"/\"acct\": ");
		await Assert.That(deleteError!.Message).StartsWith("Failed to delete credential \"svc\"/\"acct\": ");
	}

	[Test]
	public async Task Splitting_a_secret_never_cuts_a_surrogate_pair()
	{
		var secret = new string('a', OsCredentialStore.WindowsChunkLength - 1) + "\U0001F600tail";

		var parts = OsCredentialStore.SplitSecret(secret);

		await Assert.That(string.Concat(parts)).IsEqualTo(secret);
		await Assert.That(parts.All(part => part.Length <= OsCredentialStore.WindowsChunkLength && !char.IsHighSurrogate(part[^1]))).IsTrue();
	}

	[Test]
	public async Task Two_stores_change_the_saved_logins_at_the_same_time_without_losing_a_change()
	{
		var folder = NewFolder();
		var credentials = new MemoryCredentials();
		var tasks = Enumerable.Range(0, 12).Select(index => Task.Run(() =>
			new SavedLoginStore(folder, credentials).SaveAsync(Login($"login-{index}")))).ToArray();

		await Task.WhenAll(tasks);

		var names = (await new SavedLoginStore(folder, credentials).ListAsync()).Select(login => login.Name).Where(name => name != "local").Order().ToArray();
		await Assert.That(names).IsEquivalentTo(Enumerable.Range(0, 12).Select(index => $"login-{index}").Order().ToArray());
	}

	[Test]
	public async Task A_change_waits_while_another_process_holds_the_lock_of_the_saved_logins()
	{
		var folder = NewFolder();
		folder.EnsureExists();
		var store = new SavedLoginStore(folder, new MemoryCredentials());
		var held = new FileStream(Path.Combine(folder.Path, SavedLoginStore.LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

		var save = store.SaveAsync(Login());
		await Task.Delay(300);
		await Assert.That(save.IsCompleted).IsFalse();
		await held.DisposeAsync();
		await save.WaitAsync(TimeSpan.FromSeconds(10));

		await Assert.That((await store.GetActiveAsync()).Name).IsEqualTo("work");
	}

	[Test]
	[Arguments("http://logbook.example.test", "Service URL must use https unless the host is a loopback address (localhost, 127.0.0.1 or ::1).")]
	[Arguments("http://evil.localhost:8080", "Service URL must use https unless the host is a loopback address (localhost, 127.0.0.1 or ::1).")]
	[Arguments("http://10.0.0.5:8080", "Service URL must use https unless the host is a loopback address (localhost, 127.0.0.1 or ::1).")]
	public async Task Discovery_refuses_http_for_a_host_that_is_not_loopback(string url, string message)
	{
		using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("The service must not be called.")));

		var exception = await Assert.That(async () => await ServiceDiscovery.DiscoverAsync(url, client)).Throws<SavedLoginException>();

		await Assert.That(exception!.Message).IsEqualTo(message);
	}

	[Test]
	[Arguments("http://localhost:5000/", "http://localhost:5000")]
	[Arguments("http://127.0.0.1:6000", "http://127.0.0.1:6000")]
	[Arguments("http://[::1]:6000/", "http://[::1]:6000")]
	[Arguments("https://logbook.example.test/", "https://logbook.example.test")]
	public async Task Discovery_accepts_http_only_for_a_loopback_host(string url, string expected)
	{
		await Assert.That(ServiceDiscovery.Normalize(url)).IsEqualTo(expected);
	}

	private static string MakeUnsignedJwt(string payloadJson)
	{
		static string B64Url(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		return $"{B64Url("""{"alg":"RS256","typ":"JWT"}""")}.{B64Url(payloadJson)}.sig";
	}

	private static Dictionary<string, string> ParseForm(string body) =>
		body.Split('&', StringSplitOptions.RemoveEmptyEntries)
			.Select(part => part.Split('=', 2))
			.ToDictionary(
				pair => Uri.UnescapeDataString(pair[0].Replace('+', ' ')),
				pair => pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty,
				StringComparer.Ordinal);

	[Test]
	public async Task Oidc_pkce_loopback_completes_sign_in_verifies_pkce_challenge_and_returns_refresh_state()
	{
		var idToken = MakeUnsignedJwt("""{"sub":"sub-42","name":"Ada Lovelace"}""");
		var accessToken = MakeUnsignedJwt("""{"sub":"sub-42"}""");
		Dictionary<string, string>? tokenForm = null;
		using var oidcHttp = new HttpClient(new StubHandler(request =>
		{
			if (request.RequestUri!.AbsoluteUri == "https://auth.example.test/.well-known/openid-configuration")
			{
				return Json("""{"authorization_endpoint":"https://auth.example.test/oauth/authorize","token_endpoint":"https://auth.example.test/oauth/token"}""");
			}

			if (request.RequestUri.AbsoluteUri == "https://auth.example.test/oauth/token")
			{
				tokenForm = ParseForm(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
				return Json($$"""{"access_token":"{{accessToken}}","id_token":"{{idToken}}","refresh_token":"rt-pkce-1","expires_in":3600}""");
			}

			throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
		}));

		string? capturedAuthUrl = null;
		using var callbackClient = new HttpClient();
		var clock = new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
		var client = new OidcSessionClient(
			oidcHttp,
			openBrowser: url =>
			{
				capturedAuthUrl = url;
				var query = ParseForm(new Uri(url).Query.TrimStart('?'));
				var callback = $"{query["redirect_uri"]}?code=auth-code-123&state={Uri.EscapeDataString(query["state"])}";
				_ = Task.Run(() => callbackClient.GetAsync(callback));
			},
			clock: clock);

		var service = new DiscoveredServiceAuth(
			"https://logbook.example.test",
			"https://auth.example.test",
			"web-client",
			["openid", "profile", "email", "offline_access"],
			CliClientId: "cli-client");
		var prompts = new List<string>();

		var result = await client.LoginWithPkceAsync(service, prompts.Add, CancellationToken.None);

		await Assert.That(capturedAuthUrl).IsNotNull();
		var authQuery = ParseForm(new Uri(capturedAuthUrl!).Query.TrimStart('?'));
		await Assert.That(authQuery["client_id"]).IsEqualTo("cli-client");
		await Assert.That(authQuery["redirect_uri"]).StartsWith("http://127.0.0.1:");
		await Assert.That(authQuery["redirect_uri"]).EndsWith("/callback");
		await Assert.That(authQuery["code_challenge_method"]).IsEqualTo("S256");
		await Assert.That(tokenForm).IsNotNull();
		await Assert.That(tokenForm!["grant_type"]).IsEqualTo("authorization_code");
		await Assert.That(tokenForm["code"]).IsEqualTo("auth-code-123");
		await Assert.That(tokenForm["client_id"]).IsEqualTo("cli-client");
		var expectedChallenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(tokenForm["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		await Assert.That(authQuery["code_challenge"]).IsEqualTo(expectedChallenge);
		await Assert.That(result.UserId).IsEqualTo("sub-42");
		await Assert.That(result.DisplayName).IsEqualTo("Ada Lovelace");
		await Assert.That(result.TenantId).IsEqualTo("https://auth.example.test");
		await Assert.That(result.AccessToken).IsEqualTo(accessToken);
		await Assert.That(result.ExpiresAt).IsEqualTo("2030-01-01T01:00:00.000Z");
		await Assert.That(result.OidcRefresh).IsEqualTo(new OidcRefreshState("https://auth.example.test", "cli-client", "rt-pkce-1", ["openid", "profile", "email", "offline_access"]));
		await Assert.That(prompts.Single()).Contains("https://auth.example.test/oauth/authorize");
	}

	[Test]
	public async Task Oidc_device_code_polls_until_complete_and_reports_a_clear_error_when_unsupported()
	{
		var idToken = MakeUnsignedJwt("""{"oid":"oid-7","tid":"entra-tenant","name":"Grace Hopper"}""");
		var pollCount = 0;
		using var supportedHttp = new HttpClient(new StubHandler(request =>
		{
			if (request.RequestUri!.AbsoluteUri == "https://auth.example.test/.well-known/openid-configuration")
			{
				return Json("""{"authorization_endpoint":"https://auth.example.test/authorize","token_endpoint":"https://auth.example.test/token","device_authorization_endpoint":"https://auth.example.test/device"}""");
			}

			if (request.RequestUri.AbsoluteUri == "https://auth.example.test/device")
			{
				return Json("""{"device_code":"dev-1","user_code":"WXYZ-1234","verification_uri":"https://auth.example.test/verify","expires_in":300,"interval":1}""");
			}

			if (request.RequestUri.AbsoluteUri == "https://auth.example.test/token")
			{
				pollCount++;
				return pollCount == 1
					? Json("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest)
					: Json($$"""{"access_token":"dc-access","id_token":"{{idToken}}","refresh_token":"dc-refresh","expires_in":1800}""");
			}

			throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
		}));

		var clock = new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
		var client = new OidcSessionClient(supportedHttp, delay: (_, _) => Task.CompletedTask, clock: clock);
		var service = new DiscoveredServiceAuth("https://logbook.example.test", "https://auth.example.test", "shared-client", ["openid", "offline_access"]);
		var prompts = new List<string>();

		var result = await client.LoginWithDeviceCodeAsync(service, prompts.Add, CancellationToken.None);

		await Assert.That(pollCount).IsEqualTo(2);
		await Assert.That(prompts.Single()).Contains("WXYZ-1234");
		await Assert.That(result.UserId).IsEqualTo("oid-7");
		await Assert.That(result.TenantId).IsEqualTo("entra-tenant");
		await Assert.That(result.DisplayName).IsEqualTo("Grace Hopper");
		await Assert.That(result.OidcRefresh).IsEqualTo(new OidcRefreshState("https://auth.example.test", "shared-client", "dc-refresh", ["openid", "offline_access"]));

		using var unsupportedHttp = new HttpClient(new StubHandler(_ =>
			Json("""{"authorization_endpoint":"https://auth.example.test/authorize","token_endpoint":"https://auth.example.test/token"}""")));
		var unsupportedClient = new OidcSessionClient(unsupportedHttp, clock: clock);

		var exception = await Assert.That(async () => await unsupportedClient.LoginWithDeviceCodeAsync(service, _ => { }, CancellationToken.None))
			.Throws<SavedLoginException>();
		await Assert.That(exception!.Message).Contains("device_authorization_endpoint");
	}

	[Test]
	public async Task Oidc_refresh_uses_standard_refresh_token_grant_and_rotates_refresh_token()
	{
		Dictionary<string, string>? refreshForm = null;
		using var http = new HttpClient(new StubHandler(request =>
		{
			if (request.RequestUri!.AbsoluteUri == "https://auth.example.test/.well-known/openid-configuration")
			{
				return Json("""{"authorization_endpoint":"https://auth.example.test/authorize","token_endpoint":"https://auth.example.test/token"}""");
			}

			if (request.RequestUri.AbsoluteUri == "https://auth.example.test/token")
			{
				refreshForm = ParseForm(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
				return Json("""{"access_token":"fresh-access-token","refresh_token":"rotated-refresh-token","expires_in":7200}""");
			}

			throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
		}));

		var clock = new FixedClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
		var client = new OidcSessionClient(http, clock: clock);
		var state = new OidcRefreshState("https://auth.example.test", "cli-client", "old-refresh-token", ["openid", "offline_access"]);

		var refreshed = await client.RefreshAsync(state, CancellationToken.None);

		await Assert.That(refreshForm).IsNotNull();
		await Assert.That(refreshForm!["grant_type"]).IsEqualTo("refresh_token");
		await Assert.That(refreshForm["client_id"]).IsEqualTo("cli-client");
		await Assert.That(refreshForm["refresh_token"]).IsEqualTo("old-refresh-token");
		await Assert.That(refreshForm["scope"]).IsEqualTo("openid offline_access");
		await Assert.That(refreshed.AccessToken).IsEqualTo("fresh-access-token");
		await Assert.That(refreshed.ExpiresAt).IsEqualTo("2030-01-01T02:00:00.000Z");
		await Assert.That(refreshed.OidcRefresh.RefreshToken).IsEqualTo("rotated-refresh-token");
	}

	/// <summary>A folder with fake tool programs and the files that they write.</summary>
	private sealed class FakeToolFolder : IDisposable
	{
		public FakeToolFolder() => Path = Directory.CreateTempSubdirectory("fake-tools-").FullName;

		public string Path { get; }

		public void Write(string name, string script)
		{
			if (OperatingSystem.IsWindows())
			{
				throw new PlatformNotSupportedException("The fake tools need a Unix shell.");
			}

			var file = System.IO.Path.Combine(Path, name);
			File.WriteAllText(file, script);
			File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		public string Read(string name) => File.ReadAllText(System.IO.Path.Combine(Path, name));

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}

	/// <summary>An in-memory stand-in for <c>advapi32.dll</c> that enforces the 2560-byte credential blob limit.</summary>
	private sealed class FakeWindowsCredentialApi : IWindowsCredentialApi
	{
		private const int MaxBlobBytes = 2560;

		public Dictionary<string, byte[]> Entries { get; } = [];

		public int? FailureCode { get; set; }

		public void Write(string target, byte[] blob)
		{
			if (FailureCode is { } code)
			{
				throw new Win32Exception(code);
			}

			if (blob.Length > MaxBlobBytes)
			{
				throw new Win32Exception(87);
			}

			Entries[target] = [.. blob];
		}

		public byte[]? Read(string target)
		{
			if (FailureCode is { } code)
			{
				throw new Win32Exception(code);
			}

			return Entries.TryGetValue(target, out var blob) ? [.. blob] : null;
		}

		public bool Delete(string target)
		{
			if (FailureCode is { } code)
			{
				throw new Win32Exception(code);
			}

			return Entries.Remove(target);
		}
	}
}
