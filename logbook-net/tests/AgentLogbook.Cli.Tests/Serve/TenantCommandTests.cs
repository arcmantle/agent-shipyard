using System.Text.Json;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The tenant commands against a real Local API host. The TypeScript local store answers a tenant other than its own without an error, so the
/// refusal of the .NET host (one tenant for each login) has no Parity corpus case and is checked here.
/// </summary>
[NotInParallel]
public class TenantCommandTests
{
	private static Func<string, string?> Environment(string shipyardHome) =>
		name => name == ShipyardLogbookFolder.HomeVariable ? shipyardHome : null;

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-tenant-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, Func<string, string?> environment, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static async Task<ServeProcess> StartHostAsync()
	{
		var process = ServeProcess.Start(ServeProcess.NewShipyardHome(), await LocalPostgresServer.CreateDatabaseUrlAsync());
		await Assert.That(await process.WaitForDiscoveryAsync()).IsNotNull();
		return process;
	}

	[Test]
	public async Task Delete_and_rename_refuse_a_tenant_other_than_the_tenant_of_the_login_and_change_nothing()
	{
		await using var process = await StartHostAsync();
		var workspace = NewWorkspace("tenant-refusal");
		var environment = Environment(process.ShipyardHome);
		var tenant = $"local-{System.Environment.UserName}".ToLowerInvariant();
		Run(workspace, environment, "create", "initiative", "--title", "Initiative", "--json");

		var delete = Run(workspace, environment, "delete-tenant", "Someone Else", "--force", "--json");
		var rename = Run(workspace, environment, "rename-tenant", "someone-else", "other", "--force", "--json");
		var invalid = Run(workspace, environment, "delete-tenant", "!!!", "--force", "--json");
		var listed = JsonElement.Parse(Run(workspace, environment, "list-tenants", "--json").Out);

		await Assert.That(delete.Exit).IsEqualTo(1);
		await Assert.That(delete.Err).Contains("deleteTenant may only act on this store's own tenant").And.Contains("not someone-else.");
		await Assert.That(rename.Exit).IsEqualTo(1);
		await Assert.That(rename.Err).Contains("renameTenant may only act on this store's own tenant");
		await Assert.That(invalid.Exit).IsEqualTo(1);
		await Assert.That(invalid.Err).Contains("Invalid tenant name: !!!");
		await Assert.That(listed.GetProperty("tenants").GetArrayLength()).IsEqualTo(1);
		await Assert.That(listed.GetProperty("currentTenantId").GetString()!.ToLowerInvariant()).IsEqualTo(tenant);
	}

	[Test]
	public async Task Rename_to_the_same_tenant_id_fails_with_a_message()
	{
		await using var process = await StartHostAsync();
		var workspace = NewWorkspace("tenant-same-name");
		var environment = Environment(process.ShipyardHome);
		var current = JsonElement.Parse(Run(workspace, environment, "current-tenant", "--json").Out).GetProperty("tenantId").GetString()!;

		var same = Run(workspace, environment, "rename-tenant", current, current, "--force", "--json");

		await Assert.That(same.Exit).IsEqualTo(1);
		await Assert.That(same.Err).Contains("Source and destination tenant ids are the same.");
	}
}
