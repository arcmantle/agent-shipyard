using System.Net;
using System.Runtime.InteropServices;
using AgentLogbook.Api;
using AgentLogbook.Api.TestHost;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Storage.Postgres;

// The authenticated test host: the shared API host with a fake token login, so a test can act as several users in tenants of its own.
// It prints "listening on <url> " when it accepts requests and stops on a termination signal.
var url = Environment.GetEnvironmentVariable("AGENT_LOGBOOK_TEST_PG_URL");
if (string.IsNullOrWhiteSpace(url))
{
	Console.Error.WriteLine("AGENT_LOGBOOK_TEST_PG_URL must name the PostgreSQL database of the test host.");
	return 2;
}

var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
	args.Cancel = true;
	shutdown.Cancel();
};
// The stop runs on a pool thread, so the signal handler returns at once and the process ends through the normal path below.
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
	context.Cancel = true;
	ThreadPool.QueueUserWorkItem(_ => shutdown.Cancel());
});

try
{
	await using var dataSource = LocalPostgresDataSource.Create(LocalPostgresConnection.Parse(url));
	await PostgresSchemaInitializer.InitializeAsync(dataSource, cancellationToken: shutdown.Token);
	await using var host = await ApiHost.StartAsync(
		new ApiHostOptions
		{
			AuthProvider = new TestTokenAuthProvider(),
			DataSource = dataSource,
			ToolVersion = "0.0.0-test",
			ListenAddress = IPAddress.Loopback,
		},
		shutdown.Token);
	Console.WriteLine($"Authenticated test host listening on {host.Url} ");

	try
	{
		await Task.Delay(Timeout.Infinite, shutdown.Token);
	}
	catch (OperationCanceledException)
	{
		// A termination signal is the normal end of this host.
	}

	await host.StopAsync(CancellationToken.None);
	return 0;
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
	return 0;
}
catch (Exception exception) when (exception is FormatException or Npgsql.NpgsqlException or UnrecognizedSchemaException)
{
	Console.Error.WriteLine($"The authenticated test host did not start. {exception.Message}");
	return 1;
}
