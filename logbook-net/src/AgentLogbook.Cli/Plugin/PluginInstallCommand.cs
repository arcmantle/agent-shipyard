using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>
/// <c>plugin install</c> writes the Local plugin folder <c>logbook/plugin/</c> in the Shipyard data folder. The files come from the
/// installed tool, so the plugin version is the tool version. It replaces the TypeScript command <c>agent init</c>. A second run
/// changes nothing.
/// </summary>
internal sealed class PluginInstallCommand : EntityCommand
{
	public const string Name = "plugin install";
	public const string FolderName = "plugin";

	public override CommandSpec Spec { get; } = new(
		Name,
		"Write the local Agent Logbook plugin that the installed tool generates.",
		["agent-logbook plugin install"],
		Examples: ["agent-logbook plugin install", "agent-logbook plugin install --json"],
		Notes:
		[
			"Writes skill and agent loaders, manifests, the unpublished local marketplace, mcp.json and .mcp.json to logbook/plugin in the Shipyard data folder.",
			"MCP starts the installed command agent-logbook with the argument --mcp.",
			"The tool version, the plugin version and the release instruction version are equal. Run the command again after you update the tool.",
			"A second run with the same tool version changes nothing.",
		],
		Output: new OutputSpec(
			Human: ["The plugin folder and the plugin version, and whether files changed"],
			Json: ["command", "folder", "version", "changed", "written", "removed"]));

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		PluginInstallResult result;
		try
		{
			var logbook = ShipyardLogbookFolder.Resolve(runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).EnsureExists();
			result = PluginInstaller.Install(PluginPackage.Create(CliApp.Version), Path.Combine(logbook.Path, FolderName));
		}
		catch (Exception exception) when (exception is InstructionException or IOException or UnauthorizedAccessException)
		{
			return Task.FromResult(CliStore.Fail(invocation, Name, exception.Message));
		}

		var text = result.Changed
			? $"Installed the Agent Logbook plugin {result.Version} in {result.Folder}."
			: $"The Agent Logbook plugin {result.Version} in {result.Folder} is up to date.";
		Print(invocation, new PluginInstallOutput("plugin-install", result.Folder, result.Version, result.Changed, result.Written, result.Removed), text);
		return Task.FromResult(0);
	}

	private sealed record PluginInstallOutput(string Command, string Folder, string Version, bool Changed, int Written, int Removed);
}
