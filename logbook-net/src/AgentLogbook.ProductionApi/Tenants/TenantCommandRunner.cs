using AgentLogbook.Api.Setup;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;

namespace AgentLogbook.ProductionApi.Tenants;

/// <summary>
/// Runs a tenant command with the setup and migration identities of <c>DATABASE_SETUP_CONFIG</c>, under the same lock as the setup. The
/// running API has no path to these operations. Exit codes: 0 done, 1 refused or failed, 2 a purge that still needs its confirmation.
/// </summary>
internal static class TenantCommandRunner
{
	public static async Task<int> RunAsync(
		TenantCommand command,
		DatabaseSetupConfiguration setup,
		ProductionHostDependencies dependencies,
		TextWriter stdout,
		TextWriter stderr,
		CancellationToken cancellationToken)
	{
		try
		{
			var setupOptions = dependencies.ToSetupOptions();
			await using var control = HostedDatabase.Create(setup.ControlTarget, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode);
			await using var setupLock = await DatabaseSetup.LockAsync(control, cancellationToken);
			await using var owner = DatabaseSetup.CreateOwnerSource(setup, setup.ControlTarget, setupOptions);
			var store = new PostgresControlStore(owner, setup.Target.Database);

			switch (command)
			{
				case CreateDedicatedTenantCommand create:
					var tenant = await DedicatedTenantProvisioning.RunAsync(create, store, setup, setupOptions, cancellationToken);
					stdout.WriteLine($"Created the dedicated tenant '{tenant.Slug}' ({tenant.DataTenantId}) with the database '{tenant.DedicatedDatabase}'.");
					return 0;
				case PurgeTenantCommand purge:
					return await ArchivedTenantPurge.RunAsync(purge, store, setup, setupOptions, stdout, cancellationToken);
				default:
					throw new InvalidOperationException($"Unknown tenant command: {command.GetType().Name}.");
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			var message = DatabaseSetup.Describe(exception);
			// A refusal of the control store is complete text already.
			stderr.WriteLine(exception is ControlStoreException ? message : $"The tenant command failed: {message}");
			return 1;
		}
	}
}
