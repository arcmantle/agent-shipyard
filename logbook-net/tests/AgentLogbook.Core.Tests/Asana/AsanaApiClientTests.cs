using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Asana;

namespace AgentLogbook.Core.Tests.Asana;

public class AsanaApiClientTests
{
	private sealed class StubCredentialProvider(string? token, string? error = null) : IAsanaCredentialProvider
	{
		public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
			token is not null
				? Task.FromResult(token)
				: Task.FromException<string>(new AsanaCredentialException(error ?? "No Asana Personal Access Token is configured."));

		public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new AsanaCredentialStatus(
				token is not null,
				token is not null ? AsanaCredentialSource.Environment : AsanaCredentialSource.None,
				token is not null,
				false,
				"/tmp/asana-credentials.json"));
	}

	private sealed class RecordingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		public List<HttpRequestMessage> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add(request);
			return Task.FromResult(respond(request));
		}
	}

	[Test]
	public async Task GetTaskAsync_sends_authenticated_get_request_and_returns_task_info()
	{
		using var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(
				"""{"data":{"gid":"1209876543210987","name":"Parent Initiative Task","completed":false,"permalink_url":"https://app.asana.com/0/123/1209876543210987"}}""",
				Encoding.UTF8,
				"application/json"),
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var task = await client.GetTaskAsync("https://app.asana.com/0/123/1209876543210987/f");

		await Assert.That(task.Gid).IsEqualTo("1209876543210987");
		await Assert.That(task.Name).IsEqualTo("Parent Initiative Task");
		await Assert.That(task.Completed).IsFalse();
		await Assert.That(task.PermalinkUrl).IsEqualTo("https://app.asana.com/0/123/1209876543210987");

		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		var request = handler.Requests[0];
		await Assert.That(request.Method).IsEqualTo(HttpMethod.Get);
		await Assert.That(request.RequestUri!.AbsoluteUri).Contains("/api/1.0/tasks/1209876543210987");
		await Assert.That(request.Headers.Authorization!.Scheme).IsEqualTo("Bearer");
		await Assert.That(request.Headers.Authorization.Parameter).IsEqualTo("pat-secret-123");
	}

	[Test]
	public async Task GetTaskAsync_fails_cleanly_when_no_token_is_configured()
	{
		using var handler = new RecordingHttpMessageHandler(_ => throw new InvalidOperationException("Should not call HTTP when token is missing."));
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var exception = await Assert.That(async () => await client.GetTaskAsync("1209876543210987")).Throws<AsanaApiException>();
		await Assert.That(exception!.Message).Contains("No Asana Personal Access Token is configured");
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	[Arguments(HttpStatusCode.Unauthorized, "401")]
	[Arguments(HttpStatusCode.Forbidden, "403")]
	[Arguments(HttpStatusCode.NotFound, "404")]
	public async Task GetTaskAsync_surfaces_clean_errors_for_inaccessible_or_missing_tasks(HttpStatusCode statusCode, string expectedCode)
	{
		using var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(statusCode)
		{
			Content = new StringContent("""{"errors":[{"message":"Not accessible"}]}""", Encoding.UTF8, "application/json"),
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var exception = await Assert.That(async () => await client.GetTaskAsync("1209876543210987")).Throws<AsanaApiException>();
		await Assert.That(exception!.StatusCode).IsEqualTo(statusCode);
		await Assert.That(exception.Message).Contains(expectedCode).And.Contains("Not accessible").And.DoesNotContain("pat-secret-123");
	}

	[Test]
	public async Task CreateSubtaskAsync_posts_name_html_notes_and_completed_under_parent_task()
	{
		string? capturedBody = null;
		using var handler = new RecordingHttpMessageHandler(request =>
		{
			capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
			return new HttpResponseMessage(HttpStatusCode.Created)
			{
				Content = new StringContent(
					"""{"data":{"gid":"1205555555555555","name":"Logbook Progress: Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/123/1205555555555555"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var subtask = await client.CreateSubtaskAsync(
			"1209876543210987",
			new AsanaSubtaskCreateRequest("Logbook Progress: Sync (INIT_1)", "<body><h1>Sync</h1></body>", false));

		await Assert.That(subtask.Gid).IsEqualTo("1205555555555555");
		await Assert.That(subtask.Name).IsEqualTo("Logbook Progress: Sync (INIT_1)");
		await Assert.That(subtask.Completed).IsFalse();
		await Assert.That(subtask.PermalinkUrl).IsEqualTo("https://app.asana.com/0/123/1205555555555555");

		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		var request = handler.Requests[0];
		await Assert.That(request.Method).IsEqualTo(HttpMethod.Post);
		await Assert.That(request.RequestUri!.AbsoluteUri).Contains("/api/1.0/tasks/1209876543210987/subtasks");
		await Assert.That(request.Headers.Authorization!.Parameter).IsEqualTo("pat-secret-123");
		using var doc = JsonDocument.Parse(capturedBody!);
		var data = doc.RootElement.GetProperty("data");
		await Assert.That(data.GetProperty("name").GetString()).IsEqualTo("Logbook Progress: Sync (INIT_1)");
		await Assert.That(data.GetProperty("html_notes").GetString()).IsEqualTo("<body><h1>Sync</h1></body>");
		await Assert.That(data.GetProperty("completed").GetBoolean()).IsFalse();
	}

	[Test]
	public async Task UpdateTaskAsync_puts_full_html_notes_and_completed_status()
	{
		string? capturedBody = null;
		using var handler = new RecordingHttpMessageHandler(request =>
		{
			capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					"""{"data":{"gid":"1205555555555555","name":"Logbook Progress: Sync (INIT_1)","completed":true,"permalink_url":"https://app.asana.com/0/123/1205555555555555"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var updated = await client.UpdateTaskAsync(
			"1205555555555555",
			new AsanaTaskUpdateRequest("<body><h1>Updated</h1></body>", true));

		await Assert.That(updated.Gid).IsEqualTo("1205555555555555");
		await Assert.That(updated.Completed).IsTrue();

		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		var request = handler.Requests[0];
		await Assert.That(request.Method).IsEqualTo(HttpMethod.Put);
		await Assert.That(request.RequestUri!.AbsoluteUri).Contains("/api/1.0/tasks/1205555555555555");
		using var doc = JsonDocument.Parse(capturedBody!);
		var data = doc.RootElement.GetProperty("data");
		await Assert.That(data.GetProperty("html_notes").GetString()).IsEqualTo("<body><h1>Updated</h1></body>");
		await Assert.That(data.GetProperty("completed").GetBoolean()).IsTrue();
		await Assert.That(data.TryGetProperty("name", out _)).IsFalse();
	}

	[Test]
	public async Task UpdateTaskAsync_surfaces_404_status_code_for_deleted_subtask()
	{
		using var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
		{
			Content = new StringContent("""{"errors":[{"message":"Unknown object: 1205555555555555"}]}""", Encoding.UTF8, "application/json"),
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var exception = await Assert.That(async () =>
			await client.UpdateTaskAsync("1205555555555555", new AsanaTaskUpdateRequest("<body>x</body>", false)))
			.Throws<AsanaApiException>();
		await Assert.That(exception!.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task CreateSubtaskAsync_and_UpdateTaskAsync_fail_cleanly_without_token()
	{
		using var handler = new RecordingHttpMessageHandler(_ => throw new InvalidOperationException("Should not call HTTP without token."));
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		await Assert.That(async () =>
			await client.CreateSubtaskAsync("1209876543210987", new AsanaSubtaskCreateRequest("Name", "<body>x</body>", false)))
			.Throws<AsanaApiException>();
		await Assert.That(async () =>
			await client.UpdateTaskAsync("1205555555555555", new AsanaTaskUpdateRequest("<body>x</body>", false)))
			.Throws<AsanaApiException>();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}
}
