using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Tests;

public class CommandModelTests
{
	[Test]
	public async Task The_tree_has_the_root_and_one_node_for_each_registered_command()
	{
		var model = CommandModel.Walk(CliApp.Catalog.Root);

		await Assert.That(model.Select(command => command.Id)).IsEquivalentTo(
			["cli:(default)", "cli:project-identity", "cli:project", "cli:project add", "cli:project list", "cli:project remove", "cli:project block", "cli:project unblock", "cli:settings", "cli:settings get", "cli:settings set", "cli:init", "cli:instruction", "cli:instruction retrieve", "cli:instruction preview", "cli:instruction list", "cli:instruction read", "cli:instruction compare", "cli:instruction dependencies", "cli:instruction history", "cli:instruction revision", "cli:instruction save", "cli:instruction commit", "cli:instruction restore", "cli:instruction reset", "cli:instruction reset-all", "cli:instruction reset-inspect", "cli:instruction reset-all-inspect", "cli:instruction fragment", "cli:instruction fragment create", "cli:instruction fragment remove", "cli:current-tenant", "cli:list-tenants", "cli:delete-tenant", "cli:rename-tenant", "cli:auth", "cli:auth list", "cli:auth login", "cli:auth logout", "cli:auth status", "cli:auth switch", "cli:cloud", "cli:cloud migrate", "cli:import-legacy", "cli:export", "cli:import", "cli:sql", "cli:backfill-bodies", "cli:start", "cli:stop", "cli:status", "cli:kanban", "cli:plugin", "cli:plugin install", "cli:plugin export", "cli:help", "cli:schema", "cli:capabilities"]);
		await Assert.That(model.Where(command => command.Path.Count == 1).Select(command => command.Id))
			.IsEquivalentTo(CliApp.Catalog.Specs.Select(spec => $"cli:{spec.Name.Split(' ')[0]}").Distinct());
	}

	[Test]
	public async Task Every_command_declares_the_json_pretty_and_help_options()
	{
		foreach (var command in CommandModel.Walk(CliApp.Catalog.Root))
		{
			var names = command.Options.SelectMany(option => option.Names).ToList();
			await Assert.That(names).Contains("--json").And.Contains("--pretty").And.Contains("--help").And.Contains("-h");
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
