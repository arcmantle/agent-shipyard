using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;
using AgentWayfinder.Core.Extraction.Go;
using AgentWayfinder.Core.Extraction.JavaScript;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;

namespace AgentWayfinder.Cli.Infrastructure;

internal static class WayfinderRuntime
{
	public static IExtractorRegistry CreateDefaultRegistry() =>
		ExtractorRegistry.Create(
			new GoExtractor(),
			new JavaScriptExtractor(),
			new TypeScriptExtractor(),
			new CSharpExtractor());

	public static IWorkspaceDiscoverer CreateDiscoverer() =>
		new WorkspaceDiscoverer();

	public static StorageProviderRegistry CreateStorageProviders() =>
		StorageProviderRegistry.Create(
			new SqliteStorageProvider(),
			new PostgresStorageProvider());

	public static WayfinderConfig LoadConfig(string workspaceRoot) =>
		!string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot)
			? WayfinderConfig.Load(workspaceRoot)
			: new WayfinderConfig();

	public static ResolvedStorageOptions ResolveStorage(
		string workspaceRoot,
		CliStorageSelection? selection = null,
		bool ftsEnabled = true,
		bool requireExisting = false)
	{
		var normalizedWorkspace = string.IsNullOrWhiteSpace(workspaceRoot)
			? string.Empty
			: Path.GetFullPath(workspaceRoot);
		var config = LoadConfig(normalizedWorkspace);
		var effectiveSelection = selection ?? CliStorageSelection.Empty;
		return StorageConfiguration.Resolve(
			config,
			normalizedWorkspace,
			providerOverride: effectiveSelection.StorageProvider,
			databasePathOverride: effectiveSelection.DatabasePath,
			connectionStringOverride: effectiveSelection.ConnectionString,
			schemaOverride: effectiveSelection.Schema,
			disableNodeFts: !ftsEnabled,
			requireExisting: requireExisting);
	}

	public static IWayfinderStoreBundle OpenStorage(
		string workspaceRoot,
		CliStorageSelection? selection = null,
		bool ftsEnabled = true,
		bool requireExisting = false)
	{
		var resolved = ResolveStorage(workspaceRoot, selection, ftsEnabled, requireExisting);
		return CreateStorageProviders().Open(resolved.ProviderName, resolved.OpenOptions);
	}

	public static bool StorageExists(
		string workspaceRoot,
		CliStorageSelection? selection = null,
		bool requireWorkspace = true)
	{
		var resolved = ResolveStorage(workspaceRoot, selection, ftsEnabled: true, requireExisting: false);
		var options = !requireWorkspace &&
			string.Equals(resolved.ProviderName, StorageProviderNames.Postgres, StringComparison.OrdinalIgnoreCase)
			? new StorageOpenOptions
			{
				WorkspaceRoot = string.Empty,
				DatabasePath = resolved.OpenOptions.DatabasePath,
				ConnectionString = resolved.OpenOptions.ConnectionString,
				Schema = resolved.OpenOptions.Schema,
				DisableNodeFts = resolved.OpenOptions.DisableNodeFts,
				RequireExisting = false,
			}
			: resolved.OpenOptions;
		return CreateStorageProviders().Exists(resolved.ProviderName, options);
	}

	public static BenchmarkStorageScope CreateBenchmarkRunScope(
		string workspaceRoot,
		CliStorageSelection? selection = null)
	{
		var resolved = ResolveStorage(workspaceRoot, selection, ftsEnabled: true, requireExisting: false);
		var provider = CreateStorageProviders().GetRequired(resolved.ProviderName);
		var isPostgres = string.Equals(resolved.ProviderName, StorageProviderNames.Postgres, StringComparison.OrdinalIgnoreCase);
		var isolatedSchema = isPostgres ? $"bench_{Guid.NewGuid():N}" : resolved.OpenOptions.Schema;
		if (isPostgres && string.IsNullOrWhiteSpace(resolved.OpenOptions.ConnectionString))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"PostgreSQL storage requires a connection string.");
		}

		return new BenchmarkStorageScope(
			provider,
			resolved.ProviderName,
			resolved.OpenOptions,
			isolatedSchema);
	}

	public static Func<string, bool, IGraphStore> CreateBenchmarkStoreFactory(
		string workspaceRoot,
		CliStorageSelection? selection = null)
	{
		var resolved = ResolveStorage(workspaceRoot, selection, ftsEnabled: true, requireExisting: false);
		var provider = CreateStorageProviders().GetRequired(resolved.ProviderName);

		return (databasePath, ftsEnabled) =>
		{
			var options = new StorageOpenOptions
			{
				WorkspaceRoot = resolved.OpenOptions.WorkspaceRoot,
				DatabasePath = string.Equals(resolved.ProviderName, StorageProviderNames.Sqlite, StringComparison.OrdinalIgnoreCase)
					? databasePath
					: resolved.OpenOptions.DatabasePath,
				ConnectionString = resolved.OpenOptions.ConnectionString,
				Schema = resolved.OpenOptions.Schema,
				DisableNodeFts = !ftsEnabled,
				RequireExisting = false,
			};
			return new StoreBundleGraphStore(provider.Open(options));
		};
	}

	internal sealed class BenchmarkStorageScope : IAsyncDisposable
	{
		private readonly IWayfinderStorageProvider _provider;
		private readonly string _providerName;
		private readonly StorageOpenOptions _baseOptions;
		private readonly string? _isolatedSchema;
		private string _lastDatabasePath = string.Empty;

		internal BenchmarkStorageScope(
			IWayfinderStorageProvider provider,
			string providerName,
			StorageOpenOptions baseOptions,
			string? isolatedSchema)
		{
			_provider = provider;
			_providerName = providerName;
			_baseOptions = baseOptions;
			_isolatedSchema = isolatedSchema;
		}

		public Func<string, bool, IGraphStore> StoreFactory => (databasePath, ftsEnabled) =>
		{
			_lastDatabasePath = databasePath;
			var options = BuildOpenOptions(databasePath, ftsEnabled);
			return new StoreBundleGraphStore(_provider.Open(options));
		};

		public async ValueTask<long> MeasureStorageBytesAsync(CancellationToken cancellationToken)
		{
			if (string.Equals(_providerName, StorageProviderNames.Sqlite, StringComparison.OrdinalIgnoreCase))
			{
				return !string.IsNullOrEmpty(_lastDatabasePath) && File.Exists(_lastDatabasePath)
					? new FileInfo(_lastDatabasePath).Length
					: 0L;
			}

			await using var bundle = _provider.Open(BuildOpenOptions(_lastDatabasePath, ftsEnabled: true));
			return await bundle.GetStorageSizeBytesAsync(cancellationToken).ConfigureAwait(false);
		}

		public async ValueTask DisposeAsync()
		{
			if (string.Equals(_providerName, StorageProviderNames.Postgres, StringComparison.OrdinalIgnoreCase) &&
				!string.IsNullOrWhiteSpace(_baseOptions.ConnectionString) &&
				!string.IsNullOrWhiteSpace(_isolatedSchema))
			{
				await PostgresStorageProvider.DropSchemaIfExistsAsync(
					_baseOptions.ConnectionString,
					_isolatedSchema,
					CancellationToken.None).ConfigureAwait(false);
			}
		}

		private StorageOpenOptions BuildOpenOptions(string databasePath, bool ftsEnabled) =>
			new()
			{
				WorkspaceRoot = _baseOptions.WorkspaceRoot,
				DatabasePath = string.Equals(_providerName, StorageProviderNames.Sqlite, StringComparison.OrdinalIgnoreCase)
					? databasePath
					: _baseOptions.DatabasePath,
				ConnectionString = _baseOptions.ConnectionString,
				Schema = _isolatedSchema,
				DisableNodeFts = !ftsEnabled,
				RequireExisting = false,
			};
	}

	public static string ResolveDatabasePath(string workspaceRoot, string? explicitPath, bool ensureDirectory = true)
	{
		if (!string.IsNullOrWhiteSpace(explicitPath))
		{
			var fullExplicit = Path.GetFullPath(explicitPath);
			if (ensureDirectory)
			{
				var parent = Path.GetDirectoryName(fullExplicit);
				if (!string.IsNullOrEmpty(parent))
				{
					Directory.CreateDirectory(parent);
				}
			}
			return fullExplicit;
		}

		var fullWorkspace = Path.GetFullPath(workspaceRoot);
		if (ensureDirectory)
		{
			WayfinderPaths.EnsureDirectory(fullWorkspace);
		}
		return WayfinderPaths.DatabasePath(fullWorkspace);
	}

	public static bool DatabaseExists(string databasePath) =>
		string.Equals(databasePath, ":memory:", StringComparison.Ordinal) ||
		File.Exists(databasePath);

	public static IGraphStore OpenStore(string databasePath, bool ftsEnabled) =>
		OpenSqliteStore(databasePath, ftsEnabled);

	public static SqliteContributionSessionStore OpenSqliteStore(string databasePath, bool ftsEnabled = true) =>
		SqliteContributionSessionStore.Open(
			databasePath,
			new SqliteStoreOptions { DisableNodeFts = !ftsEnabled });

	public static SqliteContributionSessionStore OpenExistingSqliteStore(
		string databasePath,
		string workspace,
		bool ftsEnabled = true)
	{
		if (!DatabaseExists(databasePath))
		{
			throw new StorageException(
				StorageErrorCode.WorkspaceNotFound,
				$"open graph snapshot: workspace \"{workspace}\" not found");
		}
		return OpenSqliteStore(databasePath, ftsEnabled);
	}

	public static HttpEmbeddingProvider? TryCreateEmbeddingProvider(
		WayfinderConfig config,
		string? providerOverride = null,
		string? endpointOverride = null,
		string? modelOverride = null,
		HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentNullException.ThrowIfNull(config);

		var provider = !string.IsNullOrWhiteSpace(providerOverride)
			? providerOverride.Trim()
			: config.Catalog?.EmbeddingProvider?.Trim() ?? string.Empty;
		var endpoint = !string.IsNullOrWhiteSpace(endpointOverride)
			? endpointOverride.Trim()
			: config.Catalog?.Endpoint?.Trim() ?? string.Empty;
		var model = !string.IsNullOrWhiteSpace(modelOverride)
			? modelOverride.Trim()
			: config.Catalog?.EmbeddingModel?.Trim() ?? string.Empty;

		if (string.IsNullOrEmpty(provider) &&
			string.IsNullOrEmpty(endpoint) &&
			string.IsNullOrEmpty(model))
		{
			return null;
		}

		if (string.Equals(provider, "openai", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(provider, "openai-compatible", StringComparison.OrdinalIgnoreCase))
		{
			var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
			return HttpEmbeddingProvider.CreateOpenAiCompatible(
				model,
				endpoint,
				apiKey: apiKey,
				handler: httpMessageHandler);
		}

		if (!string.IsNullOrEmpty(provider) &&
			!string.Equals(provider, "ollama", StringComparison.OrdinalIgnoreCase))
		{
			throw new CliCommandException(
				CliErrorKind.InvalidArgument,
				$"unsupported embedding provider \"{provider}\"; expected ollama or openai");
		}

		return HttpEmbeddingProvider.CreateOllama(
			model: string.IsNullOrEmpty(model) ? null : model,
			endpoint: string.IsNullOrEmpty(endpoint) ? null : endpoint,
			handler: httpMessageHandler);
	}

	public static IPlannerProvider CreatePlannerProvider(
		WayfinderConfig config,
		ISpendStore spendStore,
		IPlannerMetricsStore metricsStore,
		string? providerOverride = null,
		string? modelOverride = null,
		string? endpointOverride = null,
		HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentNullException.ThrowIfNull(config);
		ArgumentNullException.ThrowIfNull(spendStore);
		ArgumentNullException.ThrowIfNull(metricsStore);

		if (string.Equals(providerOverride?.Trim(), DeterministicFallbackPlanner.ProviderName, StringComparison.OrdinalIgnoreCase))
		{
			return DeterministicFallbackPlanner.Instance;
		}

		var effectivePlanning = config.Planning ?? new PlanningConfig();
		if (!string.IsNullOrWhiteSpace(providerOverride) ||
			!string.IsNullOrWhiteSpace(modelOverride) ||
			!string.IsNullOrWhiteSpace(endpointOverride))
		{
			effectivePlanning = effectivePlanning with
			{
				Provider = !string.IsNullOrWhiteSpace(providerOverride) ? providerOverride.Trim() : effectivePlanning.Provider,
				Model = !string.IsNullOrWhiteSpace(modelOverride) ? modelOverride.Trim() : effectivePlanning.Model,
				Endpoint = !string.IsNullOrWhiteSpace(endpointOverride) ? endpointOverride.Trim() : effectivePlanning.Endpoint,
			};
		}

		var effectiveConfig = config with { Planning = effectivePlanning };
		var planningConfig = PlanningConfiguration.FromConfig(effectiveConfig);
		return planningConfig.CreateProvider(
			spendStore: spendStore,
			metricsStore: metricsStore,
			httpMessageHandler: httpMessageHandler,
			allowDeterministicFallback: true);
	}

	private sealed class StoreBundleGraphStore(IWayfinderStoreBundle bundle) : IGraphStore
	{
		public StoreMemoryLimits MemoryLimits => bundle.Graph.MemoryLimits;

		public bool NodeFtsEnabled => bundle.Graph.NodeFtsEnabled;

		public bool SupportsVectorSearch => bundle.Graph.SupportsVectorSearch;

		public ValueTask<IContributionSession> BeginContributionSessionAsync(
			string workspace,
			CancellationToken cancellationToken) =>
			bundle.Graph.BeginContributionSessionAsync(workspace, cancellationToken);

		public ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(
			Snapshot snapshot,
			CancellationToken cancellationToken) =>
			bundle.Graph.GetGraphQuerySchemaAsync(snapshot, cancellationToken);

		public ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(
			Snapshot snapshot,
			GraphQueryRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.ExecuteGraphQueryAsync(snapshot, request, cancellationToken);

		public ValueTask<Snapshot> OpenSnapshotAsync(
			OpenSnapshotRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.OpenSnapshotAsync(request, cancellationToken);

		public ValueTask<Snapshot> PublishAsync(
			PublishRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.PublishAsync(request, cancellationToken);

		public ValueTask<Snapshot> RollbackAsync(
			RollbackRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.RollbackAsync(request, cancellationToken);

		public ValueTask<PruneResult> PruneAsync(
			PruneRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.PruneAsync(request, cancellationToken);

		public ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(
			Snapshot snapshot,
			AffectedSourcesRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.FindAffectedSourcesAsync(snapshot, request, cancellationToken);

		public ValueTask<FactCounts> GetFactCountsAsync(
			Snapshot snapshot,
			CancellationToken cancellationToken) =>
			bundle.Graph.GetFactCountsAsync(snapshot, cancellationToken);

		public ValueTask<IReadOnlyList<NodeMatch>> LookupNodesAsync(
			Snapshot snapshot,
			NodeLookupRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.LookupNodesAsync(snapshot, request, cancellationToken);

		public ValueTask<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(
			Snapshot snapshot,
			string identifier,
			CancellationToken cancellationToken) =>
			bundle.Graph.LookupExactNodesAsync(snapshot, identifier, cancellationToken);

		public ValueTask<IReadOnlyList<LexicalMatch>> SearchNodesAsync(
			Snapshot snapshot,
			LexicalSearchRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.SearchNodesAsync(snapshot, request, cancellationToken);

		public ValueTask<TraversalResult> TraverseAsync(
			Snapshot snapshot,
			TraversalRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.TraverseAsync(snapshot, request, cancellationToken);

		public ValueTask<Explanation> ExplainAsync(
			Snapshot snapshot,
			ExplainRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.ExplainAsync(snapshot, request, cancellationToken);

		public ValueTask ExportAsync(
			Snapshot snapshot,
			ExportRequest request,
			IExportSink sink,
			CancellationToken cancellationToken) =>
			bundle.Graph.ExportAsync(snapshot, request, sink, cancellationToken);

		public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
			Snapshot snapshot,
			ResolverProjectionPageRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.GetResolverProjectionPageAsync(snapshot, request, cancellationToken);

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			Snapshot snapshot,
			ResolverTargetRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.TryGetResolverTargetAsync(snapshot, request, cancellationToken);

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			Snapshot snapshot,
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken) =>
			bundle.Graph.GetResolverPackagePageAsync(snapshot, request, cancellationToken);

		public void Dispose() => bundle.Dispose();
	}
}
