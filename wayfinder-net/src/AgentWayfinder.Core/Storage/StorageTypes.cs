using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Storage;

public enum StorageErrorCode
{
	Unknown,
	WorkspaceNotFound,
	GraphVersionNotFound,
	GraphVersionPruned,
	InvalidRequest,
	DatabaseLimitExceeded,
	SpendLimitExceeded,
}

public sealed class StorageException : Exception
{
	public StorageException()
	{
		ErrorCode = StorageErrorCode.Unknown;
	}

	public StorageException(string message)
		: base(message)
	{
		ErrorCode = StorageErrorCode.Unknown;
	}

	public StorageException(string message, Exception innerException)
		: base(message, innerException)
	{
		ErrorCode = StorageErrorCode.Unknown;
	}

	public StorageException(StorageErrorCode errorCode, string message)
		: base(message)
	{
		ErrorCode = errorCode;
	}

	public StorageException(StorageErrorCode errorCode, string message, Exception innerException)
		: base(message, innerException)
	{
		ErrorCode = errorCode;
	}

	public StorageErrorCode ErrorCode { get; }
}

public readonly record struct Snapshot(
	string Workspace,
	ulong Version,
	DateTimeOffset PublishedAt);

public readonly record struct OpenSnapshotRequest(
	string Workspace,
	ulong? Version = null);

public readonly record struct RollbackRequest(
	string Workspace,
	ulong Version);

public readonly record struct PruneRequest(
	string Workspace,
	ulong BeforeVersion);

public readonly record struct PruneResult(
	int PrunedVersions);

public readonly record struct PublishMeasurement(
	string Name,
	TimeSpan Duration,
	bool NotApplicable = false);

public static class PublishMeasurementNames
{
	public const string PublicationPreparation = "publication_preparation";
	public const string StorageWrite = "storage_write";
	public const string Commit = "commit";
	public const string StagedTransaction = "staged_transaction";
}

public sealed class PublishRequest
{
	public required string Workspace { get; init; }

	public required GraphUpdate Update { get; init; }

	public Facts WorkspaceFacts { get; init; } = Facts.Empty;

	public IReadOnlyList<string> ReplacedWorkspaceFactOwners { get; init; } = [];

	public Action<PublishMeasurement>? Measurement { get; init; }

	public Action<PublishMeasurement>? StorageWriteMeasurement { get; init; }
}

public sealed class CommitRequest
{
	public Action<PublishMeasurement>? Measurement { get; init; }

	public Action<PublishMeasurement>? StorageWriteMeasurement { get; init; }
}

public readonly record struct FactCounts(int Nodes, int Edges);

public sealed record AffectedSourcesRequest(GraphUpdate Update);

public readonly record struct ResolverProjectionPageRequest(
	string ProjectId,
	string Language,
	string AfterSourcePath,
	int Limit);

public sealed class NodeLookupRequest
{
	public string Text { get; init; } = string.Empty;

	public IReadOnlyList<string> Kinds { get; init; } = [];

	public IReadOnlyList<string> ProjectIds { get; init; } = [];

	public int Limit { get; init; } = 100;
}

public readonly record struct NodeMatch(Node Node, double Score);

public sealed class LexicalSearchRequest
{
	public string Text { get; init; } = string.Empty;

	public IReadOnlyList<string> Phrases { get; init; } = [];

	public IReadOnlyList<IReadOnlyList<string>> TokenGroups { get; init; } = [];

	public IReadOnlyList<string> Kinds { get; init; } = [];

	public IReadOnlyList<string> ProjectIds { get; init; } = [];

	public string SourcePath { get; init; } = string.Empty;

	public int Limit { get; init; } = 100;
}

public sealed record LexicalMatch(
	Node Node,
	double Score,
	IReadOnlyList<string> MatchedFields);

public enum TraversalDirection
{
	Incoming,
	Outgoing,
	Both,
}

public sealed class TraversalRequest
{
	public required IReadOnlyList<string> StartNodeIds { get; init; }

	public IReadOnlyList<string> ProjectIds { get; init; } = [];

	public TraversalDirection Direction { get; init; } = TraversalDirection.Outgoing;

	public IReadOnlyList<string> Relations { get; init; } = [];

	public int MaxDepth { get; init; } = 1;

	public int MaxNodes { get; init; } = 100;
}

public static class TruncationReason
{
	public const string DepthLimit = "depth_limit";
	public const string NodeLimit = "node_limit";
}

public sealed record TraversalResult(
	Facts Facts,
	IReadOnlyList<string> TruncationReasons,
	Node? ScopeBoundary = null)
{
	public bool Truncated => TruncationReasons.Count > 0;
}

public readonly record struct ExplainRequest(string NodeId);

public sealed record Explanation(Node Node, Facts SupportingFacts);

public sealed class ExportRequest
{
	public IReadOnlyList<string> NodeKinds { get; init; } = [];

	public IReadOnlyList<string> Relations { get; init; } = [];

	public bool IsUnfiltered => NodeKinds.Count == 0 && Relations.Count == 0;
}

public interface IExportSink
{
	void WriteNode(Node node);

	void WriteEdge(Edge edge);
}

public readonly record struct StoreMemoryLimits(
	int ContributionBatchRows,
	int ContributionBatchBytes,
	int ContributionBatchSources,
	int WorkspaceFactBatchRows,
	int WorkspaceFactBatchBytes,
	int LexicalBatchRows,
	int LexicalBatchBytes)
{
	public const long DefaultMaxResolverProjectionCacheBytes = 64L << 20;
	public const int DefaultContributionBatchRows = 5_000;
	public const int DefaultContributionBatchBytes = 4 << 20;
	public const int DefaultContributionBatchSources = 64;
	public const int DefaultWorkspaceFactBatchRows = 500;
	public const int DefaultWorkspaceFactBatchBytes = 4 << 20;
	public const int DefaultLexicalBatchRows = 500;
	public const int DefaultLexicalBatchBytes = 4 << 20;

	public static StoreMemoryLimits Default { get; } = new(
		DefaultContributionBatchRows,
		DefaultContributionBatchBytes,
		DefaultContributionBatchSources,
		DefaultWorkspaceFactBatchRows,
		DefaultWorkspaceFactBatchBytes,
		DefaultLexicalBatchRows,
		DefaultLexicalBatchBytes);
}
