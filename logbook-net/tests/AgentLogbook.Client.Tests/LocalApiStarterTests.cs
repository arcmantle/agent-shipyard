using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Client.Tests;

public class LocalApiStarterTests
{
	private static ShipyardLogbookFolder NewFolder()
	{
		var home = Directory.CreateTempSubdirectory("starter-").FullName;
		return ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home);
	}

	[Test]
	public async Task The_Windows_start_runs_the_host_in_a_hidden_command_shell_that_writes_the_log_file()
	{
		var folder = NewFolder();
		var launch = new LocalApiLaunch(@"C:\Program Files\dotnet\dotnet.exe", [@"C:\tools\host dir\AgentLogbook.LocalHost.dll", "start", "--foreground"]);

		var info = LocalApiStarter.WindowsStartInfo(folder, launch);

		await Assert.That(info.FileName).IsEqualTo("cmd.exe");
		await Assert.That(info.CreateNoWindow).IsTrue();
		await Assert.That(info.Arguments).IsEqualTo(
			"/d /s /c \"\"C:\\Program Files\\dotnet\\dotnet.exe\" \"C:\\tools\\host dir\\AgentLogbook.LocalHost.dll\" \"start\" \"--foreground\" >> \"" + folder.LogFile + "\" 2>&1 < NUL\"");
	}

	[Test]
	[Arguments("C:\\a\"b\\host.dll")]
	[Arguments("C:\\%PATH%\\host.dll")]
	[Arguments("C:\\a\nb\\host.dll")]
	public async Task The_Windows_start_refuses_a_value_that_the_command_shell_would_read_differently(string argument)
	{
		var launch = new LocalApiLaunch("dotnet.exe", [argument]);

		await Assert.That(() => LocalApiStarter.WindowsStartInfo(NewFolder(), launch)).Throws<LocalApiUnavailableException>();
	}
}
