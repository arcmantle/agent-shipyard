using AgentLogbook.Core.ProjectGroups;

namespace AgentLogbook.Core.Synchronize;

/// <summary>The request of <see cref="MigrationRpc.RestoreTenantContentMethod"/>.</summary>
public sealed record TenantContentRequest(TenantArchiveContent? Tenant);

/// <summary>The number of records of each kind in the tenant-level data. The restore returns it, and a test compares it with the archive.</summary>
public sealed record TenantContentCounts(int Themes, int CanvasScripts, int BackgroundImages, int Contexts, int ContextTerms, int ProjectGroups = 0)
{
	public static TenantContentCounts Of(TenantArchiveContent tenant) =>
		new(tenant.Themes.Count, tenant.CanvasScripts.Count, tenant.BackgroundImages.Count, tenant.Contexts.Count, tenant.ContextTerms.Count, tenant.ProjectGroups.Count);
}

/// <summary>The theme rows of one owner, in the form of the archive. The store reads them, and <see cref="TenantContent.Select"/> adds the tenant-level context chains.</summary>
public sealed record TenantThemeRows(
	IReadOnlyList<ArchiveTheme> Themes,
	IReadOnlyList<ArchiveCanvasScript> CanvasScripts,
	IReadOnlyList<ArchiveBackgroundImage> BackgroundImages)
{
	public static TenantThemeRows Empty { get; } = new([], [], []);
}

/// <summary>
/// The tenant-level data of one tenant: what the Git mirror writes into <c>&lt;tenant-id&gt;/tenant/</c> and what a restore reads back.
/// It holds the themes, the canvas scripts and the background images of the login, and the tenant-level (not project) contexts with their terms
/// and the users that wrote them. Settings of a user, instruction state and the list of projects are not part of it.
/// </summary>
public static class TenantContent
{
	/// <summary>The owner ID of the Theme Studio rows of a login. It is the same text that the web routes use, so a mirror reads the rows that the user sees.</summary>
	public static string ThemeOwnerId(string tenantId, string userName) => $"{tenantId}:{userName}";

	/// <summary>
	/// Takes the tenant-level context chains out of the chains of the tenant (a context with no scope entity, and the terms of those contexts),
	/// with the users that wrote them, and joins them to the theme rows and project groups. The legacy <c>system</c> author becomes the system user, as in a project archive.
	/// </summary>
	/// <exception cref="SynchronizeException">A chain is damaged.</exception>
	/// <exception cref="ArchiveException">The content breaks a rule of the tenant section.</exception>
	public static TenantArchiveContent Select(
		CanonicalChainBundle chains,
		TenantThemeRows themes,
		IReadOnlyList<ProjectGroupRecord>? projectGroups = null,
		IReadOnlyList<ArchiveProjectGroupCustomIcon>? projectGroupCustomIcons = null)
	{
		ArgumentNullException.ThrowIfNull(chains);
		ArgumentNullException.ThrowIfNull(themes);
		var contexts = chains.Contexts.Where(chain => chain.Head.ScopeEntityId is null).OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).ToList();
		var keys = contexts.Select(chain => chain.Head.Key).ToHashSet(StringComparer.Ordinal);
		var terms = chains.ContextTerms.Where(chain => keys.Contains(chain.Head.ContextKey)).OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).ToList();

		var authors = new HashSet<string>(StringComparer.Ordinal);
		foreach (var (createdBy, updatedBy, deltas) in contexts.Select(chain => (chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas))
			.Concat(terms.Select(chain => (chain.Head.CreatedBy, chain.Head.UpdatedBy, chain.Deltas))))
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

		var shell = new MigrationBundle(
			new CanonicalChainBundle([], contexts, terms, [], [], [], [.. chains.Users.Where(user => authors.Contains(user.Id))]),
			[],
			[],
			[],
			MigrationInstructions.Empty);
		var assigned = MigrationBundles.AssignAuthorship(shell).Chains;
		var groups = (projectGroups ?? [])
			.OrderBy(group => group.Id, StringComparer.Ordinal)
			.Select(group => group with { ProjectIds = [.. group.ProjectIds.OrderBy(id => id, StringComparer.Ordinal)] })
			.ToList();
		var groupIcons = (projectGroupCustomIcons ?? [])
			.OrderBy(icon => icon.GroupId, StringComparer.Ordinal)
			.ToList();
		return new TenantArchiveContent(themes.Themes, themes.CanvasScripts, themes.BackgroundImages, assigned.Contexts, assigned.ContextTerms, assigned.Users, groups, groupIcons);
	}

	/// <summary>The chains of a tenant section as a chain bundle, for the merge that restores them.</summary>
	public static CanonicalChainBundle Chains(TenantArchiveContent tenant) =>
		new([], tenant.Contexts, tenant.ContextTerms, [], [], [], tenant.Users);
}
