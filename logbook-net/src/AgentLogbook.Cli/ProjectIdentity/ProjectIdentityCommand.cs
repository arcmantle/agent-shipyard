using AgentLogbook.Cli.Rendering;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Core.ProjectIdentity;

namespace AgentLogbook.Cli.ProjectIdentity;

/// <summary>The <c>project-identity</c> command. It reads the project map only and starts no API host.</summary>
public sealed class ProjectIdentityCommand : ICliCommand
{
	public const string Name = "project-identity";

	public CommandSpec Spec { get; } = new(
		Name,
		"Show the project of the current folder and where the answer came from.",
		["agent-logbook project-identity"],
		Examples: ["agent-logbook project-identity", "agent-logbook project-identity --json"],
		Notes:
		[
			"The order is: the --project option, the AGENT_SHIPYARD_PROJECT_IDENTITY variable, then the project map (see \"agent-logbook project list\").",
			"A folder that none of these names has no project. The command stops with an error, and never guesses a name.",
		],
		Output: new OutputSpec(
			Human: ["Project, source, and the folder of the map that matched"],
			Json: ["command", "identity", "source", "path"]));

	public int Run(CliInvocation invocation)
	{
		var runtime = invocation.Runtime;
		ProjectIdentityResolution resolution;
		try
		{
			resolution = ProjectIdentityResolver.Resolve(runtime.WorkingDirectory, runtime.GetEnvironmentVariable, runtime.ProjectIdentity);
		}
		catch (Exception exception) when (exception is ProjectNotRegisteredException or ProjectMapException)
		{
			HumanConsole.Emit(
				runtime.Stderr,
				invocation.Json,
				() => CliJson.Serialize(new CliStoreError(exception.Message), pretty: false),
				() => $"{AgentLogbook.Cli.CliApp.CommandName} {Name}: {exception.Message}");
			return 1;
		}

		HumanConsole.Emit(
			runtime.Stdout,
			invocation.Json,
			() => CliJson.Serialize(new ProjectIdentityOutput(Name, resolution.Identity, resolution.SourceName, resolution.MatchedPath), invocation.Pretty, keepNulls: true),
			() => $"Project: {resolution.Identity}\nSource: {resolution.SourceName}" + (resolution.MatchedPath is null ? string.Empty : $"\nMatched folder: {resolution.MatchedPath}"));
		return 0;
	}

	internal sealed record ProjectIdentityOutput(string Command, string Identity, string Source, string? Path);

	internal sealed record CliStoreError(string Error);
}
