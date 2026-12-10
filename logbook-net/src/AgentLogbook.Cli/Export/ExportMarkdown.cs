using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Export;

/// <summary>What the report of one initiative is made of.</summary>
internal sealed record InitiativeMarkdownExport(
	InitiativeBundle Bundle,
	ContextDetails Context,
	IReadOnlyList<RelationRecord> Relations,
	IReadOnlyDictionary<string, IReadOnlyList<IssueCommentRecord>> CommentsByIssueId,
	IReadOnlyList<PlanEntryRecord> PlanEntries,
	IReadOnlyList<UserDirectoryRecord> Users);

/// <summary>
/// The Markdown text of the export of an initiative: the single-file report and the files of the folder export. It is the port of the TypeScript
/// <c>export-markdown.ts</c>, with the same headings, the same metadata lines and the same YAML front matter.
/// </summary>
internal static class ExportMarkdown
{
	private static readonly string[] SectionKinds = ["prd", "userStory", "adr", "issue"];

	/// <summary>
	/// The input with every list in the order of creation. The PostgreSQL reads leave the order of the bundle lists and of the relations open, so a
	/// report would list the same records in another order from one run to the next.
	/// </summary>
	public static InitiativeMarkdownExport InCreationOrder(InitiativeMarkdownExport input) =>
		input with { Bundle = InCreationOrder(input.Bundle), Relations = InCreationOrder(input.Relations) };

	public static InitiativeBundle InCreationOrder(InitiativeBundle bundle)
	{
		static List<EntityRecord> Order(IReadOnlyList<EntityRecord> entities) =>
			[.. entities.OrderBy(entity => entity.CreatedAt, StringComparer.Ordinal).ThenBy(entity => entity.Id, StringComparer.Ordinal)];

		return bundle with { Entities = Order(bundle.Entities), Prds = Order(bundle.Prds), UserStories = Order(bundle.UserStories), Adrs = Order(bundle.Adrs), Issues = Order(bundle.Issues) };
	}

	public static IReadOnlyList<RelationRecord> InCreationOrder(IReadOnlyList<RelationRecord> relations) =>
		[.. relations.OrderBy(relation => relation.CreatedAt, StringComparer.Ordinal).ThenBy(relation => relation.FromId, StringComparer.Ordinal).ThenBy(relation => relation.ToId, StringComparer.Ordinal).ThenBy(relation => relation.Type, StringComparer.Ordinal)];

	/// <summary>The report of one initiative. <paramref name="headingLevel"/> is the level of the initiative heading.</summary>
	public static string RenderInitiative(InitiativeMarkdownExport input, TimeProvider clock, bool includeFrontmatter = true, int headingLevel = 1)
	{
		var bundle = input.Bundle;
		var bundleRelations = ScopedRelations(bundle, input.Relations);
		var frontmatter = new JsonObject
		{
			["type"] = "initiative-export",
			["initiative"] = SummarizeEntity(bundle.Initiative),
			["counts"] = new JsonObject
			{
				["entities"] = bundle.Entities.Count,
				["prds"] = bundle.Prds.Count,
				["userStories"] = bundle.UserStories.Count,
				["adrs"] = bundle.Adrs.Count,
				["issues"] = bundle.Issues.Count,
				["relations"] = bundleRelations.Count,
			},
			["connections"] = SummarizeRelations(bundleRelations),
			["context"] = SummarizeContext(input.Context),
			["generatedAt"] = Timestamp(clock.GetUtcNow().UtcDateTime),
		};

		var comments = input.CommentsByIssueId;
		string[] sections =
		[
			includeFrontmatter ? RenderFrontmatter(frontmatter) : "",
			RenderEntitySection(bundle.Initiative, headingLevel, comments, input.Users, []),
			RenderContextSection(input.Context, headingLevel + 1),
			RenderEntityCollection("PRDs", bundle.Prds, headingLevel + 1, comments, [], []),
			RenderEntityCollection("User Stories", bundle.UserStories, headingLevel + 1, comments, [], []),
			RenderEntityCollection("ADRs", bundle.Adrs, headingLevel + 1, comments, [], []),
			RenderEntityCollection("Issues", bundle.Issues, headingLevel + 1, comments, input.Users, []),
			RenderEntityCollection("Entities", OtherEntities(bundle), headingLevel + 1, comments, input.Users, input.PlanEntries),
			RenderRelationsSection("Relations", bundleRelations, headingLevel + 1),
		];
		return string.Join("\n\n", sections.Where(section => section.Length > 0));
	}

	/// <summary>The entities of a bundle that have no section of their own: everything but the initiative, PRDs, user stories, ADRs and issues.</summary>
	public static IReadOnlyList<EntityRecord> OtherEntities(InitiativeBundle bundle) =>
		[.. bundle.Entities.Where(entity => entity.Id != bundle.Initiative.Id && !SectionKinds.Contains(entity.Kind))];

	/// <summary>The relations whose two ends are both entities of the bundle.</summary>
	public static IReadOnlyList<RelationRecord> ScopedRelations(InitiativeBundle bundle, IReadOnlyList<RelationRecord> relations)
	{
		var ids = new HashSet<string>(StringComparer.Ordinal) { bundle.Initiative.Id };
		foreach (var group in new[] { bundle.Entities, bundle.Prds, bundle.UserStories, bundle.Adrs, bundle.Issues })
		{
			ids.UnionWith(group.Select(entity => entity.Id));
		}

		return [.. relations.Where(relation => ids.Contains(relation.FromId) && ids.Contains(relation.ToId))];
	}

	public static string RenderEntitySection(
		EntityRecord entity,
		int level,
		IReadOnlyDictionary<string, IReadOnlyList<IssueCommentRecord>> commentsByIssueId,
		IReadOnlyList<UserDirectoryRecord> users,
		IReadOnlyList<PlanEntryRecord> planEntries)
	{
		var lines = new List<string> { $"Kind: {entity.Kind}", $"Status: {entity.Status}" };
		if (!string.IsNullOrEmpty(entity.Category))
		{
			lines.Add($"Category: {entity.Category}");
		}

		if (!string.IsNullOrEmpty(entity.Priority))
		{
			lines.Add($"Priority: {entity.Priority}");
		}

		if (!string.IsNullOrEmpty(entity.Type))
		{
			lines.Add($"Type: {entity.Type}");
		}

		lines.AddRange([$"Created by: {entity.CreatedBy}", $"Updated by: {entity.UpdatedBy}", $"Created: {entity.CreatedAt}", $"Updated: {entity.UpdatedAt}", $"Body source: {entity.BodySource}"]);
		var body = entity.Body.Trim().Length > 0 ? entity.Body : "_No body._";
		var conversation = entity.Kind == "issue"
			? RenderConversation(commentsByIssueId.TryGetValue(entity.Id, out var comments) ? comments : [], users, level + 1)
			: "";
		var projection = entity.Kind == "plan"
			? RenderPlanProjection([.. planEntries.Where(entry => entry.PlanId == entity.Id)], level + 1)
			: "";
		string[] parts = [$"{Hashes(level)} {entity.Id} {entity.Title}", string.Join("\n", lines), body, projection, conversation];
		return string.Join("\n\n", parts.Where(part => part.Length > 0));
	}

	public static string RenderEntityCollection(
		string title,
		IReadOnlyList<EntityRecord> entities,
		int headingLevel,
		IReadOnlyDictionary<string, IReadOnlyList<IssueCommentRecord>> commentsByIssueId,
		IReadOnlyList<UserDirectoryRecord> users,
		IReadOnlyList<PlanEntryRecord> planEntries)
	{
		if (entities.Count == 0)
		{
			return $"{Hashes(headingLevel)} {title}\n\nNone.";
		}

		return string.Join("\n\n", [$"{Hashes(headingLevel)} {title}", .. entities.Select(entity => RenderEntitySection(entity, 3, commentsByIssueId, users, planEntries))]);
	}

	public static string RenderPlanProjection(IReadOnlyList<PlanEntryRecord> entries, int headingLevel)
	{
		var history = PlanProjection.ProjectHistory(entries);
		var referencesById = history.GroupBy(entry => entry.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last().Reference, StringComparer.Ordinal);
		string RenderEntry(PlanEntryRecord entry)
		{
			var references = entry.ReferencedEntityIds.Count > 0 ? $" References: {string.Join(", ", entry.ReferencedEntityIds)}." : "";
			var supersession = entry.SupersededEntryIds.Count > 0
				? $" Supersedes: {string.Join(", ", entry.SupersededEntryIds.Select(id => referencesById.GetValueOrDefault(id, id)))}."
				: "";
			return $"- {entry.Reference}: {(entry.Tombstone ? "Deleted entry" : entry.Body ?? "")}{references}{supersession}";
		}

		var current = string.Join("\n\n", PlanProjection.ProjectCurrent(entries).Select(group =>
			$"{Hashes(headingLevel + 1)} {group.Title}\n\n{(group.Entries.Count == 0 ? "None." : string.Join("\n", group.Entries.Select(RenderEntry)))}"));
		var historyText = history.Count == 0 ? "None." : string.Join("\n", history.Select(RenderEntry));
		return string.Join("\n\n", [$"{Hashes(headingLevel)} Current Plan", current, $"{Hashes(headingLevel)} Plan Entry History", historyText]);
	}

	public static string RenderConversation(IReadOnlyList<IssueCommentRecord> comments, IReadOnlyList<UserDirectoryRecord> users, int headingLevel)
	{
		var heading = $"{Hashes(headingLevel)} Conversation";
		return comments.Count == 0
			? $"{heading}\n\nNo comments."
			: string.Join("\n\n", [heading, .. comments.Select(comment => RenderComment(comment, users, headingLevel + 1))]);
	}

	private static string RenderComment(IssueCommentRecord comment, IReadOnlyList<UserDirectoryRecord> users, int headingLevel)
	{
		var metadata = string.Join(
			"\n",
			$"Created by: {ResolveUser(comment.CreatedBy, users)}",
			$"Updated by: {ResolveUser(comment.UpdatedBy, users)}",
			$"Created: {comment.CreatedAt}",
			$"Updated: {comment.UpdatedAt}",
			$"References: {(comment.ReferencedIssueIds.Count > 0 ? string.Join(", ", comment.ReferencedIssueIds) : "none")}");
		var body = comment.Tombstone ? "Deleted comment" : comment.Body ?? "";
		return string.Join("\n\n", $"{Hashes(headingLevel)} {comment.Reference}", metadata, body);
	}

	private static string ResolveUser(string userId, IReadOnlyList<UserDirectoryRecord> users)
	{
		var user = users.FirstOrDefault(candidate => candidate.Id == userId);
		if (user is null)
		{
			return userId;
		}

		return string.IsNullOrEmpty(user.DisplayName) ? user.AuthenticationSubject : $"{user.DisplayName} ({user.AuthenticationSubject})";
	}

	public static string RenderRelationsSection(string title, IReadOnlyList<RelationRecord> relations, int headingLevel)
	{
		if (relations.Count == 0)
		{
			return $"{Hashes(headingLevel)} {title}\n\nNone.";
		}

		return string.Join("\n", [$"{Hashes(headingLevel)} {title}", .. relations.Select(relation => $"- {relation.FromId} --{relation.Type}--> {relation.ToId} createdBy={relation.CreatedBy} created={relation.CreatedAt}")]);
	}

	public static string RenderContextSection(ContextDetails context, int headingLevel)
	{
		var header = $"{Hashes(headingLevel)} Context";
		var metadata = string.Join(
			"\n",
			$"Scope: {context.Context.ScopeKind}",
			$"Label: {context.Context.ScopeLabel}",
			$"Title: {context.Context.Title}",
			$"Created by: {context.Context.CreatedBy ?? "none"}",
			$"Updated by: {context.Context.UpdatedBy ?? "none"}",
			$"Summary: {context.Context.Summary}");
		if (context.Terms.Count == 0)
		{
			return string.Join("\n\n", header, metadata, "No terms.");
		}

		var terms = context.Terms.Select(term =>
			$"- {term.Term}: {term.Definition}.{(term.Avoid.Count > 0 ? $" Avoid: {string.Join(", ", term.Avoid)}." : "")} Created by: {term.CreatedBy}. Updated by: {term.UpdatedBy}.");
		return string.Join("\n\n", [header, metadata, $"{Hashes(headingLevel + 1)} Terms", .. terms]);
	}

	public static JsonObject SummarizeEntity(EntityRecord entity) => new()
	{
		["id"] = entity.Id,
		["createdBy"] = entity.CreatedBy,
		["updatedBy"] = entity.UpdatedBy,
		["kind"] = entity.Kind,
		["status"] = entity.Status,
		["title"] = entity.Title,
	};

	public static JsonObject SummarizeRelation(RelationRecord relation) => new()
	{
		["from"] = relation.FromId,
		["type"] = relation.Type,
		["to"] = relation.ToId,
		["createdBy"] = relation.CreatedBy,
		["createdAt"] = relation.CreatedAt,
	};

	public static JsonArray SummarizeRelations(IEnumerable<RelationRecord> relations) => new([.. relations.Select(relation => (JsonNode?)SummarizeRelation(relation))]);

	public static JsonObject SummarizeContext(ContextDetails context) => new()
	{
		["key"] = context.Context.Key,
		["scopeKind"] = context.Context.ScopeKind,
		["scopeEntityId"] = context.Context.ScopeEntityId,
		["scopeLabel"] = context.Context.ScopeLabel,
		["title"] = context.Context.Title,
		["summary"] = context.Context.Summary,
		["createdBy"] = context.Context.CreatedBy,
		["updatedBy"] = context.Context.UpdatedBy,
		["termCount"] = context.Terms.Count,
		["terms"] = new JsonArray([.. context.Terms.Select(term => (JsonNode?)new JsonObject
		{
			["term"] = term.Term,
			["definition"] = term.Definition,
			["avoid"] = new JsonArray([.. term.Avoid.Select(item => (JsonNode?)JsonValue.Create(item))]),
			["createdBy"] = term.CreatedBy,
			["updatedBy"] = term.UpdatedBy,
		})]),
	};

	/// <summary>The time as JavaScript <c>toISOString</c> writes it: UTC with milliseconds.</summary>
	public static string Timestamp(DateTime utc) => utc.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'", CultureInfo.InvariantCulture);

	public static string RenderFrontmatter(JsonNode value)
	{
		var builder = new StringBuilder("---\n");
		AppendYaml(builder, value, 0);
		return builder.Append("---").ToString();
	}

	private static void AppendYaml(StringBuilder builder, JsonNode? value, int indent)
	{
		var prefix = new string(' ', indent);
		switch (value)
		{
			case JsonArray array:
				if (array.Count == 0)
				{
					builder.Append(prefix).Append("[]\n");
					return;
				}

				foreach (var entry in array)
				{
					if (IsScalar(entry))
					{
						builder.Append(prefix).Append("- ").Append(Scalar(entry)).Append('\n');
					}
					else
					{
						builder.Append(prefix).Append("-\n");
						AppendYaml(builder, entry, indent + 2);
					}
				}

				return;
			case JsonObject obj:
				foreach (var (key, entry) in obj)
				{
					if (IsScalar(entry))
					{
						builder.Append(prefix).Append(key).Append(": ").Append(Scalar(entry)).Append('\n');
					}
					else if (entry is JsonArray { Count: 0 })
					{
						builder.Append(prefix).Append(key).Append(": []\n");
					}
					else
					{
						builder.Append(prefix).Append(key).Append(":\n");
						AppendYaml(builder, entry, indent + 2);
					}
				}

				return;
			default:
				builder.Append(prefix).Append(Scalar(value)).Append('\n');
				return;
		}
	}

	private static bool IsScalar(JsonNode? node) => node is null or JsonValue;

	private static string Scalar(JsonNode? node)
	{
		if (node is null)
		{
			return "null";
		}

		var value = (JsonValue)node;
		if (value.TryGetValue<string>(out var text))
		{
			return QuoteJavaScript(text);
		}

		if (value.TryGetValue<bool>(out var flag))
		{
			return flag ? "true" : "false";
		}

		return value.TryGetValue<int>(out var number) ? number.ToString(CultureInfo.InvariantCulture) : "null";
	}

	/// <summary>The text as <c>JSON.stringify</c> writes it: only quote, backslash and control characters are escaped, and a lone surrogate is escaped.</summary>
	public static string QuoteJavaScript(string text)
	{
		var builder = new StringBuilder("\"");
		for (var index = 0; index < text.Length; index++)
		{
			var character = text[index];
			switch (character)
			{
				case '"': builder.Append("\\\""); break;
				case '\\': builder.Append("\\\\"); break;
				case '\b': builder.Append("\\b"); break;
				case '\f': builder.Append("\\f"); break;
				case '\n': builder.Append("\\n"); break;
				case '\r': builder.Append("\\r"); break;
				case '\t': builder.Append("\\t"); break;
				default:
					var lone = char.IsHighSurrogate(character) && !(index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
						|| char.IsLowSurrogate(character) && !(index > 0 && char.IsHighSurrogate(text[index - 1]));
					if (character < ' ' || lone)
					{
						builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
					}
					else
					{
						builder.Append(character);
					}

					break;
			}
		}

		return builder.Append('"').ToString();
	}

	private static string Hashes(int level) => new('#', level);
}
