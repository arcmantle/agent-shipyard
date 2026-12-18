using AgentLogbook.Core.Processes;

namespace AgentLogbook.Core.Tests.Processes;

/// <summary>Tests <see cref="ProcessRunner"/> command resolution, start info construction, and POSIX process execution.</summary>
public class ProcessRunnerTests
{
	private static readonly ProcessRunner Runner = new();

	private static ProcessRequest Sh(string script, string? directory = null, IReadOnlyDictionary<string, string?>? environment = null, TimeSpan? timeout = null) =>
		new("sh", ["-c", script], directory, environment, timeout);

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task Runs_in_the_given_directory_with_the_given_environment()
	{
		var directory = Directory.CreateTempSubdirectory().FullName;
		try
		{
			var result = await Runner.RunAsync(
				Sh("pwd -P; echo \"$GIT_TERMINAL_PROMPT\"", directory, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" }),
				CancellationToken.None);

			await Assert.That(result.ExitCode).IsEqualTo(0);
			await Assert.That(result.TimedOut).IsFalse();
			var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
			await Assert.That(Path.GetFileName(lines[0])).IsEqualTo(Path.GetFileName(directory));
			await Assert.That(lines[1]).IsEqualTo("0");
		}
		finally
		{
			Directory.Delete(directory);
		}
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task Returns_exit_code_and_error_output()
	{
		var result = await Runner.RunAsync(Sh("echo bad >&2; exit 3"), CancellationToken.None);

		await Assert.That(result.ExitCode).IsEqualTo(3);
		await Assert.That(result.Error.Trim()).IsEqualTo("bad");
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task Kills_a_process_that_passes_its_timeout_and_reports_it()
	{
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var result = await Runner.RunAsync(Sh("sleep 30", timeout: TimeSpan.FromMilliseconds(300)), CancellationToken.None);

		await Assert.That(result.TimedOut).IsTrue();
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task Kills_the_process_when_the_token_is_cancelled()
	{
		using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
		var watch = System.Diagnostics.Stopwatch.StartNew();

		await Assert.That(async () => await Runner.RunAsync(Sh("sleep 30"), cancel.Token)).Throws<OperationCanceledException>();
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task The_timeout_also_applies_when_a_child_holds_the_pipes_after_the_process_ends()
	{
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var result = await Runner.RunAsync(Sh("sleep 30 & echo hi", timeout: TimeSpan.FromMilliseconds(500)), CancellationToken.None);

		await Assert.That(result.TimedOut).IsTrue();
		await Assert.That(result.Output.Trim()).IsEqualTo("hi");
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task The_cancel_also_applies_when_a_child_holds_the_pipes_after_the_process_ends()
	{
		using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
		var watch = System.Diagnostics.Stopwatch.StartNew();

		await Assert.That(async () => await Runner.RunAsync(Sh("sleep 30 & echo hi"), cancel.Token)).Throws<OperationCanceledException>();
		await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task A_process_that_ends_before_the_timeout_keeps_its_exit_code()
	{
		var result = await Runner.RunAsync(Sh("exit 7", timeout: TimeSpan.FromSeconds(30)), CancellationToken.None);

		await Assert.That(result.ExitCode).IsEqualTo(7);
		await Assert.That(result.TimedOut).IsFalse();
	}

	[Test]
	[ExcludeOn(TUnit.Core.Enums.OS.Windows)]
	public async Task A_missing_program_throws_a_start_exception()
	{
		await Assert.That(async () => await Runner.RunAsync(new ProcessRequest("alog-no-such-program", []), CancellationToken.None))
			.Throws<ProcessStartException>();
	}

	[Test]
	public async Task Windows_FindOnPath_skips_extensionless_shims_and_resolves_explicit_extensions()
	{
		var root = Directory.CreateTempSubdirectory("agent-logbook-runner-path-").FullName;
		var first = Path.Combine(root, "posix-bin");
		var second = Path.Combine(root, "win-bin");
		Directory.CreateDirectory(first);
		Directory.CreateDirectory(second);
		try
		{
			await File.WriteAllTextAsync(Path.Combine(first, "claude"), "#!/bin/sh\n");
			var cmdPath = Path.Combine(second, "claude.cmd");
			await File.WriteAllTextAsync(cmdPath, "@echo off\r\n");

			await Assert.That(ProcessRunner.FindOnPath("claude", first, isWindows: true)).IsNull();
			await Assert.That(ProcessRunner.FindOnPath("claude", $"\"{first}\";\"{second}\"", isWindows: true)).IsEqualTo(cmdPath);
			await Assert.That(ProcessRunner.FindOnPath("claude.cmd", $"\"{first}\";\"{second}\"", isWindows: true)).IsEqualTo(cmdPath);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	[Arguments("claude.cmd")]
	[Arguments("codex.bat")]
	public async Task Windows_CreateStartInfo_wraps_cmd_and_bat_via_ComSpec_with_spaces_and_metacharacters(string fileName)
	{
		var root = Directory.CreateTempSubdirectory("agent-logbook-runner-cmd-").FullName;
		var bin = Path.Combine(root, "Jane Doe & Co (x86)");
		Directory.CreateDirectory(bin);
		try
		{
			var batchPath = Path.Combine(bin, fileName);
			await File.WriteAllTextAsync(batchPath, "@echo off\r\n");
			var commandName = Path.GetFileNameWithoutExtension(fileName);
			var pluginFolder = @"C:\Users\Jane Doe\logbook\plugin\";
			var request = new ProcessRequest(
				commandName,
				["plugin", "marketplace", "add", pluginFolder, @"a&b|c<d>e(f)^g", @"say ""hi"" & %PATH% !VAR!", string.Empty]);

			var info = ProcessRunner.CreateStartInfo(
				request,
				isWindows: true,
				name => name switch
				{
					"PATH" => $"\"{bin}\"",
					"ComSpec" => @"C:\Windows\System32\cmd.exe",
					_ => null,
				});

			await Assert.That(info.FileName).IsEqualTo(@"C:\Windows\System32\cmd.exe");
			await Assert.That(info.UseShellExecute).IsFalse();
			await Assert.That(info.CreateNoWindow).IsTrue();
			await Assert.That(info.ArgumentList).IsEmpty();
			await Assert.That(info.Arguments).IsEqualTo(
				$"/d /s /c \"\"{batchPath}\" plugin marketplace add \"C:\\Users\\Jane Doe\\logbook\\plugin\\\\\" \"a&b|c<d>e(f)^g\" \"say \"\\^\"\"hi\"\\^\"\" & \"^%\"PATH\"^%\" \"^!\"VAR\"^! \"\"\"");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Windows_CreateStartInfo_falls_back_to_cmd_exe_when_ComSpec_is_missing_and_runs_exe_directly()
	{
		var root = Directory.CreateTempSubdirectory("agent-logbook-runner-exe-").FullName;
		var bin = Path.Combine(root, "Host Tools");
		Directory.CreateDirectory(bin);
		try
		{
			var batPath = Path.Combine(bin, "tool.bat");
			var exePath = Path.Combine(bin, "copilot.exe");
			await File.WriteAllTextAsync(batPath, "@echo off\r\n");
			await File.WriteAllTextAsync(exePath, string.Empty);

			var batInfo = ProcessRunner.CreateStartInfo(
				new ProcessRequest("tool", [@"C:\Users\Jane Doe\file.txt"]),
				isWindows: true,
				name => name == "PATH" ? $"\"{bin}\"" : null);

			await Assert.That(batInfo.FileName).IsEqualTo("cmd.exe");
			await Assert.That(batInfo.ArgumentList).IsEmpty();
			await Assert.That(batInfo.Arguments).IsEqualTo($"/d /s /c \"\"{batPath}\" \"C:\\Users\\Jane Doe\\file.txt\"\"");

			var exeInfo = ProcessRunner.CreateStartInfo(
				new ProcessRequest("copilot", ["plugin", @"C:\Users\Jane Doe\plugin"]),
				isWindows: true,
				name => name == "PATH" ? $"\"{bin}\"" : @"C:\Windows\System32\cmd.exe");

			await Assert.That(exeInfo.FileName).IsEqualTo(exePath);
			await Assert.That(exeInfo.Arguments).IsEmpty();
			await Assert.That(exeInfo.ArgumentList).IsEquivalentTo(["plugin", @"C:\Users\Jane Doe\plugin"]);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
