using System.Text;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Synchronize;

/// <summary>The plan entries of one plan are one Markdown file with a delimiter line for each entry.</summary>
public class PlanEntryCollationTests
{
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
	private const string Delimiter = "<!-- logbook-plan-entry";

	private static readonly string[] Hostile =
	[
		"",
		"\n",
		"no final newline",
		"with final newline\n",
		"\n\n\n",
		$"{Delimiter} PLAN_OTHER -->\nafter a delimiter-like line\n",
		$"{Delimiter}\n{Delimiter} X -->",
		$"\\{Delimiter} PLAN_OTHER -->\n\\\\{Delimiter}\n\\\\\\{Delimiter} x\n",
		$"  {Delimiter} PLAN_OTHER -->\n{Delimiter}X\n",
		"line one\r\nline two\r\n",
		$"{Delimiter} PLAN_OTHER -->\r\n",
		"\r",
		"Unicode: åø 日本語 😀 ́",
		"﻿starts with a byte order mark",
		new string('x', 300_000) + "\n" + string.Concat(Enumerable.Repeat($"{Delimiter} P -->\n", 2000)),
		"---\n\n# Heading\n\n---\n",
	];

	private static (MigrationBundle Bundle, string ProjectId, string PlanId, string PlanReference) Source(params string[] texts)
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var plan = source.Bundle.Chains.Entities.Single(chain => chain.Head.Kind == "initiative").Head;
		var author = plan.CreatedBy!;
		var entries = texts.Select((text, index) =>
		{
			var head = new CanonicalPlanEntryHead(
				new Guid(index + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]).ToString(), $"PEN_TEST{index:D3}", null, plan.Id, author, author, "decision", text, null, [], [], false, 1, "",
				$"2026-12-11T00:00:{index % 60:D2}.000Z", $"2026-12-11T00:00:{index % 60:D2}.000Z");
			return new CanonicalPlanEntryChain(head with { ContentHash = ProjectBundle.HeadHash(head) }, []);
		}).ToList();
		var bundle = source.Bundle with { Chains = source.Bundle.Chains with { PlanEntries = entries } };
		return (bundle, source.Manifest.ProjectId, plan.Id, plan.Reference);
	}

	private static string Write(MigrationBundle bundle, string projectId, bool mirror = false)
	{
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-plan-entries-").FullName, "archive");
		ProjectArchive.Write(bundle, projectId, output, Path.GetTempPath(), includeInstructions: false, force: false, mirror: mirror);
		return output;
	}

	private static string PlanFile(string archive) => Directory.GetFiles(Path.Combine(archive, "planEntries")).Single();

	[Test]
	public async Task Every_hostile_text_round_trips_through_the_file_encoding_in_any_combination()
	{
		var entries = Hostile.Select((text, index) => ($"PEN_{index}", text)).ToList();
		var decoded = PlanEntryFile.Decode("planEntries/x.md", PlanEntryFile.Encode(entries));

		await Assert.That(decoded.Count).IsEqualTo(entries.Count);
		foreach (var (reference, text) in entries)
		{
			await Assert.That(decoded[reference]).IsEqualTo(text);
		}

		foreach (var (reference, text) in entries)
		{
			var alone = PlanEntryFile.Decode("planEntries/x.md", PlanEntryFile.Encode([(reference, text)]));
			await Assert.That(alone[reference]).IsEqualTo(text);
		}
	}

	[Test]
	public async Task A_text_line_that_looks_like_a_delimiter_is_never_read_as_one()
	{
		var encoded = PlanEntryFile.Encode([("PEN_1", $"{Delimiter} PEN_2 -->\ntext"), ("PEN_3", "x")]);

		var lines = encoded.Split('\n').Where(line => line.StartsWith(Delimiter, StringComparison.Ordinal)).ToList();

		await Assert.That(lines).IsEquivalentTo([$"{Delimiter} PEN_1 -->", $"{Delimiter} PEN_3 -->"]);
	}

	[Test]
	public async Task A_project_archive_holds_one_file_for_each_plan_and_round_trips_every_hostile_text()
	{
		var (bundle, projectId, _, planReference) = Source(Hostile);

		var archive = Write(bundle, projectId);
		var read = ProjectArchive.Read(archive);

		await Assert.That(Directory.GetFiles(Path.Combine(archive, "planEntries")).Length).IsEqualTo(1);
		await Assert.That(Path.GetFileName(PlanFile(archive))).IsEqualTo($"{planReference}--archive-initiative.md");
		await Assert.That(read.EditedReferences).IsEmpty();
		await Assert.That(read.Bundle.Chains.PlanEntries.Select(chain => chain.Head.Body)).IsEquivalentTo(Hostile);
		await Assert.That(read.Manifest.Documents.Count(document => document.Section == "planEntries")).IsEqualTo(Hostile.Length);
		await Assert.That(read.Manifest.Documents.Where(document => document.Section == "planEntries").Select(document => document.File).Distinct().Count()).IsEqualTo(1);
	}

	[Test]
	public async Task The_entries_are_in_the_order_of_creation_then_reference_and_a_mirror_write_gives_the_same_bytes()
	{
		var (bundle, projectId, _, _) = Source("first", "second", "third");
		var chains = bundle.Chains.PlanEntries;
		// The third entry was created first, and the first and second entries have the same time.
		var shuffled = bundle with
		{
			Chains = bundle.Chains with
			{
				PlanEntries =
				[
					new CanonicalPlanEntryChain(chains[1].Head with { CreatedAt = "2026-12-11T00:00:05.000Z" }, []),
					new CanonicalPlanEntryChain(chains[2].Head with { CreatedAt = "2026-12-11T00:00:01.000Z" }, []),
					new CanonicalPlanEntryChain(chains[0].Head with { CreatedAt = "2026-12-11T00:00:05.000Z" }, []),
				],
			},
		};

		var first = Write(shuffled, projectId, mirror: true);
		var second = Write(shuffled, projectId, mirror: true);
		var text = File.ReadAllText(PlanFile(first));

		await Assert.That(text).IsEqualTo($"{Delimiter} PEN_TEST002 -->\nthird\n{Delimiter} PEN_TEST000 -->\nfirst\n{Delimiter} PEN_TEST001 -->\nsecond\n");
		await Assert.That(File.ReadAllBytes(PlanFile(second)).SequenceEqual(File.ReadAllBytes(PlanFile(first)))).IsTrue();
		await Assert.That(File.ReadAllBytes(Path.Combine(second, "manifest.json")).SequenceEqual(File.ReadAllBytes(Path.Combine(first, "manifest.json")))).IsTrue();
	}

	[Test]
	public async Task An_edit_of_one_entry_in_the_shared_file_changes_only_that_entry()
	{
		var (bundle, projectId, _, _) = Source("alpha\n", "beta\n", "gamma\n");
		var archive = Write(bundle, projectId);
		var file = PlanFile(archive);
		File.WriteAllText(file, File.ReadAllText(file).Replace("beta\n", "beta edited\n", StringComparison.Ordinal), Utf8);

		var read = ProjectArchive.Read(archive);

		var entries = read.Bundle.Chains.PlanEntries.OrderBy(chain => chain.Head.Reference, StringComparer.Ordinal).ToList();
		await Assert.That(read.EditedReferences).IsEquivalentTo(["PEN_TEST001"]);
		await Assert.That(entries.Select(chain => chain.Head.Body)).IsEquivalentTo(["alpha\n", "beta edited\n", "gamma\n"]);
		await Assert.That(entries.Select(chain => chain.Head.Revision)).IsEquivalentTo([1, 2, 1]);
		await Assert.That(entries[1].Head.ContentHash).IsEqualTo(ProjectBundle.HeadHash(entries[1].Head));
	}

	[Test]
	public async Task An_edited_delimiter_line_gives_an_error_that_names_the_file()
	{
		var (bundle, projectId, _, planReference) = Source("alpha\n", "beta\n");
		var archive = Write(bundle, projectId);
		var file = PlanFile(archive);

		File.WriteAllText(file, File.ReadAllText(file).Replace($"{Delimiter} PEN_TEST001 -->", $"{Delimiter} PEN_TEST001", StringComparison.Ordinal), Utf8);
		var malformed = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(archive));
		File.WriteAllText(file, File.ReadAllText(file).Replace($"{Delimiter} PEN_TEST001", $"{Delimiter} PEN_TEST001 -->", StringComparison.Ordinal).Replace("PEN_TEST001", "PEN_OTHER", StringComparison.Ordinal), Utf8);
		var renamed = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(archive));

		await Assert.That(malformed.Message).Contains($"planEntries/{planReference}--archive-initiative.md").And.Contains("line 4 is not a valid delimiter line");
		await Assert.That(renamed.Message).Contains($"planEntries/{planReference}--archive-initiative.md");
	}

	[Test]
	public async Task A_missing_entry_and_text_before_the_first_delimiter_are_refused()
	{
		var (bundle, projectId, _, _) = Source("alpha\n", "beta\n");
		var archive = Write(bundle, projectId);
		var file = PlanFile(archive);
		var original = File.ReadAllText(file);

		File.WriteAllText(file, original[..original.IndexOf($"{Delimiter} PEN_TEST001", StringComparison.Ordinal)], Utf8);
		var missing = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(archive));
		File.WriteAllText(file, "stray\n" + original, Utf8);
		var stray = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(archive));

		await Assert.That(missing.Message).Contains("the entry PEN_TEST001 is missing");
		await Assert.That(stray.Message).Contains("text before the first delimiter line");
	}

	[Test]
	public async Task The_manifest_keeps_one_document_for_each_entry_and_the_plan_file_is_in_no_other_folder()
	{
		var (bundle, projectId, _, _) = Source("alpha\n", "beta\n");

		var archive = Write(bundle, projectId);
		var documents = JsonNode.Parse(File.ReadAllText(Path.Combine(archive, "manifest.json")))!["documents"]!.AsArray()
			.Where(document => document!["section"]!.GetValue<string>() == "planEntries").ToList();

		await Assert.That(documents.Count).IsEqualTo(2);
		await Assert.That(documents.All(document => document!["file"]!.GetValue<string>().StartsWith("planEntries/", StringComparison.Ordinal))).IsTrue();
		await Assert.That(Directory.GetFiles(archive, "*.md", SearchOption.AllDirectories).Count(path => path.Contains("PEN_", StringComparison.Ordinal))).IsEqualTo(0);
	}
}
