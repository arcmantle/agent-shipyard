using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;
using AgentWayfinder.Core.Extraction.Go;
using AgentWayfinder.Core.Extraction.JavaScript;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Mcp;

public sealed class McpServer : IDisposable
{
	private const string JsonRpcVersion = "2.0";
	private const int MaxInspectCandidates = 5;
	private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

	private readonly TextReader _input;
	private readonly TextWriter _output;
	private readonly bool _ownsStreams;
	private readonly McpServerOptions _options;
	private readonly IExtractorRegistry _extractorRegistry;
	private readonly IWorkspaceDiscoverer _discoverer;
	private readonly IReadOnlyList<McpToolDefinition> _tools;
	private int _disposed;

	public McpServer(TextReader input, TextWriter output, McpServerOptions? options = null)
		: this(input, output, ownsStreams: false, options)
	{
	}

	public McpServer(Stream input, Stream output, McpServerOptions? options = null)
		: this(CreateReader(input), CreateWriter(output), ownsStreams: true, options)
	{
	}

	private McpServer(TextReader input, TextWriter output, bool ownsStreams, McpServerOptions? options)
	{
		ArgumentNullException.ThrowIfNull(input);
		ArgumentNullException.ThrowIfNull(output);

		_input = input;
		_output = output;
		_ownsStreams = ownsStreams;
		_options = options ?? new McpServerOptions();
		_extractorRegistry = _options.ExtractorRegistry ?? CreateDefaultExtractorRegistry();
		_discoverer = _options.Discoverer ?? new WorkspaceDiscoverer();
		_tools = McpToolSchemas.BuildToolDefinitions(!string.IsNullOrWhiteSpace(_options.DefaultWorkspace));
	}

	private static StreamReader CreateReader(Stream input)
	{
		ArgumentNullException.ThrowIfNull(input);
		return new StreamReader(input, Utf8NoBom, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
	}

	private static StreamWriter CreateWriter(Stream output)
	{
		ArgumentNullException.ThrowIfNull(output);
		return new StreamWriter(output, Utf8NoBom, leaveOpen: true);
	}

	public async Task RunAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

		while (!cancellationToken.IsCancellationRequested)
		{
			string? line;
			try
			{
				line = await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				break;
			}

			if (line is null)
			{
				break;
			}

			if (string.IsNullOrWhiteSpace(line))
			{
				continue;
			}

			var response = await ProcessLineAsync(line, cancellationToken).ConfigureAwait(false);
			if (response is not null)
			{
				await _output.WriteLineAsync(response.AsMemory(), cancellationToken).ConfigureAwait(false);
				await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
			}
		}
	}

	public async ValueTask<string?> ProcessLineAsync(string line, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
		ArgumentNullException.ThrowIfNull(line);

		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(line);
		}
		catch (JsonException ex)
		{
			return SerializeErrorResponse(null, McpErrorCodes.ParseError, $"Parse error: {ex.Message}");
		}

		using (document)
		{
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return SerializeErrorResponse(null, McpErrorCodes.InvalidRequest, "Invalid Request: expected JSON object.");
			}

			var hasId = root.TryGetProperty("id", out var idElement);
			if (hasId && idElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null))
			{
				return SerializeErrorResponse(null, McpErrorCodes.InvalidRequest, "Invalid Request: id must be a string, number, or null.");
			}

			JsonElement? responseId = hasId ? idElement.Clone() : null;

			if (!root.TryGetProperty("jsonrpc", out var versionElement) ||
				versionElement.ValueKind != JsonValueKind.String ||
				!string.Equals(versionElement.GetString(), JsonRpcVersion, StringComparison.Ordinal))
			{
				return SerializeErrorResponse(responseId, McpErrorCodes.InvalidRequest, "Invalid Request: jsonrpc must be \"2.0\".");
			}

			if (!root.TryGetProperty("method", out var methodElement) ||
				methodElement.ValueKind != JsonValueKind.String ||
				string.IsNullOrWhiteSpace(methodElement.GetString()))
			{
				return SerializeErrorResponse(responseId, McpErrorCodes.InvalidRequest, "Invalid Request: method must be a non-empty string.");
			}

			var method = methodElement.GetString()!;
			var hasParams = root.TryGetProperty("params", out var paramsElement);

			if (!hasId)
			{
				// JSON-RPC 2.0 notifications never receive a response.
				return null;
			}

			try
			{
				return method switch
				{
					"initialize" => HandleInitialize(responseId, hasParams ? paramsElement : null),
					"notifications/initialized" => SerializeResultResponse(responseId, new McpPingResult(), McpJsonContext.Default.McpPingResult),
					"ping" => SerializeResultResponse(responseId, new McpPingResult(), McpJsonContext.Default.McpPingResult),
					"tools/list" => SerializeResultResponse(responseId, new McpListToolsResult(_tools), McpJsonContext.Default.McpListToolsResult),
					"tools/call" => await HandleToolsCallAsync(responseId, hasParams ? paramsElement : null, cancellationToken).ConfigureAwait(false),
					_ => SerializeErrorResponse(responseId, McpErrorCodes.MethodNotFound, $"Method not found: {method}"),
				};
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				return SerializeErrorResponse(responseId, McpErrorCodes.InternalError, "Request was cancelled.");
			}
			catch (Exception ex)
			{
				return SerializeErrorResponse(responseId, McpErrorCodes.InternalError, $"Internal error: {ex.Message}");
			}
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0 && _ownsStreams)
		{
			_input.Dispose();
			_output.Dispose();
		}
	}

	private string HandleInitialize(JsonElement? responseId, JsonElement? paramsElement)
	{
		var protocolVersion = _options.ProtocolVersion;
		if (paramsElement is { ValueKind: JsonValueKind.Object } obj &&
			obj.TryGetProperty("protocolVersion", out var requestedVersion) &&
			requestedVersion.ValueKind == JsonValueKind.String)
		{
			var text = requestedVersion.GetString();
			if (!string.IsNullOrWhiteSpace(text))
			{
				protocolVersion = text;
			}
		}

		var result = new McpInitializeResult(
			protocolVersion,
			new McpServerCapabilities(new McpToolsCapability()),
			new McpImplementationInfo(_options.ServerName, _options.ServerVersion));

		return SerializeResultResponse(responseId, result, McpJsonContext.Default.McpInitializeResult);
	}

	private async ValueTask<string> HandleToolsCallAsync(
		JsonElement? responseId,
		JsonElement? paramsElement,
		CancellationToken cancellationToken)
	{
		if (paramsElement is not { ValueKind: JsonValueKind.Object } callParams)
		{
			return SerializeErrorResponse(responseId, McpErrorCodes.InvalidParams, "Invalid params: expected object.");
		}

		if (!callParams.TryGetProperty("name", out var nameElement) ||
			nameElement.ValueKind != JsonValueKind.String ||
			string.IsNullOrWhiteSpace(nameElement.GetString()))
		{
			return SerializeErrorResponse(responseId, McpErrorCodes.InvalidParams, "Invalid params: tool name is required.");
		}

		var toolName = nameElement.GetString()!;
		JsonElement arguments = default;
		var hasArguments = false;
		if (callParams.TryGetProperty("arguments", out var argsElement) &&
			argsElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
		{
			if (argsElement.ValueKind != JsonValueKind.Object)
			{
				return SerializeErrorResponse(responseId, McpErrorCodes.InvalidParams, "Invalid params: arguments must be an object.");
			}
			arguments = argsElement;
			hasArguments = true;
		}

		if (!IsKnownTool(toolName))
		{
			return SerializeErrorResponse(responseId, McpErrorCodes.InvalidParams, $"Unknown tool: {toolName}");
		}

		McpCallToolResult callResult;
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			callResult = toolName switch
			{
				McpToolSchemas.QueryTool => await ExecuteQueryToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				McpToolSchemas.AskTool => await ExecuteAskToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				McpToolSchemas.PathTool => await ExecutePathToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				McpToolSchemas.InspectTool or McpToolSchemas.ExplainToolAlias => await ExecuteInspectToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				McpToolSchemas.IndexTool => await ExecuteIndexToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				McpToolSchemas.ExportTool => await ExecuteExportToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				McpToolSchemas.CatalogStatusTool or McpToolSchemas.CatalogStatusAlias => await ExecuteCatalogStatusToolAsync(arguments, hasArguments, cancellationToken).ConfigureAwait(false),
				_ => CreateToolError(McpErrorCodes.InvalidArgument, $"Unknown tool: {toolName}"),
			};
		}
		catch (McpToolException ex)
		{
			callResult = CreateToolError(ex.Code, ex.Message);
		}
		catch (FormatException ex)
		{
			callResult = CreateToolError(McpErrorCodes.InvalidArgument, ex.Message);
		}
		catch (ArgumentException ex)
		{
			callResult = CreateToolError(McpErrorCodes.InvalidArgument, ex.Message);
		}
		catch (StorageException ex)
		{
			callResult = CreateToolError(MapStorageErrorCode(ex.ErrorCode), ex.Message);
		}
		catch (PlannerException ex)
		{
			callResult = CreateToolError(McpErrorCodes.ToolInternalError, ex.Message);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			callResult = CreateToolError(McpErrorCodes.ToolInternalError, "Tool call was cancelled.");
		}
		catch (Exception ex)
		{
			callResult = CreateToolError(McpErrorCodes.ToolInternalError, ex.Message);
		}

		return SerializeResultResponse(responseId, callResult, McpJsonContext.Default.McpCallToolResult);
	}

	private async ValueTask<McpCallToolResult> ExecuteQueryToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var querySource = RequireString(arguments, hasArguments, "query");
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: true);
		var diagnostics = GetOptionalBool(arguments, hasArguments, "diagnostics", defaultValue: false);
		var maxDepth = GetOptionalInt(arguments, hasArguments, "maxDepth", defaultValue: 2, minValue: 0);
		var maxNodes = GetOptionalInt(arguments, hasArguments, "maxNodes", defaultValue: 100, minValue: 1);

		var parsed = GraphQueryParser.Parse(querySource);

		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: false, requireExisting: true);
		await using var bundle = OpenStoreBundle(resolved, workspace);
		var snapshot = await OpenSnapshotOrThrowAsync(bundle.Graph, workspace, cancellationToken).ConfigureAwait(false);

		var embeddingProvider = ResolveEmbeddingProvider(workspace, out var ownsEmbeddingProvider);
		try
		{
			var executor = new SemanticGraphQueryExecutor(bundle.Graph, bundle.Catalog);
			var limits = new GraphQueryLimits(maxDepth, maxNodes);
			var result = await executor.ExecuteAsync(
				snapshot,
				parsed,
				limits,
				new SemanticGraphQueryOptions
				{
					EmbeddingProvider = embeddingProvider,
					Diagnostics = diagnostics,
				},
				cancellationToken).ConfigureAwait(false);

			var evidence = CollectEvidence(result.Facts);
			var publishedAt = FormatTimestamp(snapshot.PublishedAt);
			var output = new McpQueryToolOutput(
				snapshot.Version,
				publishedAt,
				new McpQueryResultData(
					new McpSnapshotInfo(snapshot.Workspace, snapshot.Version, publishedAt),
					new McpLimitsInfo(maxDepth, maxNodes),
					result.Rows,
					result.Facts,
					evidence,
					[],
					result.Truncated,
					result.Diagnostics));

			return CreateToolSuccess(output, McpJsonContext.Default.McpQueryToolOutput);
		}
		finally
		{
			if (ownsEmbeddingProvider && embeddingProvider is IDisposable disposable)
			{
				disposable.Dispose();
			}
		}
	}

	private async ValueTask<McpCallToolResult> ExecuteAskToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var question = RequireString(arguments, hasArguments, "question");
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: true);
		var diagnostics = GetOptionalBool(arguments, hasArguments, "diagnostics", defaultValue: false);
		var maxDepth = GetOptionalInt(arguments, hasArguments, "maxDepth", defaultValue: 2, minValue: 0);
		var maxNodes = GetOptionalInt(arguments, hasArguments, "maxNodes", defaultValue: 100, minValue: 1);

		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: false, requireExisting: true);
		await using var bundle = OpenStoreBundle(resolved, workspace);
		var snapshot = await OpenSnapshotOrThrowAsync(bundle.Graph, workspace, cancellationToken).ConfigureAwait(false);

		var planner = ResolvePlannerProvider(workspace, bundle.Graph, bundle.Spend, bundle.PlannerMetrics, out var ownsPlanner);
		var embeddingProvider = ResolveEmbeddingProvider(workspace, out var ownsEmbeddingProvider);
		try
		{
			var engine = new AskEngine(bundle.Graph, bundle.Catalog, embeddingProvider, planner);
			var result = await engine.AskAsync(
				snapshot,
				new AskRequest
				{
					Question = question,
					MaxDepth = maxDepth,
					MaxNodes = maxNodes,
					IncludeDiagnostics = diagnostics,
				},
				cancellationToken).ConfigureAwait(false);

			var publishedAt = FormatTimestamp(snapshot.PublishedAt);
			var output = new McpAskToolOutput(
				snapshot.Version,
				publishedAt,
				new McpAskResultData(
					result.Question,
					new McpSnapshotInfo(snapshot.Workspace, snapshot.Version, publishedAt),
					new McpLimitsInfo(maxDepth, maxNodes),
					result.Plan.SelectedSource,
					result.Plan.Confidence,
					result.Plan.ConfidenceBasis,
					result.Plan.Provider,
					result.Plan.Model,
					result.Plan.UsedFallback,
					result.Plan.Rationale,
					result.RankedNodes,
					result.Rows,
					result.Facts,
					result.Evidence,
					result.ExecutedQueries,
					result.Warnings,
					result.Truncated,
					result.Diagnostics));

			return CreateToolSuccess(output, McpJsonContext.Default.McpAskToolOutput);
		}
		finally
		{
			if (ownsPlanner && planner is IDisposable disposablePlanner)
			{
				disposablePlanner.Dispose();
			}
			if (ownsEmbeddingProvider && embeddingProvider is IDisposable disposableEmbedding)
			{
				disposableEmbedding.Dispose();
			}
		}
	}

	private async ValueTask<McpCallToolResult> ExecutePathToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: false);
		var source = RequireString(arguments, hasArguments, "source");
		var target = RequireString(arguments, hasArguments, "target");
		var undirected = GetOptionalBool(arguments, hasArguments, "undirected", defaultValue: false);
		var maxDepth = GetOptionalInt(arguments, hasArguments, "maxDepth", defaultValue: 8, minValue: 0);
		var maxNodes = GetOptionalInt(arguments, hasArguments, "maxNodes", defaultValue: 100, minValue: 1);
		var projects = GetOptionalStringList(arguments, hasArguments, "projects");
		var relations = GetOptionalStringList(arguments, hasArguments, "relations");

		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: false, requireExisting: true);
		await using var bundle = OpenStoreBundle(resolved, workspace);
		var snapshot = await OpenSnapshotOrThrowAsync(bundle.Graph, workspace, cancellationToken).ConfigureAwait(false);

		var pathResult = await GraphPathFinder.FindPathAsync(
			bundle.Graph,
			snapshot,
			new PathRequest
			{
				Source = source,
				Target = target,
				AllowUndirectedFallback = undirected,
				ProjectIds = projects,
				Relations = relations,
				MaxDepth = maxDepth,
				MaxNodes = maxNodes,
			},
			cancellationToken).ConfigureAwait(false);

		var publishedAt = FormatTimestamp(snapshot.PublishedAt);
		var output = new McpPathToolOutput(
			snapshot.Version,
			publishedAt,
			new McpPathResultData(
				pathResult.SourceCandidates,
				pathResult.SourceRemainderCount,
				pathResult.TargetCandidates,
				pathResult.TargetRemainderCount,
				pathResult.Nodes,
				pathResult.Edges,
				pathResult.ScopeBoundary,
				pathResult.UsedUndirectedFallback,
				pathResult.UndirectedFallbackAttempted,
				maxDepth,
				maxNodes));

		return CreateToolSuccess(output, McpJsonContext.Default.McpPathToolOutput);
	}

	private async ValueTask<McpCallToolResult> ExecuteInspectToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: false);
		var nodeQuery = RequireString(arguments, hasArguments, "node");

		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: false, requireExisting: true);
		await using var bundle = OpenStoreBundle(resolved, workspace);
		var snapshot = await OpenSnapshotOrThrowAsync(bundle.Graph, workspace, cancellationToken).ConfigureAwait(false);

		var exact = await bundle.Graph.LookupExactNodesAsync(snapshot, nodeQuery, cancellationToken).ConfigureAwait(false);
		var matches = exact.Count > 0
			? exact
			: await bundle.Graph.LookupNodesAsync(
				snapshot,
				new NodeLookupRequest { Text = nodeQuery, Limit = MaxInspectCandidates + 1 },
				cancellationToken).ConfigureAwait(false);

		if (matches.Count == 0)
		{
			throw new McpToolException(McpErrorCodes.NodeNotFound, $"No node matches \"{nodeQuery}\".");
		}

		var publishedAt = FormatTimestamp(snapshot.PublishedAt);
		if (matches.Count > 1)
		{
			var count = Math.Min(matches.Count, MaxInspectCandidates);
			var candidates = new Node[count];
			for (var i = 0; i < count; i++)
			{
				candidates[i] = matches[i].Node;
			}

			var ambiguousOutput = new McpInspectToolOutput(
				snapshot.Version,
				publishedAt,
				new McpInspectResultData(
					candidates,
					Math.Max(0, matches.Count - MaxInspectCandidates),
					Explanation: null,
					CatalogEvidence: []));

			return CreateToolSuccess(ambiguousOutput, McpJsonContext.Default.McpInspectToolOutput);
		}

		var explanation = await bundle.Graph.ExplainAsync(snapshot, new ExplainRequest(matches[0].Node.Id), cancellationToken).ConfigureAwait(false);
		var catalogEntries = await bundle.Catalog.ReadCatalogEntriesAsync(
			snapshot,
			new CatalogEntryReadRequest([explanation.Node.Id]),
			cancellationToken).ConfigureAwait(false);

		var output = new McpInspectToolOutput(
			snapshot.Version,
			publishedAt,
			new McpInspectResultData(
				Candidates: [],
				RemainderCount: 0,
				Explanation: explanation,
				CatalogEvidence: BuildCatalogEvidence(catalogEntries)));

		return CreateToolSuccess(output, McpJsonContext.Default.McpInspectToolOutput);
	}

	private async ValueTask<McpCallToolResult> ExecuteIndexToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: true);
		if (!Directory.Exists(workspace))
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, $"Workspace directory does not exist: \"{workspace}\".");
		}

		var ftsEnabled = GetOptionalBool(arguments, hasArguments, "fts", defaultValue: true);
		var retainCatalogUnits = GetOptionalBool(arguments, hasArguments, "retainCatalogUnits", defaultValue: false);

		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: !ftsEnabled, requireExisting: false);
		var indexer = new WorkspaceIndexer(_extractorRegistry, _discoverer);
		await using var bundle = OpenStoreBundle(resolved, workspace);

		var result = await indexer.IndexAsync(
			bundle.Graph,
			new IndexRequest
			{
				Root = workspace,
				RetainCatalogUnits = retainCatalogUnits,
			},
			cancellationToken).ConfigureAwait(false);

		var counts = await bundle.Graph.GetFactCountsAsync(result.Snapshot, cancellationToken).ConfigureAwait(false);
		var publishedAt = FormatTimestamp(result.Snapshot.PublishedAt);
		var output = new McpIndexToolOutput(
			result.Snapshot.Version,
			publishedAt,
			new McpIndexResultData(
				workspace,
				bundle.Location,
				result.Snapshot.Version,
				publishedAt,
				counts.Nodes,
				counts.Edges,
				result.Diagnostics.Count));

		return CreateToolSuccess(output, McpJsonContext.Default.McpIndexToolOutput);
	}

	private async ValueTask<McpCallToolResult> ExecuteExportToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: false);
		var nodeKinds = GetOptionalStringList(arguments, hasArguments, "nodeKinds");
		var relations = GetOptionalStringList(arguments, hasArguments, "relations");

		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: false, requireExisting: true);
		await using var bundle = OpenStoreBundle(resolved, workspace);
		var snapshot = await OpenSnapshotOrThrowAsync(bundle.Graph, workspace, cancellationToken).ConfigureAwait(false);

		var collector = new ListExportSink();
		await bundle.Graph.ExportAsync(
			snapshot,
			new ExportRequest
			{
				NodeKinds = nodeKinds,
				Relations = relations,
			},
			collector,
			cancellationToken).ConfigureAwait(false);

		var publishedAt = FormatTimestamp(snapshot.PublishedAt);
		var output = new McpExportToolOutput(
			snapshot.Version,
			publishedAt,
			new McpExportResultData(collector.Nodes, collector.Edges));

		return CreateToolSuccess(output, McpJsonContext.Default.McpExportToolOutput);
	}

	private async ValueTask<McpCallToolResult> ExecuteCatalogStatusToolAsync(
		JsonElement arguments,
		bool hasArguments,
		CancellationToken cancellationToken)
	{
		var workspace = ResolveWorkspace(arguments, hasArguments, allowCurrentDirectoryFallback: true);
		var resolved = ResolveStorage(workspace, arguments, hasArguments, disableNodeFts: false, requireExisting: true);

		if (!StorageExists(resolved))
		{
			var notStarted = new McpCatalogStatusToolOutput(new McpCatalogStatusResultData(workspace, "not_started"));
			return CreateToolSuccess(notStarted, McpJsonContext.Default.McpCatalogStatusToolOutput);
		}

		await using var bundle = OpenStoreBundle(resolved, workspace);
		var (task, found) = await bundle.Catalog.ReadCatalogTaskAsync(workspace, cancellationToken).ConfigureAwait(false);

		if (!found || task is null)
		{
			var notStarted = new McpCatalogStatusToolOutput(new McpCatalogStatusResultData(workspace, "not_started"));
			return CreateToolSuccess(notStarted, McpJsonContext.Default.McpCatalogStatusToolOutput);
		}

		var endedAt = task.FinishedAt ?? DateTimeOffset.UtcNow;
		var elapsedMs = Math.Max(0, (endedAt - task.StartedAt).TotalMilliseconds);
		var data = new McpCatalogStatusResultData(
			task.Workspace,
			task.State,
			task.GraphVersion,
			task.ProcessId,
			FormatTimestamp(task.StartedAt),
			task.FinishedAt is { } finished ? FormatTimestamp(finished) : null,
			elapsedMs,
			task.CompletedUnits,
			task.TotalUnits,
			string.IsNullOrEmpty(task.Stage) ? null : task.Stage,
			task.ChangedPaths.Count > 0 ? task.ChangedPaths : null,
			string.IsNullOrEmpty(task.Failure) ? null : task.Failure);

		return CreateToolSuccess(new McpCatalogStatusToolOutput(data), McpJsonContext.Default.McpCatalogStatusToolOutput);
	}

	private string ResolveWorkspace(JsonElement arguments, bool hasArguments, bool allowCurrentDirectoryFallback)
	{
		var explicitWorkspace = GetOptionalString(arguments, hasArguments, "workspace");
		if (!string.IsNullOrWhiteSpace(explicitWorkspace))
		{
			return Path.GetFullPath(explicitWorkspace);
		}
		if (!string.IsNullOrWhiteSpace(_options.DefaultWorkspace))
		{
			return Path.GetFullPath(_options.DefaultWorkspace);
		}
		if (allowCurrentDirectoryFallback)
		{
			return Path.GetFullPath(Directory.GetCurrentDirectory());
		}

		throw new McpToolException(McpErrorCodes.InvalidArgument, "Missing required argument \"workspace\".");
	}

	private StorageProviderRegistry RequireStorageProviders() =>
		_options.StorageProviders ?? throw new McpToolException(
			McpErrorCodes.ToolInternalError,
			"No storage providers are configured for the MCP server.");

	private ResolvedStorageOptions ResolveStorage(
		string workspace,
		JsonElement arguments,
		bool hasArguments,
		bool disableNodeFts,
		bool requireExisting)
	{
		var providerOverride = FirstNonEmpty(
			GetOptionalString(arguments, hasArguments, "storage"),
			_options.DefaultStorageProvider);
		var databasePathOverride = FirstNonEmpty(
			GetOptionalDatabase(arguments, hasArguments),
			_options.DefaultDatabasePath);
		var connectionStringOverride = FirstNonEmpty(
			GetOptionalString(arguments, hasArguments, "connectionString"),
			_options.DefaultConnectionString);
		var schemaOverride = FirstNonEmpty(
			GetOptionalString(arguments, hasArguments, "schema"),
			_options.DefaultSchema);

		var config = WayfinderConfig.Load(workspace);
		var resolved = StorageConfiguration.Resolve(
			config,
			workspace,
			providerOverride: providerOverride,
			databasePathOverride: databasePathOverride,
			connectionStringOverride: connectionStringOverride,
			schemaOverride: schemaOverride,
			disableNodeFts: disableNodeFts,
			requireExisting: requireExisting);

		if (databasePathOverride is null &&
			_options.DatabasePathResolver is not null &&
			string.Equals(resolved.ProviderName, StorageProviderNames.Sqlite, StringComparison.OrdinalIgnoreCase))
		{
			var resolvedDatabasePath = _options.DatabasePathResolver(workspace);
			if (!string.IsNullOrWhiteSpace(resolvedDatabasePath))
			{
				resolved = resolved with
				{
					OpenOptions = new StorageOpenOptions
					{
						WorkspaceRoot = resolved.OpenOptions.WorkspaceRoot,
						DatabasePath = resolvedDatabasePath,
						ConnectionString = resolved.OpenOptions.ConnectionString,
						Schema = resolved.OpenOptions.Schema,
						DisableNodeFts = resolved.OpenOptions.DisableNodeFts,
						RequireExisting = resolved.OpenOptions.RequireExisting,
						Now = resolved.OpenOptions.Now,
						MemoryLimits = resolved.OpenOptions.MemoryLimits,
						MaxResolverProjectionCacheBytes = resolved.OpenOptions.MaxResolverProjectionCacheBytes,
					},
				};
			}
		}

		return resolved;
	}

	private IWayfinderStoreBundle OpenStoreBundle(ResolvedStorageOptions resolved, string workspace)
	{
		var providers = RequireStorageProviders();
		try
		{
			return providers.Open(resolved.ProviderName, resolved.OpenOptions);
		}
		catch (StorageException ex) when (ex.ErrorCode is StorageErrorCode.WorkspaceNotFound or StorageErrorCode.GraphVersionNotFound or StorageErrorCode.GraphVersionPruned)
		{
			throw new McpToolException(
				McpErrorCodes.IndexUnavailable,
				$"No published graph is available for workspace \"{workspace}\".",
				ex);
		}
		catch (StorageException ex) when (ex.ErrorCode == StorageErrorCode.InvalidRequest)
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, ex.Message, ex);
		}
	}

	private bool StorageExists(ResolvedStorageOptions resolved)
	{
		var providers = RequireStorageProviders();
		try
		{
			return providers.Exists(resolved.ProviderName, resolved.OpenOptions);
		}
		catch (StorageException ex) when (ex.ErrorCode == StorageErrorCode.InvalidRequest)
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, ex.Message, ex);
		}
	}

	private static async ValueTask<Snapshot> OpenSnapshotOrThrowAsync(
		IGraphStore store,
		string workspace,
		CancellationToken cancellationToken)
	{
		try
		{
			return await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);
		}
		catch (StorageException ex) when (ex.ErrorCode is StorageErrorCode.WorkspaceNotFound or StorageErrorCode.GraphVersionNotFound or StorageErrorCode.GraphVersionPruned)
		{
			throw new McpToolException(
				McpErrorCodes.IndexUnavailable,
				$"No published graph is available for workspace \"{workspace}\".",
				ex);
		}
	}

	private IPlannerProvider? ResolvePlannerProvider(
		string workspace,
		IGraphStore graphStore,
		ISpendStore? spendStore,
		IPlannerMetricsStore? plannerMetricsStore,
		out bool ownsProvider)
	{
		if (_options.PlannerProviderFactory is not null)
		{
			ownsProvider = false;
			return _options.PlannerProviderFactory(workspace, graphStore, spendStore, plannerMetricsStore);
		}

		var planningConfig = PlanningConfiguration.Load(workspace);
		if (string.IsNullOrEmpty(planningConfig.Provider))
		{
			ownsProvider = false;
			return null;
		}

		ownsProvider = true;
		return planningConfig.CreateProvider(spendStore, plannerMetricsStore);
	}

	private IEmbeddingProvider? ResolveEmbeddingProvider(string workspace, out bool ownsProvider)
	{
		if (_options.EmbeddingProviderFactory is not null)
		{
			ownsProvider = false;
			return _options.EmbeddingProviderFactory(workspace);
		}

		var config = WayfinderConfig.Load(workspace);
		var catalog = config.Catalog;
		if (catalog is null || string.IsNullOrWhiteSpace(catalog.EmbeddingProvider))
		{
			ownsProvider = false;
			return null;
		}

		var providerName = catalog.EmbeddingProvider.Trim();
		if (string.Equals(providerName, "ollama", StringComparison.OrdinalIgnoreCase))
		{
			ownsProvider = true;
			return HttpEmbeddingProvider.CreateOllama(
				model: string.IsNullOrWhiteSpace(catalog.EmbeddingModel) ? null : catalog.EmbeddingModel,
				endpoint: string.IsNullOrWhiteSpace(catalog.Endpoint) ? null : catalog.Endpoint);
		}

		if (string.Equals(providerName, "openai", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(providerName, "openai-compatible", StringComparison.OrdinalIgnoreCase))
		{
			if (string.IsNullOrWhiteSpace(catalog.EmbeddingModel) || string.IsNullOrWhiteSpace(catalog.Endpoint))
			{
				ownsProvider = false;
				return null;
			}
			ownsProvider = true;
			return HttpEmbeddingProvider.CreateOpenAiCompatible(
				model: catalog.EmbeddingModel,
				endpoint: catalog.Endpoint,
				apiKey: Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
		}

		ownsProvider = false;
		return null;
	}

	private static ExtractorRegistry CreateDefaultExtractorRegistry() =>
		ExtractorRegistry.Create(
			new GoExtractor(),
			new JavaScriptExtractor(),
			new TypeScriptExtractor(),
			new CSharpExtractor());

	private static bool IsKnownTool(string toolName) =>
		toolName is
			McpToolSchemas.AskTool or
			McpToolSchemas.QueryTool or
			McpToolSchemas.PathTool or
			McpToolSchemas.InspectTool or
			McpToolSchemas.ExplainToolAlias or
			McpToolSchemas.IndexTool or
			McpToolSchemas.ExportTool or
			McpToolSchemas.CatalogStatusTool or
			McpToolSchemas.CatalogStatusAlias;

	private static string? FirstNonEmpty(string? primary, string? fallback)
	{
		if (!string.IsNullOrWhiteSpace(primary))
		{
			return primary.Trim();
		}
		if (!string.IsNullOrWhiteSpace(fallback))
		{
			return fallback.Trim();
		}
		return null;
	}

	private static string MapStorageErrorCode(StorageErrorCode errorCode) =>
		errorCode switch
		{
			StorageErrorCode.WorkspaceNotFound or StorageErrorCode.GraphVersionNotFound or StorageErrorCode.GraphVersionPruned => McpErrorCodes.IndexUnavailable,
			StorageErrorCode.InvalidRequest => McpErrorCodes.InvalidArgument,
			_ => McpErrorCodes.ToolInternalError,
		};

	private static string RequireString(JsonElement arguments, bool hasArguments, string propertyName)
	{
		var value = GetOptionalString(arguments, hasArguments, propertyName);
		if (string.IsNullOrWhiteSpace(value))
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, $"Missing required argument \"{propertyName}\".");
		}
		return value;
	}

	private static string? GetOptionalDatabase(JsonElement arguments, bool hasArguments)
	{
		var database = GetOptionalString(arguments, hasArguments, "database");
		if (!string.IsNullOrWhiteSpace(database))
		{
			return database;
		}
		return GetOptionalString(arguments, hasArguments, "db");
	}

	private static string? GetOptionalString(JsonElement arguments, bool hasArguments, string propertyName)
	{
		if (!hasArguments || !arguments.TryGetProperty(propertyName, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
		{
			return null;
		}
		if (element.ValueKind != JsonValueKind.String)
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, $"Argument \"{propertyName}\" must be a string.");
		}
		var value = element.GetString();
		if (string.IsNullOrWhiteSpace(value))
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, $"Argument \"{propertyName}\" must not be empty.");
		}
		return value;
	}

	private static bool GetOptionalBool(JsonElement arguments, bool hasArguments, string propertyName, bool defaultValue)
	{
		if (!hasArguments || !arguments.TryGetProperty(propertyName, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
		{
			return defaultValue;
		}
		return element.ValueKind switch
		{
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			_ => throw new McpToolException(McpErrorCodes.InvalidArgument, $"Argument \"{propertyName}\" must be a boolean."),
		};
	}

	private static int GetOptionalInt(JsonElement arguments, bool hasArguments, string propertyName, int defaultValue, int minValue)
	{
		if (!hasArguments || !arguments.TryGetProperty(propertyName, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
		{
			return defaultValue;
		}
		if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, $"Argument \"{propertyName}\" must be an integer.");
		}
		if (value < minValue)
		{
			throw new McpToolException(
				McpErrorCodes.InvalidArgument,
				string.Create(CultureInfo.InvariantCulture, $"Argument \"{propertyName}\" must be at least {minValue}."));
		}
		return value;
	}

	private static List<string> GetOptionalStringList(JsonElement arguments, bool hasArguments, string propertyName)
	{
		if (!hasArguments || !arguments.TryGetProperty(propertyName, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
		{
			return [];
		}
		if (element.ValueKind != JsonValueKind.Array)
		{
			throw new McpToolException(McpErrorCodes.InvalidArgument, $"Argument \"{propertyName}\" must be an array of strings.");
		}

		var values = new List<string>(element.GetArrayLength());
		foreach (var item in element.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
			{
				throw new McpToolException(McpErrorCodes.InvalidArgument, $"Argument \"{propertyName}\" must contain only non-empty strings.");
			}
			values.Add(item.GetString()!);
		}
		return values;
	}

	private static List<FactEvidence> CollectEvidence(Facts facts)
	{
		var evidence = new List<FactEvidence>(facts.Nodes.Count + facts.Edges.Count);
		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			evidence.Add(facts.Nodes[i].Evidence);
		}
		for (var i = 0; i < facts.Edges.Count; i++)
		{
			evidence.Add(facts.Edges[i].Evidence);
		}
		return evidence;
	}

	private static List<McpCatalogSynopsisEvidence> BuildCatalogEvidence(IReadOnlyList<CatalogEntry> entries)
	{
		var evidence = new List<McpCatalogSynopsisEvidence>(entries.Count * 2);
		for (var i = 0; i < entries.Count; i++)
		{
			var entry = entries[i];
			if (!string.IsNullOrEmpty(entry.DeterministicSynopsis))
			{
				evidence.Add(new McpCatalogSynopsisEvidence(CatalogEmbeddingSource.Deterministic, entry.DeterministicSynopsis));
			}
			if (!string.IsNullOrEmpty(entry.CopilotSynopsis))
			{
				evidence.Add(new McpCatalogSynopsisEvidence(CatalogEmbeddingSource.Copilot, entry.CopilotSynopsis));
			}
			if (!string.IsNullOrEmpty(entry.OllamaSynopsis))
			{
				evidence.Add(new McpCatalogSynopsisEvidence(CatalogEmbeddingSource.Ollama, entry.OllamaSynopsis));
			}
			if (!string.IsNullOrEmpty(entry.ClaudeSynopsis))
			{
				evidence.Add(new McpCatalogSynopsisEvidence(CatalogEmbeddingSource.Claude, entry.ClaudeSynopsis));
			}
		}
		return evidence;
	}

	private static string FormatTimestamp(DateTimeOffset timestamp) =>
		timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

	private static McpCallToolResult CreateToolSuccess<T>(T payload, JsonTypeInfo<T> typeInfo)
	{
		var json = JsonSerializer.Serialize(payload, typeInfo);
		var structured = JsonSerializer.SerializeToElement(payload, typeInfo);
		return new McpCallToolResult(
			[new McpToolContent("text", json)],
			structured,
			IsError: false);
	}

	private static McpCallToolResult CreateToolError(string code, string message)
	{
		var payload = new McpToolErrorPayload(code, message);
		var json = JsonSerializer.Serialize(payload, McpJsonContext.Default.McpToolErrorPayload);
		var structured = JsonSerializer.SerializeToElement(payload, McpJsonContext.Default.McpToolErrorPayload);
		return new McpCallToolResult(
			[new McpToolContent("text", json)],
			structured,
			IsError: true);
	}

	private static string SerializeResultResponse<T>(JsonElement? id, T result, JsonTypeInfo<T> typeInfo)
	{
		var resultElement = JsonSerializer.SerializeToElement(result, typeInfo);
		var response = new JsonRpcResponse(JsonRpcVersion, id, Result: resultElement);
		return JsonSerializer.Serialize(response, McpJsonContext.Default.JsonRpcResponse);
	}

	private static string SerializeErrorResponse(JsonElement? id, int code, string message)
	{
		var response = new JsonRpcResponse(JsonRpcVersion, id, Error: new JsonRpcError(code, message));
		return JsonSerializer.Serialize(response, McpJsonContext.Default.JsonRpcResponse);
	}

	private sealed class ListExportSink : IExportSink
	{
		public List<Node> Nodes { get; } = [];

		public List<Edge> Edges { get; } = [];

		public void WriteNode(Node node) => Nodes.Add(node);

		public void WriteEdge(Edge edge) => Edges.Add(edge);
	}
}
