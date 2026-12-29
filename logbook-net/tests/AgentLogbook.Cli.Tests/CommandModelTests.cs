using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Tests;

public class CommandModelTests
{
	[Test]
	public async Task The_tree_has_the_root_and_one_node_for_each_registered_command()
	{
		var model = CommandModel.Walk(CliApp.Catalog.Root);

		await Assert.That(model.Select(command => command.Id)).IsEquivalentTo(
			["cli:(default)", "cli:tenant", "cli:tenant list", "cli:tenant create", "cli:tenant register", "cli:tenant archive", "cli:tenant reenable", "cli:tenant update", "cli:tenant copy", "cli:member", "cli:member list", "cli:member add", "cli:member role", "cli:member remove", "cli:user", "cli:user list", "cli:project", "cli:project add", "cli:project bind", "cli:project list", "cli:project remove", "cli:project delete", "cli:project move-initiative", "cli:project block", "cli:project unblock", "cli:project settings", "cli:project settings show", "cli:project settings asana", "cli:project settings asana set", "cli:project settings asana clear", "cli:settings", "cli:settings get", "cli:settings set", "cli:backup", "cli:backup git", "cli:backup git set", "cli:backup git status", "cli:init", "cli:current-tenant", "cli:auth", "cli:auth list", "cli:auth login", "cli:auth logout", "cli:auth status", "cli:auth switch", "cli:asana", "cli:asana token", "cli:asana token set", "cli:asana token status", "cli:asana token clear", "cli:asana boards", "cli:asana columns", "cli:asana link", "cli:asana relink", "cli:asana show", "cli:asana unlink", "cli:asana preview", "cli:asana push", "cli:asana push-to-board", "cli:cloud", "cli:cloud migrate", "cli:import-legacy", "cli:export", "cli:import", "cli:sql", "cli:start", "cli:stop", "cli:status", "cli:kanban", "cli:orchestration", "cli:orchestration list", "cli:orchestration stop", "cli:plugin", "cli:plugin install", "cli:plugin export", "cli:instruction", "cli:instruction propose", "cli:help", "cli:schema", "cli:capabilities"]);
		await Assert.That(model.Where(command => command.Path.Count == 1).Select(command => command.Id))
			.IsEquivalentTo(CliApp.Catalog.Specs.Select(spec => $"cli:{spec.Name.Split(' ')[0]}").Distinct());
	}

	[Test]
	public async Task Every_command_declares_the_json_pretty_and_help_options()
	{
		foreach (var command in CommandModel.Walk(CliApp.Catalog.Root))
		{
			var names = command.Options.SelectMany(option => option.Names).ToList();
			await Assert.That(names).Contains("--json").And.Contains("--pretty").And.Contains("--as-user").And.Contains("--login").And.Contains("--help").And.Contains("-h");
			await Assert.That(names.Count(name => name == "--login")).IsEqualTo(1);
		}
	}

	[Test]
	public async Task The_help_command_declares_its_optional_command_argument()
	{
		var help = CommandModel.Walk(CliApp.Catalog.Root).Single(command => command.Id == "cli:help");
		var argument = help.Arguments.Single();

		await Assert.That(argument.Names).IsEquivalentTo(["command"]);
		await Assert.That(argument.MinimumValues).IsEqualTo(0);
		await Assert.That(argument.Required).IsFalse();
	}
}
