using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>
/// Shared selection and conflict-detection rules for copying a project, or a whole tenant, between local tenants.
/// Both the CLI (<c>alog tenant copy</c>) and <c>MigrationBundleStore.CopyAsync</c> use these rules.
/// </summary>
public static class LocalTenantCopy
{
	private static readonly string SeededProjectId = StableIdentity.DeriveEntity(ReferenceKind.Project, "PROJ0").StableId;
	private static readonly string SeededEpicId = StableIdentity.DeriveEntity(ReferenceKind.Epic, "EPIC0").StableId;

	/// <summary>Finds one non-tombstone project in <paramref name="bundle"/> by title, reference, short reference, or ID.</summary>
	/// <exception cref="SynchronizeException">No project matches, or more than one project matches.</exception>
	public static CanonicalEntityHead FindProject(MigrationBundle bundle, string selector)
	{
		ArgumentNullException.ThrowIfNull(bundle);
		var trimmed = selector.Trim();
		if (trimmed.Length == 0)
		{
			throw new SynchronizeException("Project name must not be empty.");
		}

		var matches = bundle.Chains.Entities
			.Select(chain => chain.Head)
			.Where(head => head.Kind == "project" && !head.Tombstone)
			.Where(head =>
				string.Equals(head.Title, trimmed, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(head.Reference, trimmed, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(head.ShortReference, trimmed, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(head.Id, trimmed, StringComparison.OrdinalIgnoreCase))
			.ToList();

		return matches.Count switch
		{
			0 => throw new SynchronizeException($"Project \"{trimmed}\" was not found in the source tenant."),
			1 => matches[0],
			_ => throw new SynchronizeException(
				$"Project \"{trimmed}\" matches more than one project ({string.Join(", ", matches.Select(head => head.Reference))}). Use a project reference instead."),
		};
	}

	/// <summary>
	/// True when <paramref name="projectId"/> is the seeded default project (<c>PROJ0</c>) and holds only its untouched bootstrap
	/// project and epic records with no authored records, contexts, comments, Plan entries, drafts, or settings.
	/// </summary>
	public static bool IsUntouchedBootstrapProject(MigrationBundle bundle, string projectId)
	{
		if (projectId != SeededProjectId)
		{
			return false;
		}

		var projectEntities = bundle.Chains.Entities
			.Where(chain => chain.Head.Id == SeededProjectId || chain.Head.ProjectId == SeededProjectId)
			.ToList();
		if (projectEntities.Count == 0)
		{
			return false;
		}

		foreach (var chain in projectEntities)
		{
			var head = chain.Head;
			if ((head.Id != SeededProjectId && head.Id != SeededEpicId)
				|| head.Revision != 1
				|| head.Tombstone
				|| head.BodySource != "generated")
			{
				return false;
			}
		}

		var entityIds = projectEntities.Select(chain => chain.Head.Id).ToHashSet(StringComparer.Ordinal);
		var hasProjectContext = bundle.Chains.Contexts.Any(chain =>
			(chain.Head.ScopeEntityId is { } scopeId && entityIds.Contains(scopeId))
			|| chain.Head.Key == ContextRpc.DefaultKey
			|| chain.Head.Key == $"{ContextRpc.DefaultKey}:PROJ0"
			|| chain.Head.Key == $"{ContextRpc.DefaultKey}:{SeededProjectId}");
		if (hasProjectContext)
		{
			return false;
		}

		if (bundle.Chains.IssueComments.Any(chain => entityIds.Contains(chain.Head.IssueId))
			|| bundle.Chains.PlanEntries.Any(chain => entityIds.Contains(chain.Head.PlanId))
			|| (bundle.Chains.CompletionObservations ?? []).Any(obs => entityIds.Contains(obs.IssueId))
			|| bundle.IssueBreakdownDrafts.Any(draft => entityIds.Contains(draft.TargetId))
			|| bundle.ProjectSettings.Any(settings => settings.ProjectId == SeededProjectId))
		{
			return false;
		}

		return !bundle.Relations.Any(relation =>
			(entityIds.Contains(relation.FromId) || entityIds.Contains(relation.ToId))
			&& !(relation.FromId == SeededProjectId && relation.ToId == SeededEpicId && relation.Type == "contains"));
	}

	/// <summary>
	/// Lists every conflict between <paramref name="sourceToCopy"/> and <paramref name="targetBundle"/>.
	/// An untouched bootstrap <c>PROJ0</c>/<c>EPIC0</c> pair on either side is not treated as a conflict.
	/// </summary>
	public static IReadOnlyList<string> FindConflicts(MigrationBundle sourceToCopy, MigrationBundle targetBundle)
	{
		ArgumentNullException.ThrowIfNull(sourceToCopy);
		ArgumentNullException.ThrowIfNull(targetBundle);

		var conflicts = new List<string>();
		var sourceBootstrapOnly = IsUntouchedBootstrapProject(sourceToCopy, SeededProjectId);
		var targetBootstrapOnly = IsUntouchedBootstrapProject(targetBundle, SeededProjectId);

		var targetProjects = targetBundle.Chains.Entities
			.Select(chain => chain.Head)
			.Where(head => head.Kind == "project" && !head.Tombstone)
			.ToList();

		var skippedBootstrapIds = new HashSet<string>(StringComparer.Ordinal);
		if (sourceBootstrapOnly || targetBootstrapOnly)
		{
			skippedBootstrapIds.Add(SeededProjectId);
			skippedBootstrapIds.Add(SeededEpicId);
		}

		foreach (var srcProject in sourceToCopy.Chains.Entities.Select(chain => chain.Head).Where(head => head.Kind == "project" && !head.Tombstone))
		{
			if (srcProject.Id == SeededProjectId && (sourceBootstrapOnly || targetBootstrapOnly))
			{
				continue;
			}

			var matchById = targetProjects.FirstOrDefault(target => target.Id == srcProject.Id);
			if (matchById is not null)
			{
				conflicts.Add($"Project \"{srcProject.Title}\" ({srcProject.Reference}) already exists in the target tenant.");
				continue;
			}

			var matchByTitle = targetProjects.FirstOrDefault(target =>
				!(target.Id == SeededProjectId && targetBootstrapOnly)
				&& string.Equals(target.Title, srcProject.Title, StringComparison.OrdinalIgnoreCase));
			if (matchByTitle is not null)
			{
				conflicts.Add($"Project \"{srcProject.Title}\" already exists in the target tenant as {matchByTitle.Reference}.");
			}
		}

		var targetEntityIds = targetBundle.Chains.Entities.Select(chain => chain.Head.Id).ToHashSet(StringComparer.Ordinal);
		foreach (var srcEntity in sourceToCopy.Chains.Entities.Select(chain => chain.Head))
		{
			if (srcEntity.Kind == "project" || skippedBootstrapIds.Contains(srcEntity.Id))
			{
				continue;
			}

			if (targetEntityIds.Contains(srcEntity.Id))
			{
				conflicts.Add($"Entity {srcEntity.Reference} already exists in the target tenant.");
			}
		}

		var targetContextKeys = targetBundle.Chains.Contexts.Select(chain => chain.Head.Key).ToHashSet(StringComparer.Ordinal);
		foreach (var srcContext in sourceToCopy.Chains.Contexts.Select(chain => chain.Head))
		{
			if (targetContextKeys.Contains(srcContext.Key))
			{
				conflicts.Add($"Context \"{srcContext.Key}\" already exists in the target tenant.");
			}
		}

		var targetTermKeys = targetBundle.Chains.ContextTerms
			.Select(chain => (chain.Head.ContextKey, chain.Head.Term))
			.ToHashSet();
		foreach (var srcTerm in sourceToCopy.Chains.ContextTerms.Select(chain => chain.Head))
		{
			if (targetTermKeys.Contains((srcTerm.ContextKey, srcTerm.Term)))
			{
				conflicts.Add($"Context term \"{srcTerm.Term}\" in \"{srcTerm.ContextKey}\" already exists in the target tenant.");
			}
		}

		return conflicts;
	}

	/// <summary>
	/// Removes untouched bootstrap <c>PROJ0</c>/<c>EPIC0</c> records from <paramref name="sourceToCopy"/> when the target already
	/// holds <c>PROJ0</c> and the source <c>PROJ0</c> is an untouched bootstrap project.
	/// </summary>
	public static MigrationBundle StripRedundantBootstrap(MigrationBundle sourceToCopy, MigrationBundle targetBundle)
	{
		var targetHasSeededProject = targetBundle.Chains.Entities.Any(chain => chain.Head.Id == SeededProjectId);
		if (!targetHasSeededProject || !IsUntouchedBootstrapProject(sourceToCopy, SeededProjectId))
		{
			return sourceToCopy;
		}

		return sourceToCopy with
		{
			Chains = sourceToCopy.Chains with
			{
				Entities = [.. sourceToCopy.Chains.Entities.Where(chain => chain.Head.Id != SeededProjectId && chain.Head.Id != SeededEpicId)],
			},
			Relations = [.. sourceToCopy.Relations.Where(relation => !(relation.FromId == SeededProjectId && relation.ToId == SeededEpicId && relation.Type == "contains"))],
		};
	}
}
