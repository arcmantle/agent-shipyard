namespace AgentLogbook.Testing;

/// <summary>Linked into every test project that has snapshots. A verified file of a renamed or removed test must not stay behind.</summary>
public class SnapshotOrphanTests
{
	[Test]
	public async Task Every_verified_snapshot_belongs_to_a_test_method_of_this_project()
	{
		var folder = SnapshotStore.Default.Directory;
		if (!System.IO.Directory.Exists(folder))
		{
			return;
		}

		var methods = typeof(SnapshotOrphanTests).Assembly.GetTypes()
			.SelectMany(type => type.GetMethods().Select(method => $"{type.Name}.{method.Name}"))
			.ToHashSet(StringComparer.Ordinal);
		var orphans = System.IO.Directory.GetFiles(folder, "*.verified.*")
			.Select(file => Path.GetFileName(file)!)
			.Where(file => !methods.Contains(string.Join('.', file.Split('.').Take(2))))
			.Order(StringComparer.Ordinal)
			.ToList();

		await Assert.That(orphans).IsEmpty();
	}
}
