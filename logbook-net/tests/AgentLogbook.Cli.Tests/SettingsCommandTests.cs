using AgentLogbook.Cli;

namespace AgentLogbook.Cli.Tests;

public class SettingsCommandTests
{
	private static (int Exit, string Out, string Err) Run(string home, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, home, name => name == "AGENT_SHIPYARD_HOME" ? home : null);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task Skill_improvement_is_on_until_the_user_turns_it_off_and_it_can_be_turned_on_again()
	{
		var home = Directory.CreateTempSubdirectory("logbook-settings-").FullName;
		try
		{
			await Assert.That(Run(home, "settings", "get", "skillImprovement").Out).IsEqualTo("skillImprovement: on\n");
			await Assert.That(Run(home, "settings", "set", "skillImprovement", "off").Out).IsEqualTo("skillImprovement: off\n");
			await Assert.That(Run(home, "settings", "get", "skillImprovement", "--json").Out).Contains("\"value\":\"off\"");
			await Assert.That(File.ReadAllText(Path.Combine(home, "logbook", "user-settings.json"))).Contains("\"skillImprovement\": false");
			await Assert.That(Run(home, "settings", "set", "skillImprovement", "on").Out).IsEqualTo("skillImprovement: on\n");
			await Assert.That(Run(home, "settings", "get").Out).IsEqualTo("skillImprovement: on\n");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_write_keeps_a_setting_that_this_release_does_not_know_and_get_prints_the_canonical_name()
	{
		var home = Directory.CreateTempSubdirectory("logbook-settings-").FullName;
		try
		{
			Directory.CreateDirectory(Path.Combine(home, "logbook"));
			var file = Path.Combine(home, "logbook", "user-settings.json");
			File.WriteAllText(file, "{\"futureSetting\": 7}");

			await Assert.That(Run(home, "settings", "set", "SKILLIMPROVEMENT", "off").Out).IsEqualTo("skillImprovement: off\n");
			await Assert.That(Run(home, "settings", "get", "skillimprovement", "--json").Out).Contains("\"name\":\"skillImprovement\"");

			var stored = File.ReadAllText(file);
			await Assert.That(stored).Contains("\"futureSetting\": 7");
			await Assert.That(stored).Contains("\"skillImprovement\": false");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	[Arguments("settings get nothing", "There is no setting \"nothing\"")]
	[Arguments("settings set skillImprovement maybe", "The value \"maybe\" is not valid. Use on or off.")]
	[Arguments("settings set skillImprovement", "Usage: alog settings set <name> <on|off>")]
	public async Task A_wrong_name_or_value_fails_with_a_message_and_changes_nothing(string command, string message)
	{
		var home = Directory.CreateTempSubdirectory("logbook-settings-").FullName;
		try
		{
			var (exit, output, error) = Run(home, command.Split(' '));

			await Assert.That(exit).IsNotEqualTo(0);
			await Assert.That(output).IsEmpty();
			await Assert.That(error).Contains(message);
			await Assert.That(File.Exists(Path.Combine(home, "logbook", "user-settings.json"))).IsFalse();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_broken_settings_file_is_reported_and_never_replaced()
	{
		var home = Directory.CreateTempSubdirectory("logbook-settings-").FullName;
		try
		{
			Directory.CreateDirectory(Path.Combine(home, "logbook"));
			var file = Path.Combine(home, "logbook", "user-settings.json");
			File.WriteAllText(file, "{ not json");

			var (exit, _, error) = Run(home, "settings", "set", "skillImprovement", "off");

			await Assert.That(exit).IsNotEqualTo(0);
			await Assert.That(error).Contains("cannot be read");
			await Assert.That(File.ReadAllText(file)).IsEqualTo("{ not json");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}
}
