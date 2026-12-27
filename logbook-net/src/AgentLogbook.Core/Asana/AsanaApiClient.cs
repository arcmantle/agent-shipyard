using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Asana;

/// <summary>Verified metadata for an Asana task fetched via the Asana REST API.</summary>
public sealed record AsanaTaskInfo(
	string Gid,
	string Name,
	bool Completed,
	string? PermalinkUrl);

/// <summary>Metadata for an Asana workspace accessible to the configured token.</summary>
public sealed record AsanaWorkspaceInfo(
	string Gid,
	string Name);

/// <summary>Metadata for an Asana project (board) fetched via the Asana REST API.</summary>
public sealed record AsanaBoardInfo(
	string Gid,
	string Name,
	string? WorkspaceGid,
	string? WorkspaceName,
	string? PermalinkUrl,
	bool Archived = false);

/// <summary>Metadata for an Asana board section (column) fetched via the Asana REST API.</summary>
public sealed record AsanaSectionInfo(
	string Gid,
	string Name);

/// <summary>Payload for creating a parent Asana task in a target board and optional section.</summary>
public sealed record AsanaParentTaskCreateRequest(
	string Name,
	string BoardGid,
	string? SectionGid = null);

/// <summary>Payload for creating a Managed tracker subtask under a parent Asana task.</summary>
public sealed record AsanaSubtaskCreateRequest(
	string Name,
	string HtmlNotes,
	bool Completed);

/// <summary>Payload for updating a Managed tracker subtask's full <c>html_notes</c> and completion status.</summary>
public sealed record AsanaTaskUpdateRequest(
	string HtmlNotes,
	bool Completed,
	string? Name = null);

/// <summary>Raised when an Asana REST API request fails or credentials are missing.</summary>
public sealed class AsanaApiException(string message, HttpStatusCode? statusCode = null, Exception? inner = null)
	: RpcDomainException(message)
{
	public HttpStatusCode? StatusCode { get; } = statusCode;

	public Exception? Inner => inner;
}

/// <summary>Direct client for Asana REST API operations used by Logbook.</summary>
public interface IAsanaApiClient
{
	/// <summary>Verifies that an Asana task exists and is readable without modifying it.</summary>
	Task<AsanaTaskInfo> GetTaskAsync(string taskGid, CancellationToken cancellationToken = default);

	/// <summary>Fetches a single Asana board (project) by URL or GID without modifying it.</summary>
	Task<AsanaBoardInfo> GetBoardAsync(string boardUrlOrGid, CancellationToken cancellationToken = default);

	/// <summary>Lists Asana workspaces accessible to the configured token.</summary>
	Task<IReadOnlyList<AsanaWorkspaceInfo>> ListWorkspacesAsync(CancellationToken cancellationToken = default);

	/// <summary>Lists non-archived Asana boards (projects) accessible to the configured token, optionally filtered to one workspace GID.</summary>
	Task<IReadOnlyList<AsanaBoardInfo>> ListBoardsAsync(string? workspaceGid = null, CancellationToken cancellationToken = default);

	/// <summary>Lists live sections (columns) for an Asana board given its URL or GID.</summary>
	Task<IReadOnlyList<AsanaSectionInfo>> ListSectionsAsync(string boardUrlOrGid, CancellationToken cancellationToken = default);

	/// <summary>Creates a parent Asana task with an empty description in the target board and optional section.</summary>
	Task<AsanaTaskInfo> CreateParentTaskAsync(
		AsanaParentTaskCreateRequest request,
		CancellationToken cancellationToken = default);

	/// <summary>Creates a Managed tracker subtask under the linked parent Asana task.</summary>
	Task<AsanaTaskInfo> CreateSubtaskAsync(
		string parentTaskGid,
		AsanaSubtaskCreateRequest request,
		CancellationToken cancellationToken = default);

	/// <summary>Updates an existing Managed tracker subtask with full <c>html_notes</c> replacement and completion state.</summary>
	Task<AsanaTaskInfo> UpdateTaskAsync(
		string taskGid,
		AsanaTaskUpdateRequest request,
		CancellationToken cancellationToken = default);
}

/// <summary>
/// Calls the Asana REST API directly using <see cref="IAsanaCredentialProvider"/> for Bearer authentication.
/// </summary>
public sealed partial class AsanaApiClient : IAsanaApiClient, IDisposable
{
	public static readonly Uri DefaultBaseUri = new("https://app.asana.com/api/1.0/");

	private readonly IAsanaCredentialProvider _credentialProvider;
	private readonly HttpClient _httpClient;
	private readonly bool _ownsHttpClient;
	private readonly Uri _baseUri;

	public AsanaApiClient(
		IAsanaCredentialProvider credentialProvider,
		HttpClient? httpClient = null,
		Uri? baseUri = null)
	{
		ArgumentNullException.ThrowIfNull(credentialProvider);
		_credentialProvider = credentialProvider;
		// One client serves every user of a hosted API, so it keeps no cookie of one user for the next.
		_httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler { UseCookies = false });
		_ownsHttpClient = httpClient is null;
		_baseUri = EnsureTrailingSlash(baseUri ?? DefaultBaseUri);
	}

	public async Task<AsanaTaskInfo> GetTaskAsync(string taskGid, CancellationToken cancellationToken = default)
	{
		var canonicalGid = AsanaTaskIdentifier.ParseTaskGid(taskGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var (statusCode, body) = await SendRequestAsync(
			HttpMethod.Get,
			$"tasks/{canonicalGid}?opt_fields=gid,name,completed,permalink_url",
			token,
			$"verifying task {canonicalGid}",
			$"task {canonicalGid}",
			jsonBody: null,
			cancellationToken);

		return ParseTaskInfo(canonicalGid, "verifying task", statusCode, body);
	}

	public async Task<AsanaBoardInfo> GetBoardAsync(string boardUrlOrGid, CancellationToken cancellationToken = default)
	{
		var canonicalBoardGid = AsanaBoardIdentifier.ParseBoardGid(boardUrlOrGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var (statusCode, body) = await SendRequestAsync(
			HttpMethod.Get,
			$"projects/{canonicalBoardGid}?opt_fields=gid,name,archived,permalink_url,workspace.gid,workspace.name",
			token,
			$"fetching board {canonicalBoardGid}",
			$"board {canonicalBoardGid}",
			jsonBody: null,
			cancellationToken);

		AsanaBoardEnvelope? envelope;
		try
		{
			envelope = JsonSerializer.Deserialize(body, AsanaApiJsonContext.Default.AsanaBoardEnvelope);
		}
		catch (JsonException exception)
		{
			throw new AsanaApiException($"Asana returned an unexpected response while fetching board {canonicalBoardGid}.", statusCode, exception);
		}

		if (envelope?.Data is null || string.IsNullOrWhiteSpace(envelope.Data.Gid))
		{
			throw new AsanaApiException($"Asana returned an empty board payload while fetching board {canonicalBoardGid}.", statusCode);
		}

		return ToBoardInfo(envelope.Data, fallbackWorkspace: null);
	}

	public async Task<IReadOnlyList<AsanaWorkspaceInfo>> ListWorkspacesAsync(CancellationToken cancellationToken = default)
	{
		var token = await GetAccessTokenAsync(cancellationToken);
		return await ListWorkspacesWithTokenAsync(token, cancellationToken);
	}

	public async Task<IReadOnlyList<AsanaBoardInfo>> ListBoardsAsync(string? workspaceGid = null, CancellationToken cancellationToken = default)
	{
		string? canonicalWorkspaceGid = null;
		if (!string.IsNullOrWhiteSpace(workspaceGid))
		{
			canonicalWorkspaceGid = AsanaBoardIdentifier.ParseNumericGid(workspaceGid, "workspace");
		}

		var token = await GetAccessTokenAsync(cancellationToken);

		IReadOnlyList<AsanaWorkspaceInfo> workspaces = canonicalWorkspaceGid is not null
			? [new AsanaWorkspaceInfo(canonicalWorkspaceGid, string.Empty)]
			: await ListWorkspacesWithTokenAsync(token, cancellationToken);

		var boards = new List<AsanaBoardInfo>();
		foreach (var workspace in workspaces)
		{
			var pageItems = await FetchPaginatedAsync(
				offset => BuildPagedUri(
					$"projects?workspace={workspace.Gid}&archived=false&opt_fields=gid,name,archived,permalink_url,workspace.gid,workspace.name&limit=100",
					offset),
				token,
				$"listing boards in workspace {workspace.Gid}",
				$"boards in workspace {workspace.Gid}",
				AsanaApiJsonContext.Default.AsanaBoardListEnvelope,
				cancellationToken);

			foreach (var item in pageItems)
			{
				if (string.IsNullOrWhiteSpace(item.Gid))
				{
					continue;
				}

				boards.Add(ToBoardInfo(item, workspace));
			}
		}

		return boards;
	}

	public async Task<IReadOnlyList<AsanaSectionInfo>> ListSectionsAsync(string boardUrlOrGid, CancellationToken cancellationToken = default)
	{
		var canonicalBoardGid = AsanaBoardIdentifier.ParseBoardGid(boardUrlOrGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var items = await FetchPaginatedAsync(
			offset => BuildPagedUri($"projects/{canonicalBoardGid}/sections?opt_fields=gid,name&limit=100", offset),
			token,
			$"listing sections for board {canonicalBoardGid}",
			$"sections for board {canonicalBoardGid}",
			AsanaApiJsonContext.Default.AsanaNamedGidListEnvelope,
			cancellationToken);

		var sections = new List<AsanaSectionInfo>(items.Count);
		foreach (var item in items)
		{
			if (string.IsNullOrWhiteSpace(item.Gid))
			{
				continue;
			}

			sections.Add(new AsanaSectionInfo(item.Gid.Trim(), item.Name?.Trim() ?? string.Empty));
		}

		return sections;
	}

	public async Task<AsanaTaskInfo> CreateParentTaskAsync(
		AsanaParentTaskCreateRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.Name))
		{
			throw new AsanaApiException("Asana parent task name is required.");
		}

		var canonicalBoardGid = AsanaBoardIdentifier.ParseBoardGid(request.BoardGid);
		string? canonicalSectionGid = null;
		if (!string.IsNullOrWhiteSpace(request.SectionGid))
		{
			canonicalSectionGid = AsanaBoardIdentifier.ParseNumericGid(request.SectionGid, "section");
		}

		var token = await GetAccessTokenAsync(cancellationToken);

		IReadOnlyList<AsanaTaskMembershipPayload>? memberships = canonicalSectionGid is not null
			? [new AsanaTaskMembershipPayload(canonicalBoardGid, canonicalSectionGid)]
			: null;

		var payload = new AsanaParentTaskCreateEnvelope(
			new AsanaParentTaskCreatePayload(
				request.Name.Trim(),
				string.Empty,
				[canonicalBoardGid],
				memberships));
		var json = JsonSerializer.Serialize(payload, AsanaApiJsonContext.Default.AsanaParentTaskCreateEnvelope);

		var (statusCode, body) = await SendRequestAsync(
			HttpMethod.Post,
			"tasks?opt_fields=gid,name,completed,permalink_url",
			token,
			$"creating parent task in board {canonicalBoardGid}",
			$"parent task in board {canonicalBoardGid}",
			json,
			cancellationToken);

		return ParseTaskInfo(canonicalBoardGid, "creating parent task in board", statusCode, body);
	}

	private async Task<IReadOnlyList<AsanaWorkspaceInfo>> ListWorkspacesWithTokenAsync(string token, CancellationToken cancellationToken)
	{
		var items = await FetchPaginatedAsync(
			offset => BuildPagedUri("workspaces?opt_fields=gid,name&limit=100", offset),
			token,
			"listing workspaces",
			"workspaces",
			AsanaApiJsonContext.Default.AsanaNamedGidListEnvelope,
			cancellationToken);

		var workspaces = new List<AsanaWorkspaceInfo>(items.Count);
		foreach (var item in items)
		{
			if (string.IsNullOrWhiteSpace(item.Gid))
			{
				continue;
			}

			workspaces.Add(new AsanaWorkspaceInfo(item.Gid.Trim(), item.Name?.Trim() ?? string.Empty));
		}

		return workspaces;
	}

	public async Task<AsanaTaskInfo> CreateSubtaskAsync(
		string parentTaskGid,
		AsanaSubtaskCreateRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var canonicalParentGid = AsanaTaskIdentifier.ParseTaskGid(parentTaskGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var payload = new AsanaTaskWriteEnvelope(new AsanaTaskWritePayload(request.Name, request.HtmlNotes, request.Completed));
		var json = JsonSerializer.Serialize(payload, AsanaApiJsonContext.Default.AsanaTaskWriteEnvelope);

		var (statusCode, body) = await SendRequestAsync(
			HttpMethod.Post,
			$"tasks/{canonicalParentGid}/subtasks?opt_fields=gid,name,completed,permalink_url",
			token,
			$"creating subtask under task {canonicalParentGid}",
			$"task {canonicalParentGid}",
			json,
			cancellationToken);

		return ParseTaskInfo(canonicalParentGid, "creating subtask under task", statusCode, body);
	}

	public async Task<AsanaTaskInfo> UpdateTaskAsync(
		string taskGid,
		AsanaTaskUpdateRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var canonicalGid = AsanaTaskIdentifier.ParseTaskGid(taskGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var payload = new AsanaTaskWriteEnvelope(new AsanaTaskWritePayload(request.Name, request.HtmlNotes, request.Completed));
		var json = JsonSerializer.Serialize(payload, AsanaApiJsonContext.Default.AsanaTaskWriteEnvelope);

		var (statusCode, body) = await SendRequestAsync(
			HttpMethod.Put,
			$"tasks/{canonicalGid}?opt_fields=gid,name,completed,permalink_url",
			token,
			$"updating task {canonicalGid}",
			$"task {canonicalGid}",
			json,
			cancellationToken);

		return ParseTaskInfo(canonicalGid, "updating task", statusCode, body);
	}

	public void Dispose()
	{
		if (_ownsHttpClient)
		{
			_httpClient.Dispose();
		}
	}

	private static AsanaTaskInfo ParseTaskInfo(string taskGid, string action, HttpStatusCode statusCode, string body)
	{
		AsanaTaskEnvelope? envelope;
		try
		{
			envelope = JsonSerializer.Deserialize(body, AsanaApiJsonContext.Default.AsanaTaskEnvelope);
		}
		catch (JsonException exception)
		{
			throw new AsanaApiException($"Asana returned an unexpected response while {action} {taskGid}.", statusCode, exception);
		}

		if (envelope?.Data is null || string.IsNullOrWhiteSpace(envelope.Data.Gid))
		{
			throw new AsanaApiException($"Asana returned an empty task payload while {action} {taskGid}.", statusCode);
		}

		return new AsanaTaskInfo(
			envelope.Data.Gid.Trim(),
			envelope.Data.Name ?? string.Empty,
			envelope.Data.Completed,
			string.IsNullOrWhiteSpace(envelope.Data.PermalinkUrl) ? null : envelope.Data.PermalinkUrl.Trim());
	}

	private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
	{
		try
		{
			return await _credentialProvider.GetAccessTokenAsync(cancellationToken);
		}
		catch (AsanaCredentialException exception)
		{
			throw new AsanaApiException(exception.Message, inner: exception);
		}
	}

	private async Task<(HttpStatusCode StatusCode, string Body)> SendRequestAsync(
		HttpMethod method,
		string relativeUri,
		string token,
		string actionDescription,
		string resourceDescription,
		string? jsonBody,
		CancellationToken cancellationToken)
	{
		var requestUri = new Uri(_baseUri, relativeUri);
		using var httpRequest = new HttpRequestMessage(method, requestUri);
		if (jsonBody is not null)
		{
			httpRequest.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
		}

		httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

		HttpResponseMessage response;
		try
		{
			response = await _httpClient.SendAsync(httpRequest, cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new AsanaApiException($"Could not reach the Asana API while {actionDescription}: {exception.Message}", inner: exception);
		}
		catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
		{
			throw new AsanaApiException($"Timed out contacting the Asana API while {actionDescription}.", inner: exception);
		}

		using (response)
		{
			var body = await response.Content.ReadAsStringAsync(cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				throw BuildHttpError(resourceDescription, response.StatusCode, body);
			}

			return (response.StatusCode, body);
		}
	}

	private async Task<List<TItem>> FetchPaginatedAsync<TItem>(
		Func<string?, string> buildRelativeUri,
		string token,
		string actionDescription,
		string resourceDescription,
		System.Text.Json.Serialization.Metadata.JsonTypeInfo<AsanaListEnvelope<TItem>> typeInfo,
		CancellationToken cancellationToken)
	{
		var results = new List<TItem>();
		string? offset = null;
		var seenOffsets = new HashSet<string>(StringComparer.Ordinal);

		while (true)
		{
			var (statusCode, body) = await SendRequestAsync(
				HttpMethod.Get,
				buildRelativeUri(offset),
				token,
				actionDescription,
				resourceDescription,
				jsonBody: null,
				cancellationToken);

			AsanaListEnvelope<TItem>? envelope;
			try
			{
				envelope = JsonSerializer.Deserialize(body, typeInfo);
			}
			catch (JsonException exception)
			{
				throw new AsanaApiException($"Asana returned an unexpected response while {actionDescription}.", statusCode, exception);
			}

			if (envelope?.Data is null)
			{
				throw new AsanaApiException($"Asana returned an empty payload while {actionDescription}.", statusCode);
			}

			results.AddRange(envelope.Data);

			var nextOffset = envelope.NextPage?.Offset;
			if (string.IsNullOrWhiteSpace(nextOffset) || !seenOffsets.Add(nextOffset))
			{
				break;
			}

			offset = nextOffset;
		}

		return results;
	}

	private static string BuildPagedUri(string baseRelativeUri, string? offset) =>
		string.IsNullOrWhiteSpace(offset)
			? baseRelativeUri
			: $"{baseRelativeUri}&offset={Uri.EscapeDataString(offset)}";

	private static AsanaBoardInfo ToBoardInfo(AsanaBoardPayload payload, AsanaWorkspaceInfo? fallbackWorkspace) =>
		new(
			payload.Gid!.Trim(),
			payload.Name ?? string.Empty,
			FirstNonEmpty(payload.Workspace?.Gid, fallbackWorkspace?.Gid),
			FirstNonEmpty(payload.Workspace?.Name, fallbackWorkspace?.Name),
			string.IsNullOrWhiteSpace(payload.PermalinkUrl) ? null : payload.PermalinkUrl.Trim(),
			payload.Archived);

	private static string? FirstNonEmpty(string? primary, string? fallback)
	{
		if (!string.IsNullOrWhiteSpace(primary))
		{
			return primary.Trim();
		}

		return string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
	}

	private static AsanaApiException BuildHttpError(string resourceDescription, HttpStatusCode statusCode, string body)
	{
		var apiMessage = TryExtractErrorMessage(body);
		var detail = string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $" ({apiMessage})";
		var message = statusCode switch
		{
			HttpStatusCode.Unauthorized => $"Asana authentication failed (HTTP 401). Check your Asana Personal Access Token.{detail}",
			HttpStatusCode.Forbidden => $"Asana {resourceDescription} is not accessible with the configured token (HTTP 403).{detail}",
			HttpStatusCode.NotFound => $"Asana {resourceDescription} was not found or is not accessible (HTTP 404).{detail}",
			_ => $"Asana API request for {resourceDescription} failed with HTTP {(int)statusCode}.{detail}",
		};
		return new AsanaApiException(message, statusCode);
	}

	private static string? TryExtractErrorMessage(string body)
	{
		if (string.IsNullOrWhiteSpace(body))
		{
			return null;
		}

		try
		{
			var envelope = JsonSerializer.Deserialize(body, AsanaApiJsonContext.Default.AsanaErrorEnvelope);
			var first = envelope?.Errors?.FirstOrDefault(error => !string.IsNullOrWhiteSpace(error.Message));
			return first?.Message?.Trim();
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static Uri EnsureTrailingSlash(Uri uri) =>
		uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");

	private sealed record AsanaTaskEnvelope(AsanaTaskPayload? Data);

	private sealed record AsanaTaskPayload(
		string? Gid,
		string? Name,
		bool Completed,
		[property: JsonPropertyName("permalink_url")] string? PermalinkUrl);

	private sealed record AsanaBoardEnvelope(AsanaBoardPayload? Data);

	private sealed record AsanaBoardPayload(
		string? Gid,
		string? Name,
		bool Archived,
		[property: JsonPropertyName("permalink_url")] string? PermalinkUrl,
		AsanaNamedGidPayload? Workspace);

	private sealed record AsanaNamedGidPayload(
		string? Gid,
		string? Name);

	private sealed record AsanaNextPagePayload(
		string? Offset);

	private sealed record AsanaListEnvelope<TItem>(
		IReadOnlyList<TItem>? Data,
		[property: JsonPropertyName("next_page")] AsanaNextPagePayload? NextPage);

	private sealed record AsanaTaskWriteEnvelope(
		[property: JsonPropertyName("data")] AsanaTaskWritePayload Data);

	private sealed record AsanaTaskWritePayload(
		[property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name,
		[property: JsonPropertyName("html_notes")] string HtmlNotes,
		[property: JsonPropertyName("completed")] bool Completed);

	private sealed record AsanaParentTaskCreateEnvelope(
		[property: JsonPropertyName("data")] AsanaParentTaskCreatePayload Data);

	private sealed record AsanaParentTaskCreatePayload(
		[property: JsonPropertyName("name")] string Name,
		[property: JsonPropertyName("notes")] string Notes,
		[property: JsonPropertyName("projects")] IReadOnlyList<string> Projects,
		[property: JsonPropertyName("memberships"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AsanaTaskMembershipPayload>? Memberships);

	private sealed record AsanaTaskMembershipPayload(
		[property: JsonPropertyName("project")] string Project,
		[property: JsonPropertyName("section")] string Section);

	private sealed record AsanaErrorEnvelope(IReadOnlyList<AsanaErrorItem>? Errors);

	private sealed record AsanaErrorItem(string? Message);

	[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
	[JsonSerializable(typeof(AsanaTaskEnvelope))]
	[JsonSerializable(typeof(AsanaBoardEnvelope))]
	[JsonSerializable(typeof(AsanaListEnvelope<AsanaBoardPayload>), TypeInfoPropertyName = "AsanaBoardListEnvelope")]
	[JsonSerializable(typeof(AsanaListEnvelope<AsanaNamedGidPayload>), TypeInfoPropertyName = "AsanaNamedGidListEnvelope")]
	[JsonSerializable(typeof(AsanaTaskWriteEnvelope))]
	[JsonSerializable(typeof(AsanaParentTaskCreateEnvelope))]
	[JsonSerializable(typeof(AsanaErrorEnvelope))]
	private sealed partial class AsanaApiJsonContext : JsonSerializerContext;
}
