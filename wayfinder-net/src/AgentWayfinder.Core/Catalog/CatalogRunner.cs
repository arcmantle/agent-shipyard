using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Catalog;

public sealed record CatalogProgress(
	int CompletedUnits,
	int TotalUnits,
	string Stage);

public sealed class CatalogRunRequest
{
	public const int DefaultCheckpointUnits = 8;
	public const int DefaultEmbeddingBatchSize = 32;

	public required string Workspace { get; init; }

	public Snapshot? Snapshot { get; init; }

	public IReadOnlyList<string> ChangedPaths { get; init; } = [];

	public IReadOnlyList<string> RemovedNodeIds { get; init; } = [];

	public ICatalogSynopsisProvider? SynopsisProvider { get; init; }

	public int SynopsisSourceLimit { get; init; }

	public IEmbeddingProvider? EmbeddingProvider { get; init; }

	public int EmbeddingBatchSize { get; init; } = DefaultEmbeddingBatchSize;

	public int CheckpointUnits { get; init; } = DefaultCheckpointUnits;

	public int Concurrency { get; init; } = 1;

	public bool ReleaseModelsOnCompletion { get; init; }

	public Action<CatalogProgress>? Progress { get; init; }

	public Func<DateTimeOffset>? Now { get; init; }
}

public sealed record CatalogRunResult
{
	public required Snapshot Snapshot { get; init; }

	public required CatalogTask Task { get; init; }

	public int TotalUnits { get; init; }

	public int WrittenEntries { get; init; }

	public int WrittenEmbeddings { get; init; }

	public string SynopsisUnavailableReason { get; init; } = string.Empty;

	public string EmbeddingUnavailableReason { get; init; } = string.Empty;
}

public sealed class CatalogRunner
{
	private readonly IGraphStore _graphStore;
	private readonly ICatalogStore _catalogStore;

	public CatalogRunner(IGraphStore graphStore, ICatalogStore catalogStore)
	{
		ArgumentNullException.ThrowIfNull(graphStore);
		ArgumentNullException.ThrowIfNull(catalogStore);
		_graphStore = graphStore;
		_catalogStore = catalogStore;
	}

	public ValueTask<(CatalogTask? Task, bool Found)> ReadTaskStatusAsync(
		string workspace,
		CancellationToken cancellationToken) =>
		_catalogStore.ReadCatalogTaskAsync(workspace, cancellationToken);

	public async ValueTask<CatalogRunResult> RunAsync(
		CatalogRunRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.Workspace))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "catalog workspace: workspace is required");
		}

		var nowProvider = request.Now ?? (() => DateTimeOffset.UtcNow);
		var snapshot = await ResolveSnapshotAsync(request, cancellationToken).ConfigureAwait(false);
		var normalizedChangedPaths = NormalizeChangedPaths(request.Workspace, request.ChangedPaths);
		var startedAt = nowProvider().ToUniversalTime();
		var processId = Environment.ProcessId;
		var checkpointUnits = request.CheckpointUnits > 0 ? request.CheckpointUnits : CatalogRunRequest.DefaultCheckpointUnits;
		var embeddingBatchSize = request.EmbeddingBatchSize > 0 ? request.EmbeddingBatchSize : CatalogRunRequest.DefaultEmbeddingBatchSize;
		var concurrency = Math.Clamp(request.Concurrency > 0 ? request.Concurrency : 1, 1, 4);

		var currentTask = new CatalogTask
		{
			Workspace = snapshot.Workspace,
			GraphVersion = snapshot.Version,
			State = CatalogTaskState.Queued,
			ProcessId = processId,
			StartedAt = startedAt,
			CompletedUnits = 0,
			TotalUnits = 0,
			Stage = "Queued",
			ChangedPaths = normalizedChangedPaths,
		};
		await _catalogStore.WriteCatalogTaskAsync(currentTask, CancellationToken.None).ConfigureAwait(false);

		var completedUnits = 0;
		var totalUnits = 0;
		var writtenEntries = 0;
		var writtenEmbeddings = 0;
		var synopsisUnavailableReason = string.Empty;
		var embeddingUnavailableReason = string.Empty;

		try
		{
			cancellationToken.ThrowIfCancellationRequested();

			currentTask = currentTask with
			{
				State = CatalogTaskState.Running,
				Stage = "Preparing catalog units",
			};
			await _catalogStore.WriteCatalogTaskAsync(currentTask, cancellationToken).ConfigureAwait(false);

			if (request.RemovedNodeIds.Count > 0)
			{
				await _catalogStore.DeleteCatalogEntriesAsync(snapshot, request.RemovedNodeIds, cancellationToken).ConfigureAwait(false);
			}

			var sourcePathFilter = normalizedChangedPaths.Length > 0 ? normalizedChangedPaths : null;
			var sourceUnits = await _catalogStore.ReadCatalogUnitsAsync(snapshot, sourcePathFilter, cancellationToken).ConfigureAwait(false);
			totalUnits = sourceUnits.Count;

			currentTask = currentTask with
			{
				TotalUnits = totalUnits,
				Stage = "Preparing catalog units",
			};
			await _catalogStore.WriteCatalogTaskAsync(currentTask, cancellationToken).ConfigureAwait(false);
			request.Progress?.Invoke(new CatalogProgress(0, totalUnits, "Preparing catalog units"));

			for (var start = 0; start < totalUnits; start += checkpointUnits)
			{
				cancellationToken.ThrowIfCancellationRequested();

				var end = Math.Min(start + checkpointUnits, totalUnits);
				var batchCount = end - start;
				var batchUnits = new CatalogUnit[batchCount];
				var nodeIds = new string[batchCount];
				for (var i = 0; i < batchCount; i++)
				{
					batchUnits[i] = sourceUnits[start + i].Unit;
					nodeIds[i] = batchUnits[i].NodeId;
				}

				var existingEntries = await _catalogStore.ReadCatalogEntriesAsync(
					snapshot,
					new CatalogEntryReadRequest(nodeIds),
					cancellationToken).ConfigureAwait(false);

				var existingEmbeddings = request.EmbeddingProvider is not null
					? await _catalogStore.ReadCatalogEmbeddingsAsync(
						snapshot,
						new CatalogEmbeddingReadRequest(nodeIds),
						cancellationToken).ConfigureAwait(false)
					: [];

				var entries = BuildBatchEntries(batchUnits, existingEntries, request.SynopsisSourceLimit);

				if (request.SynopsisProvider is not null)
				{
					var unavailable = await PopulateProviderSynopsesAsync(
						entries,
						batchUnits,
						request.SynopsisProvider,
						request.SynopsisSourceLimit,
						concurrency,
						cancellationToken).ConfigureAwait(false);
					if (!string.IsNullOrEmpty(unavailable))
					{
						synopsisUnavailableReason = unavailable;
					}
				}

				cancellationToken.ThrowIfCancellationRequested();

				await _catalogStore.WriteCatalogAsync(
					snapshot,
					new CatalogWriteRequest(entries),
					cancellationToken).ConfigureAwait(false);
				writtenEntries += entries.Length;

				if (request.EmbeddingProvider is not null)
				{
					var (batchWrittenEmbeddings, unavailable) = await PopulateEmbeddingsAsync(
						snapshot,
						entries,
						existingEmbeddings,
						request.EmbeddingProvider,
						embeddingBatchSize,
						cancellationToken).ConfigureAwait(false);
					writtenEmbeddings += batchWrittenEmbeddings;
					if (!string.IsNullOrEmpty(unavailable))
					{
						embeddingUnavailableReason = unavailable;
					}
				}

				completedUnits = end;
				var stage = request.EmbeddingProvider is not null
					? "Generating catalog embeddings"
					: "Writing catalog entries";

				currentTask = currentTask with
				{
					CompletedUnits = completedUnits,
					TotalUnits = totalUnits,
					Stage = stage,
				};
				await _catalogStore.WriteCatalogTaskAsync(currentTask, cancellationToken).ConfigureAwait(false);
				request.Progress?.Invoke(new CatalogProgress(completedUnits, totalUnits, stage));
			}

			currentTask = currentTask with
			{
				State = CatalogTaskState.Complete,
				FinishedAt = nowProvider().ToUniversalTime(),
				CompletedUnits = totalUnits,
				TotalUnits = totalUnits,
				Stage = "Complete",
				Failure = string.Empty,
			};
			await _catalogStore.WriteCatalogTaskAsync(currentTask, CancellationToken.None).ConfigureAwait(false);

			return new CatalogRunResult
			{
				Snapshot = snapshot,
				Task = currentTask,
				TotalUnits = totalUnits,
				WrittenEntries = writtenEntries,
				WrittenEmbeddings = writtenEmbeddings,
				SynopsisUnavailableReason = synopsisUnavailableReason,
				EmbeddingUnavailableReason = embeddingUnavailableReason,
			};
		}
		catch (OperationCanceledException)
		{
			var interruptedTask = currentTask with
			{
				State = CatalogTaskState.Interrupted,
				FinishedAt = nowProvider().ToUniversalTime(),
				CompletedUnits = completedUnits,
				TotalUnits = totalUnits,
				Stage = "Interrupted",
				Failure = "Catalog task interrupted",
			};
			await _catalogStore.WriteCatalogTaskAsync(interruptedTask, CancellationToken.None).ConfigureAwait(false);
			throw;
		}
		catch (Exception ex)
		{
			var failedTask = currentTask with
			{
				State = CatalogTaskState.Failed,
				FinishedAt = nowProvider().ToUniversalTime(),
				CompletedUnits = completedUnits,
				TotalUnits = totalUnits,
				Stage = "Failed",
				Failure = ex.Message,
			};
			await _catalogStore.WriteCatalogTaskAsync(failedTask, CancellationToken.None).ConfigureAwait(false);
			throw;
		}
		finally
		{
			if (request.ReleaseModelsOnCompletion)
			{
				await TryReleaseModelsAsync(request.SynopsisProvider, request.EmbeddingProvider).ConfigureAwait(false);
			}
		}
	}

	private async ValueTask<Snapshot> ResolveSnapshotAsync(
		CatalogRunRequest request,
		CancellationToken cancellationToken)
	{
		if (request.Snapshot is { Version: > 0 } provided)
		{
			if (!string.Equals(provided.Workspace, request.Workspace, StringComparison.Ordinal))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"catalog workspace: snapshot workspace does not match request workspace");
			}
			return provided;
		}

		return await _graphStore.OpenSnapshotAsync(
			new OpenSnapshotRequest(request.Workspace),
			cancellationToken).ConfigureAwait(false);
	}

	private static CatalogEntry[] BuildBatchEntries(
		CatalogUnit[] units,
		IReadOnlyList<CatalogEntry> existingEntries,
		int sourceLimit)
	{
		var byNodeId = new Dictionary<string, CatalogEntry>(existingEntries.Count, StringComparer.Ordinal);
		for (var i = 0; i < existingEntries.Count; i++)
		{
			byNodeId[existingEntries[i].NodeId] = existingEntries[i];
		}

		var entries = new CatalogEntry[units.Length];
		for (var i = 0; i < units.Length; i++)
		{
			var generated = CatalogSynopsisGenerator.CreateEntry(units[i], sourceLimit);
			if (byNodeId.TryGetValue(generated.NodeId, out var stored) &&
				string.Equals(stored.Name, generated.Name, StringComparison.Ordinal) &&
				string.Equals(stored.InputFingerprint, generated.InputFingerprint, StringComparison.Ordinal) &&
				string.Equals(stored.DeterministicSynopsis, generated.DeterministicSynopsis, StringComparison.Ordinal))
			{
				entries[i] = stored;
			}
			else
			{
				entries[i] = generated;
			}
		}

		return entries;
	}

	private static async ValueTask<string> PopulateProviderSynopsesAsync(
		CatalogEntry[] entries,
		CatalogUnit[] units,
		ICatalogSynopsisProvider provider,
		int sourceLimit,
		int concurrency,
		CancellationToken cancellationToken)
	{
		var pendingIndices = new List<int>(entries.Length);
		for (var i = 0; i < entries.Length; i++)
		{
			if (!HasProviderSynopsis(entries[i], provider.Source))
			{
				pendingIndices.Add(i);
			}
		}

		if (pendingIndices.Count == 0)
		{
			return string.Empty;
		}

		var unavailable = string.Empty;
		using var gate = new SemaphoreSlim(concurrency, concurrency);
		var tasks = new Task<(int Index, string? Synopsis, bool Failed)>[pendingIndices.Count];

		for (var i = 0; i < pendingIndices.Count; i++)
		{
			var entryIndex = pendingIndices[i];
			var input = CatalogSynopsisGenerator.CreateBoundedSynopsisInput(units[entryIndex], sourceLimit);
			tasks[i] = GenerateSingleSynopsisAsync(gate, provider, entryIndex, input, cancellationToken);
		}

		var results = await Task.WhenAll(tasks).ConfigureAwait(false);
		for (var i = 0; i < results.Length; i++)
		{
			var (index, synopsis, failed) = results[i];
			if (failed || string.IsNullOrWhiteSpace(synopsis))
			{
				unavailable = $"{provider.Source} synopsis generation is unavailable";
				continue;
			}
			entries[index] = SetProviderSynopsis(entries[index], provider.Source, synopsis);
		}

		return unavailable;
	}

	private static async Task<(int Index, string? Synopsis, bool Failed)> GenerateSingleSynopsisAsync(
		SemaphoreSlim gate,
		ICatalogSynopsisProvider provider,
		int index,
		CatalogSynopsisInput input,
		CancellationToken cancellationToken)
	{
		await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var synopsis = await provider.GenerateSynopsisAsync(input, cancellationToken).ConfigureAwait(false);
			return (index, synopsis, false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return (index, null, true);
		}
		finally
		{
			gate.Release();
		}
	}

	private async ValueTask<(int Written, string UnavailableReason)> PopulateEmbeddingsAsync(
		Snapshot snapshot,
		CatalogEntry[] entries,
		IReadOnlyList<CatalogEmbedding> existingEmbeddings,
		IEmbeddingProvider provider,
		int batchSize,
		CancellationToken cancellationToken)
	{
		var storedKeys = new HashSet<string>(existingEmbeddings.Count, StringComparer.Ordinal);
		for (var i = 0; i < existingEmbeddings.Count; i++)
		{
			var emb = existingEmbeddings[i];
			storedKeys.Add($"{emb.Source}\0{emb.NodeId}\0{emb.Text}");
		}

		var missing = new List<(string NodeId, string Source, string Text)>(entries.Length * 2);
		for (var i = 0; i < entries.Length; i++)
		{
			var entry = entries[i];
			AddIfMissing(missing, storedKeys, entry.NodeId, CatalogEmbeddingSource.Deterministic, entry.DeterministicSynopsis);
			if (!string.IsNullOrEmpty(entry.CopilotSynopsis))
			{
				AddIfMissing(missing, storedKeys, entry.NodeId, CatalogEmbeddingSource.Copilot, entry.CopilotSynopsis);
			}
			if (!string.IsNullOrEmpty(entry.OllamaSynopsis))
			{
				AddIfMissing(missing, storedKeys, entry.NodeId, CatalogEmbeddingSource.Ollama, entry.OllamaSynopsis);
			}
			if (!string.IsNullOrEmpty(entry.ClaudeSynopsis))
			{
				AddIfMissing(missing, storedKeys, entry.NodeId, CatalogEmbeddingSource.Claude, entry.ClaudeSynopsis);
			}
		}

		if (missing.Count == 0)
		{
			return (0, string.Empty);
		}

		var generated = new List<CatalogEmbedding>(missing.Count);
		var unavailableReason = string.Empty;

		for (var start = 0; start < missing.Count; start += batchSize)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var count = Math.Min(batchSize, missing.Count - start);
			var texts = new string[count];
			for (var i = 0; i < count; i++)
			{
				texts[i] = missing[start + i].Text;
			}

			IReadOnlyList<IReadOnlyList<float>> vectors;
			try
			{
				vectors = await provider.EmbedAsync(texts, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch
			{
				unavailableReason = "Catalog embedding generation is unavailable";
				continue;
			}

			if (vectors.Count != count)
			{
				unavailableReason = "Catalog embedding generation is unavailable";
				continue;
			}

			for (var i = 0; i < count; i++)
			{
				var vector = vectors[i];
				if (vector.Count == 0)
				{
					unavailableReason = "Catalog embedding generation is unavailable";
					continue;
				}
				var item = missing[start + i];
				generated.Add(new CatalogEmbedding
				{
					NodeId = item.NodeId,
					Source = item.Source,
					Text = item.Text,
					Vector = vector,
				});
			}
		}

		if (generated.Count == 0)
		{
			return (0, unavailableReason);
		}

		await _catalogStore.WriteCatalogEmbeddingsAsync(
			snapshot,
			new CatalogEmbeddingWriteRequest(generated),
			cancellationToken).ConfigureAwait(false);
		return (generated.Count, unavailableReason);
	}

	private static void AddIfMissing(
		List<(string NodeId, string Source, string Text)> target,
		HashSet<string> storedKeys,
		string nodeId,
		string source,
		string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return;
		}
		if (!storedKeys.Contains($"{source}\0{nodeId}\0{text}"))
		{
			target.Add((nodeId, source, text));
		}
	}

	private static bool HasProviderSynopsis(CatalogEntry entry, string source) =>
		source switch
		{
			CatalogEmbeddingSource.Copilot => !string.IsNullOrEmpty(entry.CopilotSynopsis),
			CatalogEmbeddingSource.Ollama => !string.IsNullOrEmpty(entry.OllamaSynopsis),
			CatalogEmbeddingSource.Claude => !string.IsNullOrEmpty(entry.ClaudeSynopsis),
			_ => true,
		};

	private static CatalogEntry SetProviderSynopsis(CatalogEntry entry, string source, string synopsis) =>
		source switch
		{
			CatalogEmbeddingSource.Copilot => entry with { CopilotSynopsis = synopsis },
			CatalogEmbeddingSource.Ollama => entry with { OllamaSynopsis = synopsis },
			CatalogEmbeddingSource.Claude => entry with { ClaudeSynopsis = synopsis },
			_ => entry,
		};

	private static string[] NormalizeChangedPaths(string workspace, IReadOnlyList<string>? changedPaths)
	{
		if (changedPaths is null || changedPaths.Count == 0)
		{
			return [];
		}

		var normalizedSet = new HashSet<string>(changedPaths.Count, StringComparer.Ordinal);
		var result = new List<string>(changedPaths.Count);
		var normalizedWorkspace = workspace.Replace('\\', '/').TrimEnd('/');

		for (var i = 0; i < changedPaths.Count; i++)
		{
			var raw = changedPaths[i];
			if (string.IsNullOrWhiteSpace(raw))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, "catalog workspace: changed path cannot be empty");
			}

			var candidate = raw.Trim().Replace('\\', '/');
			if (Path.IsPathRooted(raw) &&
				normalizedWorkspace.Length > 0 &&
				candidate.StartsWith(normalizedWorkspace + "/", StringComparison.Ordinal))
			{
				candidate = candidate[(normalizedWorkspace.Length + 1)..];
			}

			while (candidate.StartsWith("./", StringComparison.Ordinal))
			{
				candidate = candidate[2..];
			}

			if (candidate.Length == 0 ||
				candidate.StartsWith('/') ||
				string.Equals(candidate, "..", StringComparison.Ordinal) ||
				candidate.StartsWith("../", StringComparison.Ordinal) ||
				candidate.Contains("/../", StringComparison.Ordinal) ||
				candidate.EndsWith("/..", StringComparison.Ordinal))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"catalog workspace: changed path \"{raw}\" must be a relative path inside the workspace");
			}

			if (normalizedSet.Add(candidate))
			{
				result.Add(candidate);
			}
		}

		result.Sort(StringComparer.Ordinal);
		return [.. result];
	}

	private static async ValueTask TryReleaseModelsAsync(
		ICatalogSynopsisProvider? synopsisProvider,
		IEmbeddingProvider? embeddingProvider)
	{
		if (synopsisProvider is not null)
		{
			try
			{
				await synopsisProvider.ReleaseModelAsync(CancellationToken.None).ConfigureAwait(false);
			}
			catch
			{
				// Ignore best-effort model release failures.
			}
		}

		if (embeddingProvider is HttpEmbeddingProvider httpProvider)
		{
			try
			{
				await httpProvider.ReleaseModelAsync(CancellationToken.None).ConfigureAwait(false);
			}
			catch
			{
				// Ignore best-effort model release failures.
			}
		}
	}
}
