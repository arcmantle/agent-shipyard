using AgentLogbook.Api;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Storage;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Cli.FakeHost;

/// <summary>
/// A Local API host inside the test process: the shared start (lock, discovery file, stop path) on the stores of the test and no database.
/// CLI and MCP processes find it through the discovery file in <see cref="ShipyardHome"/> and talk to it over HTTP, as they talk to the
/// real host.
/// </summary>
public sealed class FakeLocalHost : IAsyncDisposable
{
	private readonly LocalApiHost host;

	private FakeLocalHost(LocalApiHost host, string shipyardHome, ScriptedStores stores)
	{
		this.host = host;
		ShipyardHome = shipyardHome;
		Stores = stores;
		Folder = ShipyardLogbookFolder.Resolve(Environment, shipyardHome);
	}

	public string ShipyardHome { get; }

	public ScriptedStores Stores { get; }

	public ShipyardLogbookFolder Folder { get; }

	public string Url => host.Discovery.Url;

	/// <summary>The environment of a command that runs against this host: only the Shipyard data folder.</summary>
	/// <summary>The Shipyard home, and a project for every folder: a command needs one, and the folders of the tests are in no project map.</summary>
	public string? Environment(string name) => name switch
	{
		ShipyardLogbookFolder.HomeVariable => ShipyardHome,
		"AGENT_SHIPYARD_PROJECT_IDENTITY" => TestProject,
		_ => null,
	};

	public const string TestProject = "test-project";

	public static string NewShipyardHome() => Directory.CreateTempSubdirectory("fake-shipyard-").FullName;

	/// <summary>Starts the host with <paramref name="stores"/> as tool <paramref name="toolVersion"/> (the version of the CLI by default).</summary>
	public static async Task<FakeLocalHost> StartAsync(
		ScriptedStores stores,
		string? shipyardHome = null,
		string? toolVersion = null,
		AgentLogbook.Core.Asana.IAsanaApiClient? asanaClient = null,
		AgentLogbook.Core.Asana.IAsanaCredentialProvider? asanaCredentialProvider = null,
		IControlStore? controlStore = null)
	{
		shipyardHome ??= NewShipyardHome();
		var host = await LocalApiHost.StartWithStoresAsync(
			toolVersion ?? CliApp.Version,
			name => name == ShipyardLogbookFolder.HomeVariable ? shipyardHome : null,
			System.Environment.UserName,
			new StoreBackend(stores, stores.DirectQuery, AsanaClient: asanaClient, AsanaCredentialProvider: asanaCredentialProvider, ControlStore: controlStore));
		return new FakeLocalHost(host, shipyardHome, stores);
	}

	public async ValueTask DisposeAsync()
	{
		await host.DisposeAsync();
		try
		{
			Directory.Delete(ShipyardHome, recursive: true);
		}
		catch (IOException)
		{
			// A temporary folder that stays is not a test failure.
		}
	}
}
