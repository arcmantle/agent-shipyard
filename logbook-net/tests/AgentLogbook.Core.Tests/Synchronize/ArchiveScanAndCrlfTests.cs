using System.Reflection;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Synchronize;

/// <summary>The scan after the write of a mirror keeps the manifest hashes right, and a plan file with CRLF delimiter lines is read.</summary>
public class ArchiveScanAndCrlfTests
{
	private const string Secret = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";

	private static void Scan(string tenantFolder, string clone) =>
		typeof(GitMirror).GetMethod("RedactAndCheck", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [tenantFolder, clone]);

	[Test]
	public async Task A_text_that_the_scan_changes_is_read_back_as_an_edit_with_a_cut_history_and_no_error()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var plan = source.Bundle.Chains.Entities.Single(chain => chain.Head.Kind == "initiative").Head;
		var author = plan.CreatedBy!;
		var entries = new[] { $"secret {Secret}\n", "plain\n" }.Select((text, index) =>
		{
			var head = new CanonicalPlanEntryHead(new Guid(index + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]).ToString(), $"PEN_SCAN{index}", null, plan.Id, author, author, "decision", text, null, [], [], false, 1, "", "2026-12-11T00:00:00.000Z", "2026-12-11T00:00:00.000Z");
			return new CanonicalPlanEntryChain(head with { ContentHash = ProjectBundle.HeadHash(head) }, []);
		}).ToList();
		// The text of the term has a secret that the first pass of the mirror did not see (here: no first pass), so only the scan finds it.
		var term = source.Bundle.Chains.ContextTerms.Single();
		var termHead = term.Head with { Definition = $"The key is {Secret}.\n" };
		termHead = termHead with { ContentHash = ProjectBundle.HeadHash(termHead) };
		var bundle = source.Bundle with { Chains = source.Bundle.Chains with { PlanEntries = entries, ContextTerms = [new CanonicalContextTermChain(termHead, term.Deltas)] } };
		var clone = Directory.CreateTempSubdirectory("logbook-scan-").FullName;
		var project = Path.Combine(clone, "tenant", "projects", source.Manifest.ProjectId);
		ProjectArchive.Write(bundle, source.Manifest.ProjectId, project, clone, includeInstructions: false, force: true, mirror: true);

		Scan(Path.Combine(clone, "tenant"), clone);
		var read = ProjectArchive.Read(project);

		await Assert.That(Directory.GetFiles(project, "*.md", SearchOption.AllDirectories).Any(file => File.ReadAllText(file).Contains(Secret, StringComparison.Ordinal))).IsFalse();
		// The head hash and the reverse patches of the record are of the text before the scan, so the changed file must be an edit: the head is sealed again and the older steps are cut.
		await Assert.That(read.EditedReferences.Count).IsEqualTo(2);
		await Assert.That(read.Bundle.Chains.ContextTerms.Single().Head.Definition).Contains("[REDACTED:");
		await Assert.That(read.Bundle.Chains.ContextTerms.Single().Deltas).IsEmpty();
		await Assert.That(read.Bundle.Chains.PlanEntries.OrderBy(chain => chain.Head.Reference, StringComparer.Ordinal).Select(chain => chain.Head.Body).First()).Contains("[REDACTED:");
	}

	[Test]
	public async Task A_delimiter_line_with_a_carriage_return_is_read_and_the_text_keeps_its_carriage_returns()
	{
		var encoded = PlanEntryFile.Encode([("PEN_1", "line\r\nnext\r\n"), ("PEN_2", "x")]);

		var crlf = PlanEntryFile.Decode("planEntries/x.md", encoded.Replace("\n", "\r\n", StringComparison.Ordinal));
		var exact = PlanEntryFile.Decode("planEntries/x.md", encoded);

		await Assert.That(exact["PEN_1"]).IsEqualTo("line\r\nnext\r\n");
		await Assert.That(crlf.Keys).IsEquivalentTo(["PEN_1", "PEN_2"]);
		await Assert.That(crlf["PEN_1"]).IsEqualTo("line\r\r\nnext\r\r\n\r");
	}
}
