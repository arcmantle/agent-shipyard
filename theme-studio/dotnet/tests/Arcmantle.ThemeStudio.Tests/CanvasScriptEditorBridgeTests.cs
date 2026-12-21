using System.Diagnostics;
using Xunit;

namespace Arcmantle.ThemeStudio.Tests;

public sealed class CanvasScriptEditorBridgeTests
{
	[Fact]
	public async Task OpenAsync_writes_files_launches_editor_and_syncs_saves()
	{
		var tempDir = Path.Combine(Path.GetTempPath(), $"theme-studio-bridge-{Guid.NewGuid():N}");
		try
		{
			var store = new InMemoryThemeStore();
			var script = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
				"Orbit", "Initial", "export default class Orbit {}"));

			var savedTcs = new TaskCompletionSource<CanvasScriptSaved>(TaskCreationOptions.RunContinuationsAsynchronously);
			var launcher = new FakeLauncher();

			await using var bridge = new CanvasScriptEditorBridge(
				store,
				launcher,
				tempDir,
				saved => savedTcs.TrySetResult(saved),
				debounce: TimeSpan.FromMilliseconds(50));

			var session = await bridge.OpenAsync("alice", script.Id, CanvasEditorKind.VsCode, "notify-alice", CancellationToken.None);
			Assert.NotNull(session);
			Assert.Equal(Path.GetFullPath(tempDir), session!.Folder);
			Assert.True(File.Exists(Path.Combine(tempDir, CanvasScriptTypes.DeclarationsFileName)));
			Assert.True(File.Exists(Path.Combine(tempDir, CanvasScriptTypes.TsConfigFileName)));
			Assert.True(File.Exists(session.ScriptFile));
			Assert.Equal(CanvasEditorKind.VsCode, launcher.LastEditor);
			Assert.Equal(session.ScriptFile, launcher.LastScriptFile);

			var updatedSource = "export default class Orbit { /* edited */ }";
			await File.WriteAllTextAsync(session.ScriptFile, updatedSource);

			var saved = await savedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
			Assert.Equal("alice", saved.OwnerId);
			Assert.Equal(script.Id, saved.ScriptId);
			Assert.Equal("notify-alice", saved.NotifyKey);

			var persisted = await store.GetCanvasScriptAsync("alice", script.Id);
			Assert.Equal(updatedSource, persisted!.SourceTs);
		}
		finally
		{
			if (Directory.Exists(tempDir))
			{
				Directory.Delete(tempDir, recursive: true);
			}
		}
	}

	[Fact]
	public async Task OpenAsync_returns_null_when_script_missing_and_propagates_launch_failure()
	{
		var tempDir = Path.Combine(Path.GetTempPath(), $"theme-studio-bridge-{Guid.NewGuid():N}");
		try
		{
			var store = new InMemoryThemeStore();
			var failingLauncher = new FakeLauncher { ShouldThrow = true };

			await using var bridge = new CanvasScriptEditorBridge(
				store,
				failingLauncher,
				tempDir,
				_ => { });

			Assert.Null(await bridge.OpenAsync("alice", Guid.NewGuid(), CanvasEditorKind.Zed, "key", CancellationToken.None));

			var scripts = await store.ListCanvasScriptsAsync("alice");
			await Assert.ThrowsAsync<CanvasEditorLaunchException>(() =>
				bridge.OpenAsync("alice", scripts[0].Id, CanvasEditorKind.Zed, "key", CancellationToken.None));

			await bridge.DisposeAsync();
			await Assert.ThrowsAsync<ObjectDisposedException>(() =>
				bridge.OpenAsync("alice", scripts[0].Id, CanvasEditorKind.Zed, "key", CancellationToken.None));
		}
		finally
		{
			if (Directory.Exists(tempDir))
			{
				Directory.Delete(tempDir, recursive: true);
			}
		}
	}

	[Fact]
	public async Task ProcessCanvasEditorLauncher_falls_back_to_macos_open_and_quotes_windows_batch()
	{
		var started = new List<ProcessStartInfo>();
		var launcher = new ProcessCanvasEditorLauncher(
			tryStart: info =>
			{
				started.Add(info);
				return info.FileName == "open";
			},
			getEnvironmentVariable: _ => null,
			isWindows: false,
			isMacOs: true);

		await launcher.LaunchAsync(CanvasEditorKind.Zed, "/tmp/work", "/tmp/work/a.ts", CancellationToken.None);
		Assert.Equal(2, started.Count);
		Assert.Equal("zed", started[0].FileName);
		Assert.Equal("open", started[1].FileName);
		Assert.Equal(["-a", "Zed", "/tmp/work", "/tmp/work/a.ts"], started[1].ArgumentList.ToArray());

		var failing = new ProcessCanvasEditorLauncher(
			tryStart: _ => false,
			getEnvironmentVariable: _ => null,
			isWindows: false,
			isMacOs: false);
		await Assert.ThrowsAsync<CanvasEditorLaunchException>(() =>
			failing.LaunchAsync(CanvasEditorKind.VsCode, "/tmp/work", "/tmp/work/a.ts", CancellationToken.None));

		var cmdInfo = ProcessCanvasEditorLauncher.CreateStartInfo(
			@"C:\Program Files\VS Code\code.cmd",
			[@"C:\my folder", @"C:\my folder\script.ts"],
			isWindows: true,
			getEnvironmentVariable: key => key == "ComSpec" ? @"C:\Windows\System32\cmd.exe" : null);
		Assert.Equal(@"C:\Windows\System32\cmd.exe", cmdInfo.FileName);
		Assert.Contains("/d /s /c", cmdInfo.Arguments, StringComparison.Ordinal);
		Assert.Contains("code.cmd", cmdInfo.Arguments, StringComparison.Ordinal);
	}

	private sealed class FakeLauncher : ICanvasEditorLauncher
	{
		public CanvasEditorKind? LastEditor { get; private set; }
		public string? LastScriptFile { get; private set; }
		public bool ShouldThrow { get; init; }

		public Task LaunchAsync(CanvasEditorKind editor, string folder, string scriptFile, CancellationToken cancellationToken)
		{
			if (ShouldThrow)
			{
				throw new CanvasEditorLaunchException("Editor unavailable.");
			}

			LastEditor = editor;
			LastScriptFile = scriptFile;
			return Task.CompletedTask;
		}
	}
}
