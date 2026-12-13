using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Settings;

internal sealed record SettingView(string Name, string Value);

internal sealed record SettingsGetOutput(string Command, IReadOnlyList<SettingView> Settings);

/// <summary>The help text of the user setting commands: settings get and settings set.</summary>
internal static class SettingsSpecs
{
	public static CommandSpec Get { get; } = new(
		"settings get",
		"Show one user setting, or all of them.",
		["alog settings get [name]"],
		Positionals: [new PositionalSpec("name", "The setting name. Omit it to list every setting.", Required: false)],
		Examples: ["alog settings get", "alog settings get skillImprovement --json"],
		Notes:
		[
			"The settings belong to the user and apply to every project. They are in user-settings.json in the Logbook folder of the Shipyard data folder.",
			"skillImprovement: when on (the default), an agent that performed a skill reviews the run and saves a small improvement of that skill as a personal instruction override. Every change keeps its revision history.",
		],
		Output: new OutputSpec(
			Human: ["One line for each setting: name and value (on or off)"],
			Json: ["command", "settings"]));

	public static CommandSpec Set { get; } = new(
		"settings set",
		"Change one user setting.",
		["alog settings set <name> <on|off>"],
		Positionals:
		[
			new PositionalSpec("name", "The setting name.", Required: true),
			new PositionalSpec("value", "on or off.", Required: true),
		],
		Examples: ["alog settings set skillImprovement off", "alog settings set skillImprovement on"],
		Notes: ["A setting that was never set has its default value."],
		Output: new OutputSpec(
			Human: ["The setting and its new value"],
			Json: ["command", "settings"]));
}

internal abstract class SettingsCommand : EntityCommand
{
	protected static UserSettings Open(CliInvocation invocation) =>
		new(ShipyardLogbookFolder.Resolve(invocation.Runtime.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

	protected static IReadOnlyList<SettingView> All(UserSettings settings) => [.. UserSettings.Names.Select(name => new SettingView(name, settings.Get(name)))];

	protected static string Describe(IReadOnlyList<SettingView> settings) => string.Join('\n', settings.Select(setting => $"{setting.Name}: {setting.Value}"));
}

internal sealed class SettingsGetCommand : SettingsCommand
{
	public override CommandSpec Spec => SettingsSpecs.Get;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var settings = Open(invocation);
		var all = All(settings);
		var shown = invocation.Positionals.Count > 0 && invocation.Positionals[0].Length > 0
				? [new SettingView(UserSettings.CanonicalName(invocation.Positionals[0]), settings.Get(invocation.Positionals[0]))]
			: all;
		PrintInline(invocation, new SettingsGetOutput("settings-get", shown), Describe(shown));
		return Task.FromResult(0);
	}
}

internal sealed class SettingsSetCommand : SettingsCommand
{
	public override CommandSpec Spec => SettingsSpecs.Set;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, "alog settings set <name> <on|off>");
		if (invocation.Positionals.Count < 2 || invocation.Positionals[1].Length == 0)
		{
			throw new CommandInputException("Usage: alog settings set <name> <on|off>");
		}

		var settings = Open(invocation);
		settings.Set(name, invocation.Positionals[1]);

		var all = All(settings);
		PrintInline(invocation, new SettingsGetOutput("settings-set", all), Describe(all));
		return Task.FromResult(0);
	}
}
