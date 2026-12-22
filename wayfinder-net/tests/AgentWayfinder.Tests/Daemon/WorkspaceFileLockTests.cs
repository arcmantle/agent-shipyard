using System.Text.Json;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Daemon;

namespace AgentWayfinder.Tests.Daemon;

public sealed class WorkspaceFileLockTests
{
	[Test]
	public async Task Acquire_CreatesStateDirectoryAndBlocksConcurrentOwnerWithEndpoint()
	{
		using var workspace = new DaemonTestWorkspace();

		using var owner = WorkspaceFileLock.Acquire(workspace.Root);

		var gitIgnorePath = Path.Combine(WayfinderPaths.Directory(workspace.Root), WayfinderPaths.GitIgnoreFileName);
		await Assert.That(File.Exists(gitIgnorePath)).IsTrue();
		await Assert.That(await File.ReadAllTextAsync(gitIgnorePath)).IsEqualTo(WayfinderPaths.GitIgnoreContent);

		var metadata = WorkspaceFileLock.TryReadOwnerMetadata(owner.LockPath);
		await Assert.That(metadata).IsNotNull();
		await Assert.That(metadata!.Endpoint).IsEqualTo(owner.Endpoint);
		await Assert.That(metadata.Pid).IsEqualTo(Environment.ProcessId);

		var exception = Assert.Throws<ExistingIndexerOwnerException>(() => WorkspaceFileLock.Acquire(workspace.Root));
		await Assert.That(exception).IsNotNull();
		await Assert.That(exception!.Endpoint).IsEqualTo(owner.Endpoint);

		owner.Dispose();
		var lockContent = await File.ReadAllTextAsync(owner.LockPath);
		using var doc = JsonDocument.Parse(lockContent);
		await Assert.That(doc.RootElement.GetProperty("endpoint").GetString()).IsEqualTo(owner.Endpoint);
		await Assert.That(doc.RootElement.GetProperty("pid").GetInt32()).IsEqualTo(Environment.ProcessId);
	}

	[Test]
	public async Task Acquire_RecoversStaleAndCorruptOwnerMetadata()
	{
		using var workspace = new DaemonTestWorkspace();
		var stateDir = WayfinderPaths.EnsureDirectory(workspace.Root);
		var lockPath = Path.Combine(stateDir, WayfinderPaths.LockFileName);

		await File.WriteAllTextAsync(lockPath, """{"endpoint":"stale"}""");
		using (var recovered = WorkspaceFileLock.Acquire(workspace.Root))
		{
			await Assert.That(recovered.Endpoint).IsEqualTo(IndexerSocketPath.Resolve(workspace.Root));
		}

		await File.WriteAllTextAsync(lockPath, """{"endpoint":""");
		using (var recoveredCorrupt = WorkspaceFileLock.Acquire(workspace.Root))
		{
			await Assert.That(recoveredCorrupt.Endpoint).IsEqualTo(IndexerSocketPath.Resolve(workspace.Root));
		}
	}

	[Test]
	public async Task Acquire_SucceedsAfterOwnerDispose()
	{
		using var workspace = new DaemonTestWorkspace();

		string firstEndpoint;
		using (var firstOwner = WorkspaceFileLock.Acquire(workspace.Root))
		{
			firstEndpoint = firstOwner.Endpoint;
		}

		using var secondOwner = WorkspaceFileLock.Acquire(workspace.Root);
		await Assert.That(secondOwner.Endpoint).IsEqualTo(firstEndpoint);
	}
}
