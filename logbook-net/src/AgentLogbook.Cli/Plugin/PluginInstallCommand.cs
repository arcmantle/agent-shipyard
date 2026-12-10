using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>
/// <c>plugin install</c> writes the Local plugin folder <c>logbook/plugin/</c> in the Shipyard data folder. The files come from the
/// installed tool, so the plugin version is the tool version. It replaces the TypeScript command <c>agent init</c>. A second run
/// changes nothing. <c>--host</c> then adds the folder as a local marketplace to the Copilot or Claude host and installs the plugin;
/// <c>--vscode</c> or <c>--vscode-settings</c> adds the folder to the VS Code setting <c>chat.pluginLocations</c>.
/// </summary>
internal sealed class PluginInstallCommand(IPluginHostRunner? hostRunner = null) : EntityCommand
{
	private readonly IPluginHostRunner _hostRunner = hostRunner ?? new ProcessPluginHostRunner();

	public const string Name = "plugin install";
	public const string FolderName = "plugin";

	public override CommandSpec Spec { get; } = new(
		Name,
		"Write the local Agent Logbook plugin that the installed tool generates.",
		["agent-logbook plugin install [--host <host>] [--vscode] [--vscode-settings <file>]"],
		Options:
		[
			new OptionSpec("--host <host>", "Add the plugin folder as a local marketplace to this host and install the plugin. Runs the host command line.", AllowedValues: PluginHosts.Names),
			new OptionSpec("--vscode", "Add the plugin folder to the VS Code user setting chat.pluginLocations."),
			new OptionSpec("--vscode-settings <file>", "Add the plugin folder to chat.pluginLocations in this VS Code settings file instead of the user settings file."),
		],
		Examples:
		[
			"agent-logbook plugin install",
			"agent-logbook plugin install --json",
			"agent-logbook plugin install --host copilot",
			"agent-logbook plugin install --host claude --vscode",
		],
		Notes:
		[
			"Writes skill and agent loaders, manifests, the unpublished local marketplace, mcp.json and .mcp.json to logbook/plugin in the Shipyard data folder.",
			"MCP starts the installed command agent-logbook with the argument --mcp.",
			"The tool version, the plugin version and the release instruction version are equal. Run the command again after you update the tool.",
			"A second run with the same tool version changes nothing.",
			"--host copilot or --host claude runs the host command line: plugin marketplace add (or update when the host knows the marketplace agent-logbook) with the plugin folder, then plugin install agent-logbook@agent-logbook. Claude installs with --scope user.",
			"--vscode and --vscode-settings set chat.pluginLocations in the VS Code settings file. A settings file with comments is not changed; the command fails and you add the folder by hand.",
			"For any other host, add an MCP server with the command agent-logbook and the argument --mcp, or use the generated mcp.json in the plugin folder.",
			"The MCP server prints a warning on stderr when the version of the installed plugin differs from the tool version. It does not change the plugin folder.",
		],
		Output: new OutputSpec(
			Human: ["The plugin folder and the plugin version, and whether files changed"],
			Json: ["command", "folder", "version", "changed", "written", "removed", "host", "hostCommands", "vscodeSettings", "vscodeChanged"]));

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		var host = Option(invocation, "--host");
		if (host is not null && !PluginHosts.Names.Contains(host))
		{
			return CliStore.Fail(invocation, Name, $"Unsupported plugin host: {host}. Use {string.Join(" or ", PluginHosts.Names)}.");
		}

		var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var settingsFile = Option(invocation, "--vscode-settings");
		if (settingsFile is null && invocation.Parse.GetValue<bool>("--vscode"))
		{
			settingsFile = VsCodeSettings.DefaultPath(runtime.GetEnvironmentVariable, userHome);
		}
		else if (settingsFile is not null)
		{
			settingsFile = Path.GetFullPath(settingsFile, runtime.WorkingDirectory);
		}

		PluginInstallResult result;
		IReadOnlyList<string> hostCommands = [];
		bool? vscodeChanged = null;
		try
		{
			var logbook = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, userHome).EnsureExists();
			var pluginFolder = Path.Combine(logbook.Path, FolderName);
			// Check the settings file first, so a bad file fails before any change.
			if (settingsFile is not null)
			{
				VsCodeSettings.AddPluginLocation(settingsFile, Path.GetFullPath(pluginFolder), dryRun: true);
			}

			result = PluginInstaller.Install(PluginPackage.Create(CliApp.Version), pluginFolder);
			if (host is not null)
			{
				hostCommands = await PluginHosts.InstallAsync(_hostRunner, host, result.Folder, cancellationToken);
			}

			if (settingsFile is not null)
			{
				vscodeChanged = VsCodeSettings.AddPluginLocation(settingsFile, result.Folder);
			}
		}
		catch (Exception exception) when (exception is InstructionException or IOException or UnauthorizedAccessException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}

		var text = new System.Text.StringBuilder(result.Changed
			? $"Installed the Agent Logbook plugin {result.Version} in {result.Folder}."
			: $"The Agent Logbook plugin {result.Version} in {result.Folder} is up to date.");
		if (host is not null)
		{
			text.Append("\nInstalled the plugin in ").Append(host).Append('.');
		}

		if (vscodeChanged is { } changed)
		{
			text.Append(changed
				? $"\nAdded the plugin folder to {VsCodeSettings.Setting} in {settingsFile}."
				: $"\nThe setting {VsCodeSettings.Setting} in {settingsFile} already holds the plugin folder.");
		}

		Print(
			invocation,
			new PluginInstallOutput("plugin-install", result.Folder, result.Version, result.Changed, result.Written, result.Removed, host, host is null ? null : hostCommands, settingsFile, vscodeChanged),
			text.ToString());
		return 0;
	}

	private sealed record PluginInstallOutput(
		string Command,
		string Folder,
		string Version,
		bool Changed,
		int Written,
		int Removed,
		string? Host,
		IReadOnlyList<string>? HostCommands,
		string? VscodeSettings,
		bool? VscodeChanged);
}
