using AgentLogbook.Cli.Commands;
using Spectre.Console;

namespace AgentLogbook.Cli.Plugin;

/// <summary>Chooses the hosts for <c>plugin install</c> when the user gave no <c>--host</c>. Tests replace it, so no test waits for a key.</summary>
internal interface IPluginHostSelector
{
	/// <summary>The hosts to install in. An empty list installs in none.</summary>
	IReadOnlyList<string> Select(CliInvocation invocation, IReadOnlyList<string> installedHosts);
}

/// <summary>
/// Shows a checkbox list of the hosts whose command is in <c>PATH</c>, all selected. It asks only at a terminal. With <c>--json</c> or with
/// redirected input or output it selects nothing, so a script never waits for an answer.
/// </summary>
internal sealed class PromptPluginHostSelector : IPluginHostSelector
{
	public IReadOnlyList<string> Select(CliInvocation invocation, IReadOnlyList<string> installedHosts)
	{
		if (invocation.Json || Console.IsInputRedirected || Console.IsOutputRedirected)
		{
			return [];
		}

		if (installedHosts.Count == 0)
		{
			invocation.Runtime.Stdout.WriteLine(
				$"No agent host found in PATH (looked for: {string.Join(", ", PluginHosts.Names.Select(PluginHosts.Command))}). Install the plugin later with --host <host>.");
			return [];
		}

		var prompt = new MultiSelectionPrompt<string>()
			.Title("Install the plugin in these agent hosts? (space selects, enter confirms)")
			.NotRequired()
			.AddChoices(installedHosts);
		foreach (var host in installedHosts)
		{
			prompt.Select(host);
		}

		return AnsiConsole.Prompt(prompt);
	}
}
