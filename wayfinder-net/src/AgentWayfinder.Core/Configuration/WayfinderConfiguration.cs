using System.Text.Json;

namespace AgentWayfinder.Core.Configuration;

public static class WayfinderPaths
{
	public const string ShipyardDirectory = ".agent-shipyard";
	public const string ToolDirectory = "wayfinder";
	public const string ConfigFileName = "config.json";
	public const string GitIgnoreFileName = ".gitignore";
	public const string GitIgnoreContent = "*\n!config.json\n";
	public const string DefaultDatabaseFileName = "wayfinder.db";
	public const string LockFileName = "indexer.lock";
	public const string EndpointFileName = "indexer.sock";

	public static string Directory(string root)
	{
		ArgumentException.ThrowIfNullOrEmpty(root);
		return Path.Combine(root, ShipyardDirectory, ToolDirectory);
	}

	public static string ConfigPath(string root) =>
		Path.Combine(Directory(root), ConfigFileName);

	public static string DatabasePath(string root) =>
		Path.Combine(Directory(root), DefaultDatabaseFileName);

	public static IReadOnlyList<string> ConfigPaths(string workspaceRoot)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		var paths = new List<string>(2);
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (!string.IsNullOrEmpty(home))
		{
			paths.Add(ConfigPath(home));
		}
		paths.Add(ConfigPath(workspaceRoot));
		return paths;
	}

	public static string EnsureDirectory(string root)
	{
		var directory = Directory(root);
		System.IO.Directory.CreateDirectory(directory);
		EnsureGitIgnore(directory);
		return directory;
	}

	public static void EnsureGitIgnore(string directory)
	{
		ArgumentException.ThrowIfNullOrEmpty(directory);
		var ignorePath = Path.Combine(directory, GitIgnoreFileName);
		try
		{
			using var stream = new FileStream(ignorePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			using var writer = new StreamWriter(stream);
			writer.Write(GitIgnoreContent);
		}
		catch (IOException) when (File.Exists(ignorePath))
		{
			// Existing .gitignore is preserved.
		}
	}
}

public sealed record SourcesConfig
{
	public IReadOnlyList<string>? Include { get; init; }

	public IReadOnlyList<string>? Exclude { get; init; }
}

public sealed record PlanningConfig
{
	public string Provider { get; init; } = string.Empty;

	public string Model { get; init; } = string.Empty;

	public string FallbackModel { get; init; } = string.Empty;

	public string Effort { get; init; } = string.Empty;

	public string Endpoint { get; init; } = string.Empty;

	public int MaxAiCredits { get; init; }

	public double MaxBudgetUsd { get; init; }

	public int TimeoutSeconds { get; init; }
}

public sealed record CatalogConfig
{
	public string Provider { get; init; } = string.Empty;

	public string EmbeddingProvider { get; init; } = string.Empty;

	public string EmbeddingModel { get; init; } = string.Empty;

	public string Endpoint { get; init; } = string.Empty;

	public int Concurrency { get; init; }
}

public sealed record CopilotSpendingConfig
{
	public double? DailyAiCredits { get; init; }

	public double? WeeklyAiCredits { get; init; }

	public double? MonthlyAiCredits { get; init; }
}

public sealed record ClaudeSpendingConfig
{
	public double? DailyUsd { get; init; }

	public double? WeeklyUsd { get; init; }

	public double? MonthlyUsd { get; init; }
}

public sealed record SpendingConfig
{
	public CopilotSpendingConfig? Copilot { get; init; }

	public ClaudeSpendingConfig? Claude { get; init; }
}

public sealed record StorageConfig
{
	public string Provider { get; init; } = string.Empty;

	public string DatabasePath { get; init; } = string.Empty;

	public string ConnectionString { get; init; } = string.Empty;

	public string Schema { get; init; } = string.Empty;
}

public sealed record WayfinderConfig
{
	public SourcesConfig? Sources { get; init; }

	public PlanningConfig? Planning { get; init; }

	public CatalogConfig? Catalog { get; init; }

	public SpendingConfig? Spending { get; init; }

	public StorageConfig? Storage { get; init; }

	public static WayfinderConfig Load(string workspaceRoot)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		SourcesConfig? sources = null;
		PlanningConfig? planning = null;
		CatalogConfig? catalog = null;
		SpendingConfig? spending = null;
		StorageConfig? storage = null;

		foreach (var path in WayfinderPaths.ConfigPaths(workspaceRoot))
		{
			if (!File.Exists(path))
			{
				continue;
			}

			var bytes = File.ReadAllBytes(path);
			if (bytes.Length == 0)
			{
				continue;
			}

			var parsed = JsonSerializer.Deserialize(bytes, Infrastructure.WayfinderJsonContext.Default.WayfinderConfig);
			if (parsed is null)
			{
				continue;
			}

			if (parsed.Sources is not null)
			{
				sources = new SourcesConfig
				{
					Include = parsed.Sources.Include ?? sources?.Include,
					Exclude = parsed.Sources.Exclude ?? sources?.Exclude,
				};
			}
			if (parsed.Planning is not null)
			{
				planning = new PlanningConfig
				{
					Provider = !string.IsNullOrEmpty(parsed.Planning.Provider) ? parsed.Planning.Provider : planning?.Provider ?? string.Empty,
					Model = !string.IsNullOrEmpty(parsed.Planning.Model) ? parsed.Planning.Model : planning?.Model ?? string.Empty,
					FallbackModel = !string.IsNullOrEmpty(parsed.Planning.FallbackModel) ? parsed.Planning.FallbackModel : planning?.FallbackModel ?? string.Empty,
					Effort = !string.IsNullOrEmpty(parsed.Planning.Effort) ? parsed.Planning.Effort : planning?.Effort ?? string.Empty,
					Endpoint = !string.IsNullOrEmpty(parsed.Planning.Endpoint) ? parsed.Planning.Endpoint : planning?.Endpoint ?? string.Empty,
					MaxAiCredits = parsed.Planning.MaxAiCredits > 0 ? parsed.Planning.MaxAiCredits : planning?.MaxAiCredits ?? 0,
					MaxBudgetUsd = parsed.Planning.MaxBudgetUsd > 0 ? parsed.Planning.MaxBudgetUsd : planning?.MaxBudgetUsd ?? 0,
					TimeoutSeconds = parsed.Planning.TimeoutSeconds > 0 ? parsed.Planning.TimeoutSeconds : planning?.TimeoutSeconds ?? 0,
				};
			}
			if (parsed.Catalog is not null)
			{
				catalog = new CatalogConfig
				{
					Provider = !string.IsNullOrEmpty(parsed.Catalog.Provider) ? parsed.Catalog.Provider : catalog?.Provider ?? string.Empty,
					EmbeddingProvider = !string.IsNullOrEmpty(parsed.Catalog.EmbeddingProvider) ? parsed.Catalog.EmbeddingProvider : catalog?.EmbeddingProvider ?? string.Empty,
					EmbeddingModel = !string.IsNullOrEmpty(parsed.Catalog.EmbeddingModel) ? parsed.Catalog.EmbeddingModel : catalog?.EmbeddingModel ?? string.Empty,
					Endpoint = !string.IsNullOrEmpty(parsed.Catalog.Endpoint) ? parsed.Catalog.Endpoint : catalog?.Endpoint ?? string.Empty,
					Concurrency = parsed.Catalog.Concurrency > 0 ? parsed.Catalog.Concurrency : catalog?.Concurrency ?? 0,
				};
			}
			if (parsed.Spending is not null)
			{
				spending = new SpendingConfig
				{
					Copilot = parsed.Spending.Copilot is not null
						? new CopilotSpendingConfig
						{
							DailyAiCredits = parsed.Spending.Copilot.DailyAiCredits ?? spending?.Copilot?.DailyAiCredits,
							WeeklyAiCredits = parsed.Spending.Copilot.WeeklyAiCredits ?? spending?.Copilot?.WeeklyAiCredits,
							MonthlyAiCredits = parsed.Spending.Copilot.MonthlyAiCredits ?? spending?.Copilot?.MonthlyAiCredits,
						}
						: spending?.Copilot,
					Claude = parsed.Spending.Claude is not null
						? new ClaudeSpendingConfig
						{
							DailyUsd = parsed.Spending.Claude.DailyUsd ?? spending?.Claude?.DailyUsd,
							WeeklyUsd = parsed.Spending.Claude.WeeklyUsd ?? spending?.Claude?.WeeklyUsd,
							MonthlyUsd = parsed.Spending.Claude.MonthlyUsd ?? spending?.Claude?.MonthlyUsd,
						}
						: spending?.Claude,
				};
			}
			if (parsed.Storage is not null)
			{
				storage = new StorageConfig
				{
					Provider = !string.IsNullOrWhiteSpace(parsed.Storage.Provider) ? parsed.Storage.Provider.Trim() : storage?.Provider ?? string.Empty,
					DatabasePath = !string.IsNullOrWhiteSpace(parsed.Storage.DatabasePath) ? parsed.Storage.DatabasePath.Trim() : storage?.DatabasePath ?? string.Empty,
					ConnectionString = !string.IsNullOrWhiteSpace(parsed.Storage.ConnectionString) ? parsed.Storage.ConnectionString.Trim() : storage?.ConnectionString ?? string.Empty,
					Schema = !string.IsNullOrWhiteSpace(parsed.Storage.Schema) ? parsed.Storage.Schema.Trim() : storage?.Schema ?? string.Empty,
				};
			}
		}

		return new WayfinderConfig
		{
			Sources = sources,
			Planning = planning,
			Catalog = catalog,
			Spending = spending,
			Storage = storage,
		};
	}
}
