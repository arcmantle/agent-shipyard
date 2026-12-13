using System.Globalization;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Client;
using AgentLogbook.Core.LocalApi;

namespace AgentLogbook.Cli.Host;

/// <summary>The JSON that <c>start</c>, <c>stop</c> and <c>status</c> print, and the one human line that describes a running host.</summary>
internal sealed record HostOutput(
	string Command,
	string State,
	string? Url,
	int? Port,
	int? ProcessId,
	string? ToolVersion,
	string? StartedAt,
	string? Reason,
	int? StoppedProcessId,
	bool? Started)
{
	public static string StateName(LocalApiHostState state) => state switch
	{
		LocalApiHostState.Running => "running",
		LocalApiHostState.Stale => "stale",
		LocalApiHostState.Stopping => "stopping",
		_ => "stopped",
	};

	public static HostOutput From(string command, LocalApiHostState state, LocalApiDiscovery? discovery, string? reason = null, int? stoppedProcessId = null, bool? started = null) =>
		new(
			command,
			StateName(state),
			discovery?.Url,
			discovery?.Port,
			discovery?.ProcessId,
			discovery?.ToolVersion,
			discovery?.StartedAt.ToString("O", CultureInfo.InvariantCulture),
			reason,
			stoppedProcessId,
			started);

	/// <summary>The host as aligned lines. The version shows only the start of a development hash, and the start time is local with its age.</summary>
	public static string Running(LocalApiDiscovery host, string title = "Local API host: running") =>
		string.Join(
			'\n',
			title,
			$"  URL      {host.Url}",
			$"  Site     {host.Url}",
			$"  Process  {host.ProcessId}",
			$"  Version  {ShortVersion(host.ToolVersion)}",
			$"  Started  {host.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} ({Age(DateTimeOffset.UtcNow - host.StartedAt)})");

	private static string ShortVersion(string version)
	{
		var marker = version.IndexOf("-dev.", StringComparison.Ordinal);
		return marker >= 0 && version.Length > marker + 5 + 12 ? version[..(marker + 5 + 12)] : version;
	}

	private static string Age(TimeSpan age) => age switch
	{
		{ TotalSeconds: < 60 } => "just now",
		{ TotalMinutes: < 60 } => $"{(int)age.TotalMinutes} min ago",
		{ TotalHours: < 48 } => $"{(int)age.TotalHours} h ago",
		_ => $"{(int)age.TotalDays} days ago",
	};

	public static void Print(CliInvocation invocation, HostOutput payload, string human) =>
		HumanConsole.Emit(invocation.Runtime.Stdout, invocation.Json, () => CliJson.Serialize(payload, invocation.Pretty), () => human);
}
