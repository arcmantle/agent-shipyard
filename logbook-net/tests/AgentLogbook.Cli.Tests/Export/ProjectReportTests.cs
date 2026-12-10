using System.Text.Json;
using AgentLogbook.Cli.Export;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Tests.Export;

/// <summary>
/// The single-file report of the project without a host. <c>Fixtures/project-report.md</c> is the output of the TypeScript
/// <c>renderProjectMarkdownExport</c> for <c>Fixtures/project-snapshot.json</c> (<c>Fixtures/generate.ts</c> records both).
/// No Parity corpus case drives the report: the default project of the TypeScript SQLite store and of the .NET host differ (the creator of the
/// default records and the body source), and the order of records that share a creation time is open in both.
/// </summary>
public class ProjectReportTests
{
	private static readonly TimeProvider Clock = TimeProvider.System;

	private static (DatabaseSnapshot Snapshot, Dictionary<string, IReadOnlyList<IssueCommentRecord>> Comments) Load()
	{
		using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Export", "Fixtures", "project-snapshot.json")));
		return (
			document.RootElement.GetProperty("snapshot").Deserialize<DatabaseSnapshot>(JsonSerializerOptions.Web)!,
			document.RootElement.GetProperty("commentsByIssueId").Deserialize<Dictionary<string, IReadOnlyList<IssueCommentRecord>>>(JsonSerializerOptions.Web)!);
	}

	[Test]
	public async Task The_report_equals_the_report_of_the_TypeScript_implementation()
	{
		var (snapshot, comments) = Load();

		var report = ProjectMarkdown.Render(snapshot, comments, Clock).TrimEnd() + "\n";

		await Assert.That(report).IsEqualTo(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Export", "Fixtures", "project-report.md")));
	}

	[Test]
	public async Task A_shuffled_snapshot_gives_the_same_report()
	{
		var (snapshot, comments) = Load();
		var shuffled = snapshot with
		{
			Entities = [.. snapshot.Entities.Reverse()],
			Relations = [.. snapshot.Relations.Reverse()],
			Initiatives = [.. snapshot.Initiatives.Reverse()],
		};

		var report = ProjectMarkdown.Render(shuffled, comments, Clock).TrimEnd() + "\n";

		await Assert.That(report).IsEqualTo(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Export", "Fixtures", "project-report.md")));
	}
}
