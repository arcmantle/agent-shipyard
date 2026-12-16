using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;

namespace AgentLogbook.Cli.Entities;

internal sealed record SqlOutput(IReadOnlyList<JsonElement> Rows);

/// <summary>The help text of the sql command.</summary>
internal static class SqlSpecs
{
	public static CommandSpec Sql { get; } = new(
		"sql",
		"Run a read-only SQL query against the active local PostgreSQL database.",
		["alog sql <statement> [--tenant <name>]"],
		Positionals: [new PositionalSpec("statement", "The SQL statement to run. Quote the statement in the shell.", Required: true)],
		Options: [new OptionSpec("--tenant <name>", "Target this registered local tenant instead of the default tenant.")],
		Examples: ["alog sql \"SELECT id, title FROM entities\" --json"],
		Notes:
		[
			"This command is available only when the active saved login is local and the Local API host runs in local no-auth mode.",
			"The query runs through the direct query endpoint of the Local API host, in a read-only PostgreSQL transaction.",
		],
		Output: new OutputSpec(
			Human: ["A JSON array of result rows."],
			Json: ["An object with a rows array."]));
}

/// <summary>
/// Runs one read-only statement through <c>POST /direct-query</c> of the Local API host. A deployment host has no such endpoint, so the command
/// fails there with a message that names the rule.
/// </summary>
internal sealed class SqlCommand : EntityCommand
{
	public override CommandSpec Spec => SqlSpecs.Sql;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var statement = RequirePositional(invocation, "sql <statement>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken, tenant: Option(invocation, "--tenant"));
		var rows = await store.DirectQueryAsync(statement, cancellationToken);
		Print(invocation, new SqlOutput(rows), CliJson.Serialize(rows, pretty: true, keepNulls: true));
		return 0;
	}
}
