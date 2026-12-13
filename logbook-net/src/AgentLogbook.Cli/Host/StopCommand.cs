using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Host;

/// <summary><c>agent-logbook stop</c> ends the Local API host, and with it the live site. Active requests finish first.</summary>
public sealed class StopCommand : ICliCommand
{
	public const string Name = "stop";

	public CommandSpec Spec { get; } = new(
		Name,
		"Stop the Local API host and the live site.",
		["agent-logbook stop"],
		Examples: ["agent-logbook stop", "agent-logbook stop --json"],
		Notes:
		[
			"stop lets active requests finish, then ends the host. It succeeds when no host runs. It refuses, and touches nothing, when a live process that is not the host holds the discovery file.",
		],
		Output: new OutputSpec(
			Human: ["Stopped the Local API host (process <processId>).", "No Local API host is running."],
			Json: ["command", "state", "url", "port", "processId", "toolVersion", "startedAt", "reason", "stoppedProcessId", "started"]));

	public int Run(CliInvocation invocation) => RunAsync(invocation, CancellationToken.None).GetAwaiter().GetResult();

	internal static async Task<int> RunAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			var stopped = await LocalApiHostControl.StopAsync(folder, cancellationToken: cancellationToken);
			var human = stopped.Stopped is { } host
				? $"Stopped the Local API host (process {host.ProcessId})."
				: stopped.Note is null ? "No Local API host is running." : $"No Local API host is running. {stopped.Note}";
			HostOutput.Print(invocation, HostOutput.From(Name, LocalApiHostState.Stopped, null, stopped.Note, stopped.Stopped?.ProcessId), human);
			return 0;
		}
		catch (Exception exception) when (exception is LocalApiHostControlException or LocalApiUnavailableException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
	}
}
