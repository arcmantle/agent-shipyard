using System.Runtime.InteropServices;
using AgentLogbook.Api;
using AgentLogbook.Cli;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Serve;
using AgentLogbook.Cli.Site;

// The agent-logbook tool for the process tests: every command is the real command, but "serve" starts the Local API host on fixed answers
// (see FixedAnswers) and no database. A command that starts the host in the background finds this program, because it has the tool name.
using var shutdown = new CancellationTokenSource();

// "site --foreground" runs the same host on its port.
SiteCommand.StartHost = StartOnPortAsync;

var registrations = args is ["serve", ..]
	? new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP }
		.Select(signal => PosixSignalRegistration.Create(signal, context =>
		{
			context.Cancel = true;
			shutdown.Cancel();
		}))
		.ToArray()
	: [];

try
{
	if (args is ["serve", .. var serveArguments])
	{
		return await ServeCommand.RunAsync(serveArguments, Console.Out, Console.Error, token => StartOnPortAsync(Environment.GetEnvironmentVariable, 0, token), shutdown.Token);
	}

	return await CliApp.RunAsync(args, Console.Out, Console.Error, shutdown.Token);
}
finally
{
	foreach (var registration in registrations)
	{
		registration.Dispose();
	}
}

static Task<LocalApiHost> StartOnPortAsync(Func<string, string?> getEnvironmentVariable, int port, CancellationToken cancellationToken)
{
	// The start failure happens where the PostgreSQL host sets up its schema: after the start lock and the removal of a stale discovery file.
	Task Prepare(CancellationToken token) =>
		Environment.GetEnvironmentVariable(FixedAnswers.StartErrorVariable) is { Length: > 0 } error
			? throw new LocalApiStartupException(error)
			: Task.CompletedTask;

	return LocalApiHost.StartWithStoresAsync(
		CliApp.Version,
		getEnvironmentVariable,
		Environment.UserName,
		new StoreBackend(FixedAnswers.Create(getEnvironmentVariable), Prepare: Prepare),
		port,
		cancellationToken);
}
