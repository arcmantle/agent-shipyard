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

	[Test]
	public async Task GetBoardAsync_parses_board_url_and_returns_board_with_workspace_metadata()
	{
		using var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(
				"""{"data":{"gid":"1200000000000002","name":"Engineering Board","archived":false,"permalink_url":"https://app.asana.com/0/1200000000000002/list","workspace":{"gid":"1200000000000001","name":"Acme Corp"}}}""",
				Encoding.UTF8,
				"application/json"),
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var board = await client.GetBoardAsync("https://app.asana.com/1/1200000000000001/project/1200000000000002/board");

		await Assert.That(board.Gid).IsEqualTo("1200000000000002");
		await Assert.That(board.Name).IsEqualTo("Engineering Board");
		await Assert.That(board.WorkspaceGid).IsEqualTo("1200000000000001");
		await Assert.That(board.WorkspaceName).IsEqualTo("Acme Corp");
		await Assert.That(board.PermalinkUrl).IsEqualTo("https://app.asana.com/0/1200000000000002/list");
		await Assert.That(board.Archived).IsFalse();

		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		var request = handler.Requests[0];
		await Assert.That(request.Method).IsEqualTo(HttpMethod.Get);
		await Assert.That(request.RequestUri!.AbsoluteUri).Contains("/api/1.0/projects/1200000000000002");
		await Assert.That(request.Headers.Authorization!.Parameter).IsEqualTo("pat-secret-123");
	}

	[Test]
	public async Task ListBoardsAsync_lists_workspaces_and_paginated_non_archived_boards()
	{
		using var handler = new RecordingHttpMessageHandler(request =>
		{
			var uri = request.RequestUri!.PathAndQuery;
			if (uri.StartsWith("/api/1.0/workspaces", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"111","name":"Workspace A"},{"gid":"222","name":"Workspace B"}],"next_page":null}""");
			}

			if (uri.Contains("workspace=111", StringComparison.Ordinal) && !uri.Contains("offset=", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"1001","name":"Board One","archived":false,"permalink_url":"https://app.asana.com/0/1001/board","workspace":{"gid":"111","name":"Workspace A"}}],"next_page":{"offset":"page-2"}}""");
			}

			if (uri.Contains("workspace=111", StringComparison.Ordinal) && uri.Contains("offset=page-2", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"1002","name":"Board Two","archived":false,"permalink_url":"https://app.asana.com/0/1002/board"}],"next_page":null}""");
			}

			if (uri.Contains("workspace=222", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"2001","name":"Board Three","archived":false,"permalink_url":"https://app.asana.com/0/2001/board","workspace":{"gid":"222","name":"Workspace B"}}],"next_page":null}""");
			}

			throw new InvalidOperationException($"Unexpected URI: {uri}");
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var boards = await client.ListBoardsAsync();

		await Assert.That(boards.Count).IsEqualTo(3);
		await Assert.That(boards[0]).IsEqualTo(new AsanaBoardInfo("1001", "Board One", "111", "Workspace A", "https://app.asana.com/0/1001/board", false));
		await Assert.That(boards[1]).IsEqualTo(new AsanaBoardInfo("1002", "Board Two", "111", "Workspace A", "https://app.asana.com/0/1002/board", false));
		await Assert.That(boards[2]).IsEqualTo(new AsanaBoardInfo("2001", "Board Three", "222", "Workspace B", "https://app.asana.com/0/2001/board", false));
		await Assert.That(handler.Requests.All(r => r.Headers.Authorization!.Parameter == "pat-secret-123")).IsTrue();
		await Assert.That(handler.Requests[1].RequestUri!.Query).Contains("archived=false");
	}

	[Test]
	public async Task ListBoardsAsync_with_workspace_gid_queries_only_that_workspace()
	{
		using var handler = new RecordingHttpMessageHandler(_ =>
			JsonResponse("""{"data":[{"gid":"1001","name":"Board One","archived":false,"permalink_url":"https://app.asana.com/0/1001/board","workspace":{"gid":"111","name":"Workspace A"}}],"next_page":null}"""));
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var boards = await client.ListBoardsAsync("111");

		await Assert.That(boards.Count).IsEqualTo(1);
		await Assert.That(boards[0].Gid).IsEqualTo("1001");
		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		await Assert.That(handler.Requests[0].RequestUri!.PathAndQuery).Contains("/api/1.0/projects").And.Contains("workspace=111");
	}

	[Test]
	public async Task ListSectionsAsync_parses_board_url_and_returns_paginated_sections()
	{
		using var handler = new RecordingHttpMessageHandler(request =>
		{
			var uri = request.RequestUri!.PathAndQuery;
			if (!uri.Contains("offset=", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"9001","name":"Backlog"},{"gid":"9002","name":"In Progress"}],"next_page":{"offset":"sec-2"}}""");
			}

			return JsonResponse("""{"data":[{"gid":"9003","name":"Done"}],"next_page":null}""");
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var sections = await client.ListSectionsAsync("https://app.asana.com/0/1200000000000002/board");

		await Assert.That(sections.Count).IsEqualTo(3);
		await Assert.That(sections[0]).IsEqualTo(new AsanaSectionInfo("9001", "Backlog"));
		await Assert.That(sections[1]).IsEqualTo(new AsanaSectionInfo("9002", "In Progress"));
		await Assert.That(sections[2]).IsEqualTo(new AsanaSectionInfo("9003", "Done"));
		await Assert.That(handler.Requests.Count).IsEqualTo(2);
		await Assert.That(handler.Requests[0].RequestUri!.PathAndQuery).Contains("/api/1.0/projects/1200000000000002/sections");
		await Assert.That(handler.Requests[1].RequestUri!.PathAndQuery).Contains("offset=sec-2");
	}

	[Test]
	public async Task CreateParentTaskAsync_without_section_posts_name_empty_notes_and_project_only()
	{
		string? capturedBody = null;
		using var handler = new RecordingHttpMessageHandler(request =>
		{
			capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
			return JsonResponse(
				"""{"data":{"gid":"1207777777777777","name":"Launch Project Settings","completed":false,"permalink_url":"https://app.asana.com/0/1200000000000002/1207777777777777"}}""",
				HttpStatusCode.Created);
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var task = await client.CreateParentTaskAsync(new AsanaParentTaskCreateRequest(
			"Launch Project Settings",
			"https://app.asana.com/0/1200000000000002/board"));

		await Assert.That(task.Gid).IsEqualTo("1207777777777777");
		await Assert.That(task.Name).IsEqualTo("Launch Project Settings");
		await Assert.That(task.Completed).IsFalse();
		await Assert.That(task.PermalinkUrl).IsEqualTo("https://app.asana.com/0/1200000000000002/1207777777777777");

		await Assert.That(handler.Requests.Count).IsEqualTo(1);
		var request = handler.Requests[0];
		await Assert.That(request.Method).IsEqualTo(HttpMethod.Post);
		await Assert.That(request.RequestUri!.AbsoluteUri).Contains("/api/1.0/tasks?opt_fields=");
		await Assert.That(request.Headers.Authorization!.Parameter).IsEqualTo("pat-secret-123");

		using var doc = JsonDocument.Parse(capturedBody!);
		var data = doc.RootElement.GetProperty("data");
		await Assert.That(data.GetProperty("name").GetString()).IsEqualTo("Launch Project Settings");
		await Assert.That(data.GetProperty("notes").GetString()).IsEqualTo(string.Empty);
		await Assert.That(data.TryGetProperty("html_notes", out _)).IsFalse();
		var projects = data.GetProperty("projects").EnumerateArray().Select(element => element.GetString()!).ToList();
		await Assert.That(projects).IsEquivalentTo(["1200000000000002"]);
		await Assert.That(data.TryGetProperty("memberships", out _)).IsFalse();
	}

	[Test]
	public async Task CreateParentTaskAsync_with_section_posts_empty_notes_project_and_section_membership()
	{
		string? capturedBody = null;
		using var handler = new RecordingHttpMessageHandler(request =>
		{
			capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
			return JsonResponse(
				"""{"data":{"gid":"1208888888888888","name":"Launch Project Settings","completed":false,"permalink_url":"https://app.asana.com/0/1200000000000002/1208888888888888"}}""",
				HttpStatusCode.Created);
		});
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var task = await client.CreateParentTaskAsync(new AsanaParentTaskCreateRequest(
			"Launch Project Settings",
			"1200000000000002",
			"9002"));

		await Assert.That(task.Gid).IsEqualTo("1208888888888888");
		using var doc = JsonDocument.Parse(capturedBody!);
		var data = doc.RootElement.GetProperty("data");
		await Assert.That(data.GetProperty("name").GetString()).IsEqualTo("Launch Project Settings");
		await Assert.That(data.GetProperty("notes").GetString()).IsEqualTo(string.Empty);
		var memberships = data.GetProperty("memberships");
		await Assert.That(memberships.GetArrayLength()).IsEqualTo(1);
		await Assert.That(memberships[0].GetProperty("project").GetString()).IsEqualTo("1200000000000002");
		await Assert.That(memberships[0].GetProperty("section").GetString()).IsEqualTo("9002");
	}

	[Test]
	public async Task CreateParentTaskAsync_rejects_blank_name_and_invalid_section_gid_before_calling_http()
	{
		using var handler = new RecordingHttpMessageHandler(_ => throw new InvalidOperationException("Should not call HTTP on invalid request."));
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		await Assert.That(async () =>
			await client.CreateParentTaskAsync(new AsanaParentTaskCreateRequest("   ", "1200000000000002")))
			.Throws<AsanaApiException>();
		await Assert.That(async () =>
			await client.CreateParentTaskAsync(new AsanaParentTaskCreateRequest("Title", "1200000000000002", "not-a-gid")))
			.Throws<AgentLogbook.Core.Rpc.ExternalTrackerLinkException>();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	[Arguments(HttpStatusCode.Unauthorized, "401")]
	[Arguments(HttpStatusCode.Forbidden, "403")]
	[Arguments(HttpStatusCode.NotFound, "404")]
	[Arguments(HttpStatusCode.InternalServerError, "500")]
	public async Task Board_and_parent_task_operations_surface_clean_http_errors_without_leaking_token(HttpStatusCode statusCode, string expectedCode)
	{
		using var handler = new RecordingHttpMessageHandler(_ =>
			JsonResponse("""{"errors":[{"message":"Board access error"}]}""", statusCode));
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider("pat-secret-123"), httpClient);

		var boardError = await Assert.That(async () => await client.GetBoardAsync("1200000000000002")).Throws<AsanaApiException>();
		await Assert.That(boardError!.StatusCode).IsEqualTo(statusCode);
		await Assert.That(boardError.Message).Contains(expectedCode).And.Contains("Board access error").And.DoesNotContain("pat-secret-123");

		var listError = await Assert.That(async () => await client.ListBoardsAsync()).Throws<AsanaApiException>();
		await Assert.That(listError!.StatusCode).IsEqualTo(statusCode);
		await Assert.That(listError.Message).Contains(expectedCode).And.DoesNotContain("pat-secret-123");

		var sectionError = await Assert.That(async () => await client.ListSectionsAsync("1200000000000002")).Throws<AsanaApiException>();
		await Assert.That(sectionError!.StatusCode).IsEqualTo(statusCode);
		await Assert.That(sectionError.Message).Contains(expectedCode).And.DoesNotContain("pat-secret-123");

		var createError = await Assert.That(async () =>
			await client.CreateParentTaskAsync(new AsanaParentTaskCreateRequest("Title", "1200000000000002")))
			.Throws<AsanaApiException>();
		await Assert.That(createError!.StatusCode).IsEqualTo(statusCode);
		await Assert.That(createError.Message).Contains(expectedCode).And.DoesNotContain("pat-secret-123");
	}

	[Test]
	public async Task Board_section_and_parent_task_operations_fail_cleanly_without_token()
	{
		using var handler = new RecordingHttpMessageHandler(_ => throw new InvalidOperationException("Should not call HTTP without token."));
		using var httpClient = new HttpClient(handler);
		using var client = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		await Assert.That(async () => await client.GetBoardAsync("1200000000000002")).Throws<AsanaApiException>();
		await Assert.That(async () => await client.ListWorkspacesAsync()).Throws<AsanaApiException>();
		await Assert.That(async () => await client.ListBoardsAsync()).Throws<AsanaApiException>();
		await Assert.That(async () => await client.ListSectionsAsync("1200000000000002")).Throws<AsanaApiException>();
		await Assert.That(async () =>
			await client.CreateParentTaskAsync(new AsanaParentTaskCreateRequest("Title", "1200000000000002")))
			.Throws<AsanaApiException>();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	private static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK) =>
		new(statusCode)
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json"),
		};
}
