using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Cli.Auth;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests;

/// <summary>
/// The auth commands with a fake credential tool and a fake OIDC sign-in. A real interactive sign-in needs a person and an OIDC broker,
/// so the exchange is faked; the saved login store, the discovery request, access-status check and the output are real.
/// </summary>
public class AuthCommandTests
{
	private const string Token = "secret-access-token-2";
	private const string RefreshSecret = "secret-refresh-token-2";

	private sealed class FakeOidc(Func<DiscoveredServiceAuth, Action<string>, OidcLoginResult>? onDeviceCode = null) : IOidcSessionClient
	{
		public DiscoveredServiceAuth? AskedService { get; private set; }

		public string? UsedFlow { get; private set; }

		public Task<OidcLoginResult> LoginWithPkceAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken)
		{
			AskedService = service;
			UsedFlow = "pkce";
			onPrompt("Opening browser to sign in. If it does not open, visit:\nhttps://auth.example.test/authorize");
			return Task.FromResult(new OidcLoginResult(
				service.Issuer,
				"user-9",
				"Ada",
				Token,
				"2099-01-01T00:00:00.000Z",
				new OidcRefreshState(service.Issuer, service.EffectiveCliClientId, RefreshSecret, service.Scopes)));
		}

		public Task<OidcLoginResult> LoginWithDeviceCodeAsync(DiscoveredServiceAuth service, Action<string> onPrompt, CancellationToken cancellationToken)
		{
			AskedService = service;
			UsedFlow = "device-code";
			if (onDeviceCode is not null)
			{
				return Task.FromResult(onDeviceCode(service, onPrompt));
			}

			onPrompt("To sign in, open https://auth.example.test/device and enter the code ABCD-EFGH.");
			return Task.FromResult(new OidcLoginResult(
				service.Issuer,
				"user-9",
				"Ada",
				Token,
				"2099-01-01T00:00:00.000Z",
				new OidcRefreshState(service.Issuer, service.EffectiveCliClientId, RefreshSecret, service.Scopes)));
		}

		public Task<RefreshedOidcSession> RefreshAsync(OidcRefreshState state, CancellationToken cancellationToken) => throw new NotSupportedException();
	}

	private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(answer(request));
	}

	private sealed class Session : IDisposable
	{
		private readonly FakeCredentialTools tools = new();
		private readonly string home = Directory.CreateTempSubdirectory("auth-cli-").FullName;

		public Session(FakeOidc oidc, Func<HttpRequestMessage, HttpResponseMessage>? httpAnswer = null)
		{
			Catalog = new CommandCatalog(
			[
				new AuthListCommand(),
				new AuthLoginCommand(oidc, new HttpClient(new StubHandler(httpAnswer ?? (request => ServiceAnswer(request, "approved"))))),
				new AuthLogoutCommand(),
				new AuthStatusCommand(),
				new AuthSwitchCommand(),
			]);
		}

		public CommandCatalog Catalog { get; }

		public IReadOnlyList<string> StoredSecrets => tools.StoredSecrets;

		public string SavedLoginFile => Path.Combine(home, ShipyardLogbookFolder.LogbookSubfolderName, SavedLoginStore.FileName);

		public (int Exit, string Out, string Err) Run(params string[] args)
		{
			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var exit = CliApp.Run(Catalog, args, stdout, stderr, home, name => name switch
			{
				ShipyardLogbookFolder.HomeVariable => home,
				OsCredentialStore.ToolFolderVariable => tools.BinFolder,
				_ => null,
			});
			return (exit, stdout.ToString(), stderr.ToString());
		}

		public void Dispose()
		{
			tools.Dispose();
			Directory.Delete(home, recursive: true);
		}
	}

	private static HttpResponseMessage ServiceAnswer(HttpRequestMessage request, string approvalStatus)
	{
		if (request.RequestUri!.AbsolutePath.EndsWith("/.well-known/agent-logbook", StringComparison.Ordinal))
		{
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					"""{"auth":{"provider":"oidc","issuer":"https://auth.example.test","clientId":"web-client","cliClientId":"cli-client","scopes":["openid","profile","email","offline_access"]}}""",
					Encoding.UTF8,
					"application/json"),
			};
		}

		if (request.RequestUri.AbsolutePath.EndsWith("/api/access-request", StringComparison.Ordinal))
		{
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					$$"""{"userId":"u-9","subject":"user-9","displayName":"Ada","approvalStatus":"{{approvalStatus}}","isInstanceAdmin":false}""",
					Encoding.UTF8,
					"application/json"),
			};
		}

		return new HttpResponseMessage(HttpStatusCode.NotFound);
	}

	private static void RequireFakeTools()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			Skip.Test("The fake credential tools need a Unix shell.");
		}
	}

	[Test]
	public async Task Login_discovers_oidc_runs_pkce_by_default_saves_the_login_and_prints_no_secret()
	{
		RequireFakeTools();
		var oidc = new FakeOidc();
		using var session = new Session(oidc);

		var (exit, output, error) = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test/", "--json");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(oidc.UsedFlow).IsEqualTo("pkce");
		await Assert.That(oidc.AskedService!.Issuer).IsEqualTo("https://auth.example.test");
		await Assert.That(oidc.AskedService.EffectiveCliClientId).IsEqualTo("cli-client");
		await Assert.That(oidc.AskedService.Scopes).IsEquivalentTo(["openid", "profile", "email", "offline_access"]);
		using var json = JsonDocument.Parse(output);
		await Assert.That(json.RootElement.GetProperty("command").GetString()).IsEqualTo("auth-login");
		await Assert.That(json.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo("approved");
		var login = json.RootElement.GetProperty("login");
		await Assert.That(login.GetProperty("name").GetString()).IsEqualTo("work");
		await Assert.That(login.GetProperty("kind").GetString()).IsEqualTo("remote");
		await Assert.That(login.GetProperty("serviceUrl").GetString()).IsEqualTo("https://logbook.example.test");
		await Assert.That(login.GetProperty("tenantId").GetString()).IsEqualTo("https://auth.example.test");
		await Assert.That(login.GetProperty("displayName").GetString()).IsEqualTo("Ada");
		await Assert.That(output + error + await File.ReadAllTextAsync(session.SavedLoginFile)).DoesNotContain(Token);
		await Assert.That(output + error + await File.ReadAllTextAsync(session.SavedLoginFile)).DoesNotContain(RefreshSecret);
		await Assert.That(error).Contains("https://auth.example.test/authorize");
		await Assert.That(output).DoesNotContain("https://auth.example.test/authorize");
		await Assert.That(session.StoredSecrets.Single()).Contains(Token);
	}

	[Test]
	public async Task Login_with_device_code_uses_the_device_code_flow_and_prints_no_secret()
	{
		RequireFakeTools();
		var oidc = new FakeOidc();
		using var session = new Session(oidc);

		var (exit, output, _) = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--device-code");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(oidc.UsedFlow).IsEqualTo("device-code");
		await Assert.That(output).IsEqualTo(
			"To sign in, open https://auth.example.test/device and enter the code ABCD-EFGH.\nLogged in as Ada (tenant https://auth.example.test)\nSession expires: 2099-01-01T00:00:00.000Z\n");
		await Assert.That(output).DoesNotContain(Token);
		await Assert.That(output).DoesNotContain(RefreshSecret);
	}

	[Test]
	[Arguments("pending", "Access status: Pending")]
	[Arguments("denied", "Access status: Denied")]
	public async Task Login_reports_pending_and_denied_access_status_clearly_without_printing_any_token(string status, string expectedLine)
	{
		RequireFakeTools();
		var oidc = new FakeOidc();
		using var session = new Session(oidc, request => ServiceAnswer(request, status));

		var human = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test");
		var jsonRun = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Out).Contains(expectedLine);
		await Assert.That(human.Out + human.Err).DoesNotContain(Token);
		await Assert.That(human.Out + human.Err).DoesNotContain(RefreshSecret);

		await Assert.That(jsonRun.Exit).IsEqualTo(0);
		using var json = JsonDocument.Parse(jsonRun.Out);
		await Assert.That(json.RootElement.GetProperty("approvalStatus").GetString()).IsEqualTo(status);
		await Assert.That(jsonRun.Out + jsonRun.Err).DoesNotContain(Token);
		await Assert.That(jsonRun.Out + jsonRun.Err).DoesNotContain(RefreshSecret);
	}

	[Test]
	public async Task Status_list_switch_and_logout_follow_the_saved_login_and_never_print_a_secret()
	{
		RequireFakeTools();
		using var session = new Session(new FakeOidc());
		session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		var status = session.Run("auth", "status");
		var list = session.Run("auth", "list");
		var toLocal = session.Run("auth", "switch");
		var afterSwitch = session.Run("auth", "list", "--json");
		var toWork = session.Run("auth", "switch", "work", "--json");
		var logout = session.Run("auth", "logout");
		var afterLogout = session.Run("auth", "list");

		await Assert.That(status.Out).IsEqualTo(
			"Active saved login: work\nDestination: remote\nRemote URL: https://logbook.example.test\nIdentity: Ada (tenant https://auth.example.test)\nSession expires: 2099-01-01T00:00:00.000Z\n");
		await Assert.That(list.Out).IsEqualTo("- local (local)\n* work (remote https://logbook.example.test)\n");
		await Assert.That(toLocal.Out).IsEqualTo("Switched to saved login local.\n");
		using (var json = JsonDocument.Parse(afterSwitch.Out))
		{
			var logins = json.RootElement.GetProperty("logins").EnumerateArray().ToList();
			await Assert.That(logins.Select(entry => entry.GetProperty("active").GetBoolean())).IsEquivalentTo([true, false]);
		}

		await Assert.That(toWork.Out).Contains("\"command\":\"auth-switch\"");
		await Assert.That(logout.Out).IsEqualTo("Removed saved login work.\n");
		await Assert.That(afterLogout.Out).IsEqualTo("* local (local)\n");
		await Assert.That(session.StoredSecrets).IsEmpty();
		await Assert.That(string.Concat(status.Out, list.Out, toLocal.Out, afterSwitch.Out, toWork.Out, logout.Out)).DoesNotContain(Token);
	}

	[Test]
	public async Task A_login_that_is_signed_in_again_with_the_same_name_replaces_the_login_and_stays_one_entry()
	{
		RequireFakeTools();
		using var session = new Session(new FakeOidc());
		session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");
		session.Run("auth", "switch", "local");

		session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		await Assert.That(session.Run("auth", "list").Out).IsEqualTo("- local (local)\n* work (remote https://logbook.example.test)\n");
		await Assert.That(session.StoredSecrets.Count).IsEqualTo(1);
	}

	[Test]
	public async Task Login_fails_with_one_line_when_the_service_has_no_oidc_discovery_and_saves_nothing()
	{
		RequireFakeTools();
		var oidc = new FakeOidc();
		using var session = new Session(oidc, _ => new HttpResponseMessage(HttpStatusCode.NotFound));

		var (exit, output, error) = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).IsEqualTo("{\"error\":\"Service discovery failed with HTTP 404 at https://logbook.example.test/.well-known/agent-logbook.\"}\n");
		await Assert.That(oidc.AskedService).IsNull();
		await Assert.That(File.Exists(session.SavedLoginFile)).IsFalse();
		await Assert.That(session.StoredSecrets).IsEmpty();
	}

	[Test]
	public async Task A_human_error_names_the_command_and_a_missing_credential_tool_does_not_stop_the_local_login()
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var home = Directory.CreateTempSubdirectory("auth-cli-").FullName;
		try
		{
			var environment = (string name) => name == ShipyardLogbookFolder.HomeVariable ? home : null;

			var list = CliApp.Run(["auth", "list"], stdout, stderr, home, environment);
			var logout = CliApp.Run(["auth", "logout"], stdout, stderr, home, environment);

			await Assert.That(list).IsEqualTo(0);
			await Assert.That(logout).IsEqualTo(1);
			await Assert.That(stdout.ToString()).IsEqualTo("* local (local)\n");
			await Assert.That(stderr.ToString()).IsEqualTo("alog auth logout: The local saved login cannot be removed.\n");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task The_auth_command_without_a_subcommand_says_that_it_needs_one()
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();

		var exit = CliApp.Run(["auth"], stdout, stderr, Directory.GetCurrentDirectory(), _ => null);

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(stderr.ToString()).IsEqualTo("alog: auth needs a subcommand. Use alog help.\n");
	}
}
