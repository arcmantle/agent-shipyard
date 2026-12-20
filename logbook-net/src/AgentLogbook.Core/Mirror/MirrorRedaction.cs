using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Mirror;

/// <summary>
/// Redacts the record model of one project before the mirror archive is written, and builds the reverse patches again for the redacted text.
/// The mirror is a derived copy, so its patches can differ from the live patches. Live data and the normal export do not use this class.
/// </summary>
/// <remarks>
/// What is redacted (with <see cref="SecretRedactor"/>):
/// the text fields of every revision of every chain (entity title and body; context title and summary; term, definition and avoid words;
/// comment body; plan entry body), the head and every older revision, so no reverse patch carries a secret;
/// the key and body of each personal instruction (overrides, fragments, history);
/// the branch, repository identity and diagnostic messages of completion observations;
/// the keys and string values of the issue breakdown drafts and of the project settings (JSON text; the structure stays).
/// Not redacted: IDs, references, enums, times, relations and the user directory.
/// A chain whose text has no secret is returned as it is. For a chain that changes, every state is redacted, the reverse patches are made again
/// with <see cref="ReverseFieldPatch.Create"/> (a patch holds no hash), and the content hash of the head is computed again with <see cref="ProjectBundle.HeadHash(CanonicalEntityHead)"/>,
/// so <see cref="ProjectBundle.Validate"/> accepts the result. An instruction hash is the SHA-256 of the redacted body.
/// </remarks>
public static class MirrorRedaction
{
	/// <summary>The redacted bundle and what was replaced. A finding names a record by its reference (never by its text) and a detector.</summary>
	public sealed record Result(MigrationBundle Bundle, IReadOnlyList<RedactionFinding> Findings);

	public static Result Redact(MigrationBundle bundle)
	{
		var findings = new Counter();
		var chains = bundle.Chains;

		var entities = chains.Entities.Select(chain =>
		{
			var (head, deltas) = RebuildChain(chain.Head.Reference, EntityState(chain.Head), chain.Head.Revision, chain.Deltas, RevisionPatchRecordKind.Entity, findings);
			return head is null ? chain : new CanonicalEntityChain(Seal(chain.Head with { Title = Text(head, "title"), Body = Text(head, "body") }), deltas!);
		}).ToList();
		var contexts = chains.Contexts.Select(chain =>
		{
			var (head, deltas) = RebuildChain(chain.Head.Reference, ProjectBundle.ContextState(chain.Head), chain.Head.Revision, chain.Deltas, RevisionPatchRecordKind.Context, findings);
			return head is null ? chain : new CanonicalContextChain(Seal(chain.Head with { Title = Text(head, "title"), Summary = Text(head, "summary") }), deltas!);
		}).ToList();
		var terms = chains.ContextTerms.Select(chain =>
		{
			var (head, deltas) = RebuildChain(chain.Head.Reference, ProjectBundle.TermState(chain.Head), chain.Head.Revision, chain.Deltas, RevisionPatchRecordKind.ContextTerm, findings);
			return head is null
				? chain
				: new CanonicalContextTermChain(Seal(chain.Head with { Term = Text(head, "term"), Definition = Text(head, "definition"), Avoid = [.. head["avoid"]!.AsArray().Select(item => item!.GetValue<string>())] }), deltas!);
		}).ToList();
		var comments = chains.IssueComments.Select(chain =>
		{
			var (head, deltas) = RebuildChain(chain.Head.Reference, ProjectBundle.CommentState(chain.Head), chain.Head.Revision, chain.Deltas, RevisionPatchRecordKind.IssueComment, findings);
			return head is null ? chain : new CanonicalIssueCommentChain(Seal(chain.Head with { Body = Text(head, "body") }), deltas!);
		}).ToList();
		var plans = chains.PlanEntries.Select(chain =>
		{
			var (head, deltas) = RebuildChain(chain.Head.Reference, ProjectBundle.PlanEntryState(chain.Head), chain.Head.Revision, chain.Deltas, RevisionPatchRecordKind.PlanEntry, findings);
			return head is null ? chain : new CanonicalPlanEntryChain(Seal(chain.Head with { Body = Text(head, "body") }), deltas!);
		}).ToList();

		var observations = chains.CompletionObservations?.Select(observation => observation with
		{
			Branch = Plain(observation.Id, observation.Branch, findings),
			RepositoryIdentity = Plain(observation.Id, observation.RepositoryIdentity is { } identity ? ShipyardData.UserSettings.MaskRepo(identity) : null, findings),
			Diagnostics = [.. observation.Diagnostics.Select(diagnostic => diagnostic with { Message = Plain(observation.Id, diagnostic.Message, findings)! })],
		}).ToList();

		var drafts = bundle.IssueBreakdownDrafts.Select(draft => draft with { SnapshotJson = Json(draft.Id, draft.SnapshotJson, findings) }).ToList();
		var settings = bundle.ProjectSettings.Select(item => item with { ProspectorSettings = Json(item.ProjectId, item.ProspectorSettings, findings) }).ToList();

		var instructions = bundle.Instructions;
		var keys = InstructionKeys(instructions, findings);
		var redactedInstructions = new MigrationInstructions(
			[.. instructions.Overrides.Select((item, index) => Sealed(item with { ItemKey = keys[item.ItemKey], Body = Plain($"instruction override {index}", item.Body, findings)! }, item.Body))],
			[.. instructions.PersonalFragments.Select((item, index) => Sealed(item with { ItemKey = keys[item.ItemKey], Body = Plain($"instruction fragment {index}", item.Body, findings)! }, item.Body))],
			[.. instructions.History.Select((item, index) => Sealed(item with { ItemKey = keys[item.ItemKey], Body = Plain($"instruction history {index}", item.Body, findings)! }, item.Body))]);

		if (findings.Total == 0)
		{
			return new Result(bundle, []);
		}

		var redacted = bundle with
		{
			Chains = chains with { Entities = entities, Contexts = contexts, ContextTerms = terms, IssueComments = comments, PlanEntries = plans, CompletionObservations = observations },
			IssueBreakdownDrafts = drafts,
			ProjectSettings = settings,
			Instructions = redactedInstructions,
		};
		return new Result(redacted, findings.ToList());
	}

	/// <summary>The redacted tenant-level data and what was replaced. A finding names a record by its ID (never by its text) and a detector.</summary>
	public sealed record TenantResult(TenantArchiveContent Tenant, IReadOnlyList<RedactionFinding> Findings);

	/// <summary>
	/// Redacts the tenant-level data (see <see cref="TenantContent"/>) in the same way as a project: the tenant-level context and term chains are redacted in
	/// every revision with the patches built again, and the text of the rows is redacted: theme name, slug, tokens and canvas script parameters (JSON text, keys
	/// and string values); canvas script name, slug, description and source; background image file name; user display name. A slug that is the same
	/// after redaction gets <c>~2</c>, <c>~3</c> and so on (the number is never derived from the secret), so the slugs stay unique.
	/// Not redacted: IDs, enums, numbers, times, the authentication subject of a user, and the bytes of a background image (an image is binary and no detector reads it).
	/// </summary>
	public static TenantResult RedactTenant(TenantArchiveContent tenant)
	{
		ArgumentNullException.ThrowIfNull(tenant);
		var findings = new Counter();
		var chains = Redact(new MigrationBundle(new CanonicalChainBundle([], tenant.Contexts, tenant.ContextTerms, [], [], [], []), [], [], [], MigrationInstructions.Empty));

		string Unique(HashSet<string> used, string value)
		{
			var unique = value;
			for (var number = 2; !used.Add(unique); number++)
			{
				unique = $"{value}~{number}";
			}

			return unique;
		}

		var scriptSlugs = new HashSet<string>(StringComparer.Ordinal);
		var scripts = tenant.CanvasScripts.OrderBy(item => item.Id, StringComparer.Ordinal).Select(item =>
		{
			var name = $"canvas script {item.Id}";
			return item with
			{
				Name = Plain(name, item.Name, findings)!, Slug = Unique(scriptSlugs, Plain(name, item.Slug, findings)!),
				Description = Plain(name, item.Description, findings)!, SourceTs = Plain(name, item.SourceTs, findings)!,
			};
		}).ToList();
		var themeSlugs = new HashSet<string>(StringComparer.Ordinal);
		var themes = tenant.Themes.OrderBy(item => item.Id, StringComparer.Ordinal).Select(item =>
		{
			var name = $"theme {item.Id}";
			return item with
			{
				Name = Plain(name, item.Name, findings)!, Slug = Unique(themeSlugs, Plain(name, item.Slug, findings)!),
				TokensJson = Json(name, item.TokensJson, findings), CanvasScriptParamsJson = Json(name, item.CanvasScriptParamsJson, findings),
			};
		}).ToList();
		var images = tenant.BackgroundImages.OrderBy(item => item.Id, StringComparer.Ordinal)
			.Select(item => item with { FileName = Plain($"background image {item.Id}", item.FileName, findings)! }).ToList();
		var groupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var projectGroups = tenant.ProjectGroups.OrderBy(item => item.Id, StringComparer.Ordinal).Select(item =>
		{
			var name = $"project group {item.Id}";
			return item with
			{
				Name = Unique(groupNames, Plain(name, item.Name, findings)!),
				Description = Plain(name, item.Description, findings),
			};
		}).ToList();
		var users = tenant.Users.OrderBy(item => item.Id, StringComparer.Ordinal)
			.Select(item => item with { DisplayName = Plain($"user {item.Id}", item.DisplayName, findings) }).ToList();

		if (findings.Total == 0 && chains.Findings.Count == 0)
		{
			return new TenantResult(tenant, []);
		}

		var redacted = tenant with
		{
			Themes = themes,
			CanvasScripts = scripts,
			BackgroundImages = images,
			Contexts = chains.Bundle.Chains.Contexts,
			ContextTerms = chains.Bundle.Chains.ContextTerms,
			Users = users,
			ProjectGroups = projectGroups,
		};
		return new TenantResult(redacted, [.. chains.Findings, .. findings.ToList()]);
	}

	/// <summary>
	/// Maps each original instruction key to its redacted key. Keys that need no redaction keep their text. Two different keys that give the same
	/// redacted text would share a file and lose a body, so the later one (in the ordinal order of the ORIGINAL keys) gets <c>~2</c>, <c>~3</c>, and so on.
	/// The number is never derived from the secret. The map is the same for overrides, fragments and history, so a key means one record family in all three sets.
	/// </summary>
	private static Dictionary<string, string> InstructionKeys(MigrationInstructions instructions, Counter findings)
	{
		var originals = instructions.Overrides.Select(item => item.ItemKey)
			.Concat(instructions.PersonalFragments.Select(item => item.ItemKey))
			.Concat(instructions.History.Select(item => item.ItemKey))
			.Distinct(StringComparer.Ordinal)
			.Order(StringComparer.Ordinal)
			.ToList();
		var map = new Dictionary<string, string>(StringComparer.Ordinal);
		var used = new HashSet<string>(StringComparer.Ordinal);
		var redacted = originals.ToDictionary(key => key, key => findings.Redact("instruction key", key), StringComparer.Ordinal);
		foreach (var key in originals.Where(key => redacted[key] == key))
		{
			map[key] = key;
			used.Add(key);
		}

		foreach (var key in originals.Where(key => redacted[key] != key))
		{
			var unique = redacted[key];
			for (var number = 2; !used.Add(unique); number++)
			{
				unique = $"{redacted[key]}~{number}";
			}

			map[key] = unique;
		}

		return map;
	}

	private static JsonObject EntityState(CanonicalEntityHead head) => ProjectBundle.EntityState(head);

	private static string Text(JsonObject state, string key) => state[key]!.GetValue<string>();

	private static CanonicalEntityHead Seal(CanonicalEntityHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalContextHead Seal(CanonicalContextHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalContextTermHead Seal(CanonicalContextTermHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalIssueCommentHead Seal(CanonicalIssueCommentHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	private static CanonicalPlanEntryHead Seal(CanonicalPlanEntryHead head) => head with { ContentHash = ProjectBundle.HeadHash(head) };

	// The instruction hash is the SHA-256 of the body. It only changes when the body changed.
	private static T Sealed<T>(T record, string originalBody) where T : class => record switch
	{
		MigrationInstructionOverride item when item.Body != originalBody => item with { ContentHash = BodyHash(item.Body) } as T ?? record,
		MigrationInstructionFragment item when item.Body != originalBody => item with { ContentHash = BodyHash(item.Body) } as T ?? record,
		MigrationInstructionHistoryEntry item when item.Body != originalBody => item with { ContentHash = BodyHash(item.Body) } as T ?? record,
		_ => record,
	};

	private static string BodyHash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

	/// <summary>
	/// Walks the chain from the head back to the oldest state, redacts each state, and makes the reverse patches again.
	/// Gives <see langword="null"/> for the head state when no state has a secret: the chain stays as it is.
	/// </summary>
	private static (JsonObject? Head, IReadOnlyList<CanonicalDelta>? Deltas) RebuildChain(
		string reference, JsonObject headState, int headRevision, IReadOnlyList<CanonicalDelta> deltas, RevisionPatchRecordKind kind, Counter findings)
	{
		var registry = ReversePatchRegistry.For(kind);
		var ordered = deltas.OrderByDescending(delta => delta.Revision).ToList();
		var states = new List<JsonObject> { headState };
		foreach (var delta in ordered)
		{
			try
			{
				states.Add(ReverseFieldPatch.Apply(states[^1], new ReverseFieldPatchTransition(delta.PatchFormat, delta.ReversePatch), registry));
			}
			catch (ReversePatchException exception)
			{
				throw new SynchronizeException($"{exception.Message} Record: {reference}, revision {delta.Revision}.");
			}
		}

		var changed = false;
		var redacted = new List<JsonObject>();
		foreach (var state in states)
		{
			var copy = (JsonObject)state.DeepClone();
			foreach (var (key, value) in copy.ToList())
			{
				switch (value)
				{
					case JsonValue text when text.TryGetValue<string>(out var original):
						var next = findings.Redact(reference, original);
						if (next != original)
						{
							copy[key] = next;
							changed = true;
						}

						break;
					case JsonArray array when array.All(item => item is JsonValue v && v.TryGetValue<string>(out _)):
						for (var index = 0; index < array.Count; index++)
						{
							var original2 = array[index]!.GetValue<string>();
							var next2 = findings.Redact(reference, original2);
							if (next2 != original2)
							{
								array[index] = next2;
								changed = true;
							}
						}

						break;
				}
			}

			redacted.Add(copy);
		}

		if (!changed)
		{
			return (null, null);
		}

		var rebuilt = new List<CanonicalDelta>();
		for (var index = 0; index < ordered.Count; index++)
		{
			var patch = ReverseFieldPatch.Create(redacted[index], redacted[index + 1], registry);
			rebuilt.Add(ordered[index] with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch });
		}

		return (redacted[0], rebuilt);
	}

	private static string? Plain(string name, string? text, Counter findings) => text is null ? null : findings.Redact(name, text);

	/// <summary>JSON text: the keys and the string values are redacted and the structure stays. Text that is not JSON is redacted as plain text.</summary>
	private static string Json(string name, string text, Counter findings)
	{
		JsonNode? node;
		try
		{
			node = JsonNode.Parse(text);
		}
		catch (JsonException)
		{
			return findings.Redact(name, text);
		}

		var changed = false;
		JsonNode? Walk(JsonNode? item)
		{
			switch (item)
			{
				case JsonValue value when value.TryGetValue<string>(out var original):
					var next = findings.Redact(name, original);
					changed |= next != original;
					return next == original ? item : JsonValue.Create(next);
				case JsonObject obj:
					// A key can be a secret too. Keys are redacted, and a clash after redaction gets a number, so no value is lost.
					var entries = obj.ToList();
					obj.Clear();
					foreach (var (key, child) in entries)
					{
						var redactedKey = findings.Redact(name, key);
						changed |= redactedKey != key;
						var unique = redactedKey;
						for (var number = 2; obj.ContainsKey(unique); number++)
						{
							unique = $"{redactedKey}~{number}";
						}

						obj[unique] = Walk(child);
					}

					return obj;
				case JsonArray array:
					for (var index = 0; index < array.Count; index++)
					{
						var child = array[index];
						var replaced = Walk(child);
						if (!ReferenceEquals(replaced, child))
						{
							array[index] = replaced;
						}
					}

					return array;
				default:
					return item;
			}
		}

		Walk(node);
		return changed ? node!.ToJsonString() : text;
	}

	private sealed class Counter
	{
		private readonly Dictionary<(string Name, string Detector), int> _counts = [];

		public int Total => _counts.Values.Sum();

		public string Redact(string name, string text)
		{
			var result = SecretRedactor.Redact(name, text);
			foreach (var finding in result.Findings)
			{
				_counts[(name, finding.DetectorName)] = _counts.GetValueOrDefault((name, finding.DetectorName)) + finding.Count;
			}

			return result.Text;
		}

		public IReadOnlyList<RedactionFinding> ToList() =>
			[.. _counts.OrderBy(pair => pair.Key.Name, StringComparer.Ordinal).ThenBy(pair => pair.Key.Detector, StringComparer.Ordinal).Select(pair => new RedactionFinding(pair.Key.Name, pair.Key.Detector, pair.Value))];
	}
}
