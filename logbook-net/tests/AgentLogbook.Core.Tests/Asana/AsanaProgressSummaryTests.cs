using System.Xml.Linq;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Tests.Asana;

public class AsanaProgressSummaryTests
{
	private static readonly DateTimeOffset FixedTimestamp = new(2026, 12, 19, 1, 30, 0, TimeSpan.Zero);

	private static EntityRecord MakeEntity(
		string id,
		string reference,
		string kind,
		string title,
		string status,
		string? shortReference = null) =>
		new(
			Id: id,
			Reference: reference,
			ShortReference: shortReference ?? reference,
			CreatedBy: "user-1",
			UpdatedBy: "user-1",
			Kind: kind,
			Title: title,
			Status: status,
			Body: $"Body for {reference}",
			BodySource: "markdown",
			Category: null,
			Priority: null,
			Type: null,
			Revision: 1,
			ContentHash: $"hash-{id}",
			CreatedAt: "2026-12-18T12:00:00Z",
			UpdatedAt: "2026-12-18T12:00:00Z");

	private static InitiativeBundle MakeBundle(
		EntityRecord initiative,
		IReadOnlyList<EntityRecord> entities,
		IReadOnlyList<EntityRecord>? issues = null)
	{
		var allEntities = new List<EntityRecord> { initiative };
		allEntities.AddRange(entities);
		return new InitiativeBundle(
			Initiative: initiative,
			Entities: allEntities,
			Prds: [.. entities.Where(entity => entity.Kind == "prd")],
			UserStories: [.. entities.Where(entity => entity.Kind == "userStory")],
			Adrs: [.. entities.Where(entity => entity.Kind == "adr")],
			Issues: issues ?? [.. entities.Where(entity => entity.Kind == "issue")],
			FixLinks: [],
			SubIssueLinks: [],
			BlockerLinks: [],
			ConstrainsLinks: [],
			VersionCoverage: []);
	}

	private static XDocument AssertValidAsanaHtmlNotes(string htmlNotes)
	{
		var document = XDocument.Parse(htmlNotes, LoadOptions.None);
		if (document.Root is null || document.Root.Name.LocalName != "body")
		{
			throw new InvalidOperationException($"Expected root <body>, got <{document.Root?.Name.LocalName ?? "null"}>.");
		}

		foreach (var element in document.Descendants())
		{
			var name = element.Name.LocalName;
			if (!AsanaProgressSummaryRenderer.AllowedHtmlNotesElements.Contains(name))
			{
				throw new InvalidOperationException($"Disallowed Asana html_notes element: <{name}>.");
			}

			if (name is not ("a" or "img") && element.HasAttributes)
			{
				throw new InvalidOperationException($"Unexpected attributes on <{name}>.");
			}
		}

		return document;
	}

	[Test]
	public async Task Filters_to_active_issues_and_excludes_archived_issues_and_non_issue_kinds()
	{
		var initiative = MakeEntity("init-1", "INIT_001", "initiative", "Asana Sync", "active");
		var entities = new[]
		{
			MakeEntity("iss-1", "ISS_001", "issue", "Done issue", "done"),
			MakeEntity("iss-2", "ISS_002", "issue", "In progress issue", "in-progress"),
			MakeEntity("iss-3", "ISS_003", "issue", "Blocked issue", "blocked"),
			MakeEntity("iss-4", "ISS_004", "issue", "Todo issue", "todo"),
			MakeEntity("iss-5", "ISS_005", "issue", "Archived issue", "archived"),
			MakeEntity("prd-1", "PRD_001", "prd", "Feature PRD", "in-progress"),
			MakeEntity("us-1", "US_001", "userStory", "Preview story", "ready"),
			MakeEntity("adr-1", "ADR_001", "adr", "Link schema ADR", "current"),
			MakeEntity("debt-1", "DEBT_001", "debt", "Old debt", "open"),
			MakeEntity("plan-1", "PLAN_001", "plan", "Initial plan", "ready"),
			MakeEntity("ho-1", "HO_001", "handoff", "Session handoff", "active"),
		};
		var bundle = MakeBundle(initiative, entities);

		var rendered = AsanaProgressSummaryRenderer.Render(bundle, FixedTimestamp);
		var summary = rendered.Summary;

		await Assert.That(summary.InitiativeStatus).IsEqualTo("active");
		await Assert.That(summary.ShouldCompleteSubtask).IsFalse();
		await Assert.That(summary.Counts.ActiveTotal).IsEqualTo(4);
		await Assert.That(summary.Counts.Done).IsEqualTo(1);
		await Assert.That(summary.Counts.InProgress).IsEqualTo(1);
		await Assert.That(summary.Counts.Blocked).IsEqualTo(1);
		await Assert.That(summary.Counts.InProgressAndBlocked).IsEqualTo(2);
		await Assert.That(summary.Counts.Remaining).IsEqualTo(1);
		await Assert.That(summary.Counts.Deferred).IsEqualTo(0);

		await Assert.That(summary.Done.Select(i => i.Reference).ToArray()).IsEquivalentTo(["ISS_001"]);
		await Assert.That(summary.InProgressAndBlocked.Select(i => i.Reference).ToArray()).IsEquivalentTo(["ISS_002", "ISS_003"]);
		await Assert.That(summary.Remaining.Select(i => i.Reference).ToArray()).IsEquivalentTo(["ISS_004"]);

		var doc = AssertValidAsanaHtmlNotes(rendered.HtmlNotes);
		var text = doc.Root!.Value;
		await Assert.That(text).Contains("active");
		await Assert.That(text).Contains("1/4");
		await Assert.That(text).Contains("ISS_001");
		await Assert.That(text).Contains("ISS_002");
		await Assert.That(text).Contains("ISS_003");
		await Assert.That(text).Contains("ISS_004");
		await Assert.That(text).Contains("2026-12-19T01:30:00Z");

		await Assert.That(text).DoesNotContain("ISS_005");
		await Assert.That(text).DoesNotContain("Archived issue");
		await Assert.That(text).DoesNotContain("PRD_001");
		await Assert.That(text).DoesNotContain("US_001");
		await Assert.That(text).DoesNotContain("ADR_001");
		await Assert.That(text).DoesNotContain("DEBT_001");
		await Assert.That(text).DoesNotContain("PLAN_001");
		await Assert.That(text).DoesNotContain("HO_001");
		await Assert.That(text).DoesNotContain("Deferred");
	}

	[Test]
	public async Task Excludes_deferred_issues_from_remaining_and_shows_deferred_count_only_when_nonzero()
	{
		var initiative = MakeEntity("init-1", "INIT_001", "initiative", "Asana Sync", "active");
		var entities = new[]
		{
			MakeEntity("iss-1", "ISS_001", "issue", "Shipped slice", "done"),
			MakeEntity("iss-2", "ISS_002", "issue", "Next slice", "todo"),
			MakeEntity("iss-3", "ISS_003", "issue", "Deferred slice A", "deferred"),
			MakeEntity("iss-4", "ISS_004", "issue", "Deferred slice B", "deferred"),
		};
		var bundle = MakeBundle(initiative, entities);

		var rendered = AsanaProgressSummaryRenderer.Render(bundle, FixedTimestamp);

		await Assert.That(rendered.Summary.Counts.ActiveTotal).IsEqualTo(2);
		await Assert.That(rendered.Summary.Counts.Remaining).IsEqualTo(1);
		await Assert.That(rendered.Summary.Counts.Deferred).IsEqualTo(2);
		await Assert.That(rendered.Summary.Remaining.Select(i => i.Reference).ToArray()).IsEquivalentTo(["ISS_002"]);

		var doc = AssertValidAsanaHtmlNotes(rendered.HtmlNotes);
		var text = doc.Root!.Value;
		await Assert.That(text).Contains("Deferred: 2");
		await Assert.That(text).DoesNotContain("ISS_003");
		await Assert.That(text).DoesNotContain("ISS_004");
		await Assert.That(text).DoesNotContain("Deferred slice A");
		await Assert.That(text).DoesNotContain("Deferred slice B");
	}

	[Test]
	public async Task Renders_valid_html_notes_when_sections_are_empty_and_reflects_done_initiative()
	{
		var initiative = MakeEntity("init-1", "INIT_001", "initiative", "Empty Initiative", "done");
		var bundle = MakeBundle(initiative, []);

		var rendered = AsanaProgressSummaryRenderer.Render(bundle, FixedTimestamp);

		await Assert.That(rendered.Summary.ShouldCompleteSubtask).IsTrue();
		await Assert.That(rendered.Summary.Counts.ActiveTotal).IsEqualTo(0);
		await Assert.That(rendered.Summary.Done).IsEmpty();
		await Assert.That(rendered.Summary.InProgressAndBlocked).IsEmpty();
		await Assert.That(rendered.Summary.Remaining).IsEmpty();

		var doc = AssertValidAsanaHtmlNotes(rendered.HtmlNotes);
		var headings = doc.Descendants("h2").Select(element => element.Value).ToArray();
		await Assert.That(headings).IsEquivalentTo(["Done (0)", "In Progress and Blocked (0)", "Remaining (Todo) (0)"]);
		await Assert.That(doc.Descendants("ul")).IsEmpty();
		await Assert.That(doc.Root!.Value).Contains("Status: done");
		await Assert.That(doc.Root!.Value).Contains("0/0");
		await Assert.That(doc.Root!.Value).Contains("2026-12-19T01:30:00Z");
	}

	[Test]
	public async Task Escapes_xml_special_characters_and_strips_invalid_xml_control_characters()
	{
		var initiative = MakeEntity("init-1", "INIT_001", "initiative", "Sync <Asana> & \"Logbook\" 'v1'", "active");
		var entities = new[]
		{
			MakeEntity("iss-1", "ISS_001", "issue", "Handle <tag> & \"quotes\" 'apostrophe' \U0001F680\u0000\u0007\uD800", "todo"),
		};
		var bundle = MakeBundle(initiative, entities);

		var rendered = AsanaProgressSummaryRenderer.Render(bundle, FixedTimestamp);

		var doc = AssertValidAsanaHtmlNotes(rendered.HtmlNotes);
		var text = doc.Root!.Value;
		await Assert.That(text).Contains("Sync <Asana> & \"Logbook\" 'v1'");
		await Assert.That(text).Contains("Handle <tag> & \"quotes\" 'apostrophe' \U0001F680");
		await Assert.That(rendered.HtmlNotes).Contains("&amp;");
		await Assert.That(rendered.HtmlNotes).Contains("&lt;tag&gt;");
	}

	[Test]
	public async Task Produces_deterministic_content_hash_independent_of_input_order_timestamp_and_excluded_entities()
	{
		var initiative = MakeEntity("init-1", "INIT_001", "initiative", "Asana Sync", "active");
		var iss1 = MakeEntity("iss-1", "ISS_001", "issue", "First", "done");
		var iss2 = MakeEntity("iss-2", "ISS_002", "issue", "Second", "in-progress");
		var iss3 = MakeEntity("iss-3", "ISS_003", "issue", "Third", "blocked");
		var iss4 = MakeEntity("iss-4", "ISS_004", "issue", "Fourth", "todo");
		var prd = MakeEntity("prd-1", "PRD_001", "prd", "Ignored PRD", "approved");

		var bundleA = MakeBundle(initiative, [iss1, iss2, iss3, iss4]);
		var bundleB = MakeBundle(initiative, [iss4, iss3, prd, iss2, iss1]);
		var bundleChanged = MakeBundle(initiative, [iss1, iss2, iss3, iss4 with { Status = "done" }]);

		var renderedA = AsanaProgressSummaryRenderer.Render(bundleA, FixedTimestamp);
		var renderedB = AsanaProgressSummaryRenderer.Render(bundleB, FixedTimestamp.AddHours(2));
		var renderedChanged = AsanaProgressSummaryRenderer.Render(bundleChanged, FixedTimestamp);

		await Assert.That(renderedA.ContentHash).IsEqualTo(renderedB.ContentHash);
		await Assert.That(renderedA.ContentHash.Length).IsEqualTo(64);
		await Assert.That(renderedA.HtmlNotes).IsNotEqualTo(renderedB.HtmlNotes);
		await Assert.That(renderedA.ContentHash).IsNotEqualTo(renderedChanged.ContentHash);
	}

	[Test]
	public async Task Renders_short_references_when_present_and_falls_back_to_full_reference_when_blank()
	{
		var initiative = MakeEntity("init-1", "INIT_2TKFVHSFMM9909F6WR8K7XP78D", "initiative", "Asana Sync", "active", shortReference: "INIT_YSGJ5E");
		var issShort = MakeEntity("iss-1", "ISS_1M3CKZ9PN6909RKPB7BY7NZRDB", "issue", "Short ref issue", "done", shortReference: "ISS_ABC123");
		var issFallback = MakeEntity("iss-2", "ISS_FALLBACK_FULL", "issue", "Fallback issue", "todo", shortReference: "");
		var bundle = MakeBundle(initiative, [issShort, issFallback]);

		var rendered = AsanaProgressSummaryRenderer.Render(bundle, FixedTimestamp);
		var doc = AssertValidAsanaHtmlNotes(rendered.HtmlNotes);
		var text = doc.Root!.Value;

		await Assert.That(rendered.Summary.InitiativeShortReference).IsEqualTo("INIT_YSGJ5E");
		await Assert.That(text).Contains("(INIT_YSGJ5E)");
		await Assert.That(text).DoesNotContain("INIT_2TKFVHSFMM9909F6WR8K7XP78D");
		await Assert.That(text).Contains("ISS_ABC123");
		await Assert.That(text).DoesNotContain("ISS_1M3CKZ9PN6909RKPB7BY7NZRDB");
		await Assert.That(text).Contains("ISS_FALLBACK_FULL");
	}
}
