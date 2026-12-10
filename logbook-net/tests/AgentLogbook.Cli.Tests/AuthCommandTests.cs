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
/// The auth commands with a fake credential tool and a fake Entra sign-in. A real device-code login needs a person and a real Azure tenant,
/// so the exchange is faked; the saved login store, the discovery request and the output are real. The parity cases cover the local-only paths.
/// </summary>
public class AuthCommandTests
{
	private const string Token = "secret-access-token-2";
	private const string RefreshSecret = "secret-refresh-cache-2";

	private sealed class FakeEntra : IEntraSessionClient
	{
		public (string TenantId, string ClientId)? Asked { get; private set; }

		public Task<DeviceCodeLoginResult> LoginWithDeviceCodeAsync(string tenantId, string clientId, Action<string> onDeviceCode, CancellationToken cancellationToken)
		{
			Asked = (tenantId, clientId);
			onDeviceCode("To sign in, open https://example.test/devicelogin and enter the code ABCD-EFGH.");
			return Task.FromResult(new DeviceCodeLoginResult(
				"tenant-9", "user-9", "Ada", Token, "2099-01-01T00:00:00.000Z", new EntraRefreshState(clientId, tenantId, "home-9", RefreshSecret)));
		}

		public Task<RefreshedEntraSession> RefreshAsync(EntraRefreshState state, CancellationToken cancellationToken) => throw new NotSupportedException();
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

		public Session(FakeEntra entra, Func<HttpRequestMessage, HttpResponseMessage>? discovery = null)
		{
			Catalog = new CommandCatalog(
			[
				new AuthListCommand(),
				new AuthLoginCommand(entra, new HttpClient(new StubHandler(discovery ?? DiscoveryAnswer))),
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

	private static HttpResponseMessage DiscoveryAnswer(HttpRequestMessage request) => new(HttpStatusCode.OK)
	{
		Content = new StringContent("""{"auth":{"provider":"entra","tenantId":"tenant-9","clientId":"client-9"}}""", Encoding.UTF8, "application/json"),
	};

	private static void RequireFakeTools()
	{
		if (!FakeCredentialTools.IsSupported)
		{
			Skip.Test("The fake credential tools need a Unix shell.");
		}
	}

	[Test]
	public async Task Login_discovers_the_service_saves_the_login_and_prints_no_secret()
	{
		RequireFakeTools();
		var entra = new FakeEntra();
		using var session = new Session(entra);

		var (exit, output, error) = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test/", "--json");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(entra.Asked).IsEqualTo(("tenant-9", "client-9"));
		using var json = JsonDocument.Parse(output);
		await Assert.That(json.RootElement.GetProperty("command").GetString()).IsEqualTo("auth-login");
		var login = json.RootElement.GetProperty("login");
		await Assert.That(login.GetProperty("name").GetString()).IsEqualTo("work");
		await Assert.That(login.GetProperty("kind").GetString()).IsEqualTo("remote");
		await Assert.That(login.GetProperty("serviceUrl").GetString()).IsEqualTo("https://logbook.example.test");
		await Assert.That(login.GetProperty("tenantId").GetString()).IsEqualTo("tenant-9");
		await Assert.That(login.GetProperty("displayName").GetString()).IsEqualTo("Ada");
		await Assert.That(output + error + await File.ReadAllTextAsync(session.SavedLoginFile)).DoesNotContain(Token);
		await Assert.That(output + error + await File.ReadAllTextAsync(session.SavedLoginFile)).DoesNotContain(RefreshSecret);
		await Assert.That(error).Contains("ABCD-EFGH");
		await Assert.That(output).DoesNotContain("ABCD-EFGH");
		await Assert.That(session.StoredSecrets.Single()).Contains(Token);
	}

	[Test]
	public async Task Human_login_prints_the_sign_in_text_and_the_identity()
	{
		RequireFakeTools();
		using var session = new Session(new FakeEntra());

		var (exit, output, _) = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test");

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).IsEqualTo(
			"To sign in, open https://example.test/devicelogin and enter the code ABCD-EFGH.\nLogged in as Ada (tenant tenant-9)\nSession expires: 2099-01-01T00:00:00.000Z\n");
	}

	[Test]
	public async Task Status_list_switch_and_logout_follow_the_saved_login_and_never_print_a_secret()
	{
		RequireFakeTools();
		using var session = new Session(new FakeEntra());
		session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		var status = session.Run("auth", "status");
		var list = session.Run("auth", "list");
		var toLocal = session.Run("auth", "switch");
		var afterSwitch = session.Run("auth", "list", "--json");
		var toWork = session.Run("auth", "switch", "work", "--json");
		var logout = session.Run("auth", "logout");
		var afterLogout = session.Run("auth", "list");

		await Assert.That(status.Out).IsEqualTo(
			"Active saved login: work\nDestination: remote\nRemote URL: https://logbook.example.test\nIdentity: Ada (tenant tenant-9)\nSession expires: 2099-01-01T00:00:00.000Z\n");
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
		using var session = new Session(new FakeEntra());
		session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");
		session.Run("auth", "switch", "local");

		session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		await Assert.That(session.Run("auth", "list").Out).IsEqualTo("- local (local)\n* work (remote https://logbook.example.test)\n");
		await Assert.That(session.StoredSecrets.Count).IsEqualTo(1);
	}

	[Test]
	public async Task Login_fails_with_one_line_when_the_service_has_no_entra_discovery_and_saves_nothing()
	{
		RequireFakeTools();
		var entra = new FakeEntra();
		using var session = new Session(entra, _ => new HttpResponseMessage(HttpStatusCode.NotFound));

		var (exit, output, error) = session.Run("auth", "login", "--name", "work", "--url", "https://logbook.example.test", "--json");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).IsEqualTo("{\"error\":\"Service discovery failed with HTTP 404 at https://logbook.example.test/.well-known/agent-logbook.\"}\n");
		await Assert.That(entra.Asked).IsNull();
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
			await Assert.That(stderr.ToString()).IsEqualTo("agent-logbook auth logout: The local saved login cannot be removed.\n");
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
		await Assert.That(stderr.ToString()).IsEqualTo("agent-logbook: auth needs a subcommand. Use agent-logbook help.\n");
	}
}
