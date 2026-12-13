using AgentLogbook.Cli;

using var shutdown = new CancellationTokenSource();

return await CliApp.RunAsync(args, Console.Out, Console.Error, shutdown.Token);
