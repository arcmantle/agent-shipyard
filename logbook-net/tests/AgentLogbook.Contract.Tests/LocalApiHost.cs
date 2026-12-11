using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Contract.Tests;

/// <summary>
/// One real PostgreSQL server for the test run, and Local API hosts (<c>agent-logbook serve</c> from the build output) on it: one host and one database for each parity worker.
/// A host has one tenant, so the cases of one host run one after the other. Workers run their cases at the same time, each on its own host and database.
/// The parity tool compares the candidate CLI and the host with the golden files.
/// </summary>
internal sealed partial class LocalApiHost
{
	private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

	private const string HostPassword = "contract";

	private static readonly Lazy<Task<PostgreSqlContainer>> Server = new(StartServerAsync);
	private static readonly List<LocalApiHost> Hosts = [];

	private readonly Process process;
	private readonly string shipyardHome;
	private readonly string databaseConnectionString;

	private LocalApiHost(Process process, string shipyardHome, string url, string postgresUrl, string databaseConnectionString)
	{
		this.process = process;
		this.shipyardHome = shipyardHome;
		Url = url;
		PostgresUrl = postgresUrl;
		this.databaseConnectionString = databaseConnectionString;
	}

	internal static string CliDll { get; } = Path.Combine(AppContext.BaseDirectory, "AgentLogbook.Cli.dll");

	internal static string DotnetHost { get; } = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";

	internal string Url { get; }

	/// <summary>The PostgreSQL URL of the database of the host. The parity tool writes the fixture instruction release there for a site case.</summary>
	internal string PostgresUrl { get; }

	/// <summary>Starts a host on a new database of the shared PostgreSQL server. The first call starts the server.</summary>
	internal static async Task<LocalApiHost> StartAsync(int index)
	{
		var container = await Server.Value;
		var started = await StartHostAsync(container, index);
		lock (Hosts)
		{
			Hosts.Add(started);
		}

		return started;
	}

	/// <summary>Empties every table except the migration ledger and the instruction release tables. The host has one tenant, so each case starts on empty tables.</summary>
	internal async Task EmptyTablesAsync()
	{
		await using var connection = new NpgsqlConnection(databaseConnectionString);
		await connection.OpenAsync();
		await using var list = new NpgsqlCommand("SELECT tablename FROM pg_tables WHERE schemaname = 'public' AND tablename NOT IN ('schema_migrations', 'instruction_bundles', 'instruction_defaults')", connection);
		var tables = new List<string>();
		await using (var reader = await list.ExecuteReaderAsync())
		{
			while (await reader.ReadAsync())
			{
				tables.Add($"\"{reader.GetString(0)}\"");
			}
		}

		if (tables.Count > 0)
		{
			await using var truncate = new NpgsqlCommand($"TRUNCATE {string.Join(", ", tables)} RESTART IDENTITY CASCADE", connection);
			await truncate.ExecuteNonQueryAsync();
		}
	}

	[After(TestSession)]
	public static async Task StopAsync()
	{
		LocalApiHost[] running;
		lock (Hosts)
		{
			running = [.. Hosts];
			Hosts.Clear();
		}

		foreach (var host in running)
		{
			if (!host.process.HasExited)
			{
				host.process.Kill(entireProcessTree: true);
				await host.process.WaitForExitAsync();
			}

			host.process.Dispose();
			try
			{
				Directory.Delete(host.shipyardHome, recursive: true);
			}
			catch (IOException)
			{
				// A temporary folder that stays is not a test failure.
			}
		}

		if (Server.IsValueCreated)
		{
			await (await Server.Value).DisposeAsync();
		}
	}

	private static async Task<PostgreSqlContainer> StartServerAsync()
	{
		var container = new PostgreSqlBuilder("postgres:16-alpine")
			// The data lives in memory: the tests need no persistence.
			.WithTmpfsMount("/var/lib/postgresql/data")
			.Build();
		await container.StartAsync();
		return container;
	}

	private static async Task<LocalApiHost> StartHostAsync(PostgreSqlContainer container, int index)
	{
		var hostRole = $"logbook_contract_{index}";
		var hostDatabase = $"contract_{index}";

		// A superuser skips row-level security, so the host runs as the owner of its own database, without that right.
		var adminConnectionString = container.GetConnectionString();
		await using (var admin = new NpgsqlConnection(adminConnectionString))
		{
			await admin.OpenAsync();
			foreach (var statement in new[] { $"CREATE ROLE {hostRole} LOGIN PASSWORD '{HostPassword}'", $"CREATE DATABASE {hostDatabase} OWNER {hostRole}" })
			{
				await using var command = new NpgsqlCommand(statement, admin);
				await command.ExecuteNonQueryAsync();
			}
		}

		var shipyardHome = Directory.CreateTempSubdirectory("contract-shipyard-").FullName;
		var postgresUrl = $"postgres://{hostRole}:{HostPassword}@{container.Hostname}:{container.GetMappedPublicPort(5432)}/{hostDatabase}";
		var info = new ProcessStartInfo(DotnetHost)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		info.ArgumentList.Add(CliDll);
		info.ArgumentList.Add("serve");
		info.Environment[ShipyardLogbookFolder.HomeVariable] = shipyardHome;
		info.Environment[LocalPostgresSelection.UrlVariable] = postgresUrl;

		var host = Process.Start(info) ?? throw new InvalidOperationException("The Local API host did not start.");
		var output = new System.Text.StringBuilder();
		var url = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		host.OutputDataReceived += (_, e) =>
		{
			if (e.Data is null)
			{
				return;
			}

			lock (output)
			{
				output.AppendLine(e.Data);
			}

			var found = ListeningUrl().Match(e.Data);
			if (found.Success)
			{
				url.TrySetResult(found.Groups[1].Value);
			}
		};
		host.ErrorDataReceived += (_, e) =>
		{
			if (e.Data is not null)
			{
				lock (output)
				{
					output.AppendLine(e.Data);
				}
			}
		};
		host.BeginOutputReadLine();
		host.BeginErrorReadLine();

		using var timeout = new CancellationTokenSource(StartTimeout);
		var exited = host.WaitForExitAsync(timeout.Token);
		var ready = await Task.WhenAny(url.Task, exited);
		if (ready != url.Task)
		{
			host.Kill(entireProcessTree: true);
			lock (output)
			{
				throw new InvalidOperationException($"The Local API host was not ready within {StartTimeout}.{Environment.NewLine}{output}");
			}
		}

		var databaseConnectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = hostDatabase, Username = hostRole, Password = HostPassword }.ConnectionString;
		await InstallInstructionFixturesAsync(databaseConnectionString);
		return new LocalApiHost(host, shipyardHome, await url.Task, postgresUrl, databaseConnectionString);
	}

	/// <summary>
	/// Installs the fixture releases that the instruction cases read (<c>contract/instruction-fixtures</c>), as the TypeScript recorder does.
	/// The release tables hold no tenant data, so <see cref="EmptyTablesAsync"/> keeps them.
	/// </summary>
	private static async Task InstallInstructionFixturesAsync(string databaseConnectionString)
	{
		await using var dataSource = NpgsqlDataSource.Create(databaseConnectionString);
		foreach (var file in Directory.EnumerateFiles(Path.Combine(ContractPaths.Contract, "instruction-fixtures"), "*.json").Order(StringComparer.Ordinal))
		{
			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
			var root = document.RootElement;
			var items = root.GetProperty("items").EnumerateArray()
				.Select(item => new InstructionItem(item.GetProperty("key").GetString()!, InstructionKinds.FromWireName(item.GetProperty("kind").GetString())!.Value, item.GetProperty("body").GetString()!))
				.ToList();
			await InstructionDefaultsStore.ImportAsync(dataSource, new InstructionBundle(root.GetProperty("version").GetString()!, items));
		}
	}

	[GeneratedRegex(@"listening on (http://\S+) ")]
	private static partial Regex ListeningUrl();
}
