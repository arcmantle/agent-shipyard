using System.Diagnostics;

namespace ThemeStudio.Tests;

public class CanvasScriptEditorBridgeTests
{
	private sealed class FakeLauncher : ICanvasEditorLauncher
	{
		public List<(CanvasEditorKind Editor, string Folder, string File)> Launches { get; } = [];

		public Exception? Failure { get; init; }

		public Task LaunchAsync(CanvasEditorKind editor, string folder, string scriptFile, CancellationToken cancellationToken)
		{
			if (Failure is not null)
			{
				throw Failure;
			}

			Launches.Add((editor, folder, scriptFile));
			return Task.CompletedTask;
		}
	}

	private static string TempFolder() => Path.Combine(Path.GetTempPath(), "canvas-bridge-" + Guid.NewGuid().ToString("N"));

	private static async Task<bool> WaitAsync(Func<bool> condition)
	{
		var deadline = DateTime.UtcNow.AddSeconds(15);
		while (DateTime.UtcNow < deadline)
		{
			if (condition())
			{
				return true;
			}

			await Task.Delay(25);
		}

		return condition();
	}

	[Test]
	public async Task Open_writes_the_script_the_ambient_types_and_the_tsconfig_and_starts_the_editor()
	{
		var store = new InMemoryThemeStore();
		var script = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput("Wave Show", "d", "export function render() {}"));
		var folder = TempFolder();
		var launcher = new FakeLauncher();
		await using var bridge = new CanvasScriptEditorBridge(store, launcher, folder, _ => { }, TimeSpan.FromMilliseconds(30));
		try
		{
			var session = await bridge.OpenAsync("alice", script.Id, CanvasEditorKind.Zed, "tenant-1", CancellationToken.None);

			await Assert.That(session).IsNotNull();
			await Assert.That(session!.ScriptFile).IsEqualTo(Path.Combine(folder, $"wave-show-{script.Id.ToString("N")[..8]}.ts"));
			await Assert.That(await File.ReadAllTextAsync(session.ScriptFile)).IsEqualTo("export function render() {}");
			await Assert.That(await File.ReadAllTextAsync(Path.Combine(folder, "canvas-types.d.ts"))).Contains("QuartermasterCanvasFrame");
			await Assert.That(await File.ReadAllTextAsync(Path.Combine(folder, "tsconfig.json"))).Contains("\"include\"");
			await Assert.That(launcher.Launches.Single()).IsEqualTo((CanvasEditorKind.Zed, folder, session.ScriptFile));
			await Assert.That(await bridge.OpenAsync("alice", Guid.NewGuid(), CanvasEditorKind.Zed, "t", CancellationToken.None)).IsNull();
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	[Test]
	public async Task A_save_of_the_file_is_stored_once_and_reported_with_the_notify_key()
	{
		var store = new InMemoryThemeStore();
		var script = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput("Live", "keep me", "export function render() {}"));
		var folder = TempFolder();
		var saved = new List<CanvasScriptSaved>();
		await using var bridge = new CanvasScriptEditorBridge(store, new FakeLauncher(), folder, item => { lock (saved) { saved.Add(item); } }, TimeSpan.FromMilliseconds(30));
		try
		{
			var session = await bridge.OpenAsync("alice", script.Id, CanvasEditorKind.VsCode, "tenant-1", CancellationToken.None);
			await Task.Delay(300);
			await Assert.That(saved.Count).IsEqualTo(0).Because("the write of the bridge itself is not a save");

			await File.WriteAllTextAsync(session!.ScriptFile, "export function render() { /* v2 */ }");

			await Assert.That(await WaitAsync(() => { lock (saved) { return saved.Count > 0; } })).IsTrue();
			var stored = await store.GetCanvasScriptAsync("alice", script.Id);
			await Assert.That(stored!.SourceTs).IsEqualTo("export function render() { /* v2 */ }");
			await Assert.That(stored.Description).IsEqualTo("keep me");
			await Task.Delay(300);
			CanvasScriptSaved[] snapshot;
			lock (saved)
			{
				snapshot = [.. saved];
			}

			await Assert.That(snapshot.Length).IsEqualTo(1);
			await Assert.That(snapshot[0].NotifyKey).IsEqualTo("tenant-1");
			await Assert.That(snapshot[0].ScriptId).IsEqualTo(script.Id);
		}
		finally
		{
			await bridge.DisposeAsync();
			Directory.Delete(folder, true);
		}
	}

	[Test]
	public async Task A_failed_launch_throws_and_a_later_save_of_the_file_is_not_stored()
	{
		var store = new InMemoryThemeStore();
		var script = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput("Broken", null, "export function render() {}"));
		var folder = TempFolder();
		var saved = 0;
		await using var bridge = new CanvasScriptEditorBridge(
			store, new FakeLauncher { Failure = new CanvasEditorLaunchException("no editor") }, folder, _ => Interlocked.Increment(ref saved), TimeSpan.FromMilliseconds(30));
		try
		{
			await Assert.That(async () => await bridge.OpenAsync("alice", script.Id, CanvasEditorKind.Zed, "t", CancellationToken.None))
				.Throws<CanvasEditorLaunchException>();
			await File.WriteAllTextAsync(Path.Combine(folder, $"broken-{script.Id.ToString("N")[..8]}.ts"), "export const changed = 1;");
			await Task.Delay(400);

			await Assert.That(saved).IsEqualTo(0);
			await Assert.That((await store.GetCanvasScriptAsync("alice", script.Id))!.SourceTs).IsEqualTo("export function render() {}");
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	[Test]
	[Arguments(CanvasEditorKind.VsCode, "code", "code.cmd")]
	[Arguments(CanvasEditorKind.Zed, "zed", "zed.cmd")]
	public async Task ProcessCanvasEditorLauncher_starts_windows_cmd_editors_via_cmd_exe_with_quoted_paths(
		CanvasEditorKind editor, string bareCommand, string fileName)
	{
		var root = TempFolder();
		var posixBin = Path.Combine(root, "POSIX Bin");
		var editorBin = Path.Combine(root, "Microsoft VS Code", "bin");
		var workspace = Path.Combine(root, "Jane Doe Scripts");
		Directory.CreateDirectory(posixBin);
		Directory.CreateDirectory(editorBin);
		Directory.CreateDirectory(workspace);
		try
		{
			// An extensionless POSIX shim in an earlier PATH folder must not shadow the Windows .cmd file.
			await File.WriteAllTextAsync(Path.Combine(posixBin, bareCommand), "#!/bin/sh\n");
			var expectedCmd = Path.Combine(editorBin, fileName);
			await File.WriteAllTextAsync(expectedCmd, "@echo off\r\n");

			var started = new List<ProcessStartInfo>();
			var launcher = new ProcessCanvasEditorLauncher(
				info =>
				{
					started.Add(info);
					return true;
				},
				name => name switch
				{
					"PATH" => $"\"{posixBin}\";\"{editorBin}\";\"\"",
					"ComSpec" => @"C:\Windows\System32\cmd.exe",
					_ => null,
				},
				isWindows: true,
				isMacOs: false);

			var scriptFile = Path.Combine(workspace, "wave show.ts");
			await launcher.LaunchAsync(editor, workspace, scriptFile, CancellationToken.None);

			await Assert.That(started.Count).IsEqualTo(1);
			var info = started[0];
			await Assert.That(info.FileName).IsEqualTo(@"C:\Windows\System32\cmd.exe");
			await Assert.That(info.UseShellExecute).IsFalse();
			await Assert.That(info.CreateNoWindow).IsTrue();
			await Assert.That(info.ArgumentList).IsEmpty();
			await Assert.That(info.Arguments).IsEqualTo($"/d /s /c \"\"{expectedCmd}\" \"{workspace}\" \"{scriptFile}\"\"");
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[Test]
	public async Task ProcessCanvasEditorLauncher_starts_windows_exe_directly_without_cmd_exe()
	{
		var root = TempFolder();
		var editorBin = Path.Combine(root, "Zed Bin");
		var workspace = Path.Combine(root, "Jane Doe Scripts");
		Directory.CreateDirectory(editorBin);
		Directory.CreateDirectory(workspace);
		try
		{
			var expectedExe = Path.Combine(editorBin, "zed.exe");
			await File.WriteAllTextAsync(expectedExe, string.Empty);

			var started = new List<ProcessStartInfo>();
			var launcher = new ProcessCanvasEditorLauncher(
				info =>
				{
					started.Add(info);
					return true;
				},
				name => name == "PATH" ? $"\"{editorBin}\"" : @"C:\Windows\System32\cmd.exe",
				isWindows: true,
				isMacOs: false);

			var scriptFile = Path.Combine(workspace, "wave.ts");
			await launcher.LaunchAsync(CanvasEditorKind.Zed, workspace, scriptFile, CancellationToken.None);

			await Assert.That(started.Count).IsEqualTo(1);
			var info = started[0];
			await Assert.That(info.FileName).IsEqualTo(expectedExe);
			await Assert.That(info.Arguments).IsEmpty();
			await Assert.That(info.ArgumentList).IsEquivalentTo([workspace, scriptFile]);
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[Test]
	public async Task ProcessCanvasEditorLauncher_throws_when_editor_cannot_start_on_windows()
	{
		var launcher = new ProcessCanvasEditorLauncher(
			_ => false,
			_ => string.Empty,
			isWindows: true,
			isMacOs: false);

		await Assert.That(async () => await launcher.LaunchAsync(CanvasEditorKind.VsCode, "work", Path.Combine("work", "a.ts"), CancellationToken.None))
			.Throws<CanvasEditorLaunchException>();
	}
}
