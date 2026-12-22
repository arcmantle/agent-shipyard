using System.Diagnostics;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Graph;

internal static class PostgresGraphWriteHelper
{
	private const int UnnestThresholdRows = 512;
	private const int WorkspaceUnnestThresholdRows = 4_000;

	private const string CopyContributionNodesSql =
		"COPY contribution_nodes (workspace, source_path, valid_from_version, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) FROM STDIN (FORMAT BINARY)";

	private const string CopyContributionEdgesSql =
		"COPY contribution_edges (workspace, source_path, valid_from_version, source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) FROM STDIN (FORMAT BINARY)";

	private const string CopyCatalogUnitsSql =
		"COPY contribution_catalog_units (workspace, source_path, valid_from_version, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source) FROM STDIN (FORMAT BINARY)";

	private const string CopyDependenciesSql =
		"COPY contribution_dependencies (workspace, source_path, valid_from_version, target_path) FROM STDIN (FORMAT BINARY)";

	private const string CopySurfacesSql =
		"COPY contribution_exported_surfaces (workspace, source_path, valid_from_version, node_id, name) FROM STDIN (FORMAT BINARY)";

	private const string CopySymbolRefsSql =
		"COPY contribution_symbol_references (workspace, source_path, valid_from_version, source_id, target, receiver_type, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) FROM STDIN (FORMAT BINARY)";

	private const string CreateWorkspaceNodesStageSql = """
		CREATE TEMP TABLE IF NOT EXISTS _wf_stage_workspace_nodes (
			workspace TEXT NOT NULL,
			version BIGINT NOT NULL,
			node_id TEXT NOT NULL,
			kind TEXT NOT NULL,
			label TEXT NOT NULL,
			qualified_name TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL
		) ON COMMIT DROP;
		""";

	private const string CopyWorkspaceNodesStageSql =
		"COPY _wf_stage_workspace_nodes (workspace, version, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) FROM STDIN (FORMAT BINARY)";

	private const string MergeWorkspaceNodesStageSql = """
		INSERT INTO workspace_nodes (
			workspace, version, node_id, kind, label, qualified_name,
			span_path, start_line, start_column, end_line, end_column,
			file_hash, extractor, provenance, confidence
		)
		SELECT workspace, version, node_id, kind, label, qualified_name,
			span_path, start_line, start_column, end_line, end_column,
			file_hash, extractor, provenance, confidence
		FROM _wf_stage_workspace_nodes
		ON CONFLICT (workspace, version, node_id) DO NOTHING;
		TRUNCATE _wf_stage_workspace_nodes;
		""";

	private const string CreateWorkspaceEdgesStageSql = """
		CREATE TEMP TABLE IF NOT EXISTS _wf_stage_workspace_edges (
			workspace TEXT NOT NULL,
			version BIGINT NOT NULL,
			source_id TEXT NOT NULL,
			target_id TEXT NOT NULL,
			relation TEXT NOT NULL,
			span_path TEXT NOT NULL,
			start_line INTEGER NOT NULL,
			start_column INTEGER NOT NULL,
			end_line INTEGER NOT NULL,
			end_column INTEGER NOT NULL,
			file_hash TEXT NOT NULL,
			extractor TEXT NOT NULL,
			provenance TEXT NOT NULL,
			confidence TEXT NOT NULL,
			resolved_fact_owner TEXT NOT NULL
		) ON COMMIT DROP;
		""";

	private const string CopyWorkspaceEdgesStageSql =
		"COPY _wf_stage_workspace_edges (workspace, version, source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, resolved_fact_owner) FROM STDIN (FORMAT BINARY)";

	private const string MergeWorkspaceEdgesStageSql = """
		INSERT INTO workspace_edges (
			workspace, version, source_id, target_id, relation,
			span_path, start_line, start_column, end_line, end_column,
			file_hash, extractor, provenance, confidence, resolved_fact_owner
		)
		SELECT workspace, version, source_id, target_id, relation,
			span_path, start_line, start_column, end_line, end_column,
			file_hash, extractor, provenance, confidence, resolved_fact_owner
		FROM _wf_stage_workspace_edges
		ON CONFLICT (workspace, version, source_id, target_id, relation) DO NOTHING;
		TRUNCATE _wf_stage_workspace_edges;
		""";

	internal static async Task ClosePriorContributionsAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		string[] sourcePaths,
		long priorVersion,
		CancellationToken cancellationToken)
	{
		if (sourcePaths.Length == 0)
		{
			return;
		}

		await using var batch = new NpgsqlBatch(connection, transaction);
		AppendClosePriorContributionCommands(batch, workspace, sourcePaths, priorVersion);
		_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	private static void AppendClosePriorContributionCommands(
		NpgsqlBatch batch,
		string workspace,
		string[] sourcePaths,
		long priorVersion)
	{
		for (var i = 0; i < PostgresSchema.ContributionTables.Length; i++)
		{
			var table = PostgresSchema.ContributionTables[i];
			var command = new NpgsqlBatchCommand(
				$"UPDATE {table} SET valid_to_version = @priorVersion WHERE workspace = @workspace AND valid_to_version IS NULL AND source_path = ANY(@sourcePaths);");
			command.Parameters.AddWithValue("priorVersion", NpgsqlDbType.Bigint, priorVersion);
			command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			command.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths);
			batch.BatchCommands.Add(command);
		}
	}

	internal static async Task FlushContributionBatchAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		List<Contribution> contributions,
		Dictionary<string, TimeSpan> timings,
		CancellationToken cancellationToken)
	{
		if (contributions.Count == 0)
		{
			return;
		}

		if (contributions.Count > 1)
		{
			contributions.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.SourcePath, b.SourcePath));
		}

		var versionLong = (long)version;
		var nodeCount = 0;
		var edgeCount = 0;
		var catalogUnitCount = 0;
		var catalogCoverageCount = 0;
		var extensionCount = 0;
		var dependencyCount = 0;
		var surfaceCount = 0;
		var diagnosticCount = 0;
		var unresolvedCount = 0;
		var bindingCount = 0;
		var symbolRefCount = 0;

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			nodeCount += c.Facts.Nodes.Count;
			edgeCount += c.Facts.Edges.Count;
			catalogUnitCount += c.CatalogUnits.Count;
			if (!c.CatalogUnitsOmitted)
			{
				catalogCoverageCount++;
			}
			extensionCount += c.Metadata.Extensions.Count;
			dependencyCount += c.Dependencies.Count;
			surfaceCount += c.ExportedSurfaces.Count;
			diagnosticCount += c.Diagnostics.Count;
			unresolvedCount += c.UnresolvedReferences.Count;
			for (var j = 0; j < c.UnresolvedReferences.Count; j++)
			{
				bindingCount += c.UnresolvedReferences[j].Bindings.Count;
			}
			symbolRefCount += c.SymbolReferences.Count;
		}

		var inlineNodes = nodeCount > 0 && nodeCount <= UnnestThresholdRows;
		var inlineEdges = edgeCount > 0 && edgeCount <= UnnestThresholdRows;
		var inlineCatalogUnits = catalogUnitCount > 0 && catalogUnitCount <= UnnestThresholdRows;
		var inlineSurfaces = surfaceCount > 0 && surfaceCount <= UnnestThresholdRows;
		var inlineSymbolRefs = symbolRefCount > 0 && symbolRefCount <= UnnestThresholdRows;

		// Execute prior-version closes + all small/metadata tables (and small main tables) in ONE pipelined NpgsqlBatch!
		var batchStarted = Stopwatch.GetTimestamp();
		var batchedTables = new List<string>(12);
		await using (var batch = new NpgsqlBatch(connection, transaction))
		{
			if (version > 1)
			{
				var sourcePaths = new string[contributions.Count];
				for (var i = 0; i < contributions.Count; i++)
				{
					sourcePaths[i] = contributions[i].SourcePath;
				}
				AppendClosePriorContributionCommands(batch, workspace, sourcePaths, versionLong - 1);
			}

			// 1. file_contributions
			AppendFileContributionsBatchCommand(batch, workspace, versionLong, contributions);
			batchedTables.Add("file_contributions");

			// Small main tables when below UnnestThresholdRows (e.g. incremental updates)
			if (inlineNodes)
			{
				AppendContributionNodesBatchCommand(batch, workspace, versionLong, contributions, nodeCount);
				batchedTables.Add("contribution_nodes");
			}
			if (inlineEdges)
			{
				AppendContributionEdgesBatchCommand(batch, workspace, versionLong, contributions, edgeCount);
				batchedTables.Add("contribution_edges");
			}
			if (inlineCatalogUnits)
			{
				AppendCatalogUnitsBatchCommand(batch, workspace, versionLong, contributions, catalogUnitCount);
			}
			if (catalogCoverageCount > 0)
			{
				AppendCatalogCoverageBatchCommand(batch, workspace, versionLong, contributions, catalogCoverageCount);
			}
			if (extensionCount > 0)
			{
				AppendExtensionsBatchCommand(batch, workspace, versionLong, contributions, extensionCount);
				batchedTables.Add("contribution_extensions");
			}
			if (dependencyCount > 0)
			{
				AppendDependenciesBatchCommand(batch, workspace, versionLong, contributions, dependencyCount);
				batchedTables.Add("contribution_dependencies");
			}
			if (inlineSurfaces)
			{
				AppendSurfacesBatchCommand(batch, workspace, versionLong, contributions, surfaceCount);
				batchedTables.Add("contribution_exported_surfaces");
			}
			if (diagnosticCount > 0)
			{
				AppendDiagnosticsBatchCommand(batch, workspace, versionLong, contributions, diagnosticCount);
				batchedTables.Add("contribution_diagnostics");
			}
			if (unresolvedCount > 0)
			{
				AppendUnresolvedBatchCommand(batch, workspace, versionLong, contributions, unresolvedCount);
				batchedTables.Add("contribution_unresolved_references");
			}
			if (bindingCount > 0)
			{
				AppendBindingsBatchCommand(batch, workspace, versionLong, contributions, bindingCount);
				batchedTables.Add("contribution_module_bindings");
			}
			if (inlineSymbolRefs)
			{
				AppendSymbolRefsBatchCommand(batch, workspace, versionLong, contributions, symbolRefCount);
				batchedTables.Add("contribution_symbol_references");
			}

			_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}
		DistributeBatchTiming(timings, batchedTables, batchStarted);

		// Stream large tables using binary COPY with synchronous buffer writes (zero per-column async overhead).
		if (nodeCount > 0 && !inlineNodes)
		{
			var started = Stopwatch.GetTimestamp();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			await using (var importer = await connection.BeginBinaryImportAsync(CopyContributionNodesSql, cancellationToken).ConfigureAwait(false))
			{
				for (var i = 0; i < contributions.Count; i++)
				{
					var c = contributions[i];
					var nodes = c.Facts.Nodes;
					if (nodes.Count == 0)
					{
						continue;
					}
					seen.Clear();
					for (var j = 0; j < nodes.Count; j++)
					{
						var node = nodes[j];
						if (!seen.Add(node.Id))
						{
							continue;
						}
						importer.StartRow();
						importer.Write(workspace, NpgsqlDbType.Text);
						importer.Write(c.SourcePath, NpgsqlDbType.Text);
						importer.Write(versionLong, NpgsqlDbType.Bigint);
						importer.Write(node.Id, NpgsqlDbType.Text);
						importer.Write(node.Kind, NpgsqlDbType.Text);
						importer.Write(node.Label, NpgsqlDbType.Text);
						importer.Write(node.QualifiedName, NpgsqlDbType.Text);
						WriteEvidence(importer, node.Evidence);
					}
				}
				_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
			}
			AddTiming(timings, "contribution_nodes", started);
		}

		if (edgeCount > 0 && !inlineEdges)
		{
			var started = Stopwatch.GetTimestamp();
			var seen = new HashSet<EdgeKey>();
			await using (var importer = await connection.BeginBinaryImportAsync(CopyContributionEdgesSql, cancellationToken).ConfigureAwait(false))
			{
				for (var i = 0; i < contributions.Count; i++)
				{
					var c = contributions[i];
					var edges = c.Facts.Edges;
					if (edges.Count == 0)
					{
						continue;
					}
					seen.Clear();
					for (var j = 0; j < edges.Count; j++)
					{
						var edge = edges[j];
						if (!seen.Add(EdgeKey.From(edge)))
						{
							continue;
						}
						importer.StartRow();
						importer.Write(workspace, NpgsqlDbType.Text);
						importer.Write(c.SourcePath, NpgsqlDbType.Text);
						importer.Write(versionLong, NpgsqlDbType.Bigint);
						importer.Write(edge.SourceId, NpgsqlDbType.Text);
						importer.Write(edge.TargetId, NpgsqlDbType.Text);
						importer.Write(edge.Relation, NpgsqlDbType.Text);
						WriteEvidence(importer, edge.Evidence);
					}
				}
				_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
			}
			AddTiming(timings, "contribution_edges", started);
		}

		if (catalogUnitCount > 0 && !inlineCatalogUnits)
		{
			var seen = new HashSet<string>(StringComparer.Ordinal);
			await using var importer = await connection.BeginBinaryImportAsync(CopyCatalogUnitsSql, cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < contributions.Count; i++)
			{
				var c = contributions[i];
				var units = c.CatalogUnits;
				if (units.Count == 0)
				{
					continue;
				}
				seen.Clear();
				for (var j = 0; j < units.Count; j++)
				{
					var unit = units[j];
					if (!seen.Add(unit.NodeId))
					{
						continue;
					}
					importer.StartRow();
					importer.Write(workspace, NpgsqlDbType.Text);
					importer.Write(c.SourcePath, NpgsqlDbType.Text);
					importer.Write(versionLong, NpgsqlDbType.Bigint);
					importer.Write(unit.NodeId, NpgsqlDbType.Text);
					importer.Write(unit.Name, NpgsqlDbType.Text);
					importer.Write(unit.Kind, NpgsqlDbType.Text);
					importer.Write(unit.Owner, NpgsqlDbType.Text);
					importer.Write(unit.Signature, NpgsqlDbType.Text);
					importer.Write(PostgresRowReader.SerializeStringList(unit.Comments), NpgsqlDbType.Text);
					importer.Write(PostgresRowReader.SerializeStringList(unit.IdentifierTokens), NpgsqlDbType.Text);
					importer.Write(unit.DeclarationSource, NpgsqlDbType.Text);
				}
			}
			_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
		}

		if (surfaceCount > 0 && !inlineSurfaces)
		{
			var started = Stopwatch.GetTimestamp();
			var seen = new HashSet<StringPairKey>();
			await using (var importer = await connection.BeginBinaryImportAsync(CopySurfacesSql, cancellationToken).ConfigureAwait(false))
			{
				for (var i = 0; i < contributions.Count; i++)
				{
					var c = contributions[i];
					var surfaces = c.ExportedSurfaces;
					if (surfaces.Count == 0)
					{
						continue;
					}
					seen.Clear();
					for (var j = 0; j < surfaces.Count; j++)
					{
						var surface = surfaces[j];
						if (!seen.Add(new StringPairKey(surface.NodeId, surface.Name)))
						{
							continue;
						}
						importer.StartRow();
						importer.Write(workspace, NpgsqlDbType.Text);
						importer.Write(c.SourcePath, NpgsqlDbType.Text);
						importer.Write(versionLong, NpgsqlDbType.Bigint);
						importer.Write(surface.NodeId, NpgsqlDbType.Text);
						importer.Write(surface.Name, NpgsqlDbType.Text);
					}
				}
				_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
			}
			AddTiming(timings, "contribution_exported_surfaces", started);
		}

		if (symbolRefCount > 0 && !inlineSymbolRefs)
		{
			var started = Stopwatch.GetTimestamp();
			var seen = new HashSet<StringTripleKey>();
			await using (var importer = await connection.BeginBinaryImportAsync(CopySymbolRefsSql, cancellationToken).ConfigureAwait(false))
			{
				for (var i = 0; i < contributions.Count; i++)
				{
					var c = contributions[i];
					var symbols = c.SymbolReferences;
					if (symbols.Count == 0)
					{
						continue;
					}
					seen.Clear();
					for (var j = 0; j < symbols.Count; j++)
					{
						var symbol = symbols[j];
						if (!seen.Add(new StringTripleKey(symbol.SourceId, symbol.Target, symbol.Relation)))
						{
							continue;
						}
						importer.StartRow();
						importer.Write(workspace, NpgsqlDbType.Text);
						importer.Write(c.SourcePath, NpgsqlDbType.Text);
						importer.Write(versionLong, NpgsqlDbType.Bigint);
						importer.Write(symbol.SourceId, NpgsqlDbType.Text);
						importer.Write(symbol.Target, NpgsqlDbType.Text);
						importer.Write(symbol.ReceiverType, NpgsqlDbType.Text);
						importer.Write(symbol.Relation, NpgsqlDbType.Text);
						WriteEvidence(importer, symbol.Evidence);
					}
				}
				_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
			}
			AddTiming(timings, "contribution_symbol_references", started);
		}
	}

	internal static async Task ReplaceDependenciesAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		IReadOnlyList<Contribution> contributions,
		string[] sourcePaths,
		Dictionary<string, TimeSpan> timings,
		CancellationToken cancellationToken)
	{
		if (contributions.Count == 0)
		{
			return;
		}

		var versionLong = (long)version;
		var started = Stopwatch.GetTimestamp();

		var dependencyCount = 0;
		for (var i = 0; i < contributions.Count; i++)
		{
			dependencyCount += contributions[i].Dependencies.Count;
		}

		if (dependencyCount <= WorkspaceUnnestThresholdRows)
		{
			await using var batch = new NpgsqlBatch(connection, transaction);
			var deleteCmd = new NpgsqlBatchCommand(
				"DELETE FROM contribution_dependencies WHERE workspace = @workspace AND valid_from_version = @version AND source_path = ANY(@sourcePaths);");
			deleteCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			deleteCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
			deleteCmd.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths);
			batch.BatchCommands.Add(deleteCmd);

			if (dependencyCount > 0)
			{
				AppendDependenciesBatchCommand(batch, workspace, versionLong, contributions, dependencyCount);
			}

			_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
			if (dependencyCount > 0)
			{
				AddTiming(timings, "contribution_dependencies", started);
			}
			return;
		}

		await using (var deleteCmd = PostgresDatabase.CreateCommand(
			connection,
			transaction,
			"DELETE FROM contribution_dependencies WHERE workspace = @workspace AND valid_from_version = @version AND source_path = ANY(@sourcePaths);"))
		{
			deleteCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			deleteCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
			deleteCmd.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths);
			_ = await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}

		await CopyDependenciesAsync(connection, workspace, versionLong, contributions, cancellationToken).ConfigureAwait(false);
		AddTiming(timings, "contribution_dependencies", started);
	}

	internal static async Task FlushWorkspaceNodesAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		List<Node> nodes,
		Dictionary<string, TimeSpan> timings,
		CancellationToken cancellationToken)
	{
		if (nodes.Count == 0)
		{
			return;
		}

		var started = Stopwatch.GetTimestamp();
		var versionLong = (long)version;

		if (nodes.Count <= WorkspaceUnnestThresholdRows)
		{
			var seenIds = new HashSet<string>(nodes.Count, StringComparer.Ordinal);
			var ids = new List<string>(nodes.Count);
			var kinds = new List<string>(nodes.Count);
			var labels = new List<string>(nodes.Count);
			var qualifiedNames = new List<string>(nodes.Count);
			var spanPaths = new List<string>(nodes.Count);
			var startLines = new List<int>(nodes.Count);
			var startCols = new List<int>(nodes.Count);
			var endLines = new List<int>(nodes.Count);
			var endCols = new List<int>(nodes.Count);
			var fileHashes = new List<string>(nodes.Count);
			var extractors = new List<string>(nodes.Count);
			var provenances = new List<string>(nodes.Count);
			var confidences = new List<string>(nodes.Count);

			for (var i = 0; i < nodes.Count; i++)
			{
				var node = nodes[i];
				if (!seenIds.Add(node.Id))
				{
					continue;
				}
				ids.Add(node.Id);
				kinds.Add(node.Kind);
				labels.Add(node.Label);
				qualifiedNames.Add(node.QualifiedName);
				spanPaths.Add(node.Evidence.Span.Path);
				startLines.Add(node.Evidence.Span.StartLine);
				startCols.Add(node.Evidence.Span.StartColumn);
				endLines.Add(node.Evidence.Span.EndLine);
				endCols.Add(node.Evidence.Span.EndColumn);
				fileHashes.Add(node.Evidence.FileHash);
				extractors.Add(node.Evidence.Extractor);
				provenances.Add(node.Evidence.Provenance);
				confidences.Add(node.Evidence.Confidence);
			}

			await using var cmd = PostgresDatabase.CreateCommand(
				connection,
				transaction,
				"""
				INSERT INTO workspace_nodes (
					workspace, version, node_id, kind, label, qualified_name,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence
				)
				SELECT @workspace, @version,
					u.node_id, u.kind, u.label, u.qualified_name,
					u.span_path, u.start_line, u.start_column, u.end_line, u.end_column,
					u.file_hash, u.extractor, u.provenance, u.confidence
				FROM UNNEST(
					@node_ids, @kinds, @labels, @qualified_names,
					@span_paths, @start_lines, @start_cols, @end_lines, @end_cols,
					@file_hashes, @extractors, @provenances, @confidences
				) AS u(
					node_id, kind, label, qualified_name,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence
				)
				ON CONFLICT (workspace, version, node_id) DO NOTHING;
				""");
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
			cmd.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, ids.ToArray());
			cmd.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, kinds.ToArray());
			cmd.Parameters.AddWithValue("labels", NpgsqlDbType.Array | NpgsqlDbType.Text, labels.ToArray());
			cmd.Parameters.AddWithValue("qualified_names", NpgsqlDbType.Array | NpgsqlDbType.Text, qualifiedNames.ToArray());
			cmd.Parameters.AddWithValue("span_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPaths.ToArray());
			cmd.Parameters.AddWithValue("start_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, startLines.ToArray());
			cmd.Parameters.AddWithValue("start_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, startCols.ToArray());
			cmd.Parameters.AddWithValue("end_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, endLines.ToArray());
			cmd.Parameters.AddWithValue("end_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, endCols.ToArray());
			cmd.Parameters.AddWithValue("file_hashes", NpgsqlDbType.Array | NpgsqlDbType.Text, fileHashes.ToArray());
			cmd.Parameters.AddWithValue("extractors", NpgsqlDbType.Array | NpgsqlDbType.Text, extractors.ToArray());
			cmd.Parameters.AddWithValue("provenances", NpgsqlDbType.Array | NpgsqlDbType.Text, provenances.ToArray());
			cmd.Parameters.AddWithValue("confidences", NpgsqlDbType.Array | NpgsqlDbType.Text, confidences.ToArray());
			_ = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

			AddTiming(timings, "workspace_nodes", started);
			return;
		}

		await using (var createCmd = PostgresDatabase.CreateCommand(connection, transaction, CreateWorkspaceNodesStageSql))
		{
			_ = await createCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}

		var seen = new HashSet<string>(nodes.Count, StringComparer.Ordinal);
		await using (var importer = await connection.BeginBinaryImportAsync(CopyWorkspaceNodesStageSql, cancellationToken).ConfigureAwait(false))
		{
			for (var i = 0; i < nodes.Count; i++)
			{
				var node = nodes[i];
				if (!seen.Add(node.Id))
				{
					continue;
				}
				importer.StartRow();
				importer.Write(workspace, NpgsqlDbType.Text);
				importer.Write(versionLong, NpgsqlDbType.Bigint);
				importer.Write(node.Id, NpgsqlDbType.Text);
				importer.Write(node.Kind, NpgsqlDbType.Text);
				importer.Write(node.Label, NpgsqlDbType.Text);
				importer.Write(node.QualifiedName, NpgsqlDbType.Text);
				WriteEvidence(importer, node.Evidence);
			}
			_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
		}

		await using (var mergeCmd = PostgresDatabase.CreateCommand(connection, transaction, MergeWorkspaceNodesStageSql))
		{
			_ = await mergeCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}

		AddTiming(timings, "workspace_nodes", started);
	}

	internal static async Task FlushWorkspaceEdgesAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		List<Edge> edges,
		Dictionary<string, TimeSpan> timings,
		CancellationToken cancellationToken)
	{
		if (edges.Count == 0)
		{
			return;
		}

		var started = Stopwatch.GetTimestamp();
		var versionLong = (long)version;

		if (edges.Count <= WorkspaceUnnestThresholdRows)
		{
			var seenKeys = new HashSet<EdgeKey>(edges.Count);
			var sourceIds = new List<string>(edges.Count);
			var targetIds = new List<string>(edges.Count);
			var relations = new List<string>(edges.Count);
			var spanPaths = new List<string>(edges.Count);
			var startLines = new List<int>(edges.Count);
			var startCols = new List<int>(edges.Count);
			var endLines = new List<int>(edges.Count);
			var endCols = new List<int>(edges.Count);
			var fileHashes = new List<string>(edges.Count);
			var extractors = new List<string>(edges.Count);
			var provenances = new List<string>(edges.Count);
			var confidences = new List<string>(edges.Count);

			for (var i = 0; i < edges.Count; i++)
			{
				var edge = edges[i];
				if (!seenKeys.Add(EdgeKey.From(edge)))
				{
					continue;
				}
				sourceIds.Add(edge.SourceId);
				targetIds.Add(edge.TargetId);
				relations.Add(edge.Relation);
				spanPaths.Add(edge.Evidence.Span.Path);
				startLines.Add(edge.Evidence.Span.StartLine);
				startCols.Add(edge.Evidence.Span.StartColumn);
				endLines.Add(edge.Evidence.Span.EndLine);
				endCols.Add(edge.Evidence.Span.EndColumn);
				fileHashes.Add(edge.Evidence.FileHash);
				extractors.Add(edge.Evidence.Extractor);
				provenances.Add(edge.Evidence.Provenance);
				confidences.Add(edge.Evidence.Confidence);
			}

			await using var cmd = PostgresDatabase.CreateCommand(
				connection,
				transaction,
				"""
				INSERT INTO workspace_edges (
					workspace, version, source_id, target_id, relation,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence, resolved_fact_owner
				)
				SELECT @workspace, @version,
					u.source_id, u.target_id, u.relation,
					u.span_path, u.start_line, u.start_column, u.end_line, u.end_column,
					u.file_hash, u.extractor, u.provenance, u.confidence, u.span_path
				FROM UNNEST(
					@source_ids, @target_ids, @relations,
					@span_paths, @start_lines, @start_cols, @end_lines, @end_cols,
					@file_hashes, @extractors, @provenances, @confidences
				) AS u(
					source_id, target_id, relation,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence
				)
				ON CONFLICT (workspace, version, source_id, target_id, relation) DO NOTHING;
				""");
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
			cmd.Parameters.AddWithValue("source_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, sourceIds.ToArray());
			cmd.Parameters.AddWithValue("target_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, targetIds.ToArray());
			cmd.Parameters.AddWithValue("relations", NpgsqlDbType.Array | NpgsqlDbType.Text, relations.ToArray());
			cmd.Parameters.AddWithValue("span_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPaths.ToArray());
			cmd.Parameters.AddWithValue("start_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, startLines.ToArray());
			cmd.Parameters.AddWithValue("start_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, startCols.ToArray());
			cmd.Parameters.AddWithValue("end_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, endLines.ToArray());
			cmd.Parameters.AddWithValue("end_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, endCols.ToArray());
			cmd.Parameters.AddWithValue("file_hashes", NpgsqlDbType.Array | NpgsqlDbType.Text, fileHashes.ToArray());
			cmd.Parameters.AddWithValue("extractors", NpgsqlDbType.Array | NpgsqlDbType.Text, extractors.ToArray());
			cmd.Parameters.AddWithValue("provenances", NpgsqlDbType.Array | NpgsqlDbType.Text, provenances.ToArray());
			cmd.Parameters.AddWithValue("confidences", NpgsqlDbType.Array | NpgsqlDbType.Text, confidences.ToArray());
			_ = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

			AddTiming(timings, "workspace_edges", started);
			return;
		}

		await using (var createCmd = PostgresDatabase.CreateCommand(connection, transaction, CreateWorkspaceEdgesStageSql))
		{
			_ = await createCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}

		var seen = new HashSet<EdgeKey>(edges.Count);
		await using (var importer = await connection.BeginBinaryImportAsync(CopyWorkspaceEdgesStageSql, cancellationToken).ConfigureAwait(false))
		{
			for (var i = 0; i < edges.Count; i++)
			{
				var edge = edges[i];
				if (!seen.Add(EdgeKey.From(edge)))
				{
					continue;
				}
				importer.StartRow();
				importer.Write(workspace, NpgsqlDbType.Text);
				importer.Write(versionLong, NpgsqlDbType.Bigint);
				importer.Write(edge.SourceId, NpgsqlDbType.Text);
				importer.Write(edge.TargetId, NpgsqlDbType.Text);
				importer.Write(edge.Relation, NpgsqlDbType.Text);
				WriteEvidence(importer, edge.Evidence);
				importer.Write(edge.Evidence.Span.Path, NpgsqlDbType.Text);
			}
			_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
		}

		await using (var mergeCmd = PostgresDatabase.CreateCommand(connection, transaction, MergeWorkspaceEdgesStageSql))
		{
			_ = await mergeCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}

		AddTiming(timings, "workspace_edges", started);
	}

	internal static (int Rows, int Bytes) EstimateContributionSize(Contribution contribution)
	{
		var rows = 1
			+ contribution.Facts.Nodes.Count
			+ contribution.Facts.Edges.Count
			+ contribution.CatalogUnits.Count
			+ (contribution.CatalogUnitsOmitted ? 0 : 1)
			+ contribution.Metadata.Extensions.Count
			+ contribution.Dependencies.Count
			+ contribution.ExportedSurfaces.Count
			+ contribution.Diagnostics.Count
			+ contribution.UnresolvedReferences.Count
			+ contribution.SymbolReferences.Count;

		long bytes = 64
			+ contribution.ProjectId.Length
			+ contribution.SourcePath.Length
			+ contribution.Metadata.Name.Length
			+ contribution.Metadata.Version.Length;

		for (var i = 0; i < contribution.Facts.Nodes.Count; i++)
		{
			bytes += ResolverProjectionCache.EstimateNodeBytes(contribution.Facts.Nodes[i]);
		}
		for (var i = 0; i < contribution.Facts.Edges.Count; i++)
		{
			bytes += ResolverProjectionCache.EstimateEdgeBytes(contribution.Facts.Edges[i]);
		}
		for (var i = 0; i < contribution.Metadata.Extensions.Count; i++)
		{
			bytes += 16 + contribution.Metadata.Extensions[i].Length;
		}
		for (var i = 0; i < contribution.Dependencies.Count; i++)
		{
			bytes += 24 + contribution.Dependencies[i].TargetPath.Length;
		}
		for (var i = 0; i < contribution.ExportedSurfaces.Count; i++)
		{
			bytes += 24 + contribution.ExportedSurfaces[i].NodeId.Length + contribution.ExportedSurfaces[i].Name.Length;
		}
		for (var i = 0; i < contribution.Diagnostics.Count; i++)
		{
			bytes += 24 + contribution.Diagnostics[i].Severity.Length + contribution.Diagnostics[i].Message.Length;
		}
		for (var i = 0; i < contribution.UnresolvedReferences.Count; i++)
		{
			var reference = contribution.UnresolvedReferences[i];
			rows += reference.Bindings.Count;
			bytes += 32 + reference.SourceId.Length + reference.Target.Length + reference.Kind.Length;
			for (var j = 0; j < reference.Bindings.Count; j++)
			{
				var binding = reference.Bindings[j];
				bytes += 24 + binding.ImportedName.Length + binding.ExportedName.Length + binding.LocalName.Length;
			}
		}
		for (var i = 0; i < contribution.SymbolReferences.Count; i++)
		{
			var symbol = contribution.SymbolReferences[i];
			bytes += 32
				+ symbol.SourceId.Length
				+ symbol.Target.Length
				+ symbol.ReceiverType.Length
				+ symbol.Relation.Length
				+ ResolverProjectionCache.EstimateEvidenceBytes(symbol.Evidence);
		}
		for (var i = 0; i < contribution.CatalogUnits.Count; i++)
		{
			var unit = contribution.CatalogUnits[i];
			bytes += 64 + unit.NodeId.Length + unit.Name.Length + unit.Kind.Length + unit.Owner.Length + unit.Signature.Length + unit.DeclarationSource.Length;
		}

		return (rows, (int)Math.Min(int.MaxValue, bytes));
	}

	internal static void ReportWriteMeasurements(
		Action<PublishMeasurement>? callback,
		Dictionary<string, TimeSpan> timings)
	{
		if (callback is null)
		{
			return;
		}

		for (var i = 0; i < PostgresSchema.ReportedStorageWriteTables.Length; i++)
		{
			var name = PostgresSchema.ReportedStorageWriteTables[i];
			if (timings.TryGetValue(name, out var duration))
			{
				callback(new PublishMeasurement(name, duration, NotApplicable: false));
			}
			else
			{
				callback(new PublishMeasurement(name, TimeSpan.Zero, NotApplicable: true));
			}
		}
	}

	private static void AppendFileContributionsBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions)
	{
		var count = contributions.Count;
		var sourcePaths = new string[count];
		var projectIds = new string[count];
		var extractorNames = new string[count];
		var extractorVersions = new string[count];
		for (var i = 0; i < count; i++)
		{
			var c = contributions[i];
			sourcePaths[i] = c.SourcePath;
			projectIds[i] = c.ProjectId;
			extractorNames[i] = c.Metadata.Name;
			extractorVersions[i] = c.Metadata.Version;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO file_contributions (workspace, source_path, valid_from_version, project_id, extractor_name, extractor_version)
			SELECT @workspace, u.source_path, @version, u.project_id, u.extractor_name, u.extractor_version
			FROM UNNEST(@source_paths, @project_ids, @extractor_names, @extractor_versions)
				AS u(source_path, project_id, extractor_name, extractor_version);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths);
		cmd.Parameters.AddWithValue("project_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, projectIds);
		cmd.Parameters.AddWithValue("extractor_names", NpgsqlDbType.Array | NpgsqlDbType.Text, extractorNames);
		cmd.Parameters.AddWithValue("extractor_versions", NpgsqlDbType.Array | NpgsqlDbType.Text, extractorVersions);
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendContributionNodesBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var sourcePaths = new List<string>(capacity);
		var nodeIds = new List<string>(capacity);
		var kinds = new List<string>(capacity);
		var labels = new List<string>(capacity);
		var qualifiedNames = new List<string>(capacity);
		var spanPaths = new List<string>(capacity);
		var startLines = new List<int>(capacity);
		var startCols = new List<int>(capacity);
		var endLines = new List<int>(capacity);
		var endCols = new List<int>(capacity);
		var fileHashes = new List<string>(capacity);
		var extractors = new List<string>(capacity);
		var provenances = new List<string>(capacity);
		var confidences = new List<string>(capacity);

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var nodes = c.Facts.Nodes;
			if (nodes.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < nodes.Count; j++)
			{
				var node = nodes[j];
				if (!seen.Add(node.Id))
				{
					continue;
				}
				sourcePaths.Add(c.SourcePath);
				nodeIds.Add(node.Id);
				kinds.Add(node.Kind);
				labels.Add(node.Label);
				qualifiedNames.Add(node.QualifiedName);
				spanPaths.Add(node.Evidence.Span.Path);
				startLines.Add(node.Evidence.Span.StartLine);
				startCols.Add(node.Evidence.Span.StartColumn);
				endLines.Add(node.Evidence.Span.EndLine);
				endCols.Add(node.Evidence.Span.EndColumn);
				fileHashes.Add(node.Evidence.FileHash);
				extractors.Add(node.Evidence.Extractor);
				provenances.Add(node.Evidence.Provenance);
				confidences.Add(node.Evidence.Confidence);
			}
		}

		if (nodeIds.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_nodes (
				workspace, source_path, valid_from_version, node_id, kind, label, qualified_name,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			)
			SELECT @workspace, u.source_path, @version, u.node_id, u.kind, u.label, u.qualified_name,
				u.span_path, u.start_line, u.start_column, u.end_line, u.end_column,
				u.file_hash, u.extractor, u.provenance, u.confidence
			FROM UNNEST(
				@source_paths, @node_ids, @kinds, @labels, @qualified_names,
				@span_paths, @start_lines, @start_cols, @end_lines, @end_cols,
				@file_hashes, @extractors, @provenances, @confidences
			) AS u(
				source_path, node_id, kind, label, qualified_name,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, nodeIds.ToArray());
		cmd.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, kinds.ToArray());
		cmd.Parameters.AddWithValue("labels", NpgsqlDbType.Array | NpgsqlDbType.Text, labels.ToArray());
		cmd.Parameters.AddWithValue("qualified_names", NpgsqlDbType.Array | NpgsqlDbType.Text, qualifiedNames.ToArray());
		cmd.Parameters.AddWithValue("span_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPaths.ToArray());
		cmd.Parameters.AddWithValue("start_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, startLines.ToArray());
		cmd.Parameters.AddWithValue("start_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, startCols.ToArray());
		cmd.Parameters.AddWithValue("end_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, endLines.ToArray());
		cmd.Parameters.AddWithValue("end_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, endCols.ToArray());
		cmd.Parameters.AddWithValue("file_hashes", NpgsqlDbType.Array | NpgsqlDbType.Text, fileHashes.ToArray());
		cmd.Parameters.AddWithValue("extractors", NpgsqlDbType.Array | NpgsqlDbType.Text, extractors.ToArray());
		cmd.Parameters.AddWithValue("provenances", NpgsqlDbType.Array | NpgsqlDbType.Text, provenances.ToArray());
		cmd.Parameters.AddWithValue("confidences", NpgsqlDbType.Array | NpgsqlDbType.Text, confidences.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendContributionEdgesBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<EdgeKey>();
		var sourcePaths = new List<string>(capacity);
		var sourceIds = new List<string>(capacity);
		var targetIds = new List<string>(capacity);
		var relations = new List<string>(capacity);
		var spanPaths = new List<string>(capacity);
		var startLines = new List<int>(capacity);
		var startCols = new List<int>(capacity);
		var endLines = new List<int>(capacity);
		var endCols = new List<int>(capacity);
		var fileHashes = new List<string>(capacity);
		var extractors = new List<string>(capacity);
		var provenances = new List<string>(capacity);
		var confidences = new List<string>(capacity);

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var edges = c.Facts.Edges;
			if (edges.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < edges.Count; j++)
			{
				var edge = edges[j];
				if (!seen.Add(EdgeKey.From(edge)))
				{
					continue;
				}
				sourcePaths.Add(c.SourcePath);
				sourceIds.Add(edge.SourceId);
				targetIds.Add(edge.TargetId);
				relations.Add(edge.Relation);
				spanPaths.Add(edge.Evidence.Span.Path);
				startLines.Add(edge.Evidence.Span.StartLine);
				startCols.Add(edge.Evidence.Span.StartColumn);
				endLines.Add(edge.Evidence.Span.EndLine);
				endCols.Add(edge.Evidence.Span.EndColumn);
				fileHashes.Add(edge.Evidence.FileHash);
				extractors.Add(edge.Evidence.Extractor);
				provenances.Add(edge.Evidence.Provenance);
				confidences.Add(edge.Evidence.Confidence);
			}
		}

		if (sourceIds.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_edges (
				workspace, source_path, valid_from_version, source_id, target_id, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			)
			SELECT @workspace, u.source_path, @version, u.source_id, u.target_id, u.relation,
				u.span_path, u.start_line, u.start_column, u.end_line, u.end_column,
				u.file_hash, u.extractor, u.provenance, u.confidence
			FROM UNNEST(
				@source_paths, @source_ids, @target_ids, @relations,
				@span_paths, @start_lines, @start_cols, @end_lines, @end_cols,
				@file_hashes, @extractors, @provenances, @confidences
			) AS u(
				source_path, source_id, target_id, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("source_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, sourceIds.ToArray());
		cmd.Parameters.AddWithValue("target_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, targetIds.ToArray());
		cmd.Parameters.AddWithValue("relations", NpgsqlDbType.Array | NpgsqlDbType.Text, relations.ToArray());
		cmd.Parameters.AddWithValue("span_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPaths.ToArray());
		cmd.Parameters.AddWithValue("start_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, startLines.ToArray());
		cmd.Parameters.AddWithValue("start_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, startCols.ToArray());
		cmd.Parameters.AddWithValue("end_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, endLines.ToArray());
		cmd.Parameters.AddWithValue("end_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, endCols.ToArray());
		cmd.Parameters.AddWithValue("file_hashes", NpgsqlDbType.Array | NpgsqlDbType.Text, fileHashes.ToArray());
		cmd.Parameters.AddWithValue("extractors", NpgsqlDbType.Array | NpgsqlDbType.Text, extractors.ToArray());
		cmd.Parameters.AddWithValue("provenances", NpgsqlDbType.Array | NpgsqlDbType.Text, provenances.ToArray());
		cmd.Parameters.AddWithValue("confidences", NpgsqlDbType.Array | NpgsqlDbType.Text, confidences.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendCatalogUnitsBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var sourcePaths = new List<string>(capacity);
		var nodeIds = new List<string>(capacity);
		var names = new List<string>(capacity);
		var kinds = new List<string>(capacity);
		var owners = new List<string>(capacity);
		var signatures = new List<string>(capacity);
		var comments = new List<string>(capacity);
		var idTokens = new List<string>(capacity);
		var declSources = new List<string>(capacity);

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var units = c.CatalogUnits;
			if (units.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < units.Count; j++)
			{
				var unit = units[j];
				if (!seen.Add(unit.NodeId))
				{
					continue;
				}
				sourcePaths.Add(c.SourcePath);
				nodeIds.Add(unit.NodeId);
				names.Add(unit.Name);
				kinds.Add(unit.Kind);
				owners.Add(unit.Owner);
				signatures.Add(unit.Signature);
				comments.Add(PostgresRowReader.SerializeStringList(unit.Comments));
				idTokens.Add(PostgresRowReader.SerializeStringList(unit.IdentifierTokens));
				declSources.Add(unit.DeclarationSource);
			}
		}

		if (nodeIds.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_catalog_units (
				workspace, source_path, valid_from_version, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source
			)
			SELECT @workspace, u.source_path, @version, u.node_id, u.name, u.kind, u.owner, u.signature, u.comments, u.identifier_tokens, u.declaration_source
			FROM UNNEST(
				@source_paths, @node_ids, @names, @kinds, @owners, @signatures, @comments, @identifier_tokens, @declaration_sources
			) AS u(
				source_path, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source
			);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, nodeIds.ToArray());
		cmd.Parameters.AddWithValue("names", NpgsqlDbType.Array | NpgsqlDbType.Text, names.ToArray());
		cmd.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, kinds.ToArray());
		cmd.Parameters.AddWithValue("owners", NpgsqlDbType.Array | NpgsqlDbType.Text, owners.ToArray());
		cmd.Parameters.AddWithValue("signatures", NpgsqlDbType.Array | NpgsqlDbType.Text, signatures.ToArray());
		cmd.Parameters.AddWithValue("comments", NpgsqlDbType.Array | NpgsqlDbType.Text, comments.ToArray());
		cmd.Parameters.AddWithValue("identifier_tokens", NpgsqlDbType.Array | NpgsqlDbType.Text, idTokens.ToArray());
		cmd.Parameters.AddWithValue("declaration_sources", NpgsqlDbType.Array | NpgsqlDbType.Text, declSources.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendCatalogCoverageBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var sourcePaths = new List<string>(capacity);
		for (var i = 0; i < contributions.Count; i++)
		{
			if (!contributions[i].CatalogUnitsOmitted)
			{
				sourcePaths.Add(contributions[i].SourcePath);
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_catalog_unit_coverage (workspace, source_path, valid_from_version)
			SELECT @workspace, u.source_path, @version
			FROM UNNEST(@source_paths) AS u(source_path);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendExtensionsBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var sourcePaths = new List<string>(capacity);
		var extensions = new List<string>(capacity);
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var exts = c.Metadata.Extensions;
			if (exts.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < exts.Count; j++)
			{
				if (seen.Add(exts[j]))
				{
					sourcePaths.Add(c.SourcePath);
					extensions.Add(exts[j]);
				}
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_extensions (workspace, source_path, valid_from_version, extension)
			SELECT @workspace, u.source_path, @version, u.extension
			FROM UNNEST(@source_paths, @extensions) AS u(source_path, extension);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("extensions", NpgsqlDbType.Array | NpgsqlDbType.Text, extensions.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendDependenciesBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		IReadOnlyList<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var sourcePaths = new List<string>(capacity);
		var targetPaths = new List<string>(capacity);
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var deps = c.Dependencies;
			if (deps.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < deps.Count; j++)
			{
				var target = deps[j].TargetPath;
				if (seen.Add(target))
				{
					sourcePaths.Add(c.SourcePath);
					targetPaths.Add(target);
				}
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_dependencies (workspace, source_path, valid_from_version, target_path)
			SELECT @workspace, u.source_path, @version, u.target_path
			FROM UNNEST(@source_paths, @target_paths) AS u(source_path, target_path);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("target_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, targetPaths.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendSurfacesBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<StringPairKey>();
		var sourcePaths = new List<string>(capacity);
		var nodeIds = new List<string>(capacity);
		var names = new List<string>(capacity);
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var surfaces = c.ExportedSurfaces;
			if (surfaces.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < surfaces.Count; j++)
			{
				var s = surfaces[j];
				if (seen.Add(new StringPairKey(s.NodeId, s.Name)))
				{
					sourcePaths.Add(c.SourcePath);
					nodeIds.Add(s.NodeId);
					names.Add(s.Name);
				}
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_exported_surfaces (workspace, source_path, valid_from_version, node_id, name)
			SELECT @workspace, u.source_path, @version, u.node_id, u.name
			FROM UNNEST(@source_paths, @node_ids, @names) AS u(source_path, node_id, name);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, nodeIds.ToArray());
		cmd.Parameters.AddWithValue("names", NpgsqlDbType.Array | NpgsqlDbType.Text, names.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendDiagnosticsBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<StringPairKey>();
		var sourcePaths = new List<string>(capacity);
		var severities = new List<string>(capacity);
		var messages = new List<string>(capacity);
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var diags = c.Diagnostics;
			if (diags.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < diags.Count; j++)
			{
				var d = diags[j];
				if (seen.Add(new StringPairKey(d.Severity, d.Message)))
				{
					sourcePaths.Add(c.SourcePath);
					severities.Add(d.Severity);
					messages.Add(d.Message);
				}
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_diagnostics (workspace, source_path, valid_from_version, severity, message)
			SELECT @workspace, u.source_path, @version, u.severity, u.message
			FROM UNNEST(@source_paths, @severities, @messages) AS u(source_path, severity, message);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("severities", NpgsqlDbType.Array | NpgsqlDbType.Text, severities.ToArray());
		cmd.Parameters.AddWithValue("messages", NpgsqlDbType.Array | NpgsqlDbType.Text, messages.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendUnresolvedBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<StringTripleKey>();
		var sourcePaths = new List<string>(capacity);
		var sourceIds = new List<string>(capacity);
		var targets = new List<string>(capacity);
		var kinds = new List<string>(capacity);
		var ambiguous = new List<bool>(capacity);

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var refs = c.UnresolvedReferences;
			if (refs.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < refs.Count; j++)
			{
				var r = refs[j];
				if (seen.Add(new StringTripleKey(r.SourceId, r.Target, r.Kind)))
				{
					sourcePaths.Add(c.SourcePath);
					sourceIds.Add(r.SourceId);
					targets.Add(r.Target);
					kinds.Add(r.Kind);
					ambiguous.Add(r.Ambiguous);
				}
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_unresolved_references (workspace, source_path, valid_from_version, source_id, target, kind, ambiguous)
			SELECT @workspace, u.source_path, @version, u.source_id, u.target, u.kind, u.ambiguous
			FROM UNNEST(@source_paths, @source_ids, @targets, @kinds, @ambiguous)
				AS u(source_path, source_id, target, kind, ambiguous);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("source_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, sourceIds.ToArray());
		cmd.Parameters.AddWithValue("targets", NpgsqlDbType.Array | NpgsqlDbType.Text, targets.ToArray());
		cmd.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, kinds.ToArray());
		cmd.Parameters.AddWithValue("ambiguous", NpgsqlDbType.Array | NpgsqlDbType.Boolean, ambiguous.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendBindingsBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<BindingKey>();
		var sourcePaths = new List<string>(capacity);
		var sourceIds = new List<string>(capacity);
		var targets = new List<string>(capacity);
		var kinds = new List<string>(capacity);
		var importedNames = new List<string>(capacity);
		var exportedNames = new List<string>(capacity);
		var localNames = new List<string>(capacity);

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var refs = c.UnresolvedReferences;
			if (refs.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < refs.Count; j++)
			{
				var r = refs[j];
				var bindings = r.Bindings;
				for (var k = 0; k < bindings.Count; k++)
				{
					var b = bindings[k];
					var key = new BindingKey(r.SourceId, r.Target, r.Kind, b.ImportedName, b.ExportedName, b.LocalName);
					if (seen.Add(key))
					{
						sourcePaths.Add(c.SourcePath);
						sourceIds.Add(r.SourceId);
						targets.Add(r.Target);
						kinds.Add(r.Kind);
						importedNames.Add(b.ImportedName);
						exportedNames.Add(b.ExportedName);
						localNames.Add(b.LocalName);
					}
				}
			}
		}

		if (sourcePaths.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_module_bindings (
				workspace, source_path, valid_from_version, source_id, target, kind, imported_name, exported_name, local_name
			)
			SELECT @workspace, u.source_path, @version, u.source_id, u.target, u.kind, u.imported_name, u.exported_name, u.local_name
			FROM UNNEST(@source_paths, @source_ids, @targets, @kinds, @imported_names, @exported_names, @local_names)
				AS u(source_path, source_id, target, kind, imported_name, exported_name, local_name);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("source_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, sourceIds.ToArray());
		cmd.Parameters.AddWithValue("targets", NpgsqlDbType.Array | NpgsqlDbType.Text, targets.ToArray());
		cmd.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, kinds.ToArray());
		cmd.Parameters.AddWithValue("imported_names", NpgsqlDbType.Array | NpgsqlDbType.Text, importedNames.ToArray());
		cmd.Parameters.AddWithValue("exported_names", NpgsqlDbType.Array | NpgsqlDbType.Text, exportedNames.ToArray());
		cmd.Parameters.AddWithValue("local_names", NpgsqlDbType.Array | NpgsqlDbType.Text, localNames.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static void AppendSymbolRefsBatchCommand(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		List<Contribution> contributions,
		int capacity)
	{
		var seen = new HashSet<StringTripleKey>();
		var sourcePaths = new List<string>(capacity);
		var sourceIds = new List<string>(capacity);
		var targets = new List<string>(capacity);
		var receiverTypes = new List<string>(capacity);
		var relations = new List<string>(capacity);
		var spanPaths = new List<string>(capacity);
		var startLines = new List<int>(capacity);
		var startCols = new List<int>(capacity);
		var endLines = new List<int>(capacity);
		var endCols = new List<int>(capacity);
		var fileHashes = new List<string>(capacity);
		var extractors = new List<string>(capacity);
		var provenances = new List<string>(capacity);
		var confidences = new List<string>(capacity);

		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var symbols = c.SymbolReferences;
			if (symbols.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < symbols.Count; j++)
			{
				var s = symbols[j];
				if (!seen.Add(new StringTripleKey(s.SourceId, s.Target, s.Relation)))
				{
					continue;
				}
				sourcePaths.Add(c.SourcePath);
				sourceIds.Add(s.SourceId);
				targets.Add(s.Target);
				receiverTypes.Add(s.ReceiverType);
				relations.Add(s.Relation);
				spanPaths.Add(s.Evidence.Span.Path);
				startLines.Add(s.Evidence.Span.StartLine);
				startCols.Add(s.Evidence.Span.StartColumn);
				endLines.Add(s.Evidence.Span.EndLine);
				endCols.Add(s.Evidence.Span.EndColumn);
				fileHashes.Add(s.Evidence.FileHash);
				extractors.Add(s.Evidence.Extractor);
				provenances.Add(s.Evidence.Provenance);
				confidences.Add(s.Evidence.Confidence);
			}
		}

		if (sourceIds.Count == 0)
		{
			return;
		}

		var cmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO contribution_symbol_references (
				workspace, source_path, valid_from_version, source_id, target, receiver_type, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			)
			SELECT @workspace, u.source_path, @version, u.source_id, u.target, u.receiver_type, u.relation,
				u.span_path, u.start_line, u.start_column, u.end_line, u.end_column,
				u.file_hash, u.extractor, u.provenance, u.confidence
			FROM UNNEST(
				@source_paths, @source_ids, @targets, @receiver_types, @relations,
				@span_paths, @start_lines, @start_cols, @end_lines, @end_cols,
				@file_hashes, @extractors, @provenances, @confidences
			) AS u(
				source_path, source_id, target, receiver_type, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		cmd.Parameters.AddWithValue("source_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths.ToArray());
		cmd.Parameters.AddWithValue("source_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, sourceIds.ToArray());
		cmd.Parameters.AddWithValue("targets", NpgsqlDbType.Array | NpgsqlDbType.Text, targets.ToArray());
		cmd.Parameters.AddWithValue("receiver_types", NpgsqlDbType.Array | NpgsqlDbType.Text, receiverTypes.ToArray());
		cmd.Parameters.AddWithValue("relations", NpgsqlDbType.Array | NpgsqlDbType.Text, relations.ToArray());
		cmd.Parameters.AddWithValue("span_paths", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPaths.ToArray());
		cmd.Parameters.AddWithValue("start_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, startLines.ToArray());
		cmd.Parameters.AddWithValue("start_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, startCols.ToArray());
		cmd.Parameters.AddWithValue("end_lines", NpgsqlDbType.Array | NpgsqlDbType.Integer, endLines.ToArray());
		cmd.Parameters.AddWithValue("end_cols", NpgsqlDbType.Array | NpgsqlDbType.Integer, endCols.ToArray());
		cmd.Parameters.AddWithValue("file_hashes", NpgsqlDbType.Array | NpgsqlDbType.Text, fileHashes.ToArray());
		cmd.Parameters.AddWithValue("extractors", NpgsqlDbType.Array | NpgsqlDbType.Text, extractors.ToArray());
		cmd.Parameters.AddWithValue("provenances", NpgsqlDbType.Array | NpgsqlDbType.Text, provenances.ToArray());
		cmd.Parameters.AddWithValue("confidences", NpgsqlDbType.Array | NpgsqlDbType.Text, confidences.ToArray());
		batch.BatchCommands.Add(cmd);
	}

	private static async Task CopyDependenciesAsync(
		NpgsqlConnection connection,
		string workspace,
		long versionLong,
		IReadOnlyList<Contribution> contributions,
		CancellationToken cancellationToken)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		await using var importer = await connection.BeginBinaryImportAsync(CopyDependenciesSql, cancellationToken).ConfigureAwait(false);
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var dependencies = c.Dependencies;
			if (dependencies.Count == 0)
			{
				continue;
			}
			seen.Clear();
			for (var j = 0; j < dependencies.Count; j++)
			{
				var targetPath = dependencies[j].TargetPath;
				if (!seen.Add(targetPath))
				{
					continue;
				}
				importer.StartRow();
				importer.Write(workspace, NpgsqlDbType.Text);
				importer.Write(c.SourcePath, NpgsqlDbType.Text);
				importer.Write(versionLong, NpgsqlDbType.Bigint);
				importer.Write(targetPath, NpgsqlDbType.Text);
			}
		}
		_ = await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
	}

	private static void WriteEvidence(
		NpgsqlBinaryImporter importer,
		FactEvidence evidence)
	{
		importer.Write(evidence.Span.Path, NpgsqlDbType.Text);
		importer.Write(evidence.Span.StartLine, NpgsqlDbType.Integer);
		importer.Write(evidence.Span.StartColumn, NpgsqlDbType.Integer);
		importer.Write(evidence.Span.EndLine, NpgsqlDbType.Integer);
		importer.Write(evidence.Span.EndColumn, NpgsqlDbType.Integer);
		importer.Write(evidence.FileHash, NpgsqlDbType.Text);
		importer.Write(evidence.Extractor, NpgsqlDbType.Text);
		importer.Write(evidence.Provenance, NpgsqlDbType.Text);
		importer.Write(evidence.Confidence, NpgsqlDbType.Text);
	}

	private static void DistributeBatchTiming(
		Dictionary<string, TimeSpan> timings,
		List<string> tableNames,
		long startTimestamp)
	{
		if (tableNames.Count == 0)
		{
			return;
		}
		var totalTicks = Math.Max(tableNames.Count, Stopwatch.GetElapsedTime(startTimestamp).Ticks);
		var perTable = TimeSpan.FromTicks(Math.Max(1L, totalTicks / tableNames.Count));
		for (var i = 0; i < tableNames.Count; i++)
		{
			var name = tableNames[i];
			if (timings.TryGetValue(name, out var existing))
			{
				timings[name] = existing + perTable;
			}
			else
			{
				timings[name] = perTable;
			}
		}
	}

	private static void AddTiming(Dictionary<string, TimeSpan> timings, string tableName, long startTimestamp)
	{
		var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
		if (elapsed <= TimeSpan.Zero)
		{
			elapsed = TimeSpan.FromTicks(1);
		}
		if (timings.TryGetValue(tableName, out var existing))
		{
			timings[tableName] = existing + elapsed;
		}
		else
		{
			timings[tableName] = elapsed;
		}
	}

	private readonly record struct EdgeKey(string SourceId, string TargetId, string Relation)
	{
		internal static EdgeKey From(Edge edge) => new(edge.SourceId, edge.TargetId, edge.Relation);
	}

	private readonly record struct StringPairKey(string First, string Second);

	private readonly record struct StringTripleKey(string First, string Second, string Third);

	private readonly record struct BindingKey(
		string SourceId,
		string Target,
		string Kind,
		string ImportedName,
		string ExportedName,
		string LocalName);
}
