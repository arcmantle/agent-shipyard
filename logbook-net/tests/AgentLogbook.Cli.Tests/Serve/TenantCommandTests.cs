using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>The tenant commands against a Local API host that serves fixed answers. The store refuses a tenant other than the tenant of the login.</summary>
public class TenantCommandTests
{
	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-tenant-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task Delete_and_rename_send_the_normalized_tenant_name_and_print_the_refusal_of_the_store()
	{
		var tenant = $"local-{Environment.UserName}".ToLowerInvariant();
		var stores = new ScriptedStores();
		stores.TenantScript
			.On(nameof(ITenantAdmin.DeleteAsync), arguments => throw new TenantAdminException($"deleteTenant may only act on this store's own tenant ({arguments[0]}), not {arguments[1]}."))
			.On(nameof(ITenantAdmin.RenameAsync), _ => throw new TenantAdminException("renameTenant may only act on this store's own tenant."))
			.Returns(nameof(ITenantAdmin.ListAsync), (IReadOnlyList<TenantSummary>)[new TenantSummary(new TenantRecordCounts(0, 0, 0, 0, 0), tenant, tenant)]);
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = NewWorkspace("tenant-refusal");

		var delete = Run(workspace, host, "delete-tenant", "Someone Else", "--force", "--json");
		var rename = Run(workspace, host, "rename-tenant", "someone-else", "other", "--force", "--json");
		var invalid = Run(workspace, host, "delete-tenant", "!!!", "--force", "--json");
		var listed = JsonElement.Parse(Run(workspace, host, "list-tenants", "--json").Out);

		await Assert.That(delete.Exit).IsEqualTo(1);
		await Assert.That(delete.Err).Contains("deleteTenant may only act on this store's own tenant").And.Contains("not someone-else.");
		await Assert.That(rename.Exit).IsEqualTo(1);
		await Assert.That(rename.Err).Contains("renameTenant may only act on this store's own tenant");
		await Assert.That(invalid.Exit).IsEqualTo(1);
		await Assert.That(invalid.Err).Contains("Invalid tenant name: !!!");
		await Assert.That(stores.TenantScript.CallsOf(nameof(ITenantAdmin.DeleteAsync)).Count).IsEqualTo(1);
		await Assert.That(listed.GetProperty("tenants").GetArrayLength()).IsEqualTo(1);
		await Assert.That(listed.GetProperty("currentTenantId").GetString()!.ToLowerInvariant()).IsEqualTo(tenant);
	}
}
