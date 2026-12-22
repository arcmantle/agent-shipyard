using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

internal sealed class SqliteWriteStatements : IDisposable
{
	private readonly sqlite3 _db;
	private readonly sqlite3_stmt _insertFileContribution;
	private readonly sqlite3_stmt _insertNode;
	private readonly sqlite3_stmt _insertEdge;
	private readonly sqlite3_stmt _insertCatalogUnit;
	private readonly sqlite3_stmt _insertCatalogCoverage;
	private readonly sqlite3_stmt _insertExtension;
	private readonly sqlite3_stmt _insertDependency;
	private readonly sqlite3_stmt _insertSurface;
	private readonly sqlite3_stmt _insertDiagnostic;
	private readonly sqlite3_stmt _insertUnresolved;
	private readonly sqlite3_stmt _insertBinding;
	private readonly sqlite3_stmt _insertSymbolRef;
	private readonly sqlite3_stmt _insertWorkspaceNode;
	private readonly sqlite3_stmt _insertWorkspaceEdge;
	private readonly sqlite3_stmt[] _closeContributionStatements;
	private bool _disposed;

	internal SqliteWriteStatements(sqlite3 db)
	{
		_db = db;
		_closeContributionStatements = new sqlite3_stmt[SqliteSchema.ContributionTables.Length];
		try
		{
			_insertFileContribution = SqliteNative.Prepare(
				db,
				"INSERT INTO file_contributions (workspace, source_path, valid_from_version, project_id, extractor_name, extractor_version) VALUES (?1, ?2, ?3, ?4, ?5, ?6);");
			_insertNode = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_nodes (workspace, source_path, valid_from_version, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16);");
			_insertEdge = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_edges (workspace, source_path, valid_from_version, source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15);");
			_insertCatalogUnit = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_catalog_units (workspace, source_path, valid_from_version, node_id, name, kind, owner, signature, comments, identifier_tokens, declaration_source) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11);");
			_insertCatalogCoverage = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_catalog_unit_coverage (workspace, source_path, valid_from_version) VALUES (?1, ?2, ?3);");
			_insertExtension = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_extensions (workspace, source_path, valid_from_version, extension) VALUES (?1, ?2, ?3, ?4);");
			_insertDependency = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_dependencies (workspace, source_path, valid_from_version, target_path) VALUES (?1, ?2, ?3, ?4);");
			_insertSurface = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_exported_surfaces (workspace, source_path, valid_from_version, node_id, name) VALUES (?1, ?2, ?3, ?4, ?5);");
			_insertDiagnostic = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_diagnostics (workspace, source_path, valid_from_version, severity, message) VALUES (?1, ?2, ?3, ?4, ?5);");
			_insertUnresolved = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_unresolved_references (workspace, source_path, valid_from_version, source_id, target, kind, ambiguous) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7);");
			_insertBinding = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_module_bindings (workspace, source_path, valid_from_version, source_id, target, kind, imported_name, exported_name, local_name) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9);");
			_insertSymbolRef = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO contribution_symbol_references (workspace, source_path, valid_from_version, source_id, target, receiver_type, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16);");
			_insertWorkspaceNode = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO workspace_nodes (workspace, version, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15);");
			_insertWorkspaceEdge = SqliteNative.Prepare(
				db,
				"INSERT OR IGNORE INTO workspace_edges (workspace, version, source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, resolved_fact_owner) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15);");

			for (var i = 0; i < SqliteSchema.ContributionTables.Length; i++)
			{
				_closeContributionStatements[i] = SqliteNative.Prepare(
					db,
					$"UPDATE {SqliteSchema.ContributionTables[i]} SET valid_to_version = ?1 WHERE workspace = ?2 AND source_path = ?3 AND valid_to_version IS NULL;");
			}
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	internal void ClosePriorContribution(string workspace, string sourcePath, long priorVersion)
	{
		for (var i = 0; i < _closeContributionStatements.Length; i++)
		{
			var stmt = _closeContributionStatements[i];
			SqliteNative.BindInt64(_db, stmt, 1, priorVersion);
			SqliteNative.BindText(_db, stmt, 2, workspace);
			SqliteNative.BindText(_db, stmt, 3, sourcePath);
			SqliteNative.StepDone(_db, stmt);
			SqliteNative.ResetAndClear(stmt);
		}
	}

	internal void FlushContributionBatch(
		string workspace,
		ulong version,
		List<Contribution> contributions,
		Dictionary<string, TimeSpan> timings)
	{
		if (contributions.Count == 0)
		{
			return;
		}

		var versionLong = (long)version;

		if (version > 1)
		{
			for (var i = 0; i < contributions.Count; i++)
			{
				ClosePriorContribution(workspace, contributions[i].SourcePath, versionLong - 1);
			}
		}

		// 1. file_contributions
		var started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			SqliteNative.BindText(_db, _insertFileContribution, 1, workspace);
			SqliteNative.BindText(_db, _insertFileContribution, 2, c.SourcePath);
			SqliteNative.BindInt64(_db, _insertFileContribution, 3, versionLong);
			SqliteNative.BindText(_db, _insertFileContribution, 4, c.ProjectId);
			SqliteNative.BindText(_db, _insertFileContribution, 5, c.Metadata.Name);
			SqliteNative.BindText(_db, _insertFileContribution, 6, c.Metadata.Version);
			SqliteNative.StepDone(_db, _insertFileContribution);
			SqliteNative.ResetAndClear(_insertFileContribution);
		}
		AddTiming(timings, "file_contributions", started);

		// 2. contribution_nodes
		var wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var nodes = c.Facts.Nodes;
			for (var j = 0; j < nodes.Count; j++)
			{
				wroteAny = true;
				var node = nodes[j];
				SqliteNative.BindText(_db, _insertNode, 1, workspace);
				SqliteNative.BindText(_db, _insertNode, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertNode, 3, versionLong);
				SqliteNative.BindText(_db, _insertNode, 4, node.Id);
				SqliteNative.BindText(_db, _insertNode, 5, node.Kind);
				SqliteNative.BindText(_db, _insertNode, 6, node.Label);
				SqliteNative.BindText(_db, _insertNode, 7, node.QualifiedName);
				SqliteRowReader.BindEvidence(_db, _insertNode, 8, node.Evidence);
				SqliteNative.StepDone(_db, _insertNode);
				SqliteNative.ResetAndClear(_insertNode);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_nodes", started);
		}

		// 3. contribution_edges
		wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var edges = c.Facts.Edges;
			for (var j = 0; j < edges.Count; j++)
			{
				wroteAny = true;
				var edge = edges[j];
				SqliteNative.BindText(_db, _insertEdge, 1, workspace);
				SqliteNative.BindText(_db, _insertEdge, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertEdge, 3, versionLong);
				SqliteNative.BindText(_db, _insertEdge, 4, edge.SourceId);
				SqliteNative.BindText(_db, _insertEdge, 5, edge.TargetId);
				SqliteNative.BindText(_db, _insertEdge, 6, edge.Relation);
				SqliteRowReader.BindEvidence(_db, _insertEdge, 7, edge.Evidence);
				SqliteNative.StepDone(_db, _insertEdge);
				SqliteNative.ResetAndClear(_insertEdge);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_edges", started);
		}

		// 4. contribution_catalog_units & coverage
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var units = c.CatalogUnits;
			for (var j = 0; j < units.Count; j++)
			{
				var unit = units[j];
				SqliteNative.BindText(_db, _insertCatalogUnit, 1, workspace);
				SqliteNative.BindText(_db, _insertCatalogUnit, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertCatalogUnit, 3, versionLong);
				SqliteNative.BindText(_db, _insertCatalogUnit, 4, unit.NodeId);
				SqliteNative.BindText(_db, _insertCatalogUnit, 5, unit.Name);
				SqliteNative.BindText(_db, _insertCatalogUnit, 6, unit.Kind);
				SqliteNative.BindText(_db, _insertCatalogUnit, 7, unit.Owner);
				SqliteNative.BindText(_db, _insertCatalogUnit, 8, unit.Signature);
				SqliteNative.BindText(_db, _insertCatalogUnit, 9, SerializeStringList(unit.Comments));
				SqliteNative.BindText(_db, _insertCatalogUnit, 10, SerializeStringList(unit.IdentifierTokens));
				SqliteNative.BindText(_db, _insertCatalogUnit, 11, unit.DeclarationSource);
				SqliteNative.StepDone(_db, _insertCatalogUnit);
				SqliteNative.ResetAndClear(_insertCatalogUnit);
			}

			if (!c.CatalogUnitsOmitted)
			{
				SqliteNative.BindText(_db, _insertCatalogCoverage, 1, workspace);
				SqliteNative.BindText(_db, _insertCatalogCoverage, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertCatalogCoverage, 3, versionLong);
				SqliteNative.StepDone(_db, _insertCatalogCoverage);
				SqliteNative.ResetAndClear(_insertCatalogCoverage);
			}
		}

		// 5. contribution_extensions
		wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var extensions = c.Metadata.Extensions;
			for (var j = 0; j < extensions.Count; j++)
			{
				wroteAny = true;
				SqliteNative.BindText(_db, _insertExtension, 1, workspace);
				SqliteNative.BindText(_db, _insertExtension, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertExtension, 3, versionLong);
				SqliteNative.BindText(_db, _insertExtension, 4, extensions[j]);
				SqliteNative.StepDone(_db, _insertExtension);
				SqliteNative.ResetAndClear(_insertExtension);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_extensions", started);
		}

		// 6. contribution_dependencies
		wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var dependencies = c.Dependencies;
			for (var j = 0; j < dependencies.Count; j++)
			{
				wroteAny = true;
				SqliteNative.BindText(_db, _insertDependency, 1, workspace);
				SqliteNative.BindText(_db, _insertDependency, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertDependency, 3, versionLong);
				SqliteNative.BindText(_db, _insertDependency, 4, dependencies[j].TargetPath);
				SqliteNative.StepDone(_db, _insertDependency);
				SqliteNative.ResetAndClear(_insertDependency);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_dependencies", started);
		}

		// 7. contribution_exported_surfaces
		wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var surfaces = c.ExportedSurfaces;
			for (var j = 0; j < surfaces.Count; j++)
			{
				wroteAny = true;
				var surface = surfaces[j];
				SqliteNative.BindText(_db, _insertSurface, 1, workspace);
				SqliteNative.BindText(_db, _insertSurface, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertSurface, 3, versionLong);
				SqliteNative.BindText(_db, _insertSurface, 4, surface.NodeId);
				SqliteNative.BindText(_db, _insertSurface, 5, surface.Name);
				SqliteNative.StepDone(_db, _insertSurface);
				SqliteNative.ResetAndClear(_insertSurface);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_exported_surfaces", started);
		}

		// 8. contribution_diagnostics
		wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var diagnostics = c.Diagnostics;
			for (var j = 0; j < diagnostics.Count; j++)
			{
				wroteAny = true;
				var diagnostic = diagnostics[j];
				SqliteNative.BindText(_db, _insertDiagnostic, 1, workspace);
				SqliteNative.BindText(_db, _insertDiagnostic, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertDiagnostic, 3, versionLong);
				SqliteNative.BindText(_db, _insertDiagnostic, 4, diagnostic.Severity);
				SqliteNative.BindText(_db, _insertDiagnostic, 5, diagnostic.Message);
				SqliteNative.StepDone(_db, _insertDiagnostic);
				SqliteNative.ResetAndClear(_insertDiagnostic);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_diagnostics", started);
		}

		// 9. contribution_unresolved_references & 10. contribution_module_bindings
		var wroteUnresolved = false;
		var unresolvedStarted = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var refs = c.UnresolvedReferences;
			for (var j = 0; j < refs.Count; j++)
			{
				wroteUnresolved = true;
				var reference = refs[j];
				SqliteNative.BindText(_db, _insertUnresolved, 1, workspace);
				SqliteNative.BindText(_db, _insertUnresolved, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertUnresolved, 3, versionLong);
				SqliteNative.BindText(_db, _insertUnresolved, 4, reference.SourceId);
				SqliteNative.BindText(_db, _insertUnresolved, 5, reference.Target);
				SqliteNative.BindText(_db, _insertUnresolved, 6, reference.Kind);
				SqliteNative.BindInt(_db, _insertUnresolved, 7, reference.Ambiguous ? 1 : 0);
				SqliteNative.StepDone(_db, _insertUnresolved);
				SqliteNative.ResetAndClear(_insertUnresolved);
			}
		}
		if (wroteUnresolved)
		{
			AddTiming(timings, "contribution_unresolved_references", unresolvedStarted);
		}

		var wroteBindings = false;
		var bindingsStarted = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var refs = c.UnresolvedReferences;
			for (var j = 0; j < refs.Count; j++)
			{
				var reference = refs[j];
				var bindings = reference.Bindings;
				for (var k = 0; k < bindings.Count; k++)
				{
					wroteBindings = true;
					var binding = bindings[k];
					SqliteNative.BindText(_db, _insertBinding, 1, workspace);
					SqliteNative.BindText(_db, _insertBinding, 2, c.SourcePath);
					SqliteNative.BindInt64(_db, _insertBinding, 3, versionLong);
					SqliteNative.BindText(_db, _insertBinding, 4, reference.SourceId);
					SqliteNative.BindText(_db, _insertBinding, 5, reference.Target);
					SqliteNative.BindText(_db, _insertBinding, 6, reference.Kind);
					SqliteNative.BindText(_db, _insertBinding, 7, binding.ImportedName);
					SqliteNative.BindText(_db, _insertBinding, 8, binding.ExportedName);
					SqliteNative.BindText(_db, _insertBinding, 9, binding.LocalName);
					SqliteNative.StepDone(_db, _insertBinding);
					SqliteNative.ResetAndClear(_insertBinding);
				}
			}
		}
		if (wroteBindings)
		{
			AddTiming(timings, "contribution_module_bindings", bindingsStarted);
		}

		// 11. contribution_symbol_references
		wroteAny = false;
		started = Stopwatch.GetTimestamp();
		for (var i = 0; i < contributions.Count; i++)
		{
			var c = contributions[i];
			var symbols = c.SymbolReferences;
			for (var j = 0; j < symbols.Count; j++)
			{
				wroteAny = true;
				var symbol = symbols[j];
				SqliteNative.BindText(_db, _insertSymbolRef, 1, workspace);
				SqliteNative.BindText(_db, _insertSymbolRef, 2, c.SourcePath);
				SqliteNative.BindInt64(_db, _insertSymbolRef, 3, versionLong);
				SqliteNative.BindText(_db, _insertSymbolRef, 4, symbol.SourceId);
				SqliteNative.BindText(_db, _insertSymbolRef, 5, symbol.Target);
				SqliteNative.BindText(_db, _insertSymbolRef, 6, symbol.ReceiverType);
				SqliteNative.BindText(_db, _insertSymbolRef, 7, symbol.Relation);
				SqliteRowReader.BindEvidence(_db, _insertSymbolRef, 8, symbol.Evidence);
				SqliteNative.StepDone(_db, _insertSymbolRef);
				SqliteNative.ResetAndClear(_insertSymbolRef);
			}
		}
		if (wroteAny)
		{
			AddTiming(timings, "contribution_symbol_references", started);
		}
	}

	internal void InsertDependency(string workspace, string sourcePath, ulong version, string targetPath)
	{
		SqliteNative.BindText(_db, _insertDependency, 1, workspace);
		SqliteNative.BindText(_db, _insertDependency, 2, sourcePath);
		SqliteNative.BindInt64(_db, _insertDependency, 3, (long)version);
		SqliteNative.BindText(_db, _insertDependency, 4, targetPath);
		SqliteNative.StepDone(_db, _insertDependency);
		SqliteNative.ResetAndClear(_insertDependency);
	}

	internal void FlushWorkspaceNodes(
		string workspace,
		ulong version,
		List<Node> nodes,
		Dictionary<string, TimeSpan> timings)
	{
		if (nodes.Count == 0)
		{
			return;
		}
		var started = Stopwatch.GetTimestamp();
		var versionLong = (long)version;
		for (var i = 0; i < nodes.Count; i++)
		{
			var node = nodes[i];
			SqliteNative.BindText(_db, _insertWorkspaceNode, 1, workspace);
			SqliteNative.BindInt64(_db, _insertWorkspaceNode, 2, versionLong);
			SqliteNative.BindText(_db, _insertWorkspaceNode, 3, node.Id);
			SqliteNative.BindText(_db, _insertWorkspaceNode, 4, node.Kind);
			SqliteNative.BindText(_db, _insertWorkspaceNode, 5, node.Label);
			SqliteNative.BindText(_db, _insertWorkspaceNode, 6, node.QualifiedName);
			SqliteRowReader.BindEvidence(_db, _insertWorkspaceNode, 7, node.Evidence);
			SqliteNative.StepDone(_db, _insertWorkspaceNode);
			SqliteNative.ResetAndClear(_insertWorkspaceNode);
		}
		AddTiming(timings, "workspace_nodes", started);
	}

	internal void FlushWorkspaceEdges(
		string workspace,
		ulong version,
		List<Edge> edges,
		Dictionary<string, TimeSpan> timings)
	{
		if (edges.Count == 0)
		{
			return;
		}
		var started = Stopwatch.GetTimestamp();
		var versionLong = (long)version;
		for (var i = 0; i < edges.Count; i++)
		{
			var edge = edges[i];
			SqliteNative.BindText(_db, _insertWorkspaceEdge, 1, workspace);
			SqliteNative.BindInt64(_db, _insertWorkspaceEdge, 2, versionLong);
			SqliteNative.BindText(_db, _insertWorkspaceEdge, 3, edge.SourceId);
			SqliteNative.BindText(_db, _insertWorkspaceEdge, 4, edge.TargetId);
			SqliteNative.BindText(_db, _insertWorkspaceEdge, 5, edge.Relation);
			SqliteRowReader.BindEvidence(_db, _insertWorkspaceEdge, 6, edge.Evidence);
			SqliteNative.BindText(_db, _insertWorkspaceEdge, 15, edge.Evidence.Span.Path);
			SqliteNative.StepDone(_db, _insertWorkspaceEdge);
			SqliteNative.ResetAndClear(_insertWorkspaceEdge);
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
		for (var i = 0; i < SqliteSchema.ReportedSqliteWriteTables.Length; i++)
		{
			var name = SqliteSchema.ReportedSqliteWriteTables[i];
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

	private static void AddTiming(Dictionary<string, TimeSpan> timings, string tableName, long startTimestamp)
	{
		var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
		if (timings.TryGetValue(tableName, out var existing))
		{
			timings[tableName] = existing + elapsed;
		}
		else
		{
			timings[tableName] = elapsed;
		}
	}

	private static string SerializeStringList(IReadOnlyList<string> values)
	{
		if (values.Count == 0)
		{
			return "[]";
		}
		var buffer = new ArrayBufferWriter<byte>(64);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartArray();
			for (var i = 0; i < values.Count; i++)
			{
				writer.WriteStringValue(values[i]);
			}
			writer.WriteEndArray();
		}
		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_insertFileContribution?.Dispose();
		_insertNode?.Dispose();
		_insertEdge?.Dispose();
		_insertCatalogUnit?.Dispose();
		_insertCatalogCoverage?.Dispose();
		_insertExtension?.Dispose();
		_insertDependency?.Dispose();
		_insertSurface?.Dispose();
		_insertDiagnostic?.Dispose();
		_insertUnresolved?.Dispose();
		_insertBinding?.Dispose();
		_insertSymbolRef?.Dispose();
		_insertWorkspaceNode?.Dispose();
		_insertWorkspaceEdge?.Dispose();
		if (_closeContributionStatements is not null)
		{
			for (var i = 0; i < _closeContributionStatements.Length; i++)
			{
				_closeContributionStatements[i]?.Dispose();
			}
		}
	}
}
