using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>
/// <c>plugin install</c> writes the Local plugin folder <c>logbook/plugin/</c> in the Shipyard data folder. The files come from the
/// installed tool, so the plugin version is the tool version. A second run
/// changes nothing. <c>--host</c> then installs the folder in Claude Code, GitHub Copilot, Codex or Antigravity. Without <c>--host</c>, a terminal
/// shows the hosts that are in <c>PATH</c> as a checkbox list with all of them selected.
/// </summary>
internal sealed class PluginInstallCommand(IPluginHostRunner? hostRunner = null, IPluginHostSelector? hostSelector = null) : EntityCommand
{
	private readonly IPluginHostRunner _hostRunner = hostRunner ?? new ProcessPluginHostRunner();
	private readonly IPluginHostSelector _hostSelector = hostSelector ?? new PromptPluginHostSelector();

	public const string Name = "plugin install";
	public const string FolderName = "plugin";

	public override CommandSpec Spec { get; } = new(
		Name,
		"Write the local Agent Logbook plugin that the installed tool generates.",
		["agent-logbook plugin install [--host <host>]"],
		Options:
		[
			new OptionSpec("--host <host>", "Install the plugin folder in this host. Runs the host command line. Without it, a terminal shows the hosts in PATH to choose from.", AllowedValues: PluginHosts.Names),
		],
		Examples:
		[
			"agent-logbook plugin install",
			"agent-logbook plugin install --json",
			"agent-logbook plugin install --host copilot",
			"agent-logbook plugin install --host codex",
		],
		Notes:
		[
			"Writes skill and agent loaders, the manifest of each host, the local marketplaces, mcp.json, .mcp.json and mcp_config.json to logbook/plugin in the Shipyard data folder.",
			"Without --host, a terminal lists the agent hosts whose command is in PATH (claude, copilot, codex, agy) as a checkbox list. All are selected. Enter installs in the selected hosts. With --json, or when input or output is redirected, no host is installed.",
			"The same plugin is committed in the git repository of the tool under plugins/agent-logbook. Install it from there with the plugin commands of your host.",
			"MCP starts the installed command agent-logbook with the argument --mcp.",
			"The tool version, the plugin version and the release instruction version are equal. Run the command again after you update the tool.",
			"A second run with the same tool version changes nothing.",
			"--host copilot or --host claude runs the host command line: plugin marketplace add (or update when the host knows the marketplace agent-logbook) with the plugin folder, then plugin install agent-logbook@agent-logbook. Claude installs with --scope user.",
			"--host codex runs codex plugin marketplace add with the plugin folder. Then install the plugin from the Plugins directory in Codex.",
			"--host antigravity runs agy plugin install with the plugin folder.",
			"For any other host, add an MCP server with the command agent-logbook and the argument --mcp, or use the generated mcp.json in the plugin folder.",
			"The MCP server prints a warning on stderr when the version of the installed plugin differs from the tool version. It does not change the plugin folder.",
		],
		Output: new OutputSpec(
			Human: ["The plugin folder and the plugin version, and whether files changed"],
			Json: ["command", "folder", "version", "changed", "written", "removed", "hosts", "hostCommands", "nextSteps"]));

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		var host = Option(invocation, "--host");
		if (host is not null && !PluginHosts.Names.Contains(host))
		{
			return CliStore.Fail(invocation, Name, $"Unsupported plugin host: {host}. Use one of: {string.Join(", ", PluginHosts.Names)}.");
		}

		var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		PluginInstallResult result;
		try
		{
			var logbook = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, userHome).EnsureExists();
			var pluginFolder = Path.Combine(logbook.Path, FolderName);
			result = PluginInstaller.Install(PluginPackage.Create(CliApp.Version), pluginFolder);
		}
		catch (Exception exception) when (exception is InstructionException or IOException or UnauthorizedAccessException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}

		// The folder is written first, so a host failure leaves a valid folder. Each host is tried; the command fails when one of them failed.
		IReadOnlyList<string> hosts = host is not null ? [host] : _hostSelector.Select(invocation, PluginHosts.Names.Where(PluginHosts.IsInstalled).ToList());
		var hostCommands = new List<string>();
		var installed = new List<string>();
		var failures = new List<string>();
		foreach (var selected in hosts)
		{
			try
			{
				hostCommands.AddRange(await PluginHosts.InstallAsync(_hostRunner, selected, result.Folder, cancellationToken));
				installed.Add(selected);
			}
			catch (InstructionException exception)
			{
				failures.Add($"{selected}: {exception.Message}");
			}
		}

		if (failures.Count > 0)
		{
			return CliStore.Fail(
				invocation,
				Name,
				$"The plugin was not installed in every host. {string.Join(" ", failures)}{(installed.Count > 0 ? $" Installed in: {string.Join(", ", installed)}." : string.Empty)}");
		}

		var nextSteps = installed.Select(PluginHosts.NextStep).OfType<string>().ToList();
		var text = new System.Text.StringBuilder(result.Changed
			? $"Installed the Agent Logbook plugin {result.Version} in {result.Folder}."
			: $"The Agent Logbook plugin {result.Version} in {result.Folder} is up to date.");
		foreach (var name in installed)
		{
			text.Append("\nInstalled the plugin in ").Append(name).Append('.');
		}

		foreach (var nextStep in nextSteps)
		{
			text.Append('\n').Append(nextStep);
		}

		Print(
			invocation,
			new PluginInstallOutput("plugin-install", result.Folder, result.Version, result.Changed, result.Written, result.Removed, installed, hostCommands, nextSteps),
			text.ToString());
		return 0;
	}

	internal sealed record PluginInstallOutput(
		string Command,
		string Folder,
		string Version,
		bool Changed,
		int Written,
		int Removed,
		IReadOnlyList<string> Hosts,
		IReadOnlyList<string> HostCommands,
		IReadOnlyList<string> NextSteps);
}
