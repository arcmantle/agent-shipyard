using System.Text;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Export;

/// <summary>The files that the folder export of an initiative wrote. <see cref="Files"/> holds absolute paths, in ordinal order.</summary>
internal sealed record DirectoryExportResult(string Mode, string Scope, string OutputPath, IReadOnlyList<string> Files);

/// <summary>
/// The folder export of an initiative: <c>initiative.md</c> (the whole report), <c>context.md</c>, one file for each PRD, user story, ADR, issue and other
/// entity, and one file for each relation type.
/// </summary>
internal static class InitiativeDirectoryExport
{
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	/// <summary>Writes the folder. An existing output needs <paramref name="force"/> and is replaced.</summary>
	/// <exception cref="ArchiveException">The output exists and <paramref name="force"/> is not set, or the output would replace the current directory or its parent.</exception>
	public static DirectoryExportResult Write(InitiativeMarkdownExport input, TimeProvider clock, string outputPath, string currentDirectory, bool force)
	{
		var output = Path.GetFullPath(outputPath, currentDirectory);
		var bundle = input.Bundle;
		var relations = ExportMarkdown.ScopedRelations(bundle, input.Relations);
		var rendered = new List<(string Path, string Content)>();
		void Write(string relativePath, string content) =>
			rendered.Add((Path.GetFullPath(Path.Combine(output, relativePath)), content.TrimEnd() + "\n"));

		void WriteGroup(string group, IReadOnlyList<EntityRecord> entities, bool withConversation, bool withPlans)
		{
			foreach (var entity in entities)
			{
				Write(
					Path.Combine(group, $"{entity.Id}.md"),
					RenderEntity(entity, relations, withConversation ? input.CommentsByIssueId : new Dictionary<string, IReadOnlyList<IssueCommentRecord>>(), withConversation ? input.Users : [], withPlans ? input.PlanEntries : []));
			}
		}

		Write("initiative.md", ExportMarkdown.RenderInitiative(input, clock));
		Write("context.md", RenderContext(input.Context));
		WriteGroup("prds", bundle.Prds, false, false);
		WriteGroup("user-stories", bundle.UserStories, false, false);
		WriteGroup("adrs", bundle.Adrs, false, false);
		WriteGroup("issues", bundle.Issues, true, false);
		WriteGroup("entities", ExportMarkdown.OtherEntities(bundle), true, true);
		foreach (var group in relations.GroupBy(relation => relation.Type, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
		{
			Write(Path.Combine("relations", $"{group.Key}.md"), RenderRelationGroup(group.Key, [.. group]));
		}

		// Nothing is deleted or written before every file is rendered, so a failed render leaves an existing folder as it was.
		PrepareOutput(output, currentDirectory, force);
		foreach (var (path, content) in rendered)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content, Utf8);
		}

		return new DirectoryExportResult("directory", "initiative", output, [.. rendered.Select(file => file.Path).Order(StringComparer.Ordinal)]);
	}

	private static void PrepareOutput(string output, string currentDirectory, bool force)
	{
		var exists = Directory.Exists(output) || File.Exists(output);
		if (exists)
		{
			if (!force)
			{
				throw new ArchiveException($"Export output already exists: {output}. Use --force to replace it.");
			}

			// A replaced folder is deleted with all its content, so it must not hold the current directory.
			if (ContainsDirectory(ArchivePaths.RealPath(output), ArchivePaths.RealPath(currentDirectory)))
			{
				throw new ArchiveException("An export cannot replace the current directory or its parent.");
			}

			// Only the folder of an earlier initiative export is replaced, never another folder or a link.
			var report = Path.Combine(output, "initiative.md");
			if (!Directory.Exists(output) || new DirectoryInfo(output).LinkTarget is not null || !File.Exists(report) || !File.ReadAllText(report).StartsWith("---\ntype: \"initiative-export\"", StringComparison.Ordinal))
			{
				throw new ArchiveException($"Export output already exists: {output}. Use --force only to replace an initiative export.");
			}

			Directory.Delete(output, recursive: true);
		}

		Directory.CreateDirectory(output);
	}

	internal static bool ContainsDirectory(string containerPath, string targetPath) =>
		ContainsDirectory(containerPath, targetPath, OperatingSystem.IsWindows());

	internal static bool ContainsDirectory(string containerPath, string targetPath, bool isWindows)
	{
		if (!isWindows)
		{
			var relative = Path.GetRelativePath(containerPath, targetPath);
			return !Path.IsPathRooted(relative)
				&& !relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0].Equals("..", StringComparison.Ordinal);
		}

		var (containerRoot, containerSegments) = SplitWindowsPath(containerPath);
		var (targetRoot, targetSegments) = SplitWindowsPath(targetPath);
		if (!containerRoot.Equals(targetRoot, StringComparison.OrdinalIgnoreCase) || containerSegments.Count > targetSegments.Count)
		{
			return false;
		}

		for (var i = 0; i < containerSegments.Count; i++)
		{
			if (!containerSegments[i].Equals(targetSegments[i], StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
		}

		return true;
	}

	private static (string Root, List<string> Segments) SplitWindowsPath(string path)
	{
		var value = path;
		var isUnc = false;
		if (value.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
		{
			value = value[8..];
			isUnc = true;
		}
		else if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
		{
			value = value[4..];
		}

		string root;
		string remainder;
		if (isUnc || (value.Length >= 2 && IsWindowsSeparator(value[0]) && IsWindowsSeparator(value[1])))
		{
			var uncBody = isUnc ? value : value[2..];
			var uncParts = uncBody.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
			if (uncParts.Length >= 2)
			{
				root = $@"\\{uncParts[0]}\{uncParts[1]}";
				return (root, NormalizeSegments(uncParts.Skip(2)));
			}

			root = @"\\";
			remainder = uncBody;
		}
		else if (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':')
		{
			root = value[..2];
			remainder = value[2..];
		}
		else if (value.Length >= 1 && IsWindowsSeparator(value[0]))
		{
			root = @"\";
			remainder = value[1..];
		}
		else
		{
			root = string.Empty;
			remainder = value;
		}

		return (root, NormalizeSegments(remainder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)));
	}

	private static bool IsWindowsSeparator(char ch) => ch is '\\' or '/';

	private static List<string> NormalizeSegments(IEnumerable<string> rawSegments)
	{
		var segments = new List<string>();
		foreach (var segment in rawSegments)
		{
			if (segment == ".")
			{
				continue;
			}

			if (segment == "..")
			{
				if (segments.Count > 0)
				{
					segments.RemoveAt(segments.Count - 1);
				}

				continue;
			}

			segments.Add(segment);
		}

		return segments;
	}

	private static string RenderEntity(
		EntityRecord entity,
		IReadOnlyList<RelationRecord> relations,
		IReadOnlyDictionary<string, IReadOnlyList<IssueCommentRecord>> commentsByIssueId,
		IReadOnlyList<UserDirectoryRecord> users,
		IReadOnlyList<PlanEntryRecord> planEntries)
	{
		var frontmatter = new JsonObject
		{
			["id"] = entity.Id,
			["kind"] = entity.Kind,
			["status"] = entity.Status,
			["title"] = entity.Title,
			["bodySource"] = entity.BodySource,
			["category"] = entity.Category,
			["priority"] = entity.Priority,
			["type"] = entity.Type,
			["createdBy"] = entity.CreatedBy,
			["updatedBy"] = entity.UpdatedBy,
			["createdAt"] = entity.CreatedAt,
			["updatedAt"] = entity.UpdatedAt,
			["incomingConnections"] = ExportMarkdown.SummarizeRelations(relations.Where(relation => relation.ToId == entity.Id)),
			["outgoingConnections"] = ExportMarkdown.SummarizeRelations(relations.Where(relation => relation.FromId == entity.Id)),
		};
		var body = entity.Body.Trim().Length > 0 ? entity.Body : "_No body._";
		var conversation = entity.Kind == "issue"
			? ExportMarkdown.RenderConversation(commentsByIssueId.TryGetValue(entity.Id, out var comments) ? comments : [], users, 2)
			: "";
		var projection = entity.Kind == "plan"
			? ExportMarkdown.RenderPlanProjection([.. planEntries.Where(entry => entry.PlanId == entity.Id)], 2)
			: "";
		return string.Join(
			"\n\n",
			ExportMarkdown.RenderFrontmatter(frontmatter),
			$"# {entity.Id} {entity.Title}",
			$"Kind: {entity.Kind}",
			$"Status: {entity.Status}",
			body,
			projection,
			conversation);
	}

	private static string RenderContext(ContextDetails context)
	{
		var frontmatter = new JsonObject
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
		};
		var terms = context.Terms.Count == 0
			? ["No terms."]
			: context.Terms.Select(term =>
				$"- {term.Term}: {term.Definition}{(term.Avoid.Count > 0 ? $" Avoid: {string.Join(", ", term.Avoid)}." : "")} Created by: {term.CreatedBy}. Updated by: {term.UpdatedBy}.").ToArray();
		return string.Join(
			"\n\n",
			[ExportMarkdown.RenderFrontmatter(frontmatter), $"# {context.Context.Title}", context.Context.Summary.Length > 0 ? context.Context.Summary : "No summary.", "## Terms", .. terms]);
	}

	private static string RenderRelationGroup(string relationType, IReadOnlyList<RelationRecord> relations)
	{
		var frontmatter = new JsonObject
		{
			["relationType"] = relationType,
			["edgeCount"] = relations.Count,
			["edges"] = ExportMarkdown.SummarizeRelations(relations),
		};
		var lines = relations.Count == 0
			? ["None."]
			: relations.Select(relation => $"- {relation.FromId} -> {relation.ToId} ({relation.CreatedAt}, created by {relation.CreatedBy})").ToArray();
		return string.Join("\n\n", [ExportMarkdown.RenderFrontmatter(frontmatter), $"# {relationType}", .. lines]);
	}
}
