using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// End-to-end CLI tests for <c>alog tenant add</c> and <c>alog tenant list</c> against a loopback local host control server.
/// </summary>
public class TenantAddAndListCommandTests
{
	private sealed class FakeLocalControlServer : IDisposable
	{
		private readonly HttpListener listener;
		private readonly Task loop;
		private readonly Func<string, (int StatusCode, string Json)> onAddTenant;
		private readonly Func<string> onListTenants;
		private readonly Func<string, bool, (int StatusCode, string Json)>? onRemoveTenant;

		public FakeLocalControlServer(
			Func<string, (int StatusCode, string Json)> onAddTenant,
			Func<string> onListTenants,
			Func<string, bool, (int StatusCode, string Json)>? onRemoveTenant = null)
		{
			this.onAddTenant = onAddTenant;
			this.onListTenants = onListTenants;
			this.onRemoveTenant = onRemoveTenant;

			for (var attempt = 1; ; attempt++)
			{
				int port;
				using (var probe = new TcpListener(IPAddress.Loopback, 0))
				{
					probe.Start();
					port = ((IPEndPoint)probe.LocalEndpoint).Port;
				}

				var candidate = new HttpListener();
				candidate.Prefixes.Add($"http://127.0.0.1:{port}/");
				try
				{
					candidate.Start();
				}
				catch (HttpListenerException) when (attempt < 10)
				{
					candidate.Close();
					continue;
				}

				listener = candidate;
				Port = port;
				Url = $"http://127.0.0.1:{port}";
				break;
			}

			loop = Task.Run(ServeAsync);
		}

		public int Port { get; }

		public string Url { get; }

		public List<string> AddCalls { get; } = [];

		public List<(string Name, bool Drop)> RemoveCalls { get; } = [];

		private async Task ServeAsync()
		{
			while (listener.IsListening)
			{
				HttpListenerContext context;
				try
				{
					context = await listener.GetContextAsync();
				}
				catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
				{
					return;
				}

				var path = context.Request.Url!.AbsolutePath;
				if (path == "/local/host" && context.Request.HttpMethod == "GET")
				{
					var identity = new JsonObject
					{
						["processId"] = Environment.ProcessId,
						["toolVersion"] = CliApp.Version,
					};
					await WriteJsonAsync(context.Response, 200, identity.ToJsonString());
					continue;
				}

				if (path == "/local/tenants" && context.Request.HttpMethod == "GET")
				{
					await WriteJsonAsync(context.Response, 200, onListTenants());
					continue;
				}

				if (path == "/local/tenants" && context.Request.HttpMethod == "POST")
				{
					using var doc = await JsonDocument.ParseAsync(context.Request.InputStream);
					var name = doc.RootElement.GetProperty("name").GetString()!;
					lock (AddCalls)
					{
						AddCalls.Add(name);
					}

					var (statusCode, json) = onAddTenant(name);
					await WriteJsonAsync(context.Response, statusCode, json);
					continue;
				}

				if (path.StartsWith("/local/tenants/", StringComparison.Ordinal) && context.Request.HttpMethod == "DELETE")
				{
					var name = Uri.UnescapeDataString(path["/local/tenants/".Length..]);
					var drop = string.Equals(context.Request.QueryString["drop"], "true", StringComparison.OrdinalIgnoreCase);
					lock (RemoveCalls)
					{
						RemoveCalls.Add((name, drop));
					}

					var (statusCode, json) = onRemoveTenant?.Invoke(name, drop) ?? (404, """{"error":"not found"}""");
					await WriteJsonAsync(context.Response, statusCode, json);
					continue;
				}

				await WriteJsonAsync(context.Response, 404, """{"error":"not found"}""");
			}
		}

		private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, string json)
		{
			response.StatusCode = statusCode;
			response.ContentType = "application/json";
			var bytes = Encoding.UTF8.GetBytes(json);
			response.ContentLength64 = bytes.Length;
			await response.OutputStream.WriteAsync(bytes);
			response.OutputStream.Close();
		}

		public void Dispose()
		{
			listener.Stop();
			listener.Close();
			try
			{
				loop.GetAwaiter().GetResult();
			}
			catch
			{
			}
		}
	}

	private static (string Home, Func<string, string?> Environment) CreateHome(FakeLocalControlServer? server)
	{
		var home = Directory.CreateTempSubdirectory("logbook-cli-tenant-mgmt-").FullName;
		Func<string, string?> env = key => key switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			_ => null,
		};

		if (server is not null)
		{
			var folder = ShipyardLogbookFolder.Resolve(env, home).EnsureExists();
			new LocalApiDiscovery(server.Url, server.Port, Environment.ProcessId, CliApp.Version, DateTimeOffset.UtcNow).Write(folder);
		}

		return (home, env);
	}

	private static (int Exit, string Out, string Err) Run(Func<string, string?> env, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, Environment.CurrentDirectory, env);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task Tenant_add_and_tenant_list_show_name_database_and_state_in_human_and_json_modes()
	{
		static JsonObject Entry(string name, string database, string state, string? reason = null) => new()
		{
			["name"] = name,
			["database"] = database,
			["state"] = state,
			["reason"] = reason,
		};

		var tenants = new JsonArray
		{
			(JsonNode)Entry("default", "agent_logbook", "open"),
			(JsonNode)Entry("staging", "agent_logbook_staging", "unopened"),
			(JsonNode)Entry("broken", "agent_logbook_broken", "failed", "database does not exist"),
		};

		using var server = new FakeLocalControlServer(
			name =>
			{
				var created = Entry(name, LocalTenantRegistry.DatabaseNameFor(name), "open");
				tenants.Add((JsonNode)created.DeepClone());
				return (201, created.ToJsonString());
			},
			() => new JsonObject { ["tenants"] = tenants.DeepClone() }.ToJsonString());

		var (home, env) = CreateHome(server);
		try
		{
			var addHuman = Run(env, "tenant", "add", "work");
			await Assert.That(addHuman.Exit).IsEqualTo(0);
			await Assert.That(addHuman.Out).Contains("work").And.Contains("agent_logbook_work").And.Contains("open");

			var addJson = Run(env, "tenant", "add", "team-2", "--json");
			await Assert.That(addJson.Exit).IsEqualTo(0);
			var addedDoc = JsonElement.Parse(addJson.Out);
			await Assert.That(addedDoc.GetProperty("command").GetString()).IsEqualTo("tenant-add");
			await Assert.That(addedDoc.GetProperty("tenant").GetProperty("name").GetString()).IsEqualTo("team-2");
			await Assert.That(addedDoc.GetProperty("tenant").GetProperty("database").GetString()).IsEqualTo("agent_logbook_team-2");
			await Assert.That(addedDoc.GetProperty("tenant").GetProperty("state").GetString()).IsEqualTo("open");

			var listHuman = Run(env, "tenant", "list");
			await Assert.That(listHuman.Exit).IsEqualTo(0);
			await Assert.That(listHuman.Out).Contains("default").And.Contains("agent_logbook").And.Contains("open");
			await Assert.That(listHuman.Out).Contains("staging").And.Contains("agent_logbook_staging").And.Contains("unopened");
			await Assert.That(listHuman.Out).Contains("broken").And.Contains("failed").And.Contains("database does not exist");
			await Assert.That(listHuman.Out).Contains("work").And.Contains("team-2");

			var listJson = Run(env, "tenant", "list", "--json");
			await Assert.That(listJson.Exit).IsEqualTo(0);
			var listedDoc = JsonElement.Parse(listJson.Out);
			await Assert.That(listedDoc.GetProperty("command").GetString()).IsEqualTo("tenant-list");
			await Assert.That(listedDoc.GetProperty("tenants").GetArrayLength()).IsEqualTo(5);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Tenant_add_refuses_bad_names_and_reserved_default_before_calling_host()
	{
		using var server = new FakeLocalControlServer(
			_ => (201, "{}"),
			() => """{"tenants":[]}""");

		var (home, env) = CreateHome(server);
		try
		{
			var reserved = Run(env, "tenant", "add", "default");
			await Assert.That(reserved.Exit).IsEqualTo(1);
			await Assert.That(reserved.Err).Contains("reserved");

			var badChars = Run(env, "tenant", "add", "Bad_Name");
			await Assert.That(badChars.Exit).IsEqualTo(1);
			await Assert.That(badChars.Err).Contains("lowercase");

			var tooLong = Run(env, "tenant", "add", new string('a', 33));
			await Assert.That(tooLong.Exit).IsEqualTo(1);
			await Assert.That(tooLong.Err).Contains("32");

			await Assert.That(server.AddCalls.Count).IsEqualTo(0);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Tenant_add_list_and_remove_fail_with_clear_message_when_host_is_not_running()
	{
		var (home, env) = CreateHome(server: null);
		try
		{
			var add = Run(env, "tenant", "add", "work");
			await Assert.That(add.Exit).IsEqualTo(1);
			await Assert.That(add.Err).Contains("alog start");

			var list = Run(env, "tenant", "list");
			await Assert.That(list.Exit).IsEqualTo(1);
			await Assert.That(list.Err).Contains("alog start");

			var remove = Run(env, "tenant", "remove", "work");
			await Assert.That(remove.Exit).IsEqualTo(1);
			await Assert.That(remove.Err).Contains("alog start");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Tenant_add_surfaces_CREATEDB_refusal_from_host()
	{
		using var server = new FakeLocalControlServer(
			_ => (403, """{"error":"The PostgreSQL role 'restricted' lacks the CREATEDB right. Grant CREATEDB to the role before adding a tenant."}"""),
			() => """{"tenants":[]}""");

		var (home, env) = CreateHome(server);
		try
		{
			var add = Run(env, "tenant", "add", "work");
			await Assert.That(add.Exit).IsEqualTo(1);
			await Assert.That(add.Err).Contains("CREATEDB");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task Tenant_remove_unregisters_keeps_database_or_drops_after_confirmation_and_refuses_default()
	{
		using var server = new FakeLocalControlServer(
			_ => (201, "{}"),
			() => """{"tenants":[]}""",
			(name, drop) => name switch
			{
				"work" or "dropme" => (200, new JsonObject
				{
					["name"] = name,
					["database"] = LocalTenantRegistry.DatabaseNameFor(name),
					["dropped"] = drop,
				}.ToJsonString()),
				_ => (404, $$"""{"error":"Tenant '{{name}}' is not registered."}"""),
			});

		var (home, env) = CreateHome(server);
		try
		{
			// Refuses default before calling host.
			var defaultRemove = Run(env, "tenant", "remove", "default");
			await Assert.That(defaultRemove.Exit).IsEqualTo(1);
			await Assert.That(defaultRemove.Err).Contains("default");

			// Refuses --drop without --yes before calling host.
			var unconfirmedDrop = Run(env, "tenant", "remove", "dropme", "--drop");
			await Assert.That(unconfirmedDrop.Exit).IsEqualTo(1);
			await Assert.That(unconfirmedDrop.Err).Contains("--yes");
			await Assert.That(server.RemoveCalls.Count).IsEqualTo(0);

			// Unregisters without drop (human output).
			var removeKeep = Run(env, "tenant", "remove", "work");
			await Assert.That(removeKeep.Exit).IsEqualTo(0);
			await Assert.That(removeKeep.Out).Contains("work").And.Contains("agent_logbook_work");
			await Assert.That(server.RemoveCalls[^1]).IsEqualTo(("work", false));

			// Unregisters and drops with --drop --yes (JSON output).
			var removeDrop = Run(env, "tenant", "remove", "dropme", "--drop", "--yes", "--json");
			await Assert.That(removeDrop.Exit).IsEqualTo(0);
			var dropDoc = JsonElement.Parse(removeDrop.Out);
			await Assert.That(dropDoc.GetProperty("command").GetString()).IsEqualTo("tenant-remove");
			await Assert.That(dropDoc.GetProperty("name").GetString()).IsEqualTo("dropme");
			await Assert.That(dropDoc.GetProperty("database").GetString()).IsEqualTo("agent_logbook_dropme");
			await Assert.That(dropDoc.GetProperty("dropped").GetBoolean()).IsTrue();
			await Assert.That(server.RemoveCalls[^1]).IsEqualTo(("dropme", true));

			// Surfaces 404 from host.
			var unknown = Run(env, "tenant", "remove", "missing");
			await Assert.That(unknown.Exit).IsEqualTo(1);
			await Assert.That(unknown.Err).Contains("missing");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}
}
