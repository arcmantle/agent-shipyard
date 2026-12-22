using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;

namespace AgentWayfinder.Tests.Storage.Sqlite;

public sealed class SqliteStoreWorkflowTests
{
	private static readonly Vocabulary TestVocabulary = Vocabulary.CreateLanguageVocabulary(
		"typescript",
		["typescript:function"]);

	[Test]
	public async Task ContributionSession_ReportsAllTwelveSqliteWriteMeasurements()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var main = BuildContribution("src/app/main.ts", "mainFn", unresolvedTarget: "./helper");
		var helper = BuildContribution("src/app/helper.ts", "helperFn");

		await using var session = await store.BeginContributionSessionAsync("ws", CancellationToken.None);
		await session.StageSourceAsync(main.SourcePath, CancellationToken.None);
		await session.StageSourceAsync(helper.SourcePath, CancellationToken.None);
		await session.WriteContributionAsync(main, CancellationToken.None);
		await session.WriteContributionAsync(helper, CancellationToken.None);
		await session.SealContributionsAsync(CancellationToken.None);

		var callEdge = new Edge(main.Facts.Nodes[2].Id, helper.Facts.Nodes[2].Id, "typescript:calls", main.Facts.Nodes[2].Evidence);
		await session.WriteWorkspaceFactsAsync(new Facts([], [callEdge]), CancellationToken.None);
		_ = await session.SealWorkspaceFactsAsync(CancellationToken.None);

		var writeMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);
		var lifecycleMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);

		var snapshot = await session.CommitAsync(
			new CommitRequest
			{
				Measurement = m => lifecycleMeasurements[m.Name] = m,
				StorageWriteMeasurement = m => writeMeasurements[m.Name] = m,
			},
			CancellationToken.None);

		await Assert.That(snapshot.Version).IsEqualTo(1UL);
		await Assert.That(lifecycleMeasurements.ContainsKey(PublishMeasurementNames.Commit)).IsTrue();
		await Assert.That(lifecycleMeasurements.ContainsKey(PublishMeasurementNames.StagedTransaction)).IsTrue();
		await Assert.That(writeMeasurements.Count).IsEqualTo(12);
		await Assert.That(writeMeasurements["file_contributions"].NotApplicable).IsFalse();
		await Assert.That(writeMeasurements["contribution_nodes"].NotApplicable).IsFalse();
		await Assert.That(writeMeasurements["workspace_edges"].NotApplicable).IsFalse();
		await Assert.That(writeMeasurements["workspace_nodes"].NotApplicable).IsTrue();

		var publishMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);
		_ = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([BuildContribution("src/app/extra.ts", "extraFn")]),
				Measurement = m => publishMeasurements[m.Name] = m,
			},
			CancellationToken.None);

		await Assert.That(publishMeasurements.ContainsKey(PublishMeasurementNames.StorageWrite)).IsTrue();
		await Assert.That(publishMeasurements.ContainsKey(PublishMeasurementNames.Commit)).IsTrue();
	}

	[Test]
	public async Task Open_CreatesAllV27SchemaTables()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var expectedTables = new[]
		{
			"catalog_entries",
			"catalog_search",
			"catalog_embeddings",
			"catalog_tasks",
			"copilot_planner_metrics",
			"claude_planner_metrics",
			"spending_reservations",
		};
		var allPresent = store.WithReadConnection(db =>
		{
			foreach (var table in expectedTables)
			{
				if (!SqliteSchema.TableExists(db, table))
				{
					throw new InvalidOperationException($"Missing v27 table: {table}");
				}
			}
			return true;
		});

		await Assert.That(allPresent).IsTrue();
	}

	[Test]
	public async Task NativeTreeSitterGrammars_ParseAllFourLanguagesWithoutErrors()
	{
		var samples = new (TreeSitterLanguage Language, string Code)[]
		{
			(TreeSitterLanguage.TypeScript(), "export function hello(name: string): string { return name; }"),
			(TreeSitterLanguage.Tsx(), "export const View = () => <div />;"),
			(TreeSitterLanguage.JavaScript(), "export function hello(name) { return name; }"),
			(TreeSitterLanguage.Go(), "package main\nfunc Hello(name string) string { return name }\n"),
			(TreeSitterLanguage.CSharp(), "namespace Demo; public class Greeter { public string Hello(string name) => name; }"),
		};

		using var parser = new TreeSitterParser();
		foreach (var (language, code) in samples)
		{
			parser.SetLanguage(language);
			int isNull;
			int hasError;
			using (var tree = parser.ParseUtf8(Encoding.UTF8.GetBytes(code)))
			{
				var root = tree.RootNode;
				isNull = TreeSitterNative.NodeIsNull(in root);
				hasError = TreeSitterNative.NodeHasError(in root);
			}
			await Assert.That(isNull).IsEqualTo(0);
			await Assert.That(hasError).IsEqualTo(0);
		}
	}

	private static Contribution BuildContribution(
		string path,
		string functionName,
		string? unresolvedTarget = null)
	{
		var evidence = SqliteStoreCapabilityTests.CreateEvidence(path);
		var projectNode = new Node("project:.", "project", "project:.", "project:.", evidence);
		var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", path, path, evidence);
		var fnSpan = new Span(path, 2, 1, 4, 1);
		var fnEvidence = evidence with { Span = fnSpan };
		var fnNode = new Node(
			NodeId.Create("typescript:function", fnSpan),
			"typescript:function",
			functionName,
			$"{path}::{functionName}",
			fnEvidence);

		IReadOnlyList<UnresolvedReference> unresolved = unresolvedTarget is null
			? []
			:
			[
				new UnresolvedReference(
					fileNode.Id,
					unresolvedTarget,
					ModuleReferenceKind.Import,
					Ambiguous: false,
					[new ModuleBinding("helperFn", "helperFn", "helperFn")]),
			];

		return Contribution.Create(
			TestVocabulary,
			new ContributionInput
			{
				ProjectId = "project:.",
				SourcePath = path,
				Metadata = new ExtractorMetadata("typescript", "v1", [".ts"]),
				Facts = new Facts(
					[projectNode, fileNode, fnNode],
					[
						new Edge(projectNode.Id, fileNode.Id, "contains", evidence),
						new Edge(fileNode.Id, fnNode.Id, "defines", fnEvidence),
					]),
				UnresolvedReferences = unresolved,
				ExportedSurfaces = [new ExportedSurface(fnNode.Id, functionName)],
				Diagnostics = [new Diagnostic(DiagnosticSeverity.Info, $"indexed {path}")],
			});
	}
}
