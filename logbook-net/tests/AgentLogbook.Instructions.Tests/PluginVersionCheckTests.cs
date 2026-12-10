namespace AgentLogbook.Instructions.Tests;

public class PluginVersionCheckTests
{
	[Test]
	public async Task A_plugin_of_another_version_gives_a_warning_and_the_folder_is_not_changed()
	{
		var folder = Directory.CreateTempSubdirectory("agent-logbook-version-").FullName;
		try
		{
			PluginInstaller.Install(PluginPackage.Create("1.0.0"), folder);
			var before = File.ReadAllText(Path.Combine(folder, "plugin.json"));

			var warning = PluginVersionCheck.Warning(folder, "2.0.0");

			await Assert.That(warning).Contains("version 1.0.0").And.Contains("version 2.0.0").And.Contains("plugin install");
			await Assert.That(File.ReadAllText(Path.Combine(folder, "plugin.json"))).IsEqualTo(before);
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	[Test]
	public async Task An_equal_version_a_missing_folder_and_a_foreign_manifest_give_no_warning()
	{
		var folder = Directory.CreateTempSubdirectory("agent-logbook-version-").FullName;
		try
		{
			var foreign = Path.Combine(folder, "foreign");
			Directory.CreateDirectory(foreign);
			File.WriteAllText(Path.Combine(foreign, "plugin.json"), """{"name":"other","version":"9.9.9"}""");
			PluginInstaller.Install(PluginPackage.Create("1.0.0"), Path.Combine(folder, "own"));

			await Assert.That(PluginVersionCheck.Warning(Path.Combine(folder, "own"), "1.0.0")).IsNull();
			await Assert.That(PluginVersionCheck.Warning(Path.Combine(folder, "missing"), "1.0.0")).IsNull();
			await Assert.That(PluginVersionCheck.Warning(foreign, "1.0.0")).IsNull();
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}
}
