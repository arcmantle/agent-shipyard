using System.Runtime.InteropServices;
using AgentLogbook.ProductionApi;

// The production API host. It reads the deployment settings from the environment, refuses to start when one is missing or wrong, and stops
// on SIGTERM or Ctrl+C: it reports not ready, drains the active requests until SHUTDOWN_TIMEOUT_MS, and closes the database connections.
// With --setup-only it runs the database setup of DATABASE_SETUP_CONFIG and ends without a listener.
// Exit codes: 0 normal stop or completed setup, 1 start or setup failure or a drain that missed the deadline, 2 invalid settings.
return await ProductionProgram.RunAsync(args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);

internal static class ProductionProgram
{
	public static async Task<int> RunAsync(string[] args, Func<string, string?> getEnvironmentVariable, TextWriter stdout, TextWriter stderr, ProductionHostDependencies? dependencies = null, CancellationToken stopRequested = default)
	{
		var setupOnly = args.Contains("--setup-only", StringComparer.Ordinal);
		ProductionSettings settings;
		try
		{
			settings = ProductionSettings.Parse(getEnvironmentVariable);
			if (setupOnly && settings.Setup is null)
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

		if (setupOnly)
		{
			try
			{
				await ProductionHost.RunSetupAsync(settings.Setup!, dependencies ?? new ProductionHostDependencies(), shutdown.Token);
			}
			catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
			{
				stderr.WriteLine("Database setup was stopped before it completed.");
				return 1;
			}
			catch (ProductionStartupException exception)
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
