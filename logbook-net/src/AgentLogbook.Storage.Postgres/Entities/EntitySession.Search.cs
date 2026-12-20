using AgentLogbook.Core.Entities;
using System.Globalization;
using Dapper;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Search;
using AgentLogbook.Core.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

internal sealed partial class EntitySession
{
	private sealed class SearchDocumentRow
	{
		public string SourceType { get; init; } = "";

		public string SourceId { get; init; } = "";

		public string? Reference { get; init; }

		public string ShortReference { get; init; } = "";

		public string Title { get; init; } = "";

		public string? ParentId { get; init; }

		public string? ParentLabel { get; init; }

		public string ProjectId { get; init; } = "";

		public string ProjectLabel { get; init; } = "";

		public string? StatusOrRole { get; init; }

		public string UpdatedAt { get; init; } = "";

		public string Body { get; init; } = "";
	}

	private sealed class CompletionObservationCompatibilityRow
	{
		public string IssueId { get; init; } = "";

		public string? RepositoryIdentity { get; init; }

		public string? CommitSha { get; init; }

		public string CalculatedVersionState { get; init; } = "";

		public string? CalculatedVersion { get; init; }
	}

	/// <summary>Searches every project of the tenant. A parse error, an unreadable request and a failed read are answers, not exceptions.</summary>
	public async Task<SearchResponse> SearchAsync(SearchRequest? input)
	{
		if (input is null)
		{
			return new SearchResponse("operational-error");
		}

		try
		{
			var query = JavaScriptWhiteSpace.Trim(input.Query);
			if (input.SourceTypes is { Count: 0 } || query.Length == 0)
			{
				return new SearchResponse("available", [], input.RetrievalDiagnostics);
			}

			var parsed = SearchQueryParser.Parse(query);
			if (parsed.Expression is not { } expression)
			{
				return new SearchResponse("parse-error", Error: parsed.Error);
			}

			var documents = (await ListSearchDocumentsAsync(SearchNarrowing.Of(expression), query))
				.Where(document => input.SourceTypes is null || input.SourceTypes.Contains(document.SourceType))
				.ToList();
			if (input.ScopeMissing && documents.Count > 0)
			{
				// The search reads the scope of each document, and fails at the first one.
				return new SearchResponse("operational-error");
			}

			if (input.CurrentProject)
			{
				documents = documents.Where(document => document.ProjectId == input.ProjectId).ToList();
			}
			else if (input.CurrentGroup)
			{
				var groupProjectIds = await ResolveCurrentGroupProjectIdsAsync(input.ProjectId);
				documents = documents.Where(document => groupProjectIds.Contains(document.ProjectId)).ToList();
			}
			var ranked = documents.Select(document => SearchRanking.Rank(document, query, expression)).OfType<RankedSearchDocument>().ToList();
			var compatibilities = input.RetrievalContext is { } context ? await ListCodeCompatibilitiesAsync(ranked.Where(document => document.Document is { SourceType: "entity", StatusOrRole: "done" }).Select(document => document.Document.SourceId), context) : new Dictionary<string, CodeCompatibility>();
			var compareCompatibility = input.RetrievalContext is not { HasDiagnostics: true };
			var limited = ranked
				.Select(document => document with
				{
					CodeCompatibility = compatibilities.TryGetValue(document.Document.SourceId, out var compatibility)
						? compatibility
						: input.RetrievalContext is not null && document.Document.SourceType == "entity" && document.Document.StatusOrRole == "done" ? CodeCompatibility.Unknown : null,
				})
				.OrderBy(document => document, Comparer<RankedSearchDocument>.Create((left, right) => SearchRanking.Compare(left, right, compareCompatibility)))
				.Take(SearchRpc.MaximumCandidates)
				.ToList();
			var results = limited.Take(SearchRanking.ResultCount(input.Limit, limited.Count)).Select(document => SearchRanking.ToResult(document, expression)).ToList();
			return new SearchResponse("available", results, input.RetrievalDiagnostics);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// The transaction of a failed statement is aborted, so the answer is the state and not a second read.
			return new SearchResponse("operational-error");
		}
	}

	/// <summary>The SQL that tests one record kind against a narrowing: the full-text columns, the trigram columns and the columns of the identity of the record.</summary>
	private sealed record NarrowingColumns(Func<string, string> FullText, Func<string, string> Similar, string Identity);

	private static string NarrowingSql(SearchNarrowing narrowing, NarrowingColumns columns, DynamicParameters parameters, string? identityQuery)
	{
		var index = 0;
		string Render(SearchNarrowing node)
		{
			switch (node)
			{
				case SearchNarrowing.FullText fullText:
					var tsName = $"ts{index++}";
					parameters.Add(tsName, fullText.TsQuery);
					return columns.FullText($"@{tsName}");
				case SearchNarrowing.Similar similar:
					var wordName = $"word{index++}";
					parameters.Add(wordName, similar.Word);
					return columns.Similar($"@{wordName}");
				case SearchNarrowing.All all:
					return "(" + string.Join(" AND ", all.Operands.Select(Render)) + ")";
				case SearchNarrowing.Any any:
					return "(" + string.Join(" OR ", any.Operands.Select(Render)) + ")";
				default:
					throw new InvalidOperationException($"Search narrowing {node.GetType().Name} is not supported.");
			}
		}

		var sql = Render(narrowing);
		// A word of a query can also be the identity of a record, which no column of text holds.
		return identityQuery is null ? sql : $"({sql} OR {columns.Identity})";
	}

	private async Task<IReadOnlyList<SearchDocument>> ListSearchDocumentsAsync(SearchNarrowing? narrowing, string query)
	{
		var parameters = new DynamicParameters();
		parameters.Add("defaultProjectId", DefaultWorkspace.Project.StableId);
		var identityQuery = narrowing is not null && !query.Any(char.IsWhiteSpace) ? query.ToLowerInvariant() : null;
		if (identityQuery is not null)
		{
			parameters.Add("identityQuery", identityQuery);
		}

		string FullTextOf(string column, string parameter) => $"to_tsvector('simple', {column}) @@ to_tsquery('simple', {parameter})";
		string Identity(string id, string reference, string shortReference) =>
			$"(starts_with(lower({id}::text), @identityQuery) OR starts_with(lower(COALESCE({reference}, '')), @identityQuery) OR starts_with(lower({shortReference}), @identityQuery))";
		string Filter(NarrowingColumns columns) => narrowing is null ? string.Empty : $" AND {NarrowingSql(narrowing, columns, parameters, identityQuery)}";

		var entityFilter = Filter(new NarrowingColumns(
			parameter => FullTextOf("entity.title || ' ' || entity.body", parameter),
			parameter => $"({parameter} <% (entity.title || ' ' || entity.body))",
			Identity("entity.id", "entity.reference", "entity.short_reference")));
		var planFilter = Filter(new NarrowingColumns(
			parameter => $"({FullTextOf("entry.body", parameter)} OR {FullTextOf("plan.title", parameter)})",
			parameter => $"({parameter} <% entry.body OR {parameter} <% plan.title)",
			Identity("entry.id", "entry.reference", "entry.short_reference")));
		var commentFilter = Filter(new NarrowingColumns(
			parameter => $"({FullTextOf("comment.body", parameter)} OR {FullTextOf("issue.title", parameter)})",
			parameter => $"({parameter} <% comment.body OR {parameter} <% issue.title)",
			Identity("comment.id", "comment.reference", "comment.short_reference")));
		var contextFilter = Filter(new NarrowingColumns(
			parameter => FullTextOf("context.title || ' ' || context.summary", parameter),
			parameter => $"({parameter} <% (context.title || ' ' || context.summary))",
			Identity("context.id", "context.reference", "context.short_reference")));
		var termFilter = Filter(new NarrowingColumns(
			parameter => FullTextOf("term.term || ' ' || term.definition", parameter),
			parameter => $"({parameter} <% (term.term || ' ' || term.definition))",
			Identity("term.id", "NULL", "term.short_reference")));
		if (narrowing is not null && ContainsSimilar(narrowing))
		{
			// The threshold is the one setting of the operator. It lasts to the end of the transaction of this search.
			await Execute("SELECT set_config('pg_trgm.word_similarity_threshold', @threshold, true)", new { threshold = SearchNarrowing.SimilarityThreshold(narrowing).ToString(CultureInfo.InvariantCulture) });
		}

		var rows = await Query<SearchDocumentRow>(
			$"""
			WITH structural_parents AS (
				SELECT DISTINCT ON (tenant_id, to_id) tenant_id, to_id, from_id
				FROM relations
				WHERE type IN ('owns', 'tracks', 'decomposes', 'creates', 'records')
				ORDER BY tenant_id, to_id, from_id
			)
			SELECT 'entity' AS SourceType, entity.id::text AS SourceId, entity.reference AS Reference, entity.short_reference AS ShortReference,
				entity.title AS Title, parent.id::text AS ParentId, parent.title AS ParentLabel, entity.project_id::text AS ProjectId,
				project.title AS ProjectLabel, entity.status AS StatusOrRole, entity.updated_at AS UpdatedAt, entity.body AS Body
			FROM entities AS entity
			JOIN entities AS project ON project.tenant_id = entity.tenant_id AND project.id = entity.project_id AND project.kind = 'project'
			LEFT JOIN structural_parents AS structural_parent ON structural_parent.tenant_id = entity.tenant_id AND structural_parent.to_id = entity.id
			LEFT JOIN entities AS parent ON parent.tenant_id = entity.tenant_id AND parent.id = structural_parent.from_id
			WHERE entity.tombstone = FALSE{entityFilter}
			UNION ALL
			SELECT 'plan-entry' AS SourceType, entry.id::text AS SourceId, entry.reference AS Reference, entry.short_reference AS ShortReference,
				plan.title AS Title, plan.id::text AS ParentId, plan.title AS ParentLabel, plan.project_id::text AS ProjectId,
				project.title AS ProjectLabel, entry.role AS StatusOrRole, entry.updated_at AS UpdatedAt, entry.body AS Body
			FROM plan_entries AS entry
			JOIN entities AS plan ON plan.tenant_id = entry.tenant_id AND plan.id = entry.plan_id
			JOIN entities AS project ON project.tenant_id = entry.tenant_id AND project.id = plan.project_id AND project.kind = 'project'
			WHERE entry.tombstone = FALSE{planFilter}
			UNION ALL
			SELECT 'issue-comment' AS SourceType, comment.id::text AS SourceId, comment.reference AS Reference, comment.short_reference AS ShortReference,
				issue.title AS Title, issue.id::text AS ParentId, issue.title AS ParentLabel, issue.project_id::text AS ProjectId,
				project.title AS ProjectLabel, NULL AS StatusOrRole, comment.updated_at AS UpdatedAt, comment.body AS Body
			FROM issue_comments AS comment
			JOIN entities AS issue ON issue.tenant_id = comment.tenant_id AND issue.id = comment.issue_id
			JOIN entities AS project ON project.tenant_id = comment.tenant_id AND project.id = issue.project_id AND project.kind = 'project'
			WHERE comment.tombstone = FALSE{commentFilter}
			UNION ALL
			SELECT 'context' AS SourceType, context.id::text AS SourceId, context.reference AS Reference, context.short_reference AS ShortReference,
				context.title AS Title, scope.id::text AS ParentId, scope.title AS ParentLabel, project.id::text AS ProjectId,
				project.title AS ProjectLabel, NULL AS StatusOrRole, context.updated_at AS UpdatedAt, context.summary AS Body
			FROM contexts AS context
			LEFT JOIN entities AS scope ON scope.tenant_id = context.tenant_id AND scope.id = context.scope_entity_id
			JOIN entities AS project ON project.tenant_id = context.tenant_id AND project.id = COALESCE(scope.project_id, @defaultProjectId::uuid) AND project.kind = 'project'
			WHERE TRUE{contextFilter}
			UNION ALL
			SELECT 'context-term' AS SourceType, term.id::text AS SourceId, NULL AS Reference, term.short_reference AS ShortReference,
				term.term AS Title, scope.id::text AS ParentId, scope.title AS ParentLabel, project.id::text AS ProjectId,
				project.title AS ProjectLabel, NULL AS StatusOrRole, term.updated_at AS UpdatedAt, term.definition AS Body
			FROM context_terms AS term
			JOIN contexts AS context ON context.tenant_id = term.tenant_id AND context.key = term.context_key
			LEFT JOIN entities AS scope ON scope.tenant_id = context.tenant_id AND scope.id = context.scope_entity_id
			JOIN entities AS project ON project.tenant_id = context.tenant_id AND project.id = COALESCE(scope.project_id, @defaultProjectId::uuid) AND project.kind = 'project'
			WHERE term.tombstone = FALSE{termFilter}
			""",
			parameters);
		return rows.Select(row => new SearchDocument(
			row.SourceType,
			row.SourceId,
			row.Reference ?? CanonicalReference.Encode(ReferenceKind.ContextTerm, row.SourceId),
			row.ShortReference,
			row.Title,
			row.ParentId,
			row.ParentLabel,
			row.ProjectId,
			row.ProjectLabel,
			row.StatusOrRole,
			row.UpdatedAt,
			VisibleMarkdown.ToText(row.Body))).ToList();
	}

	private static bool ContainsSimilar(SearchNarrowing narrowing) => narrowing switch
	{
		SearchNarrowing.Similar => true,
		SearchNarrowing.All all => all.Operands.Any(ContainsSimilar),
		SearchNarrowing.Any any => any.Operands.Any(ContainsSimilar),
		_ => false,
	};

	private async Task<HashSet<string>> ResolveCurrentGroupProjectIdsAsync(string? projectId)
	{
		if (string.IsNullOrEmpty(projectId) || !Guid.TryParse(projectId, out _))
		{
			return [];
		}

		var memberIds = (await Query<string>(
			"""
			WITH RECURSIVE group_tree(group_id, depth) AS (
				SELECT active.group_id, 1
				FROM project_group_members AS active
				WHERE active.tenant_id = @tenantId
					AND active.project_id = @projectId::uuid
				UNION ALL
				SELECT child.id, tree.depth + 1
				FROM project_groups AS child
				JOIN group_tree AS tree
					ON child.tenant_id = @tenantId
					AND child.parent_group_id = tree.group_id
				WHERE tree.depth < 1024
			)
			SELECT DISTINCT member.project_id::text
			FROM group_tree AS tree
			JOIN project_group_members AS member
				ON member.tenant_id = @tenantId
				AND member.group_id = tree.group_id
			""",
			new { tenantId, projectId })).ToHashSet(StringComparer.Ordinal);
		if (memberIds.Count == 0)
		{
			memberIds.Add(projectId);
		}

		return memberIds;
	}

	/// <summary>The compatibility of each completed entity of the ranked documents, from the latest completion observation of its issue.</summary>
	private async Task<Dictionary<string, CodeCompatibility>> ListCodeCompatibilitiesAsync(IEnumerable<string> doneIssueIds, WorkspaceRetrievalContext context)
	{
		var issueIds = doneIssueIds.ToArray();
		if (issueIds.Length == 0)
		{
			return [];
		}

		var rows = await Query<CompletionObservationCompatibilityRow>(
			"""
			SELECT DISTINCT ON (issue_id) issue_id::text AS IssueId, repository_identity AS RepositoryIdentity, commit_sha AS CommitSha,
				calculated_version_state AS CalculatedVersionState, calculated_version AS CalculatedVersion
			FROM completion_observations
			WHERE tenant_id = @tenantId AND issue_id = ANY(@issueIds::uuid[])
			ORDER BY issue_id, completion_ordinal DESC
			""",
			new { tenantId, issueIds });
		var byIssue = rows.ToDictionary(
			row => row.IssueId,
			row => CodeCompatibilityRules.Get(new CompletionObservationSource(row.RepositoryIdentity, row.CommitSha, row.CalculatedVersionState, row.CalculatedVersion), context));
		// A completed issue without an observation is unknown.
		return issueIds.Distinct().ToDictionary(id => id, id => byIssue.GetValueOrDefault(id, CodeCompatibility.Unknown));
	}
}
