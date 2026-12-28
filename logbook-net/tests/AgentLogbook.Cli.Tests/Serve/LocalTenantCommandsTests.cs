using System.Text.Json;
using AgentLogbook.Cli.FakeHost;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// End-to-end CLI tests for unified <c>alog tenant</c>, <c>alog user</c>, and <c>--as-user</c> against a loopback
/// <see cref="FakeLocalHost"/> backed by <see cref="FakeControlStore"/> and <c>LocalLoopbackAuthProvider</c>.
/// </summary>
public class LocalTenantCommandsTests
{
	private static (int Exit, string Out, string Err) Run(string workingDir, Func<string, string?> env, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workingDir, env);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task Local_tenant_create_list_user_list_and_as_user_switch_dev_user_over_loopback()
	{
		var control = new FakeControlStore();
		await using var host = await FakeLocalHost.StartAsync(new ScriptedStores(), controlStore: control);
		var workspace = Directory.CreateTempSubdirectory("logbook-cli-local-tenant-").FullName;
		try
		{
			var created = Run(workspace, host.Environment, "tenant", "create", "work", "--name", "Work", "--json");
			await Assert.That(created.Exit).IsEqualTo(0);
			await Assert.That(created.Err).IsEmpty();
			var createdDoc = JsonElement.Parse(created.Out);
			await Assert.That(createdDoc.GetProperty("command").GetString()).IsEqualTo("tenant-create");
			await Assert.That(createdDoc.GetProperty("tenant").GetProperty("slug").GetString()).IsEqualTo("work");

			var osList = Run(workspace, host.Environment, "tenant", "list", "--json");
			await Assert.That(osList.Exit).IsEqualTo(0);
			var osDoc = JsonElement.Parse(osList.Out);
			await Assert.That(osDoc.GetProperty("isInstanceAdmin").GetBoolean()).IsTrue();
			var osUserId = osDoc.GetProperty("userId").GetString();
			var osPersonalId = osDoc.GetProperty("personalTenantId").GetString();

			var aliceList = Run(workspace, host.Environment, "tenant", "list", "--as-user", "alice", "--json");
			await Assert.That(aliceList.Exit).IsEqualTo(0);
			var aliceDoc = JsonElement.Parse(aliceList.Out);
			await Assert.That(aliceDoc.GetProperty("isInstanceAdmin").GetBoolean()).IsFalse();
			await Assert.That(aliceDoc.GetProperty("userId").GetString()).IsNotEqualTo(osUserId);
			await Assert.That(aliceDoc.GetProperty("personalTenantId").GetString()).IsNotEqualTo(osPersonalId);

			var users = Run(workspace, host.Environment, "user", "list", "--json");
			await Assert.That(users.Exit).IsEqualTo(0);
			var usersDoc = JsonElement.Parse(users.Out);
			await Assert.That(usersDoc.GetProperty("command").GetString()).IsEqualTo("user-list");
			await Assert.That(usersDoc.GetProperty("users").GetArrayLength()).IsEqualTo(2);
		}
		finally
		{
			Directory.Delete(workspace, recursive: true);
		}
	}
}
