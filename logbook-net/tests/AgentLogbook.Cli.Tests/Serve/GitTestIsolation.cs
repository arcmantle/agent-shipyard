namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// Makes every git process that a test of this assembly starts (also the one that the CLI starts by itself) ignore the git config of the user and of the system:
/// no credential helper (so the keychain is never called), no prompt, no network askpass. The values are set on the test process, and git processes inherit them.
/// </summary>
internal static class GitTestIsolation
{
	public static void Apply()
	{
		var home = Path.Combine(Path.GetTempPath(), "logbook-git-isolated-home");
		Directory.CreateDirectory(home);
		foreach (var (name, value) in new Dictionary<string, string>
		{
			["GIT_CONFIG_NOSYSTEM"] = "1",
			["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
			["GIT_CONFIG_COUNT"] = "1",
			["GIT_CONFIG_KEY_0"] = "credential.helper",
			["GIT_CONFIG_VALUE_0"] = string.Empty,
			["GIT_TERMINAL_PROMPT"] = "0",
			["GCM_INTERACTIVE"] = "never",
			["GIT_ASKPASS"] = "echo",
			["SSH_ASKPASS"] = "echo",
			["XDG_CONFIG_HOME"] = Path.Combine(home, "xdg"),
		})
		{
			Environment.SetEnvironmentVariable(name, value);
		}
	}
}
