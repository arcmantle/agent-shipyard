using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Auth;

internal sealed record AuthLoginOutput(string Command, SavedLoginView Login);

internal sealed record AuthListEntry(SavedLoginView Login, bool Active);

internal sealed record AuthListOutput(string Command, IReadOnlyList<AuthListEntry> Logins);

internal sealed record AuthLogoutOutput(string Command, string Name);

/// <summary>What the five <c>auth</c> commands share: the saved login store of the user and the text of a saved login.</summary>
internal abstract class AuthCommand : EntityCommand
{
	protected static SavedLoginStore OpenStore(CliInvocation invocation)
	{
		var runtime = invocation.Runtime;
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		return new SavedLoginStore(folder, new OsCredentialStore(runtime.GetEnvironmentVariable));
	}

	protected static string DescribeIdentity(SavedLoginView login) => $"{login.DisplayName ?? login.UserId} (tenant {login.TenantId})";
}

internal sealed class AuthListCommand : AuthCommand
{
	public override CommandSpec Spec => AuthSpecs.List;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var store = OpenStore(invocation);
		var logins = await store.ListAsync(cancellationToken);
		var active = await store.GetActiveAsync(cancellationToken);
		var entries = logins.Select(login => new AuthListEntry(login, login.Name == active.Name)).ToList();
		var lines = entries.Select(entry =>
			$"{(entry.Active ? "*" : "-")} {entry.Login.Name} ({(entry.Login.IsLocal ? "local" : $"remote {entry.Login.ServiceUrl}")})");
		Print(invocation, new AuthListOutput("auth-list", entries), string.Join('\n', lines));
		return 0;
	}
}

internal sealed class AuthStatusCommand : AuthCommand
{
	public override CommandSpec Spec => AuthSpecs.Status;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var login = await OpenStore(invocation).GetActiveAsync(cancellationToken);
		var text = login.IsLocal
			? "Active saved login: local\nDestination: local"
			: $"Active saved login: {login.Name}\nDestination: remote\nRemote URL: {login.ServiceUrl}\nIdentity: {DescribeIdentity(login)}\nSession expires: {login.ExpiresAt}";
		Print(invocation, new AuthLoginOutput("auth-status", login), text);
		return 0;
	}
}

internal sealed class AuthSwitchCommand : AuthCommand
{
	public override CommandSpec Spec => AuthSpecs.Switch;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var store = OpenStore(invocation);
		var name = invocation.Positionals.Count > 0 ? invocation.Positionals[0] : null;
		if (string.IsNullOrEmpty(name))
		{
			var logins = await store.ListAsync(cancellationToken);
			var active = await store.GetActiveAsync(cancellationToken);
			var index = logins.ToList().FindIndex(login => login.Name == active.Name);
			name = logins[(index + 1) % logins.Count].Name;
		}

		await store.SetActiveAsync(name, cancellationToken);
		var login = await store.GetActiveAsync(cancellationToken);
		Print(invocation, new AuthLoginOutput("auth-switch", login), $"Switched to saved login {login.Name}.");
		return 0;
	}
}

internal sealed class AuthLogoutCommand : AuthCommand
{
	public override CommandSpec Spec => AuthSpecs.Logout;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var store = OpenStore(invocation);
		var name = invocation.Positionals.Count > 0 ? invocation.Positionals[0] : null;
		if (string.IsNullOrEmpty(name))
		{
			name = (await store.GetActiveAsync(cancellationToken)).Name;
		}

		await store.RemoveAsync(name, cancellationToken);
		Print(invocation, new AuthLogoutOutput("auth-logout", name), $"Removed saved login {name}.");
		return 0;
	}
}

/// <summary>
/// <c>auth login</c>: finds the Entra settings of a remote service, runs the device-code sign-in, and saves the login as the active one.
/// A real sign-in needs a person and a real Azure tenant, so <paramref name="entra"/> and <paramref name="http"/> are the seams of the tests.
/// </summary>
internal sealed class AuthLoginCommand(IEntraSessionClient? entra = null, HttpClient? http = null) : AuthCommand
{
	public override CommandSpec Spec => AuthSpecs.Login;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var (name, serviceUrl) = ResolveInput(invocation);
		if (name == SavedLoginView.LocalName)
		{
			throw new SavedLoginException($"Saved-login name \"{SavedLoginView.LocalName}\" is reserved.");
		}

		var store = OpenStore(invocation);
		using var ownedHttp = http is null ? new HttpClient() : null;
		var discovered = await ServiceDiscovery.DiscoverAsync(serviceUrl, http ?? ownedHttp!, cancellationToken);

		// With --json the sign-in text goes to standard error, so standard output stays one JSON document.
		var prompts = invocation.Json ? invocation.Runtime.Stderr : invocation.Runtime.Stdout;
		var result = await (entra ?? new MsalEntraSessionClient()).LoginWithDeviceCodeAsync(
			discovered.TenantId,
			discovered.ClientId,
			message => HumanConsole.WriteLine(prompts, message),
			cancellationToken);

		var login = new RemoteSavedLogin(
			name, discovered.ServiceUrl, result.TenantId, result.UserId, result.DisplayName, result.AccessToken, result.ExpiresAt, result.EntraRefresh);
		await store.SaveAsync(login, cancellationToken);

		var view = login.ToView();
		Print(invocation, new AuthLoginOutput("auth-login", view), $"Logged in as {view.DisplayName ?? view.UserId} (tenant {view.TenantId})\nSession expires: {view.ExpiresAt}");
		return 0;
	}

	private static (string Name, string ServiceUrl) ResolveInput(CliInvocation invocation)
	{
		var name = Option(invocation, "--name")?.Trim();
		var serviceUrl = Option(invocation, "--url")?.Trim();
		if (invocation.Json)
		{
			return (
				string.IsNullOrEmpty(name) ? throw new CommandInputException("`auth login --json` requires --name <name>.") : name,
				string.IsNullOrEmpty(serviceUrl) ? throw new CommandInputException("`auth login --json` requires --url <url>.") : serviceUrl);
		}

		if ((string.IsNullOrEmpty(name) || string.IsNullOrEmpty(serviceUrl)) && (Console.IsInputRedirected || Console.IsOutputRedirected))
		{
			throw new CommandInputException("`auth login` requires --name <name> and --url <url> outside an interactive terminal.");
		}

		name = string.IsNullOrEmpty(name) ? Prompt(invocation, "Saved login name: ") : name;
		serviceUrl = string.IsNullOrEmpty(serviceUrl) ? Prompt(invocation, "Service URL: ") : serviceUrl;
		return (
			name.Length == 0 ? throw new CommandInputException("Saved-login name cannot be empty.") : name,
			serviceUrl.Length == 0 ? throw new CommandInputException("Service URL cannot be empty.") : serviceUrl);
	}

	private static string Prompt(CliInvocation invocation, string question)
	{
		invocation.Runtime.Stdout.Write(question);
		invocation.Runtime.Stdout.Flush();
		return (Console.In.ReadLine() ?? string.Empty).Trim();
	}
}
