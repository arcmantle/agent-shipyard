using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>
/// Selects one project out of a migration bundle and checks a project bundle. A
/// project bundle holds exactly one project with its records, relations, drafts and settings, and every chain must replay down to its oldest step.
/// </summary>
public static class ProjectBundle
{
	private const string DefaultProjectAlias = "PROJ0";
	private const string DefaultEpicAlias = "EPIC0";

	/// <summary>Takes the records of one project, gives the bootstrap records a baseline, and checks the result.</summary>
	/// <exception cref="SynchronizeException">The selected bundle breaks a rule of a project bundle.</exception>
	public static MigrationBundle Select(MigrationBundle bundle, string projectId, bool includeInstructions = false)
	{
		var seededIds = new HashSet<string>(StringComparer.Ordinal)
		{
			StableIdentity.DeriveEntity(ReferenceKind.Project, DefaultProjectAlias).StableId,
			StableIdentity.DeriveEntity(ReferenceKind.Epic, DefaultEpicAlias).StableId,
		};
		var entities = bundle.Chains.Entities
			.Where(chain => chain.Head.Id == projectId || chain.Head.ProjectId == projectId)
			.Select(chain => WithBootstrapBaseline(chain, seededIds))
			.ToList();
		var ids = entities.Select(chain => chain.Head.Id).ToHashSet(StringComparer.Ordinal);
		var contexts = bundle.Chains.Contexts.Where(chain => IsProjectContext(chain.Head, projectId, ids)).ToList();
		var contextKeys = contexts.Select(chain => chain.Head.Key).ToHashSet(StringComparer.Ordinal);
		var contextTerms = bundle.Chains.ContextTerms.Where(chain => contextKeys.Contains(chain.Head.ContextKey)).ToList();
		var issueComments = bundle.Chains.IssueComments.Where(chain => ids.Contains(chain.Head.IssueId)).ToList();
		var planEntries = bundle.Chains.PlanEntries.Where(chain => ids.Contains(chain.Head.PlanId)).ToList();
		var observations = (bundle.Chains.CompletionObservations ?? []).Where(record => ids.Contains(record.IssueId)).ToList();
		var relations = bundle.Relations.Where(record => ids.Contains(record.FromId) || ids.Contains(record.ToId)).ToList();

		var authors = new HashSet<string>(relations.Select(record => record.CreatedBy), StringComparer.Ordinal);
		void AddAuthors(string? createdBy, string? updatedBy, IReadOnlyList<CanonicalDelta> deltas)
		{
			if (createdBy is not null)
			{
				authors.Add(createdBy);
			}

			if (updatedBy is not null)
			{
				authors.Add(updatedBy);
			}

			foreach (var delta in deltas)
			{
				authors.Add(delta.Author);
			}
		}

		foreach (var chain in entities) AddAuthors(chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas);
		foreach (var chain in contexts) AddAuthors(chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas);
		foreach (var chain in contextTerms) AddAuthors(chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas);
		foreach (var chain in issueComments) AddAuthors(chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas);
		foreach (var chain in planEntries) AddAuthors(chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas);

		var selected = new MigrationBundle(
			new CanonicalChainBundle(entities, contexts, contextTerms, issueComments, planEntries, observations, [.. bundle.Chains.Users.Where(user => authors.Contains(user.Id))]),
			relations,
			[.. bundle.IssueBreakdownDrafts.Where(record => ids.Contains(record.TargetId))],
			[.. bundle.ProjectSettings.Where(record => record.ProjectId == projectId)],
			includeInstructions ? bundle.Instructions : MigrationInstructions.Empty);
		var canonical = MigrationBundles.AssignAuthorship(selected);
		Validate(canonical, projectId, bundle);
		return canonical;
	}

	/// <summary>Checks the content hash and the delta chain of tenant-level context and term chains.</summary>
	/// <exception cref="SynchronizeException">A chain is damaged.</exception>
	internal static void ValidateTenantChains(IReadOnlyList<CanonicalContextChain> contexts, IReadOnlyList<CanonicalContextTermChain> terms)
	{
		foreach (var chain in contexts) ValidateChain(chain.Head.Reference, "context", chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), ContextState(chain.Head), chain.Deltas, RevisionPatchRecordKind.Context);
		foreach (var chain in terms) ValidateChain(chain.Head.Reference, "contextTerm", chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), TermState(chain.Head), chain.Deltas, RevisionPatchRecordKind.ContextTerm);
	}

	/// <summary>Checks that a bundle is one complete project with consistent records and chains.</summary>
	/// <param name="source">
	/// The bundle that the records came from, or <see langword="null"/>. It only helps to name the other end of a relation in the error message: it does not change what is checked.
	/// </param>
	/// <exception cref="SynchronizeException">The bundle breaks a rule of a project bundle.</exception>
	public static void Validate(MigrationBundle bundle, string projectId, MigrationBundle? source = null)
	{
		MigrationBundles.Require(bundle);
		var chains = bundle.Chains;
		var entities = new Dictionary<string, CanonicalEntityHead>(StringComparer.Ordinal);
		foreach (var chain in chains.Entities)
		{
			entities[chain.Head.Id] = chain.Head;
		}

		if (chains.Entities.Count(chain => chain.Head.Kind == "project") != 1 || !entities.TryGetValue(projectId, out var project) || project.Kind != "project")
		{
			throw new SynchronizeException("A project archive must contain exactly one project.");
		}

		foreach (var chain in chains.Entities)
		{
			var head = chain.Head;
			if (head.Id != projectId && head.ProjectId != projectId)
			{
				throw new SynchronizeException($"Record {head.Reference} belongs to another project.");
			}

			if (!EntityRules.IsKind(head.Kind) || !EntityRules.IsValidStatus(head.Kind, head.Status))
			{
				throw new SynchronizeException($"Invalid archive status: {head.Reference}.");
			}

			var visited = new HashSet<string>(StringComparer.Ordinal);
			var current = head;
			while (current.ParentId is not null)
			{
				if (!visited.Add(current.Id))
				{
					throw new SynchronizeException($"Archive parent cycle: {head.Reference}.");
				}

				current = entities.TryGetValue(current.ParentId, out var parent)
					? parent
					: throw new SynchronizeException($"Archive parent is missing: {head.Reference}.");
			}
		}

		foreach (var relation in bundle.Relations)
		{
			entities.TryGetValue(relation.FromId, out var from);
			entities.TryGetValue(relation.ToId, out var to);
			if (from is null || to is null || !EntityRules.IsAllowedRelation(from.Kind, to.Kind, relation.Type))
			{
				throw new SynchronizeException($"Invalid or external project relation: {relation.FromId} {relation.Type} {relation.ToId}. {DescribeRelationEnd("From", relation.FromId, from, source)} {DescribeRelationEnd("To", relation.ToId, to, source)}");
			}

			if (EntityRules.IsStructuralRelationType(relation.Type) && to.ParentId != relation.FromId)
			{
				throw new SynchronizeException("Archive structural relations do not match parent metadata.");
			}
		}

		var contextKeys = chains.Contexts.Select(chain => chain.Head.Key).ToHashSet(StringComparer.Ordinal);
		var entityIds = entities.Keys.ToHashSet(StringComparer.Ordinal);
		if (chains.Contexts.Any(chain => !IsProjectContext(chain.Head, projectId, entityIds)) || chains.ContextTerms.Any(chain => !contextKeys.Contains(chain.Head.ContextKey)))
		{
			throw new SynchronizeException("Archive context has an invalid project scope.");
		}

		if (HasDuplicate(chains.Entities.Select(chain => chain.Head.Id)) || HasDuplicate(chains.Contexts.Select(chain => chain.Head.Id))
			|| HasDuplicate(chains.ContextTerms.Select(chain => chain.Head.Id)) || HasDuplicate(chains.IssueComments.Select(chain => chain.Head.Id))
			|| HasDuplicate(chains.PlanEntries.Select(chain => chain.Head.Id)))
		{
			throw new SynchronizeException("Duplicate archive record ID.");
		}

		foreach (var chain in chains.Entities) ValidateChain(chain.Head.Reference, chain.Head.Kind, chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), EntityState(chain.Head), chain.Deltas, RevisionPatchRecordKind.Entity);
		foreach (var chain in chains.Contexts) ValidateChain(chain.Head.Reference, "context", chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), ContextState(chain.Head), chain.Deltas, RevisionPatchRecordKind.Context);
		foreach (var chain in chains.ContextTerms) ValidateChain(chain.Head.Reference, "contextTerm", chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), TermState(chain.Head), chain.Deltas, RevisionPatchRecordKind.ContextTerm);
		foreach (var chain in chains.IssueComments) ValidateChain(chain.Head.Reference, "issueComment", chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), CommentState(chain.Head), chain.Deltas, RevisionPatchRecordKind.IssueComment);
		foreach (var chain in chains.PlanEntries) ValidateChain(chain.Head.Reference, "planEntry", chain.Head.Revision, chain.Head.ContentHash, HeadHash(chain.Head), PlanEntryState(chain.Head), chain.Deltas, RevisionPatchRecordKind.PlanEntry);

		if (bundle.ProjectSettings.Any(record => record.ProjectId != projectId) || bundle.IssueBreakdownDrafts.Any(record => !entities.ContainsKey(record.TargetId)))
		{
			throw new SynchronizeException("Archive settings or drafts belong to another project.");
		}

		var instructions = bundle.Instructions;
		foreach (var (itemKey, body, contentHash) in instructions.Overrides.Select(record => (record.ItemKey, record.Body, record.ContentHash))
			.Concat(instructions.PersonalFragments.Select(record => (record.ItemKey, record.Body, record.ContentHash)))
			.Concat(instructions.History.Select(record => (record.ItemKey, record.Body, record.ContentHash))))
		{
			if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))) != contentHash)
			{
				throw new SynchronizeException($"Archive instruction hash mismatch: {itemKey}.");
			}
		}
	}

	/// <summary>The counts that a restore of <paramref name="bundle"/> must leave in the tenant.</summary>
	public static MigrationRecordCounts ExpectedCounts(MigrationBundle bundle)
	{
		var chains = bundle.Chains;
		var instructions = bundle.Instructions;
		return new MigrationRecordCounts(
			chains.Entities.Count, bundle.Relations.Count, chains.Contexts.Count, chains.ContextTerms.Count, chains.IssueComments.Count, chains.PlanEntries.Count,
			(chains.CompletionObservations ?? []).Count,
			chains.Entities.Sum(chain => chain.Deltas.Count) + chains.Contexts.Sum(chain => chain.Deltas.Count) + chains.ContextTerms.Sum(chain => chain.Deltas.Count)
				+ chains.IssueComments.Sum(chain => chain.Deltas.Count) + chains.PlanEntries.Sum(chain => chain.Deltas.Count),
			bundle.IssueBreakdownDrafts.Count, bundle.ProjectSettings.Count, instructions.Overrides.Count, instructions.PersonalFragments.Count, instructions.History.Count);
	}

	/// <summary>Checks that the tenant holds exactly the records of the restored bundle.</summary>
	/// <exception cref="SynchronizeException">A count differs.</exception>
	public static void VerifyRestoreCounts(MigrationBundle bundle, MigrationRecordCounts actual)
	{
		var mismatched = MigrationRecordCounts.Differences(ExpectedCounts(bundle), actual);
		if (mismatched.Count > 0)
		{
			throw new SynchronizeException($"Project restore record counts differ: {string.Join(", ", mismatched)}.");
		}
	}

	public static string HeadHash(CanonicalEntityHead head) => ContentHash.ForEntity(head.Title, head.Body);

	public static string HeadHash(CanonicalContextHead head) => ContentHash.ForContext(head.Title, head.Summary);

	public static string HeadHash(CanonicalContextTermHead head) => ContentHash.ForContextTerm(head.Term, head.Definition, head.Avoid, head.Tombstone);

	public static string HeadHash(CanonicalIssueCommentHead head) => ContentHash.ForIssueComment(head.Body, head.ReferencedIssueIds, head.Tombstone);

	public static string HeadHash(CanonicalPlanEntryHead head) =>
		ContentHash.ForPlanEntry(head.Role, head.Body, head.ScopeDirection, head.ReferencedEntityIds, head.SupersededEntryIds, head.Tombstone);

	public static JsonObject EntityState(CanonicalEntityHead head) => new()
	{
		["title"] = head.Title,
		["body"] = head.Body,
		["bodySource"] = head.BodySource,
		["category"] = head.Category,
		["priority"] = head.Priority,
		["type"] = head.Type,
		["status"] = head.Status,
		["parentId"] = head.ParentId,
		["tombstone"] = head.Tombstone,
	};

	public static JsonObject ContextState(CanonicalContextHead head) => new() { ["title"] = head.Title, ["summary"] = head.Summary };

	public static JsonObject TermState(CanonicalContextTermHead head) => new()
	{
		["term"] = head.Term,
		["definition"] = head.Definition,
		["avoid"] = Strings(head.Avoid),
		["tombstone"] = head.Tombstone,
	};

	public static JsonObject CommentState(CanonicalIssueCommentHead head) => new()
	{
		["body"] = head.Body,
		["referencedIssueIds"] = Strings(head.ReferencedIssueIds),
		["tombstone"] = head.Tombstone,
	};

	public static JsonObject PlanEntryState(CanonicalPlanEntryHead head) => new()
	{
		["role"] = head.Role,
		["body"] = head.Body,
		["scopeDirection"] = head.ScopeDirection,
		["referencedEntityIds"] = Strings(head.ReferencedEntityIds),
		["supersededEntryIds"] = Strings(head.SupersededEntryIds),
		["tombstone"] = head.Tombstone,
	};

	private static JsonArray Strings(IEnumerable<string> values) => [.. values.Select(value => (JsonNode?)JsonValue.Create(value))];

	private static bool HasDuplicate(IEnumerable<string> ids) => ids.GroupBy(id => id, StringComparer.Ordinal).Any(group => group.Count() > 1);

	private static bool IsProjectContext(CanonicalContextHead head, string projectId, HashSet<string> entityIds)
	{
		if (head.ScopeEntityId is not null)
		{
			return entityIds.Contains(head.ScopeEntityId);
		}

		if (head.Key == $"{ContextRpc.DefaultKey}:{projectId}")
		{
			return true;
		}

		var seededProjectId = StableIdentity.DeriveEntity(ReferenceKind.Project, DefaultProjectAlias).StableId;
		return projectId == seededProjectId && (head.Key == ContextRpc.DefaultKey || head.Key == $"{ContextRpc.DefaultKey}:{DefaultProjectAlias}");
	}

	// Older databases created the bootstrap project and epic records without a baseline delta.
	private static CanonicalEntityChain WithBootstrapBaseline(CanonicalEntityChain chain, HashSet<string> seededIds)
	{
		var bootstrap = seededIds.Contains(chain.Head.Id) || (chain.Head.Kind is "project" or "epic" && chain.Head.BodySource == "generated");
		if (!bootstrap || chain.Head.Revision != 1 || chain.Deltas.Count != 0 || (chain.Head.ContentHash != "" && chain.Head.ContentHash != HeadHash(chain.Head)))
		{
			return chain;
		}

		var author = chain.Head.CreatedBy ?? MigrationBundles.ReservedSystemAuthor;
		var head = chain.Head with { CreatedBy = author, UpdatedBy = chain.Head.UpdatedBy ?? MigrationBundles.ReservedSystemAuthor, ContentHash = HeadHash(chain.Head) };
		var state = EntityState(head);
		var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		return new CanonicalEntityChain(head, [new CanonicalDelta(BaselineDeltaId(head.Id), 1, author, head.CreatedAt, patch.PatchFormat, patch.ReversePatch)]);
	}

	/// <summary>A GUID that depends only on the record, so that two exports of the same bootstrap record give the same files.</summary>
	private static string BaselineDeltaId(string headId)
	{
		var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"baseline-delta:{headId}"))[..16];
		return new Guid(bytes).ToString();
	}

	/// <summary>Names one end of a refused relation: the reference, kind and project of the record, or only the ID when no record is known.</summary>
	private static string DescribeRelationEnd(string label, string id, CanonicalEntityHead? head, MigrationBundle? source)
	{
		head ??= source?.Chains.Entities.Select(chain => chain.Head).FirstOrDefault(candidate => candidate.Id == id);
		if (head is null)
		{
			return $"{label}: record {id} is not in the bundle.";
		}

		var project = head.Kind == "project" ? head.Id : head.ProjectId;
		return $"{label}: {head.Reference} ({head.Kind}, project {project ?? "none"}).";
	}

	private static void ValidateChain(
		string reference, string recordKind, int headRevision, string storedHash, string computedHash, JsonObject headState, IReadOnlyList<CanonicalDelta> deltas, RevisionPatchRecordKind kind)
	{
		if (storedHash != computedHash)
		{
			throw new SynchronizeException($"Archive content hash mismatch: {reference}.");
		}

		if (deltas.Any(delta => delta.Revision < 1))
		{
			throw new SynchronizeException($"Archive revision below 1: {reference}.");
		}

		var registry = ReversePatchRegistry.For(kind);
		var state = headState;
		var revision = headRevision;
		foreach (var delta in deltas.OrderByDescending(delta => delta.Revision))
		{
			if (delta.Revision != revision--)
			{
				throw new SynchronizeException($"Archive revision gap: {reference}.");
			}

			try
			{
				state = ReverseFieldPatch.Apply(state, new ReverseFieldPatchTransition(delta.PatchFormat, delta.ReversePatch), registry);
			}
			catch (ReversePatchException exception)
			{
				throw new SynchronizeException($"{exception.Message} Record: {reference} ({recordKind}), revision {delta.Revision}.");
			}
		}

		// The steps must be contiguous from the head down to the oldest step. A history that ends above revision 1 is valid: it means that older
		// versions are not available (a cut history, or a record that never had a step for its first revisions).
	}
}
