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
using AgentWayfinder.Core.Storage.Sqlite;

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
		SqlitePlannerStore plannerStore,
		string? providerOverride = null,
		string? modelOverride = null,
		string? endpointOverride = null,
		HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentNullException.ThrowIfNull(config);
		ArgumentNullException.ThrowIfNull(plannerStore);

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
			spendStore: plannerStore,
			metricsStore: plannerStore,
			httpMessageHandler: httpMessageHandler,
			allowDeterministicFallback: true);
	}
}
