using AgentLogbook.Api;
using AgentLogbook.Cli;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Host;
using AgentLogbook.Core.LocalApi;

// The agent-logbook tool for the process tests: every command is the real command, but "start --foreground" starts the Local API host on fixed answers
// (see FixedAnswers) and no database. A command that starts the host in the background finds this program, because it has the tool name.
using var shutdown = new CancellationTokenSource();

StartCommand.StartHost = StartOnPortAsync;

// The foreground host takes over the termination signals itself.
return await CliApp.RunAsync(args, Console.Out, Console.Error, shutdown.Token);

static async Task<IForegroundHost> StartOnPortAsync(Func<string, string?> getEnvironmentVariable, int port, CancellationToken cancellationToken)
{
	// The start failure happens where the real host sets up its schema: after the start lock and the removal of a stale discovery file.
	Task Prepare(CancellationToken token) =>
		Environment.GetEnvironmentVariable(FixedAnswers.StartErrorVariable) is { Length: > 0 } error
			? throw new LocalApiStartupException(error)
			: Task.CompletedTask;

	return await LocalApiHost.StartWithStoresAsync(
		CliApp.Version,
		getEnvironmentVariable,
		Environment.UserName,
		new StoreBackend(FixedAnswers.Create(getEnvironmentVariable), Prepare: Prepare),
		port,
		cancellationToken);
}
