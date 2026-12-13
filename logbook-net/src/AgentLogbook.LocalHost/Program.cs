using System.Runtime.InteropServices;
using AgentLogbook.Api;
using AgentLogbook.Cli;
using AgentLogbook.Cli.Host;
using AgentLogbook.Cli.Kanban;
using AgentLogbook.LocalHost;

// The host program of the tool. The native client starts it in the background for `start` and `kanban`, as `dotnet AgentLogbook.LocalHost.dll start --foreground`.
// It is the whole command line with the two server commands switched on: the Local API host (PostgreSQL, ASP.NET) and the Kanban server.
using var shutdown = new CancellationTokenSource();

StartCommand.StartHost = async (getEnvironmentVariable, port, cancellationToken) =>
	await LocalApiHost.StartAsync(CliApp.Version, getEnvironmentVariable, Environment.UserName, port, cancellationToken);
KanbanCommand.StartKanbanServer = async (port, cancellationToken) => await KanbanServer.StartAsync(port, cancellationToken);

// The foreground host ignores SIGHUP, so a closed terminal does not stop it. SIGINT and SIGTERM end the host: the commands handle them themselves.
using var hangup = args is ["start", ..] && args.Contains("--foreground")
	? PosixSignalRegistration.Create(PosixSignal.SIGHUP, context => context.Cancel = true)
	: null;

return await CliApp.RunAsync(args, Console.Out, Console.Error, shutdown.Token);
