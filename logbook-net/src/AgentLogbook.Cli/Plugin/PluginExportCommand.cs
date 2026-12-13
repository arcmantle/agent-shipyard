using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>
/// <c>plugin export</c> writes the plugin into a git repository: the folder <c>plugins/agent-logbook</c> and the marketplace files of Claude Code,
/// GitHub Copilot and Codex at the root. It uses the release version, so a development build writes the same files. <c>--check</c> writes nothing and fails
/// when a committed file differs from the generated one.
/// </summary>
internal sealed class PluginExportCommand : EntityCommand
{
	public const string Name = "plugin export";

	public override CommandSpec Spec { get; } = new(
		Name,
		"Write the Agent Logbook plugin into a git repository, or check that the files there are current.",
		["agent-logbook plugin export [--repo <folder>] [--check]"],
		Options:
		[
			new OptionSpec("--repo <folder>", "The root of the git repository. Defaults to the nearest folder above the current folder that holds .git."),
			new OptionSpec("--check", "Write nothing. Fail with exit code 1 and list the files that differ from the generated ones."),
		],
		Examples: ["agent-logbook plugin export", "agent-logbook plugin export --repo ~/src/agent-issues", "agent-logbook plugin export --check --json"],
		Notes:
		[
			"Writes plugins/agent-logbook and the marketplace files .claude-plugin/marketplace.json, .github/plugin/marketplace.json and .agents/plugins/marketplace.json.",
			"Users install from the repository with the plugin commands of their host. The files carry the release version of the tool.",
			"Run the command after you change a skill, an agent or the tool version, and commit the result. CI runs it with --check.",
		],
		Output: new OutputSpec(
			Human: ["The repository, the plugin version, and whether files changed"],
			Json: ["command", "repository", "version", "changed", "written", "removed", "differences"]));

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var runtime = invocation.Runtime;
		try
		{
			var root = Option(invocation, "--repo") is { } given
				? Path.GetFullPath(given, runtime.WorkingDirectory)
				: FindRepositoryRoot(runtime.WorkingDirectory) ?? throw new CommandInputException("No git repository found above the current folder. Use --repo <folder>.");
			if (!Directory.Exists(root))
			{
				throw new CommandInputException($"The folder '{root}' does not exist.");
			}

			var package = PluginPackage.Create(CliApp.ReleaseVersion);
			if (invocation.Parse.GetValue<bool>("--check"))
			{
				var differences = PluginRepository.Differences(package, root);
				if (differences.Count > 0)
				{
					return Task.FromResult(CliStore.Fail(
						invocation,
						Name,
						$"The plugin files in {root} are not current: {string.Join(", ", differences)}. Run 'agent-logbook plugin export' and commit the result."));
				}

				PrintInline(invocation, new ExportOutput("plugin-export", root, package.Version, false, 0, 0, []), $"The plugin files {package.Version} in {root} are current.");
				return Task.FromResult(0);
			}

			var result = PluginRepository.Write(package, root);
			PrintInline(
				invocation,
				new ExportOutput("plugin-export", result.Root, result.Version, result.Changed, result.Written, result.Removed, []),
				result.Changed ? $"Wrote the Agent Logbook plugin {result.Version} into {result.Root}." : $"The plugin files {result.Version} in {result.Root} are up to date.");
			return Task.FromResult(0);
		}
		catch (Exception exception) when (exception is InstructionException or IOException or UnauthorizedAccessException)
		{
			return Task.FromResult(CliStore.Fail(invocation, Name, exception.Message));
		}
	}

	private static string? FindRepositoryRoot(string start)
	{
		for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
		{
			if (Directory.Exists(Path.Combine(folder.FullName, ".git")) || File.Exists(Path.Combine(folder.FullName, ".git")))
			{
				return folder.FullName;
			}
		}

		return null;
	}

	internal sealed record ExportOutput(string Command, string Repository, string Version, bool Changed, int Written, int Removed, IReadOnlyList<string> Differences);
}
