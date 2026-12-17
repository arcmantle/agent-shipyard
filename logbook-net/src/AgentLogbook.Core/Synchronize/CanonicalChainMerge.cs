using System.Text.Json.Nodes;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>
/// Compares and merges canonical bundles. A record that only one side has is taken. A record at the same revision must match. A record that
/// is ahead must extend the other chain: its reverse deltas must lead from its head to the other head. Anything else is a conflict, and
/// no history union, timestamp resolution or overwrite is tried.
/// </summary>
public static class CanonicalChainMerge
{
	private static readonly string[] BodySources = ["authored", "generated"];

	/// <summary>Checks both bundles and returns the bundle that holds the newest chain of every record.</summary>
	/// <exception cref="SynchronizeConflictError">A record is divergent or stale.</exception>
	/// <exception cref="SynchronizeException">A bundle breaks a rule of the canonical format, or two bundles reuse a reference.</exception>
	public static CanonicalChainBundle Merge(CanonicalChainBundle left, CanonicalChainBundle right)
	{
		AssertReferenceCollisions(left, right);
		Validate(left);
		Validate(right);
		return new CanonicalChainBundle(
			MergeChains(left.Entities, right.Entities, chain => chain.Head.Id, chain => chain.Head.Revision, EntityHeadsMatch, AssertEntityExtension, "entity", chain => chain.Head.Id, chain => chain.Head.ContentHash),
			MergeChains(left.Contexts, right.Contexts, chain => chain.Head.Id, chain => chain.Head.Revision, ContextHeadsMatch, AssertContextExtension, "context", chain => chain.Head.Key, chain => chain.Head.ContentHash),
			MergeChains(left.ContextTerms, right.ContextTerms, chain => chain.Head.Id, chain => chain.Head.Revision, TermHeadsMatch, AssertTermExtension, "context-term", chain => chain.Head.Id, chain => chain.Head.ContentHash),
			MergeChains(left.IssueComments, right.IssueComments, chain => chain.Head.Id, chain => chain.Head.Revision, CommentHeadsMatch, AssertCommentExtension, "issue-comment", chain => chain.Head.Id, chain => chain.Head.ContentHash),
			MergeChains(left.PlanEntries, right.PlanEntries, chain => chain.Head.Id, chain => chain.Head.Revision, PlanEntryHeadsMatch, AssertPlanEntryExtension, "plan-entry", chain => chain.Head.Id, chain => chain.Head.ContentHash),
			left.CompletionObservations is null && right.CompletionObservations is null
				? null
				: MergeObservations(left.CompletionObservations ?? [], right.CompletionObservations ?? []),
			MergeUsers(left.Users, right.Users));
	}

	/// <summary>Checks that every reference in a bundle names a record of the bundle, and that every head follows the record rules.</summary>
	/// <exception cref="SynchronizeException">The bundle breaks a rule.</exception>
	public static void Validate(CanonicalChainBundle bundle)
	{
		var entities = new Dictionary<string, CanonicalEntityHead>(StringComparer.Ordinal);
		foreach (var chain in bundle.Entities)
		{
			entities[chain.Head.Id] = chain.Head;
		}

		var planEntries = new Dictionary<string, CanonicalPlanEntryHead>(StringComparer.Ordinal);
		foreach (var chain in bundle.PlanEntries)
		{
			planEntries[chain.Head.Id] = chain.Head;
		}

		foreach (var chain in bundle.Entities)
		{
			var head = chain.Head;
			AssertHead(head.Reference, head.Id, head.Kind);
			if (!EntityRules.IsKind(head.Kind) || !BodySources.Contains(head.BodySource))
			{
				throw new SynchronizeException($"Cannot import invalid entity {head.Id}.");
			}

			if (head.ParentId is not null && !entities.ContainsKey(head.ParentId))
			{
				throw new SynchronizeException($"Missing canonical parent {head.ParentId} for {head.Id}.");
			}

			if (head.Type is not null && !EntityRules.IsType(head.Kind, head.Type))
			{
				throw new SynchronizeException($"Invalid canonical entity type {head.Type} for {head.Id}.");
			}

			var parent = head.ParentId is null ? null : entities[head.ParentId];
			if (head.Kind == "plan" && parent is not null && parent.Kind != "initiative")
			{
				throw new SynchronizeException($"Plan {head.Id} requires an initiative parent.");
			}

			if (head.Type == "pioneer-map" && parent?.Kind != "initiative")
			{
				throw new SynchronizeException($"pioneer-map {head.Id} requires an initiative parent.");
			}

			if (head.Type == "pioneer-ticket" && (parent?.Kind != "issue" || parent.Type != "pioneer-map"))
			{
				throw new SynchronizeException($"pioneer-ticket {head.Id} requires a pioneer-map parent.");
			}
		}

		foreach (var chain in bundle.Contexts)
		{
			AssertHead(chain.Head.Reference, chain.Head.Id, "context");
			if (chain.Head.ScopeEntityId is not null && !entities.ContainsKey(chain.Head.ScopeEntityId))
			{
				throw new SynchronizeException($"Missing canonical context scope {chain.Head.ScopeEntityId} for {chain.Head.Id}.");
			}
		}

		foreach (var chain in bundle.ContextTerms)
		{
			AssertHead(chain.Head.Reference, chain.Head.Id, "contextTerm");
		}

		foreach (var chain in bundle.IssueComments)
		{
			var head = chain.Head;
			AssertHead(head.Reference, head.Id, "issueComment");
			if (!entities.TryGetValue(head.IssueId, out var issue) || issue.Kind != "issue")
			{
				throw new SynchronizeException($"Missing canonical issue {head.IssueId} for comment {head.Id}.");
			}

			if (JavaScriptWhiteSpace.Trim(head.Body).Length == 0)
			{
				throw new SynchronizeException($"Issue comment {head.Id} must have a body.");
			}

			if (head.ReferencedIssueIds.Distinct(StringComparer.Ordinal).Count() != head.ReferencedIssueIds.Count)
			{
				throw new SynchronizeException($"Issue comment {head.Id} has duplicate referenced issue IDs.");
			}

			foreach (var referenced in head.ReferencedIssueIds)
			{
				if (!entities.TryGetValue(referenced, out var target) || target.Kind != "issue")
				{
					throw new SynchronizeException($"Missing canonical referenced issue {referenced} for comment {head.Id}.");
				}
			}
		}

		foreach (var chain in bundle.PlanEntries)
		{
			ValidatePlanEntry(chain.Head, entities, planEntries);
		}

		foreach (var observation in bundle.CompletionObservations ?? [])
		{
			if (!entities.TryGetValue(observation.IssueId, out var issue) || issue.Kind != "issue")
			{
				throw new SynchronizeException($"Missing canonical issue {observation.IssueId} for completion observation {observation.Id}.");
			}

			if (observation.CompletionOrdinal < 1)
			{
				throw new SynchronizeException($"Invalid completion ordinal for completion observation {observation.Id}.");
			}
		}
	}

	/// <summary>The history measures of a bundle. Only a record with at least one delta counts. Materialization depths come from the process.</summary>
	public static HistoryDiagnostics MeasureHistory(CanonicalChainBundle bundle, int entityDepth, int contextDepth, int termDepth) => new(
		MeasureKind(bundle.Entities.Select(chain => (chain.Head.Id, chain.Deltas)), entityDepth),
		MeasureKind(bundle.Contexts.Select(chain => (chain.Head.Key, chain.Deltas)), contextDepth),
		MeasureKind(bundle.ContextTerms.Select(chain => ($"{chain.Head.ContextKey}:{chain.Head.Term}", chain.Deltas)), termDepth));

	private static HistoryKindDiagnostics MeasureKind(IEnumerable<(string RecordId, IReadOnlyList<CanonicalDelta> Deltas)> records, int maxMaterializationDepth)
	{
		var populated = records
			.Where(record => record.Deltas.Count > 0)
			.Select(record => new HistoryRecordDiagnostics(record.RecordId, record.Deltas.Count, record.Deltas.Sum(delta => (long)delta.ReversePatch.Length)))
			.OrderBy(record => record.RecordId, StringComparer.Ordinal)
			.ToList();
		return new HistoryKindDiagnostics(
			populated.Sum(record => record.HistoryBytes), populated.Sum(record => record.DeltaCount), populated.Count == 0 ? 0 : populated.Max(record => record.DeltaCount),
			maxMaterializationDepth, populated);
	}

	private static void ValidatePlanEntry(CanonicalPlanEntryHead head, Dictionary<string, CanonicalEntityHead> entities, Dictionary<string, CanonicalPlanEntryHead> planEntries)
	{
		AssertHead(head.Reference, head.Id, "planEntry");
		if (!entities.TryGetValue(head.PlanId, out var plan) || plan.Kind != "plan")
		{
			throw new SynchronizeException($"Missing canonical Plan {head.PlanId} for Plan entry {head.Id}.");
		}

		if (!PlanEntryRules.IsRole(head.Role))
		{
			throw new SynchronizeException($"Invalid canonical Plan entry role {head.Role} for {head.Id}.");
		}

		if (JavaScriptWhiteSpace.Trim(head.Body).Length == 0)
		{
			throw new SynchronizeException($"Plan entry {head.Id} must have a body.");
		}

		if (head.Role == "scope" && head.ScopeDirection is null)
		{
			throw new SynchronizeException($"Scope Plan entry {head.Id} requires a scope direction.");
		}

		if (head.ScopeDirection is not null && !PlanEntryRules.IsScopeDirection(head.ScopeDirection))
		{
			throw new SynchronizeException($"Invalid canonical Plan entry scope direction {head.ScopeDirection} for {head.Id}.");
		}

		if (head.Role != "scope" && head.ScopeDirection is not null)
		{
			throw new SynchronizeException($"Only scope Plan entries can have a scope direction: {head.Id}.");
		}

		if (head.ReferencedEntityIds.Distinct(StringComparer.Ordinal).Count() != head.ReferencedEntityIds.Count)
		{
			throw new SynchronizeException($"Plan entry {head.Id} has duplicate referenced entity IDs.");
		}

		foreach (var entityId in head.ReferencedEntityIds)
		{
			if (!entities.ContainsKey(entityId))
			{
				throw new SynchronizeException($"Missing canonical referenced entity {entityId} for Plan entry {head.Id}.");
			}
		}

		if (head.SupersededEntryIds.Distinct(StringComparer.Ordinal).Count() != head.SupersededEntryIds.Count)
		{
			throw new SynchronizeException($"Plan entry {head.Id} has duplicate superseded entry IDs.");
		}

		foreach (var supersededId in head.SupersededEntryIds)
		{
			if (!planEntries.TryGetValue(supersededId, out var superseded) || superseded.PlanId != head.PlanId || superseded.Tombstone)
			{
				throw new SynchronizeException($"Missing canonical superseded Plan entry {supersededId} for Plan entry {head.Id}.");
			}

			if (head.Role == "decision" && superseded.Role is not ("question" or "decision"))
			{
				throw new SynchronizeException($"Decision Plan entry {head.Id} can supersede only question or decision Plan entries.");
			}
		}
	}

	private static void AssertHead(string reference, string id, string expectedKind)
	{
		var decoded = CanonicalReference.Decode(reference);
		if (ReferenceKinds.ToWireName(decoded.Kind) != expectedKind || decoded.StableId != id)
		{
			throw new SynchronizeException($"Canonical reference {reference} does not match {expectedKind} Stable identity {id}.");
		}
	}

	private static void AssertReferenceCollisions(CanonicalChainBundle left, CanonicalChainBundle right)
	{
		AssertUnique(left.Entities, right.Entities, chain => chain.Head.Reference, chain => chain.Head.Id, "canonical-reference");
		AssertUnique(left.Entities, right.Entities, chain => CanonicalReference.ShortReference(chain.Head.Id, chain.Head.Kind, chain.Head.ShortReference), chain => chain.Head.Id, "short-reference");
		AssertUnique(left.Contexts, right.Contexts, chain => chain.Head.Reference, chain => chain.Head.Id, "canonical-reference");
		AssertUnique(left.Contexts, right.Contexts, chain => CanonicalReference.ShortReference(chain.Head.Id, "context", chain.Head.ShortReference), chain => chain.Head.Id, "short-reference");
		AssertUnique(left.Contexts, right.Contexts, chain => chain.Head.Key, chain => chain.Head.Id, "context-key");
		AssertUnique(left.ContextTerms, right.ContextTerms, chain => CanonicalReference.ShortReference(chain.Head.Id, "contextTerm", chain.Head.ShortReference), chain => chain.Head.Id, "short-reference");
		AssertUnique(left.ContextTerms, right.ContextTerms, chain => $"{chain.Head.ContextKey}\0{chain.Head.Term.ToLowerInvariant()}", chain => chain.Head.Id, "term-name");
		AssertUnique(left.IssueComments, right.IssueComments, chain => chain.Head.Reference, chain => chain.Head.Id, "canonical-reference");
		AssertUnique(left.IssueComments, right.IssueComments, chain => CanonicalReference.ShortReference(chain.Head.Id, "issueComment", chain.Head.ShortReference), chain => chain.Head.Id, "short-reference");
		AssertUnique(left.PlanEntries, right.PlanEntries, chain => chain.Head.Reference, chain => chain.Head.Id, "canonical-reference");
		AssertUnique(left.PlanEntries, right.PlanEntries, chain => CanonicalReference.ShortReference(chain.Head.Id, "planEntry", chain.Head.ShortReference), chain => chain.Head.Id, "short-reference");
	}

	private static void AssertUnique<TChain>(
		IEnumerable<TChain> left, IEnumerable<TChain> right, Func<TChain, string> keyOf, Func<TChain, string> identityOf, string collisionClass)
	{
		var identities = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var chain in left.Concat(right))
		{
			var key = keyOf(chain);
			var identity = identityOf(chain);
			if (identities.TryGetValue(key, out var existing) && existing != identity)
			{
				throw new SynchronizeException($"Synchronization preflight {collisionClass} collision: {key}.");
			}

			identities[key] = identity;
		}
	}

	private static List<TChain> MergeChains<TChain>(
		IReadOnlyList<TChain> left, IReadOnlyList<TChain> right, Func<TChain, string> keyOf, Func<TChain, int> revisionOf,
		Func<TChain, TChain, bool> headsMatch, Action<TChain, TChain> assertExtension, string recordKind, Func<TChain, string> recordIdOf, Func<TChain, string> hashOf)
	{
		var merged = new List<TChain>(left);
		var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
		for (var index = 0; index < merged.Count; index++)
		{
			indexByKey[keyOf(merged[index])] = index;
		}

		foreach (var candidate in right)
		{
			if (!indexByKey.TryGetValue(keyOf(candidate), out var position))
			{
				indexByKey[keyOf(candidate)] = merged.Count;
				merged.Add(candidate);
				continue;
			}

			var current = merged[position];
			var candidateRevision = revisionOf(candidate);
			var currentRevision = revisionOf(current);
			if (candidateRevision == currentRevision && headsMatch(candidate, current))
			{
				continue;
			}

			if (candidateRevision > currentRevision)
			{
				assertExtension(candidate, current);
				merged[position] = candidate;
				continue;
			}

			if (candidateRevision < currentRevision)
			{
				assertExtension(current, candidate);
				continue;
			}

			throw new SynchronizeConflictError(recordKind, recordIdOf(current), currentRevision, hashOf(current));
		}

		return merged;
	}

	// ---- head comparisons ----

	private static bool EntityHeadsMatch(CanonicalEntityChain left, CanonicalEntityChain right)
	{
		var (l, r) = (left.Head, right.Head);
		return l.Reference == r.Reference
			&& CanonicalReference.ShortReference(l.Id, l.Kind, l.ShortReference) == CanonicalReference.ShortReference(r.Id, r.Kind, r.ShortReference)
			&& l.CreatedBy == r.CreatedBy && l.UpdatedBy == r.UpdatedBy && l.ContentHash == r.ContentHash && l.Kind == r.Kind && l.Title == r.Title && l.Body == r.Body
			&& l.BodySource == r.BodySource && l.Category == r.Category && l.Priority == r.Priority && l.Type == r.Type && l.Status == r.Status
			&& l.ParentId == r.ParentId && l.Tombstone == r.Tombstone;
	}

	private static bool ContextHeadsMatch(CanonicalContextChain left, CanonicalContextChain right)
	{
		var (l, r) = (left.Head, right.Head);
		return l.Reference == r.Reference
			&& CanonicalReference.ShortReference(l.Id, "context", l.ShortReference) == CanonicalReference.ShortReference(r.Id, "context", r.ShortReference)
			&& l.CreatedBy == r.CreatedBy && l.UpdatedBy == r.UpdatedBy && l.Key == r.Key && l.ContentHash == r.ContentHash && l.ScopeEntityId == r.ScopeEntityId
			&& l.Title == r.Title && l.Summary == r.Summary;
	}

	private static bool TermHeadsMatch(CanonicalContextTermChain left, CanonicalContextTermChain right)
	{
		var (l, r) = (left.Head, right.Head);
		return l.Reference == r.Reference
			&& CanonicalReference.ShortReference(l.Id, "contextTerm", l.ShortReference) == CanonicalReference.ShortReference(r.Id, "contextTerm", r.ShortReference)
			&& l.CreatedBy == r.CreatedBy && l.UpdatedBy == r.UpdatedBy && l.ContentHash == r.ContentHash && l.ContextKey == r.ContextKey && l.Term == r.Term
			&& l.Definition == r.Definition && l.Avoid.SequenceEqual(r.Avoid) && l.Tombstone == r.Tombstone;
	}

	private static bool CommentHeadsMatch(CanonicalIssueCommentChain left, CanonicalIssueCommentChain right)
	{
		var (l, r) = (left.Head, right.Head);
		return l.Reference == r.Reference
			&& CanonicalReference.ShortReference(l.Id, "issueComment", l.ShortReference) == CanonicalReference.ShortReference(r.Id, "issueComment", r.ShortReference)
			&& l.IssueId == r.IssueId && l.CreatedBy == r.CreatedBy && l.UpdatedBy == r.UpdatedBy && l.ContentHash == r.ContentHash && l.Body == r.Body
			&& l.ReferencedIssueIds.SequenceEqual(r.ReferencedIssueIds) && l.Tombstone == r.Tombstone;
	}

	private static bool PlanEntryHeadsMatch(CanonicalPlanEntryChain left, CanonicalPlanEntryChain right)
	{
		var (l, r) = (left.Head, right.Head);
		return l.Reference == r.Reference
			&& CanonicalReference.ShortReference(l.Id, "planEntry", l.ShortReference) == CanonicalReference.ShortReference(r.Id, "planEntry", r.ShortReference)
			&& l.PlanId == r.PlanId && l.CreatedBy == r.CreatedBy && l.UpdatedBy == r.UpdatedBy && l.ContentHash == r.ContentHash && l.Role == r.Role && l.Body == r.Body
			&& l.ScopeDirection == r.ScopeDirection && l.ReferencedEntityIds.SequenceEqual(r.ReferencedEntityIds)
			&& l.SupersededEntryIds.SequenceEqual(r.SupersededEntryIds) && l.Tombstone == r.Tombstone;
	}

	// ---- extension checks: the reverse deltas of the longer chain must lead to the head of the shorter one ----

	private static void AssertEntityExtension(CanonicalEntityChain candidate, CanonicalEntityChain current)
	{
		var head = candidate.Head;
		var state = new JsonObject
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
		var expected = current.Head;
		var materialized = Walk(state, head.Revision, expected.Revision, candidate.Deltas, RevisionPatchRecordKind.Entity, expected.Id);
		if (Text(materialized, "title") != expected.Title || Text(materialized, "body") != expected.Body || Text(materialized, "bodySource") != expected.BodySource
			|| Text(materialized, "category") != expected.Category || Text(materialized, "priority") != expected.Priority || Text(materialized, "type") != expected.Type
			|| Text(materialized, "status") != expected.Status || Text(materialized, "parentId") != expected.ParentId || Flag(materialized, "tombstone") != expected.Tombstone
			|| ContentHash.ForEntity(Text(materialized, "title")!, Text(materialized, "body")!) != expected.ContentHash)
		{
			ThrowConflict("entity", expected.Id, expected.Revision, expected.ContentHash);
		}
	}

	private static void AssertContextExtension(CanonicalContextChain candidate, CanonicalContextChain current)
	{
		var head = candidate.Head;
		var materialized = Walk(
			new JsonObject { ["title"] = head.Title, ["summary"] = head.Summary }, head.Revision, current.Head.Revision, candidate.Deltas, RevisionPatchRecordKind.Context, $"context {head.Key}");
		if (Text(materialized, "title") != current.Head.Title || Text(materialized, "summary") != current.Head.Summary || head.ScopeEntityId != current.Head.ScopeEntityId
			|| ContentHash.ForContext(Text(materialized, "title")!, Text(materialized, "summary")!) != current.Head.ContentHash)
		{
			ThrowConflict("context", current.Head.Key, current.Head.Revision, current.Head.ContentHash);
		}
	}

	private static void AssertTermExtension(CanonicalContextTermChain candidate, CanonicalContextTermChain current)
	{
		var head = candidate.Head;
		var materialized = Walk(
			new JsonObject { ["term"] = head.Term, ["definition"] = head.Definition, ["avoid"] = Strings(head.Avoid), ["tombstone"] = head.Tombstone },
			head.Revision, current.Head.Revision, candidate.Deltas, RevisionPatchRecordKind.ContextTerm, $"context term {head.Term} in {head.ContextKey}");
		var avoid = StringList(materialized, "avoid");
		if (head.ContextKey != current.Head.ContextKey || Text(materialized, "term") != current.Head.Term || Text(materialized, "definition") != current.Head.Definition
			|| !avoid.SequenceEqual(current.Head.Avoid) || Flag(materialized, "tombstone") != current.Head.Tombstone
			|| ContentHash.ForContextTerm(Text(materialized, "term")!, Text(materialized, "definition")!, avoid, Flag(materialized, "tombstone")) != current.Head.ContentHash)
		{
			ThrowConflict("context-term", current.Head.Id, current.Head.Revision, current.Head.ContentHash);
		}
	}

	private static void AssertCommentExtension(CanonicalIssueCommentChain candidate, CanonicalIssueCommentChain current)
	{
		var head = candidate.Head;
		var materialized = Walk(
			new JsonObject { ["body"] = head.Body, ["referencedIssueIds"] = Strings(head.ReferencedIssueIds), ["tombstone"] = head.Tombstone },
			head.Revision, current.Head.Revision, candidate.Deltas, RevisionPatchRecordKind.IssueComment, "issue comment");
		var references = StringList(materialized, "referencedIssueIds");
		if (head.IssueId != current.Head.IssueId || Text(materialized, "body") != current.Head.Body || !references.SequenceEqual(current.Head.ReferencedIssueIds)
			|| Flag(materialized, "tombstone") != current.Head.Tombstone
			|| ContentHash.ForIssueComment(Text(materialized, "body")!, references, Flag(materialized, "tombstone")) != current.Head.ContentHash)
		{
			ThrowConflict("issue-comment", current.Head.Id, current.Head.Revision, current.Head.ContentHash);
		}
	}

	private static void AssertPlanEntryExtension(CanonicalPlanEntryChain candidate, CanonicalPlanEntryChain current)
	{
		var head = candidate.Head;
		var materialized = Walk(
			new JsonObject
			{
				["role"] = head.Role,
				["body"] = head.Body,
				["scopeDirection"] = head.ScopeDirection,
				["referencedEntityIds"] = Strings(head.ReferencedEntityIds),
				["supersededEntryIds"] = Strings(head.SupersededEntryIds),
				["tombstone"] = head.Tombstone,
			},
			head.Revision, current.Head.Revision, candidate.Deltas, RevisionPatchRecordKind.PlanEntry, "Plan entry");
		var references = StringList(materialized, "referencedEntityIds");
		var superseded = StringList(materialized, "supersededEntryIds");
		if (head.PlanId != current.Head.PlanId || Text(materialized, "role") != current.Head.Role || Text(materialized, "body") != current.Head.Body
			|| Text(materialized, "scopeDirection") != current.Head.ScopeDirection || !references.SequenceEqual(current.Head.ReferencedEntityIds)
			|| !superseded.SequenceEqual(current.Head.SupersededEntryIds) || Flag(materialized, "tombstone") != current.Head.Tombstone
			|| ContentHash.ForPlanEntry(Text(materialized, "role")!, Text(materialized, "body")!, Text(materialized, "scopeDirection"), references, superseded, Flag(materialized, "tombstone"))
				!= current.Head.ContentHash)
		{
			ThrowConflict("plan-entry", current.Head.Id, current.Head.Revision, current.Head.ContentHash);
		}
	}

	/// <summary>Applies the reverse deltas from the head revision down to the target revision.</summary>
	private static JsonObject Walk(
		JsonObject headState, int headRevision, int targetRevision, IReadOnlyList<CanonicalDelta> deltas, RevisionPatchRecordKind kind, string label)
	{
		if (deltas.Any(delta => delta.Revision < 1))
		{
			throw new SynchronizeException($"Broken delta chain for {label}: a delta has a revision below 1.");
		}

		var registry = ReversePatchRegistry.For(kind);
		var byRevision = deltas.GroupBy(delta => delta.Revision).ToDictionary(group => group.Key, group => group.First());
		var state = headState;
		for (var revision = headRevision; revision > targetRevision; revision--)
		{
			if (!byRevision.TryGetValue(revision, out var delta))
			{
				throw new SynchronizeException($"Broken delta chain for {label}: delta for revision {revision} is missing.");
			}

			try
			{
				state = ReverseFieldPatch.Apply(state, new ReverseFieldPatchTransition(delta.PatchFormat, delta.ReversePatch), registry);
			}
			catch (ReversePatchException exception)
			{
				throw new SynchronizeException(exception.Message);
			}
		}

		// The step of the target revision itself is not needed: the state of the target revision is built from the steps above it.
		// A history that ends above revision 1 is valid, but a gap between the head and the oldest step is not.
		if (byRevision.Count > 0)
		{
			for (var revision = byRevision.Keys.Min(); revision <= headRevision; revision++)
			{
				if (!byRevision.ContainsKey(revision))
				{
					throw new SynchronizeException($"Broken delta chain for {label}: delta for revision {revision} is missing.");
				}
			}
		}

		return state;
	}

	private static void ThrowConflict(string recordKind, string recordId, int revision, string contentHash) =>
		throw new SynchronizeConflictError(recordKind, recordId, revision, contentHash);

	private static string? Text(JsonObject state, string key) => state.TryGetPropertyValue(key, out var value) && value is not null ? value.GetValue<string>() : null;

	private static bool Flag(JsonObject state, string key) => state.TryGetPropertyValue(key, out var value) && value is not null && value.GetValue<bool>();

	private static List<string> StringList(JsonObject state, string key) =>
		state.TryGetPropertyValue(key, out var value) && value is JsonArray array ? [.. array.Select(item => item!.GetValue<string>())] : [];

	private static JsonArray Strings(IEnumerable<string> values) => [.. values.Select(value => (JsonNode?)JsonValue.Create(value))];

	// ---- completion observations and users ----

	private static List<CompletionObservation> MergeObservations(IReadOnlyList<CompletionObservation> left, IReadOnlyList<CompletionObservation> right)
	{
		var merged = new Dictionary<string, CompletionObservation>(StringComparer.Ordinal);
		foreach (var observation in left.Concat(right))
		{
			if (merged.TryGetValue(observation.Id, out var current) && !ObservationsMatch(current, observation))
			{
				throw new CompletionObservationConflictError(observation.Id);
			}

			merged[observation.Id] = observation;
		}

		return [.. merged.Values
			.OrderBy(observation => observation.IssueId, StringComparer.Ordinal)
			.ThenBy(observation => observation.CompletionOrdinal)
			.ThenBy(observation => observation.Id, StringComparer.Ordinal)];
	}

	/// <summary>Whether two observations hold the same immutable facts.</summary>
	public static bool ObservationsMatch(CompletionObservation left, CompletionObservation right) =>
		left.IssueId == right.IssueId && left.CompletionOrdinal == right.CompletionOrdinal && left.RepositoryIdentity == right.RepositoryIdentity
		&& left.CommitSha == right.CommitSha && left.Branch == right.Branch && left.Dirty == right.Dirty && left.CapturedAt == right.CapturedAt
		&& left.CalculatedVersionState == right.CalculatedVersionState && left.CalculatedVersion == right.CalculatedVersion
		&& left.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)).SequenceEqual(right.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)));

	private static List<UserDirectoryRecord> MergeUsers(IReadOnlyList<UserDirectoryRecord> left, IReadOnlyList<UserDirectoryRecord> right)
	{
		var users = new Dictionary<string, UserDirectoryRecord>(StringComparer.Ordinal);
		foreach (var candidate in left.Concat(right))
		{
			if (!users.TryGetValue(candidate.Id, out var current))
			{
				users[candidate.Id] = candidate;
				continue;
			}

			if (current.AuthenticationSubject != candidate.AuthenticationSubject)
			{
				throw new SynchronizeException($"User identity collision: {candidate.Id}.");
			}

			users[candidate.Id] = SelectUser(current, candidate);
		}

		return [.. users.Values.OrderBy(user => user.Id, StringComparer.Ordinal)];
	}

	private static UserDirectoryRecord SelectUser(UserDirectoryRecord left, UserDirectoryRecord right)
	{
		if (left.DisplayName is null)
		{
			return right;
		}

		if (right.DisplayName is null)
		{
			return left;
		}

		var byTime = string.CompareOrdinal(left.UpdatedAt, right.UpdatedAt);
		if (byTime != 0)
		{
			return byTime > 0 ? left : right;
		}

		return string.CompareOrdinal(left.DisplayName, right.DisplayName) > 0 ? left : right;
	}
}
