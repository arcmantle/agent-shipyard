namespace AgentLogbook.Cli.Tests;

public partial class PluginHostOptionTests
{
	[Test]
	public async Task A_bad_vscode_settings_file_fails_before_the_host_command_runs()
	{
		var home = NewHome();
		try
		{
			var settings = Path.Combine(home, "settings.json");
			File.WriteAllText(settings, "{ not json");
			var runner = new FakeHostRunner();

			var (exit, _, error) = Run(runner, home, "plugin", "install", "--host", "claude", "--vscode-settings", settings);

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(error).Contains("not valid JSON");
			await Assert.That(runner.Calls).IsEmpty();
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_vscode_settings_file_with_a_byte_order_mark_is_accepted()
	{
		var home = NewHome();
		try
		{
			var settings = Path.Combine(home, "settings.json");
			File.WriteAllText(settings, "{ \"editor.fontSize\": 14 }", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

			var (exit, _, _) = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode-settings", settings);

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(File.ReadAllText(settings)).Contains("chat.pluginLocations");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_linked_vscode_settings_file_keeps_its_link()
	{
		var home = NewHome();
		try
		{
			var real = Path.Combine(home, "dotfiles-settings.json");
			var link = Path.Combine(home, "settings.json");
			File.WriteAllText(real, "{}");
			File.CreateSymbolicLink(link, real);

			var (exit, _, _) = Run(new FakeHostRunner(), home, "plugin", "install", "--vscode-settings", link);

			await Assert.That(exit).IsEqualTo(0);
			await Assert.That(new FileInfo(link).LinkTarget).IsNotNull();
			await Assert.That(File.ReadAllText(real)).Contains("chat.pluginLocations");
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}
}
