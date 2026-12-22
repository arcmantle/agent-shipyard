using System.Text.Json.Serialization;
using AgentWayfinder.Core.Benchmarking;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Daemon;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Infrastructure;

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	WriteIndented = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Span))]
[JsonSerializable(typeof(FactEvidence))]
[JsonSerializable(typeof(Node))]
[JsonSerializable(typeof(Edge))]
[JsonSerializable(typeof(Facts))]
[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(FactCounts))]
[JsonSerializable(typeof(PruneResult))]
[JsonSerializable(typeof(GraphQueryResult))]
[JsonSerializable(typeof(PathResult))]
[JsonSerializable(typeof(BenchmarkMeasurement))]
[JsonSerializable(typeof(BenchmarkRun))]
[JsonSerializable(typeof(ScaleShape))]
[JsonSerializable(typeof(RssCalibration))]
[JsonSerializable(typeof(WayfinderConfig))]
[JsonSerializable(typeof(SourcesConfig))]
[JsonSerializable(typeof(PlanningConfig))]
[JsonSerializable(typeof(CatalogConfig))]
[JsonSerializable(typeof(SpendingConfig))]
[JsonSerializable(typeof(CopilotSpendingConfig))]
[JsonSerializable(typeof(ClaudeSpendingConfig))]
[JsonSerializable(typeof(StorageConfig))]
[JsonSerializable(typeof(CatalogEntry))]
[JsonSerializable(typeof(CatalogTask))]
[JsonSerializable(typeof(CatalogEmbedding))]
[JsonSerializable(typeof(CatalogMatch))]
[JsonSerializable(typeof(IReadOnlyList<CatalogEntry>))]
[JsonSerializable(typeof(IReadOnlyList<CatalogMatch>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(PlanRequest))]
[JsonSerializable(typeof(PlanResult))]
[JsonSerializable(typeof(PlannerMetric))]
[JsonSerializable(typeof(CopilotPlannerMetric))]
[JsonSerializable(typeof(CopilotPlannerDailyMetrics))]
[JsonSerializable(typeof(IReadOnlyList<CopilotPlannerDailyMetrics>))]
[JsonSerializable(typeof(ClaudePlannerMetric))]
[JsonSerializable(typeof(ClaudePlannerDailyMetrics))]
[JsonSerializable(typeof(IReadOnlyList<ClaudePlannerDailyMetrics>))]
[JsonSerializable(typeof(SpendLimits))]
[JsonSerializable(typeof(SpendReservation))]
[JsonSerializable(typeof(IndexerStatus))]
public sealed partial class WayfinderJsonContext : JsonSerializerContext;
