using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>The redaction of the record model before the mirror is written: every text of every revision, with a valid history after it.</summary>
public class MirrorRedactionTests
{
	private const string Secret = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";

	private static MigrationBundle Fixture() => ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;

	private static CanonicalDelta Baseline(CanonicalDelta old, JsonObject state, RevisionPatchRecordKind kind)
	{
		var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(kind));
		return old with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch };
	}

	private static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

	// A secret in the head text of every kind of chain (each chain has one revision), and in every other record that has text.
	private static MigrationBundle WithSecretEverywhere(MigrationBundle bundle)
	{
		var chains = bundle.Chains;
		var entities = chains.Entities.Select(chain =>
		{
			var head = chain.Head with { Title = $"{chain.Head.Title} {Secret}", Body = $"{chain.Head.Body}\nnote {Secret}" };
			head = head with { ContentHash = ProjectBundle.HeadHash(head) };
			return new CanonicalEntityChain(head, [Baseline(chain.Deltas[0], ProjectBundle.EntityState(head), RevisionPatchRecordKind.Entity)]);
		}).ToList();
		var contexts = chains.Contexts.Select(chain =>
		{
			var head = chain.Head with { Title = $"{chain.Head.Title} {Secret}", Summary = $"{chain.Head.Summary}\nnote {Secret}" };
			head = head with { ContentHash = ProjectBundle.HeadHash(head) };
			return new CanonicalContextChain(head, [Baseline(chain.Deltas[0], ProjectBundle.ContextState(head), RevisionPatchRecordKind.Context)]);
		}).ToList();
		var terms = chains.ContextTerms.Select(chain =>
		{
			var head = chain.Head with { Term = $"{chain.Head.Term} {Secret}", Definition = $"{chain.Head.Definition} {Secret}", Avoid = [.. chain.Head.Avoid, Secret] };
			head = head with { ContentHash = ProjectBundle.HeadHash(head) };
			return new CanonicalContextTermChain(head, [Baseline(chain.Deltas[0], ProjectBundle.TermState(head), RevisionPatchRecordKind.ContextTerm)]);
		}).ToList();
		var comments = chains.IssueComments.Select(chain =>
		{
			var head = chain.Head with { Body = $"{chain.Head.Body}\nnote {Secret}" };
			head = head with { ContentHash = ProjectBundle.HeadHash(head) };
			return new CanonicalIssueCommentChain(head, [Baseline(chain.Deltas[0], ProjectBundle.CommentState(head), RevisionPatchRecordKind.IssueComment)]);
		}).ToList();
		var issueHead = chains.Entities.First(chain => chain.Head.Kind == "issue").Head;
		var author = chains.Users[0].Id;
		var plan = new CanonicalPlanEntryHead("2d2d2d2d-0000-4000-8000-000000000001", "PLAN_EXTRA", null, issueHead.Id, author, author, "decision", "Plan body\n", null, [], [], false, 1, "", "2026-12-11T00:00:00.000Z", "2026-12-11T00:00:00.000Z");
		plan = plan with { ContentHash = ProjectBundle.HeadHash(plan) };
		var plans = chains.PlanEntries.Append(new CanonicalPlanEntryChain(plan, [Baseline(chains.IssueComments[0].Deltas[0], ProjectBundle.PlanEntryState(plan), RevisionPatchRecordKind.PlanEntry)])).Select(chain =>
		{
			var head = chain.Head with { Body = $"{chain.Head.Body}\nnote {Secret}" };
			head = head with { ContentHash = ProjectBundle.HeadHash(head) };
			return new CanonicalPlanEntryChain(head, [Baseline(chain.Deltas[0], ProjectBundle.PlanEntryState(head), RevisionPatchRecordKind.PlanEntry)]);
		}).ToList();
		var observation = new CompletionObservation("0b0b0b0b-0000-4000-8000-000000000001", chains.Entities.First(chain => chain.Head.Kind == "issue").Head.Id, 1, $"https://user:{Secret}@github.com/x/y.git", "abc", Secret, false, "2026-01-01T00:00:00.000Z", "calculated", null, [new CompletionDiagnostic("c", $"message {Secret}")]);
		// A plain password in a URL is no known secret pattern. It is a second observation, so each rule has its own record.
		var plainUrl = observation with { Id = "0b0b0b0b-0000-4000-8000-000000000002", CompletionOrdinal = 2, RepositoryIdentity = "https://user:plainpassword1@github.com/x/y.git", Branch = "main", Diagnostics = [] };
		var bare = plainUrl with { Id = "0b0b0b0b-0000-4000-8000-000000000003", CompletionOrdinal = 3, RepositoryIdentity = Secret };
		var project = chains.Entities.Single(chain => chain.Head.Kind == "project").Head.Id;
		var issue = chains.Entities.First(chain => chain.Head.Kind == "issue").Head.Id;
		return bundle with
		{
			Chains = chains with { Entities = entities, Contexts = contexts, ContextTerms = terms, IssueComments = comments, PlanEntries = plans, CompletionObservations = [observation, plainUrl, bare] },
			IssueBreakdownDrafts = [new MigrationIssueBreakdownDraft("1c1c1c1c-0000-4000-8000-000000000001", issue, "draft", $"{{\"{Secret}\":1,\"title\":\"token {Secret}\",\"list\":[\"{Secret}\"]}}", "digest", null, "", "2026-01-01T00:00:00.000Z", "2026-01-01T00:00:00.000Z")],
			ProjectSettings = [new MigrationProjectSettings(project, $"{{\"k\":\"{Secret}\"}}")],
			Instructions = new MigrationInstructions(
				[new MigrationInstructionOverride($"skill/{Secret}", "skill", $"o {Secret}", 1, Sha($"o {Secret}"), "0.1.0")],
				[new MigrationInstructionFragment($"personal/{Secret}", 1, $"f {Secret}", Sha($"f {Secret}"), false)],
				[new MigrationInstructionHistoryEntry($"skill/{Secret}", 1, "skill", $"h {Secret}", Sha($"h {Secret}"), "0.1.0", false)]),
		};
	}

	private static string Everything(MigrationBundle bundle)
	{
		var json = JsonSerializer.Serialize(bundle, RpcWire.JsonOptions);
		var text = new System.Text.StringBuilder(json);
		void Walk(JsonNode? node)
		{
			switch (node)
			{
				case JsonObject obj:
					foreach (var (_, child) in obj) Walk(child);
					break;
				case JsonArray array:
					foreach (var child in array) Walk(child);
					break;
				case JsonValue value when value.TryGetValue<string>(out var item) && item.Length >= 8:
					var buffer = new byte[item.Length];
					if (Convert.TryFromBase64String(item, buffer, out var count))
					{
						text.Append('\n').Append(System.Text.Encoding.UTF8.GetString(buffer, 0, count));
					}

					break;
			}
		}

		Walk(JsonNode.Parse(json));
		return text.ToString();
	}

	[Test]
	public async Task Every_text_of_the_model_loses_its_secret_and_the_histories_stay_valid()
	{
		var bundle = WithSecretEverywhere(Fixture());
		var projectId = bundle.Chains.Entities.Single(chain => chain.Head.Kind == "project").Head.Id;
		await Assert.That(Everything(bundle)).Contains(Secret);
		await Assert.That(bundle.Chains.IssueComments.Count).IsGreaterThan(0);
		await Assert.That(bundle.Chains.PlanEntries.Count).IsEqualTo(1);
		await Assert.That(bundle.Chains.ContextTerms.Count).IsGreaterThan(0);
		await Assert.That(bundle.Chains.Contexts.Count).IsGreaterThan(0);

		var result = MirrorRedaction.Redact(bundle);

		ProjectBundle.Validate(result.Bundle, projectId);
		await Assert.That(Everything(result.Bundle).Contains(Secret[4..], StringComparison.Ordinal)).IsFalse();
		await Assert.That(Everything(result.Bundle)).Contains("[REDACTED:github-token]");
		await Assert.That(Everything(result.Bundle).Contains("plainpassword1", StringComparison.Ordinal)).IsFalse();
		await Assert.That(string.Join('|', result.Bundle.Chains.CompletionObservations!.Select(item => item.RepositoryIdentity))).IsEqualTo("https://user:***@github.com/x/y.git|https://user:***@github.com/x/y.git|[REDACTED:github-token]");
		await Assert.That(result.Findings.All(finding => !finding.FileName.Contains(Secret, StringComparison.Ordinal))).IsTrue();
		await Assert.That(result.Bundle.Chains.ContextTerms.All(chain => !chain.Head.Avoid.Contains(Secret))).IsTrue();
		// The draft JSON keeps its shape. A secret in a key or in a value is replaced, and the key is still a key.
		var draft = JsonNode.Parse(result.Bundle.IssueBreakdownDrafts.Single().SnapshotJson)!.AsObject();
		await Assert.That(draft["title"]!.GetValue<string>()).IsEqualTo("token [REDACTED:github-token]");
		await Assert.That(draft.ContainsKey("[REDACTED:github-token]")).IsTrue();
	}

	[Test]
	public async Task A_model_with_no_secret_is_returned_as_it_is()
	{
		var bundle = Fixture();

		var result = MirrorRedaction.Redact(bundle);

		await Assert.That(ReferenceEquals(result.Bundle, bundle)).IsTrue();
		await Assert.That(result.Findings).IsEmpty();
	}

	internal static TenantArchiveContent WithBrokenContextPatch(TenantArchiveContent content) =>
		content with { Contexts = [.. content.Contexts.Select(chain => chain with { Deltas = [.. chain.Deltas.Select(delta => delta.Revision == 2 ? delta with { ReversePatch = [1, 1, 100] } : delta)] })] };

	internal static TenantArchiveContent WithBrokenTermPatch(TenantArchiveContent content) =>
		content with { ContextTerms = [.. content.ContextTerms.Select(chain => chain with { Deltas = [.. chain.Deltas.Select(delta => delta.Revision == 2 ? delta with { ReversePatch = [1, 1, 100] } : delta)] })] };

	[Test]
	public async Task A_tenant_level_context_or_term_with_a_patch_that_cannot_be_applied_gives_a_synchronize_error_that_names_the_record()
	{
		var withSecrets = TenantFixture.WithSecrets();

		var context = Assert.Throws<SynchronizeException>(() => MirrorRedaction.RedactTenant(WithBrokenContextPatch(withSecrets)));
		var term = Assert.Throws<SynchronizeException>(() => MirrorRedaction.RedactTenant(WithBrokenTermPatch(withSecrets)));

		await Assert.That(context.Message).IsEqualTo("Malformed reverse field patch: payload is out of range. Record: CTX_SHARED, revision 2.");
		await Assert.That(term.Message).IsEqualTo("Malformed reverse field patch: payload is out of range. Record: TERM_SHARED, revision 2.");
	}
}
