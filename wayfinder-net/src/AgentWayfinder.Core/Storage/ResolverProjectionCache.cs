using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Storage;

public sealed class ResolverProjectionCache
{
	private readonly Lock _lock = new();
	private readonly long _maxBytes;
	private readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> _entries = [];
	private readonly LinkedList<CacheEntry> _lru = new();
	private long _currentBytes;

	public ResolverProjectionCache(long maxBytes)
	{
		_maxBytes = maxBytes;
	}

	public long CurrentBytes
	{
		get
		{
			lock (_lock)
			{
				return _currentBytes;
			}
		}
	}

	public int EntryCount
	{
		get
		{
			lock (_lock)
			{
				return _entries.Count;
			}
		}
	}

	public bool TryGetTarget(Snapshot snapshot, ResolverTargetRequest request, out ResolverTarget? target)
	{
		var key = CacheKey.ForTarget(snapshot.Workspace, snapshot.Version, request.ProjectId, request.Language, request.SourcePath);
		lock (_lock)
		{
			if (_entries.TryGetValue(key, out var node))
			{
				_lru.Remove(node);
				_lru.AddFirst(node);
				target = node.Value.Target;
				return true;
			}
		}
		target = null;
		return false;
	}

	public void PutTarget(Snapshot snapshot, ResolverTargetRequest request, ResolverTarget target)
	{
		ArgumentNullException.ThrowIfNull(target);
		var bytes = EstimateTargetBytes(target);
		var key = CacheKey.ForTarget(snapshot.Workspace, snapshot.Version, request.ProjectId, request.Language, request.SourcePath);
		Put(key, new CacheEntry(key, bytes, target, Page: null));
	}

	public bool TryGetProjectionPage(
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		out IReadOnlyList<ResolverProjection>? page)
	{
		var key = CacheKey.ForPage(
			snapshot.Workspace,
			snapshot.Version,
			request.ProjectId,
			request.Language,
			request.AfterSourcePath,
			request.Limit);
		lock (_lock)
		{
			if (_entries.TryGetValue(key, out var node))
			{
				_lru.Remove(node);
				_lru.AddFirst(node);
				page = node.Value.Page;
				return page is not null;
			}
		}
		page = null;
		return false;
	}

	public void PutProjectionPage(
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		IReadOnlyList<ResolverProjection> page)
	{
		ArgumentNullException.ThrowIfNull(page);
		var bytes = EstimatePageBytes(page);
		var key = CacheKey.ForPage(
			snapshot.Workspace,
			snapshot.Version,
			request.ProjectId,
			request.Language,
			request.AfterSourcePath,
			request.Limit);
		Put(key, new CacheEntry(key, bytes, Target: null, page));
	}

	public void InvalidateWorkspace(string workspace, ulong? version = null)
	{
		InvalidateWorkspaceWhere(workspace, v => !version.HasValue || v == version.Value);
	}

	public void InvalidateWorkspaceWhere(string workspace, Func<ulong, bool> predicate)
	{
		ArgumentNullException.ThrowIfNull(predicate);
		lock (_lock)
		{
			var current = _lru.First;
			while (current is not null)
			{
				var next = current.Next;
				var key = current.Value.Key;
				if (string.Equals(key.Workspace, workspace, StringComparison.Ordinal) && predicate(key.Version))
				{
					_entries.Remove(key);
					_lru.Remove(current);
					_currentBytes -= current.Value.Bytes;
				}
				current = next;
			}
		}
	}

	private void Put(CacheKey key, CacheEntry entry)
	{
		if (entry.Bytes <= 0 || entry.Bytes > _maxBytes)
		{
			return;
		}

		lock (_lock)
		{
			if (_entries.TryGetValue(key, out var existing))
			{
				_currentBytes -= existing.Value.Bytes;
				_lru.Remove(existing);
				_entries.Remove(key);
			}

			while (_currentBytes + entry.Bytes > _maxBytes && _lru.Last is not null)
			{
				var oldest = _lru.Last;
				_lru.RemoveLast();
				_entries.Remove(oldest.Value.Key);
				_currentBytes -= oldest.Value.Bytes;
			}

			var node = new LinkedListNode<CacheEntry>(entry);
			_lru.AddFirst(node);
			_entries[key] = node;
			_currentBytes += entry.Bytes;
		}
	}

	public static long EstimatePageBytes(IReadOnlyList<ResolverProjection> projections)
	{
		ArgumentNullException.ThrowIfNull(projections);
		long total = 32;
		for (var i = 0; i < projections.Count; i++)
		{
			total += EstimateProjectionBytes(projections[i]);
		}
		return total;
	}

	public static long EstimateProjectionBytes(ResolverProjection projection)
	{
		ArgumentNullException.ThrowIfNull(projection);
		long bytes = 64
			+ projection.ProjectId.Length
			+ projection.SourcePath.Length
			+ EstimateMetadataBytes(projection.Metadata);

		for (var i = 0; i < projection.Nodes.Count; i++)
		{
			bytes += EstimateNodeBytes(projection.Nodes[i]);
		}
		for (var i = 0; i < projection.Edges.Count; i++)
		{
			bytes += EstimateEdgeBytes(projection.Edges[i]);
		}
		bytes += EstimateUnresolvedReferencesBytes(projection.UnresolvedReferences);
		bytes += EstimateSymbolReferencesBytes(projection.SymbolReferences);
		bytes += EstimateExportedSurfacesBytes(projection.ExportedSurfaces);
		for (var i = 0; i < projection.Dependencies.Count; i++)
		{
			bytes += 16 + projection.Dependencies[i].SourcePath.Length + projection.Dependencies[i].TargetPath.Length;
		}
		bytes += EstimateDiagnosticsBytes(projection.Diagnostics);
		return bytes;
	}

	public static long EstimateTargetBytes(ResolverTarget target)
	{
		ArgumentNullException.ThrowIfNull(target);
		long bytes = 64
			+ target.ProjectId.Length
			+ target.SourcePath.Length
			+ EstimateMetadataBytes(target.Metadata);

		for (var i = 0; i < target.Nodes.Count; i++)
		{
			bytes += EstimateNodeBytes(target.Nodes[i]);
		}
		bytes += EstimateUnresolvedReferencesBytes(target.UnresolvedReferences);
		bytes += EstimateSymbolReferencesBytes(target.SymbolReferences);
		bytes += EstimateExportedSurfacesBytes(target.ExportedSurfaces);
		bytes += EstimateDiagnosticsBytes(target.Diagnostics);
		return bytes;
	}

	public static long EstimateNodeBytes(Node node) =>
		48
			+ node.Id.Length
			+ node.Kind.Length
			+ node.Label.Length
			+ node.QualifiedName.Length
			+ EstimateEvidenceBytes(node.Evidence);

	public static long EstimateEdgeBytes(Edge edge) =>
		48
			+ edge.SourceId.Length
			+ edge.TargetId.Length
			+ edge.Relation.Length
			+ EstimateEvidenceBytes(edge.Evidence);

	public static long EstimateEvidenceBytes(FactEvidence evidence) =>
		40
			+ evidence.Span.Path.Length
			+ evidence.FileHash.Length
			+ evidence.Extractor.Length
			+ evidence.Provenance.Length
			+ evidence.Confidence.Length;

	private static long EstimateMetadataBytes(ExtractorMetadata metadata)
	{
		long bytes = metadata.Name.Length + metadata.Version.Length;
		for (var i = 0; i < metadata.Extensions.Count; i++)
		{
			bytes += metadata.Extensions[i].Length;
		}
		return bytes;
	}

	private static long EstimateUnresolvedReferencesBytes(IReadOnlyList<UnresolvedReference> references)
	{
		long bytes = 0;
		for (var i = 0; i < references.Count; i++)
		{
			var reference = references[i];
			bytes += 24 + reference.SourceId.Length + reference.Target.Length + reference.Kind.Length;
			for (var j = 0; j < reference.Bindings.Count; j++)
			{
				var binding = reference.Bindings[j];
				bytes += 16 + binding.ImportedName.Length + binding.ExportedName.Length + binding.LocalName.Length;
			}
		}
		return bytes;
	}

	private static long EstimateSymbolReferencesBytes(IReadOnlyList<SymbolReference> references)
	{
		long bytes = 0;
		for (var i = 0; i < references.Count; i++)
		{
			var reference = references[i];
			bytes += 24
				+ reference.SourceId.Length
				+ reference.Target.Length
				+ reference.ReceiverType.Length
				+ reference.Relation.Length
				+ EstimateEvidenceBytes(reference.Evidence);
		}
		return bytes;
	}

	private static long EstimateExportedSurfacesBytes(IReadOnlyList<ExportedSurface> surfaces)
	{
		long bytes = 0;
		for (var i = 0; i < surfaces.Count; i++)
		{
			bytes += 16 + surfaces[i].NodeId.Length + surfaces[i].Name.Length;
		}
		return bytes;
	}

	private static long EstimateDiagnosticsBytes(IReadOnlyList<Diagnostic> diagnostics)
	{
		long bytes = 0;
		for (var i = 0; i < diagnostics.Count; i++)
		{
			bytes += 16 + diagnostics[i].Severity.Length + diagnostics[i].Message.Length;
		}
		return bytes;
	}

	private readonly record struct CacheKey(
		byte Kind,
		string Workspace,
		ulong Version,
		string ProjectId,
		string Language,
		string PathKey,
		int Limit)
	{
		internal static CacheKey ForTarget(string workspace, ulong version, string projectId, string language, string sourcePath) =>
			new(1, workspace, version, projectId, language, sourcePath, 0);

		internal static CacheKey ForPage(string workspace, ulong version, string projectId, string language, string afterSourcePath, int limit) =>
			new(2, workspace, version, projectId, language, afterSourcePath, limit);
	}

	private readonly record struct CacheEntry(
		CacheKey Key,
		long Bytes,
		ResolverTarget? Target,
		IReadOnlyList<ResolverProjection>? Page);
}
