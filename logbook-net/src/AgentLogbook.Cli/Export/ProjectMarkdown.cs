using System.Text.Json.Nodes;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Export;

/// <summary>
/// The single-file report of the whole project: the front matter, the summary, the user directory, every entity and relation, and the report of each
/// initiative one level lower. It is the port of <c>renderProjectMarkdownExport</c>.
/// </summary>
internal static class ProjectMarkdown
{
	/// <summary>The report. <paramref name="commentsByIssueId"/> holds every comment of each issue of the snapshot.</summary>
	public static string Render(DatabaseSnapshot input, IReadOnlyDictionary<string, IReadOnlyList<IssueCommentRecord>> commentsByIssueId, TimeProvider clock)
	{
		var snapshot = InCreationOrder(input);
		var frontmatter = new JsonObject
		{
			["type"] = "project-export",
			["generatedAt"] = snapshot.GeneratedAt,
			["counts"] = new JsonObject
			{
				["entities"] = snapshot.Entities.Count,
				["relations"] = snapshot.Relations.Count,
				["initiatives"] = snapshot.Initiatives.Count,
				["projectAdrs"] = snapshot.ProjectAdrs.Count,
				["orphans"] = snapshot.Orphans.Count,
			},
			["connections"] = ExportMarkdown.SummarizeRelations(snapshot.Relations),
			["sharedContext"] = ExportMarkdown.SummarizeContext(snapshot.Contexts.Shared),
		};

		var initiatives = string.Join("\n\n", snapshot.Initiatives.Select(bundle =>
		{
			var context = snapshot.Contexts.Initiatives.FirstOrDefault(details => details.Context.ScopeEntityId == bundle.Initiative.Id) ?? EmptyInitiativeContext(bundle.Initiative);
			return ExportMarkdown.RenderInitiative(
				new InitiativeMarkdownExport(bundle, context, snapshot.Relations, commentsByIssueId, snapshot.PlanEntries, snapshot.Users),
				clock,
				includeFrontmatter: false,
				headingLevel: 2);
		}));
		string[] sections =
		[
			ExportMarkdown.RenderFrontmatter(frontmatter),
			"# Project Export",
			string.Join("\n", $"Generated at: {snapshot.GeneratedAt}", $"Initiatives: {snapshot.Initiatives.Count}", $"Entities: {snapshot.Entities.Count}", $"Relations: {snapshot.Relations.Count}"),
			RenderUserDirectory(snapshot),
			ExportMarkdown.RenderEntityCollection("Entities", snapshot.Entities, 2, commentsByIssueId, snapshot.Users, snapshot.PlanEntries),
			ExportMarkdown.RenderRelationsSection("Relations", snapshot.Relations, 2),
			initiatives,
		];
		return string.Join("\n\n", sections.Where(section => section.Length > 0));
	}

	/// <summary>The snapshot with the entities, relations and initiatives in the order of creation (see <see cref="ExportMarkdown.InCreationOrder(InitiativeMarkdownExport)"/>).</summary>
	private static DatabaseSnapshot InCreationOrder(DatabaseSnapshot snapshot) => snapshot with
	{
		Entities = [.. snapshot.Entities.OrderBy(entity => entity.CreatedAt, StringComparer.Ordinal).ThenBy(entity => entity.Id, StringComparer.Ordinal)],
		Relations = ExportMarkdown.InCreationOrder(snapshot.Relations),
		Initiatives = [.. snapshot.Initiatives.OrderBy(bundle => bundle.Initiative.CreatedAt, StringComparer.Ordinal).ThenBy(bundle => bundle.Initiative.Id, StringComparer.Ordinal).Select(ExportMarkdown.InCreationOrder)],
	};

	private static string RenderUserDirectory(DatabaseSnapshot snapshot)
	{
		var ids = new HashSet<string>(StringComparer.Ordinal);
		foreach (var entity in snapshot.Entities)
		{
			ids.Add(entity.CreatedBy);
			ids.Add(entity.UpdatedBy);
		}

		ids.UnionWith(snapshot.Relations.Select(relation => relation.CreatedBy));
		foreach (var details in new[] { snapshot.Contexts.Shared }.Concat(snapshot.Contexts.Initiatives))
		{
			if (details.Context.CreatedBy is { } created)
			{
				ids.Add(created);
			}

			if (details.Context.UpdatedBy is { } updated)
			{
				ids.Add(updated);
			}

			foreach (var term in details.Terms)
			{
				ids.Add(term.CreatedBy);
				ids.Add(term.UpdatedBy);
			}
		}

		var users = snapshot.Users.Where(user => ids.Contains(user.Id)).ToList();
		return users.Count == 0
			? "## User Directory\n\nNone."
			: string.Join("\n", ["## User Directory", .. users.Select(user => $"- {user.Id}: {user.AuthenticationSubject}{(string.IsNullOrEmpty(user.DisplayName) ? "" : $" ({user.DisplayName})")}")]);
	}

	private static ContextDetails EmptyInitiativeContext(EntityRecord initiative) => new(
		new ContextRecord(null, null, null, null, null, initiative.Id, "initiative", initiative.Id, initiative.Title, $"{initiative.Title} Context", "", 0, "", null, null, false),
		[]);
}
