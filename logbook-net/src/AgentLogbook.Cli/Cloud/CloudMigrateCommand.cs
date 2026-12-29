using AgentLogbook.Core.Json;
using System.Globalization;
using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Client;
using AgentLogbook.Client.SavedLogins;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Cloud;

internal sealed record CloudMigrateOutput(
	string Command,
	bool DryRun,
	string CloudApiUrl,
	string TenantId,
	string Tenant,
	long Bytes,
	MigrationRecordCounts Local,
	MigrationRecordCounts? Cloud,
	IReadOnlyList<string> Mismatched);

/// <summary>The help text of the command <c>cloud migrate</c>.</summary>
internal static class CloudSpecs
{
	public static CommandSpec Migrate { get; } = new(
		"cloud migrate",
		"Move the whole local tenant into an empty hosted tenant of the active remote saved login.",
		["alog cloud migrate [--tenant <tenant>] [--from <name>] [--dry-run]"],
		Options:
		[
			new OptionSpec("--tenant <tenant>", "Migrate into this hosted tenant (slug or ID) instead of your personal tenant."),
			new OptionSpec("--from <name>", "Export this registered local tenant. The default is the tenant of the project binding, else 'default'."),
			new OptionSpec("--dry-run", "Report what would move and check the cloud tenant without changing it."),
		],
		Examples: ["alog cloud migrate --dry-run", "alog cloud migrate", "alog cloud migrate --tenant team --from work"],
		Notes:
		[
			"The command is one time and push only. It needs an active remote saved login; run auth login or auth switch first.",
			"The source is the local login (the Local API host). The destination is a hosted tenant of the active remote saved login: --tenant, else your personal tenant.",
			"The destination tenant must be empty, and you need the admin role in it. Before it sends data, also with --dry-run, the command reads your role and asks the service to run the empty-tenant check of its import.",
			"The check counts entities other than the default project and epic, context summaries and terms, issue comments, plan entries, completion observations, issue-breakdown drafts, project settings, your personal instructions, project groups, External-tracker links, and your own Theme Studio themes, canvas scripts and background images.",
			"Relations and the system Theme Studio items do not count. The import can still refuse the data for another reason; then nothing is written.",
			"The migration also moves the project groups with their members and custom icons, the External-tracker links, and your Theme Studio themes, background images and canvas scripts.",
			"After the import, the record counts of each feature are compared on both sides. The command exits with 1 when a count differs.",
			"The cloud accepts one request of at most 49 MB. Background images and custom icons count toward it.",
		],
		Output: new OutputSpec(
			Human: ["Migrated <size> to <service URL> (tenant <tenant>).", "One line for each feature with the local and the cloud count"],
			Json: ["command", "dryRun", "cloudApiUrl", "tenantId", "tenant", "bytes", "local", "cloud", "mismatched"]));
}

/// <summary>
/// <c>cloud migrate</c>: reads the migration bundle of the local login and pushes it into a hosted tenant of the active remote saved login.
/// The local side never uses the saved login, so the destination is the only remote side.
/// </summary>
internal sealed class CloudMigrateCommand : EntityCommand
{
	/// <summary>The hosted JSON-RPC body limit is 50 MiB; this keeps room for the request envelope.</summary>
	public const long MaximumMigrationBytes = 49L * 1024 * 1024;

	public override CommandSpec Spec => CloudSpecs.Migrate;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		if (runtime.DevUser is not null)
		{
			throw new InvalidBackendRouteException("--as-user is only supported on local loopback logins and cannot be used with a remote Entra login.");
		}

		var dryRun = invocation.Parse.GetValue<bool>("--dry-run");
		// A blank value must not select the default local source or the personal destination, so it stops the command first.
		var from = Option(invocation, "--from");
		// A local tenant name can start with "-". With the form --from="$NAME" and no value, the parser takes the next option as the value.
		if (from is not null && (string.IsNullOrWhiteSpace(from) || from.StartsWith("--", StringComparison.Ordinal)))
		{
			throw new InvalidBackendRouteException("Tenant name must not be empty or start with '--'. Give --from a value, or leave it out.");
		}

		var destinationTenant = WorkspaceStore.HostedTenant(TenantOption(invocation));
		var folder = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		// The migration moves the whole tenant, so a folder with no project is fine here: the identity is optional.
		var resolved = ProjectIdentityResolver.TryResolve(runtime.WorkingDirectory, runtime.GetEnvironmentVariable, runtime.ProjectIdentity);
		var identity = resolved?.Identity ?? runtime.ProjectIdentity;
		var tenant = LocalSource(invocation, resolved);

		using var progress = Rendering.CliProgress.Start(invocation, "Checking the saved login");
		var savedLogins = SavedLoginRouting.Default(folder, runtime.GetEnvironmentVariable);
		var remote = await savedLogins.Store.LoadActiveRemoteAsync(cancellationToken)
			?? throw new SynchronizeException(
				$"Synchronization requires an active remote saved login. Run \"{CliApp.CommandName} auth switch <name>\" or \"{CliApp.CommandName} auth login\" first.");
		var destination = await SavedLoginRefresh.EnsureFreshAsync(remote, savedLogins, cancellationToken);

		// No saved logins are given, so the route is the process override or the local login, never the destination.
		var source = await BackendRouter.ResolveAsync(runtime.GetEnvironmentVariable, folder, tenant: tenant, cancellationToken: cancellationToken);
		var destinationUrl = new Uri(destination.ServiceUrl);
		if (Uri.Compare(source.BaseUrl, destinationUrl, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
		{
			throw new SynchronizeException($"The source and the destination are the same service ({destination.ServiceUrl}). Unset {BackendRouter.ApiUrlVariable} to read the local login.");
		}

		using var local = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = source.BaseUrl,
			BearerToken = source.BearerToken,
			ProjectIdentity = identity,
			WorkspaceRoot = runtime.WorkingDirectory,
			Tenant = IsDefaultLocalTenant(source.Tenant) ? null : source.Tenant,
		});
		// The project binding chooses the local source only: the destination is the tenant of the option, else the personal tenant.
		using var cloud = new HttpStore(new HttpStoreOptions { BaseUrl = destinationUrl, BearerToken = destination.AccessToken, ProjectIdentity = identity, WorkspaceRoot = runtime.WorkingDirectory, Tenant = destinationTenant });

		progress.Report("Reading the data of the local tenant");
		MigrationBundle bundle;
		try
		{
			bundle = await local.ExportTenantMigrationBundleAsync(cancellationToken);
		}
		catch (RpcException exception) when (Option(invocation, "--from") is null && tenant != RpcWire.DefaultTenantName)
		{
			throw new SynchronizeException($"{exception.Message} The project binding names '{tenant}'. Choose the local source with --from <name>.");
		}
		progress.Report("Counting the local records");
		var localCounts = await local.CountMigrationRecordsAsync(cancellationToken);
		var bytes = JsonTypes.SerializeToUtf8Bytes(bundle, RpcWire.JsonOptions).LongLength;
		if (bytes > MaximumMigrationBytes)
		{
			throw new SynchronizeException(
				$"The migration data is {Megabytes(bytes)} MB; the cloud accepts at most {MaximumMigrationBytes / 1024 / 1024} MB in one request.");
		}

		progress.Report("Checking the cloud service");
		var target = await CheckTargetAsync(cloud, destination.ServiceUrl, cancellationToken);
		if (dryRun)
		{
			progress.Dispose();
			var preview = new CloudMigrateOutput("cloud migrate", true, destination.ServiceUrl, target.Id, target.Slug, bytes, localCounts, null, []);
			Print(invocation, preview, Render(preview));
			return 0;
		}

		progress.Report("Sending the data to the cloud");
		var cloudCounts = await cloud.ImportMigrationBundleAsync(bundle, cancellationToken);
		var result = new CloudMigrateOutput(
			"cloud migrate", false, destination.ServiceUrl, target.Id, target.Slug, bytes, localCounts, cloudCounts, MigrationRecordCounts.Differences(localCounts, cloudCounts));
		progress.Dispose();
		PrintInline(invocation, result, Render(result));
		return result.Mismatched.Count == 0 ? 0 : 1;
	}

	/// <summary>The local tenant to export: <c>--from</c>, else the local tenant of the project binding, else the default tenant.</summary>
	private static string LocalSource(CliInvocation invocation, ProjectIdentityResolution? resolved)
	{
		if (Option(invocation, "--from") is { } from)
		{
			return from;
		}

		if (resolved?.Tenant is not { } bound || IsDefaultLocalTenant(bound))
		{
			return RpcWire.DefaultTenantName;
		}

		// A binding can name a hosted tenant. Another local tenant could be the wrong data, so the user chooses it.
		try
		{
			return ProjectMap.EnsureTenantRegistered(bound);
		}
		catch (ProjectMapException exception)
		{
			throw new ProjectMapException($"{exception.Message} The project binding names it. Choose the local source with --from <name>.", exception);
		}
	}

	private static bool IsDefaultLocalTenant(string? tenant) =>
		tenant is null
		|| tenant.Equals(RpcWire.DefaultTenantName, StringComparison.OrdinalIgnoreCase)
		|| tenant.Equals(ProjectMap.PersonalTenantName, StringComparison.OrdinalIgnoreCase);

	/// <summary>The destination tenant, after the checks that the role permits the import and that the service finds the tenant empty. It only reads.</summary>
	private static async Task<AccessibleTenant> CheckTargetAsync(HttpStore cloud, string serviceUrl, CancellationToken cancellationToken)
	{
		try
		{
			var tenants = await cloud.ListAccessibleTenantsAsync(cancellationToken);
			var target = tenants.Tenants.FirstOrDefault(tenant => tenant.Id == tenants.CurrentTenantId)
				?? throw new SynchronizeException($"The cloud service ({serviceUrl}) did not name the tenant of the request. Nothing was sent.");

			// The import needs the admin role (RpcMethodAccess), so a dry run must refuse the same as the live run.
			if (target.Role != "admin")
			{
				throw new SynchronizeException($"You have the {target.Role} role in the cloud tenant {target.Slug}. A migration needs the admin role. Nothing was sent.");
			}

			// The service runs the rule of its import, so the client has no rule of its own about what an empty tenant holds.
			if (!(await cloud.CheckMigrationTargetAsync(cancellationToken)).Empty)
			{
				throw new SynchronizeException($"The cloud tenant {target.Slug} already contains records. Migrate only into an empty tenant. Nothing was sent.");
			}

			return target;
		}
		catch (RpcException exception) when (exception.Code == RpcWire.MethodNotFoundCode)
		{
			throw new SynchronizeException($"The cloud service ({serviceUrl}) is older than this command: it cannot check the destination tenant before the import. Update it and run the command again. Nothing was sent.");
		}
	}

	private static string Megabytes(long bytes) => (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture);

	private static string Render(CloudMigrateOutput result)
	{
		using var local = JsonDocument.Parse(CliJson.Serialize(result.Local, pretty: false));
		using var cloud = result.Cloud is null ? null : JsonDocument.Parse(CliJson.Serialize(result.Cloud, pretty: false));
		// A count that the cloud does not give is zero, as in MigrationRecordCounts.Differences.
		var rows = local.RootElement.EnumerateObject().Select(feature =>
			$"  {feature.Name}: {feature.Value.GetInt32()} local{(cloud is null ? "" : $", {(cloud.RootElement.TryGetProperty(feature.Name, out var count) ? count.GetInt32() : 0)} cloud")}");
		var size = $"{Megabytes(result.Bytes)} MB";
		if (result.DryRun)
		{
			return string.Join('\n', [$"Dry run: would migrate {size} to {result.CloudApiUrl} (tenant {result.Tenant}).", .. rows]);
		}

		var verdict = result.Mismatched.Count == 0 ? "All counts agree." : $"Counts differ for: {string.Join(", ", result.Mismatched)}.";
		return string.Join('\n', [$"Migrated {size} to {result.CloudApiUrl} (tenant {result.Tenant}).", .. rows, verdict]);
	}
}
