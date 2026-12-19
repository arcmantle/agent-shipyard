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
		_httpClient = httpClient ?? new HttpClient();
		_ownsHttpClient = httpClient is null;
		_baseUri = EnsureTrailingSlash(baseUri ?? DefaultBaseUri);
	}

	public async Task<AsanaTaskInfo> GetTaskAsync(string taskGid, CancellationToken cancellationToken = default)
	{
		var canonicalGid = AsanaTaskIdentifier.ParseTaskGid(taskGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var requestUri = new Uri(_baseUri, $"tasks/{canonicalGid}?opt_fields=gid,name,completed,permalink_url");
		using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

		HttpResponseMessage response;
		try
		{
			response = await _httpClient.SendAsync(request, cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new AsanaApiException($"Could not reach the Asana API while verifying task {canonicalGid}: {exception.Message}", inner: exception);
		}
		catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
		{
			throw new AsanaApiException($"Timed out contacting the Asana API while verifying task {canonicalGid}.", inner: exception);
		}

		using (response)
		{
			var body = await response.Content.ReadAsStringAsync(cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				throw BuildHttpError(canonicalGid, response.StatusCode, body);
			}

			return ParseTaskInfo(canonicalGid, "verifying task", response.StatusCode, body);
		}
	}

	public async Task<AsanaTaskInfo> CreateSubtaskAsync(
		string parentTaskGid,
		AsanaSubtaskCreateRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var canonicalParentGid = AsanaTaskIdentifier.ParseTaskGid(parentTaskGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var requestUri = new Uri(_baseUri, $"tasks/{canonicalParentGid}/subtasks?opt_fields=gid,name,completed,permalink_url");
		var payload = new AsanaTaskWriteEnvelope(new AsanaTaskWritePayload(request.Name, request.HtmlNotes, request.Completed));
		var json = JsonSerializer.Serialize(payload, AsanaApiJsonContext.Default.AsanaTaskWriteEnvelope);

		using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri)
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json"),
		};
		httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

		HttpResponseMessage response;
		try
		{
			response = await _httpClient.SendAsync(httpRequest, cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new AsanaApiException($"Could not reach the Asana API while creating subtask under task {canonicalParentGid}: {exception.Message}", inner: exception);
		}
		catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
		{
			throw new AsanaApiException($"Timed out contacting the Asana API while creating subtask under task {canonicalParentGid}.", inner: exception);
		}

		using (response)
		{
			var body = await response.Content.ReadAsStringAsync(cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				throw BuildHttpError(canonicalParentGid, response.StatusCode, body);
			}

			return ParseTaskInfo(canonicalParentGid, "creating subtask under task", response.StatusCode, body);
		}
	}

	public async Task<AsanaTaskInfo> UpdateTaskAsync(
		string taskGid,
		AsanaTaskUpdateRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var canonicalGid = AsanaTaskIdentifier.ParseTaskGid(taskGid);
		var token = await GetAccessTokenAsync(cancellationToken);

		var requestUri = new Uri(_baseUri, $"tasks/{canonicalGid}?opt_fields=gid,name,completed,permalink_url");
		var payload = new AsanaTaskWriteEnvelope(new AsanaTaskWritePayload(request.Name, request.HtmlNotes, request.Completed));
		var json = JsonSerializer.Serialize(payload, AsanaApiJsonContext.Default.AsanaTaskWriteEnvelope);

		using var httpRequest = new HttpRequestMessage(HttpMethod.Put, requestUri)
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json"),
		};
		httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

		HttpResponseMessage response;
		try
		{
			response = await _httpClient.SendAsync(httpRequest, cancellationToken);
		}
		catch (HttpRequestException exception)
		{
			throw new AsanaApiException($"Could not reach the Asana API while updating task {canonicalGid}: {exception.Message}", inner: exception);
		}
		catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
		{
			throw new AsanaApiException($"Timed out contacting the Asana API while updating task {canonicalGid}.", inner: exception);
		}

		using (response)
		{
			var body = await response.Content.ReadAsStringAsync(cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				throw BuildHttpError(canonicalGid, response.StatusCode, body);
			}

			return ParseTaskInfo(canonicalGid, "updating task", response.StatusCode, body);
		}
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

	private static AsanaApiException BuildHttpError(string taskGid, HttpStatusCode statusCode, string body)
	{
		var apiMessage = TryExtractErrorMessage(body);
		var detail = string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $" ({apiMessage})";
		var message = statusCode switch
		{
			HttpStatusCode.Unauthorized => $"Asana authentication failed (HTTP 401). Check your Asana Personal Access Token.{detail}",
			HttpStatusCode.Forbidden => $"Asana task {taskGid} is not accessible with the configured token (HTTP 403).{detail}",
			HttpStatusCode.NotFound => $"Asana task {taskGid} was not found or is not accessible (HTTP 404).{detail}",
			_ => $"Asana API request for task {taskGid} failed with HTTP {(int)statusCode}.{detail}",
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

	private sealed record AsanaTaskWriteEnvelope(
		[property: JsonPropertyName("data")] AsanaTaskWritePayload Data);

	private sealed record AsanaTaskWritePayload(
		[property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name,
		[property: JsonPropertyName("html_notes")] string HtmlNotes,
		[property: JsonPropertyName("completed")] bool Completed);

	private sealed record AsanaErrorEnvelope(IReadOnlyList<AsanaErrorItem>? Errors);

	private sealed record AsanaErrorItem(string? Message);

	[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
	[JsonSerializable(typeof(AsanaTaskEnvelope))]
	[JsonSerializable(typeof(AsanaTaskWriteEnvelope))]
	[JsonSerializable(typeof(AsanaErrorEnvelope))]
	private sealed partial class AsanaApiJsonContext : JsonSerializerContext;
}
