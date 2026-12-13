using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Host;

/// <summary><c>agent-logbook status</c> shows whether the Local API host runs. It never starts a host.</summary>
public sealed class StatusCommand : ICliCommand
{
	public const string Name = "status";

	public CommandSpec Spec { get; } = new(
		Name,
		"Show whether the Local API host and the live site run.",
		["agent-logbook status"],
		Examples: ["agent-logbook status", "agent-logbook status --json"],
		Notes:
		[
			"status reads the discovery file and asks the host who it is. It never starts a host. It exits with 0 for a running, stopping or stopped host and with 1 for a stale state.",
		],
		Output: new OutputSpec(
			Human: ["Local API host: running, then the URL, site, process, version and start time on aligned lines.", "No Local API host is running."],
			Json: ["command", "state", "url", "port", "processId", "toolVersion", "startedAt", "reason", "stoppedProcessId", "started"]));

	public int Run(CliInvocation invocation) => RunAsync(invocation, CancellationToken.None).GetAwaiter().GetResult();

	internal static async Task<int> RunAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			var status = await LocalApiHostControl.InspectAsync(folder, cancellationToken: cancellationToken);
			HostOutput.Print(invocation, HostOutput.From(Name, status.State, status.Discovery, status.Reason), Human(status));
			return status.State == LocalApiHostState.Stale ? 1 : 0;
		}
		catch (Exception exception) when (exception is LocalApiHostControlException or LocalApiUnavailableException or ShipyardDataFolderException)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
	}

	private static string Human(LocalApiHostStatus status) => status.State switch
	{
		LocalApiHostState.Running => HostOutput.Running(status.Discovery!),
		LocalApiHostState.Stopping => $"The Local API host is stopping. {status.Reason}",
		LocalApiHostState.Stale => $"The Local API host state is stale. {status.Reason}",
		_ => "No Local API host is running. Start it with 'agent-logbook start'.",
	};
}
