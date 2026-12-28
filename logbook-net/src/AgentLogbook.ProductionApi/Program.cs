using System.Runtime.InteropServices;
using AgentLogbook.Api.Setup;
using AgentLogbook.ProductionApi;
using AgentLogbook.ProductionApi.Tenants;

// The production API host. It reads the deployment settings from the environment, refuses to start when one is missing or wrong, and stops
// on SIGTERM or Ctrl+C: it reports not ready, drains the active requests until SHUTDOWN_TIMEOUT_MS, and closes the database connections.
// With --setup-only it runs the database setup of DATABASE_SETUP_CONFIG and ends without a listener. With a "tenant" command it runs that
// operator command with the identities of DATABASE_SETUP_CONFIG and ends without a listener.
// Exit codes: 0 normal stop, completed setup or command, 1 start, setup or command failure or a drain that missed the deadline, 2 invalid
// settings or arguments, or a purge without its confirmation.
return await ProductionProgram.RunAsync(args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);

internal static class ProductionProgram
{
	public static async Task<int> RunAsync(string[] args, Func<string, string?> getEnvironmentVariable, TextWriter stdout, TextWriter stderr, ProductionHostDependencies? dependencies = null, CancellationToken stopRequested = default)
	{
		var setupOnly = args.Contains("--setup-only", StringComparer.Ordinal);
		TenantCommand? command = null;
		if (args is [TenantCommand.Verb, ..])
		{
			command = TenantCommand.Parse(args);
			if (command is null)
			{
				stderr.WriteLine(TenantCommand.Usage);
				return 2;
			}
		}

		ProductionSettings settings;
		try
		{
			settings = ProductionSettings.Parse(getEnvironmentVariable);
			if ((setupOnly || command is not null) && settings.Setup is null)
			{
				throw new ProductionSettingsException(ProductionSettings.SetupVariable);
			}
		}
		catch (ProductionSettingsException exception)
		{
			stderr.WriteLine(exception.Message);
			return 2;
		}

		using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stopRequested);
		using var cancelKey = Cancel(shutdown);
		using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
		{
			context.Cancel = true;
			ThreadPool.QueueUserWorkItem(_ => shutdown.Cancel());
		});

		if (command is not null)
		{
			try
			{
				return await TenantCommandRunner.RunAsync(command, settings.Setup!, dependencies ?? new ProductionHostDependencies(), stdout, stderr, shutdown.Token);
			}
			catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
			{
				stderr.WriteLine("The tenant command was stopped before it completed.");
				return 1;
			}
		}

		if (setupOnly)
		{
			try
			{
				var failed = await DatabaseSetup.RunAsync(settings.Setup!, (dependencies ?? new ProductionHostDependencies()).ToSetupOptions(), shutdown.Token);
				if (failed is not null)
				{
					stderr.WriteLine(failed);
					return 1;
				}
			}
			catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
			{
				stderr.WriteLine("Database setup was stopped before it completed.");
				return 1;
			}
			catch (Exception exception) when (exception is DatabaseSetupException or ProductionStartupException)
			{
				stderr.WriteLine(exception.Message);
				return 1;
			}

			stdout.WriteLine("Database setup completed.");
			return 0;
		}

		ProductionHost host;
		try
		{
			host = await ProductionHost.StartAsync(settings, dependencies ?? new ProductionHostDependencies(), shutdown.Token);
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
			return 0;
		}
		catch (ProductionStartupException exception)
		{
			stderr.WriteLine(exception.Message);
			return 1;
		}

		await using (host)
		{
			if (host.SetupWarning is { } warning)
			{
				stderr.WriteLine(warning);
			}

			stdout.WriteLine($"Production API host listening on {host.Url}.");
			try
			{
				await Task.Delay(Timeout.Infinite, shutdown.Token);
			}
			catch (OperationCanceledException)
			{
				// A termination signal is the normal end of this host.
			}

			if (await host.StopAsync())
			{
				return 0;
			}

			stderr.WriteLine("The API did not drain before SHUTDOWN_TIMEOUT_MS.");
			return 1;
		}
	}

	private static Unsubscribe Cancel(CancellationTokenSource shutdown)
	{
		ConsoleCancelEventHandler handler = (_, args) =>
		{
			args.Cancel = true;
			shutdown.Cancel();
		};
		Console.CancelKeyPress += handler;
		return new Unsubscribe(() => Console.CancelKeyPress -= handler);
	}

	private sealed class Unsubscribe(Action action) : IDisposable
	{
		public void Dispose() => action();
	}
}
