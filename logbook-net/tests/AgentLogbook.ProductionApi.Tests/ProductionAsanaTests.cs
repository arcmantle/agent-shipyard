using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>The hosted Asana rules: each request brings the token of its user in <c>X-Asana-Access-Token</c>, and the host uses no token of its own.</summary>
public class ProductionAsanaTests
{
	private const string Ada = "44444444-4444-4444-8444-444444444444";
	private const string Grace = "55555555-5555-4555-8555-555555555555";

	/// <summary>Answers as the Asana API. It names the one board after the token of the call, so an answer shows which token made it.</summary>
	private sealed class FakeAsana(int concurrentUsers = 1) : HttpMessageHandler
	{
		private readonly TaskCompletionSource allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int arrived;

		public ConcurrentQueue<string> Tokens { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var token = request.Headers.Authorization!.Parameter!;
			Tokens.Enqueue(token);
			var workspaces = request.RequestUri!.AbsolutePath.EndsWith("/workspaces", StringComparison.Ordinal);
			if (workspaces)
			{
				// Holds every user in flight at the same time, so a shared token slot would show.
				if (Interlocked.Increment(ref arrived) == concurrentUsers)
				{
					allArrived.SetResult();
				}

				await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
			}

			var data = workspaces ? """{"gid":"1","name":"Workspace"}""" : $$"""{"gid":"2","name":"{{token}}"}""";
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"data":[{{data}}]}""") };
		}
	}

	private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, Uri url, string path, string token, string? asanaToken, string? body = null)
	{
		using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(url, path));
		request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
		if (asanaToken is not null)
		{
			request.Headers.TryAddWithoutValidation("X-Asana-Access-Token", asanaToken);
		}

		if (body is not null)
		{
			request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
		}

		using var response = await client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	private static string Call(string method) => $$"""{"jsonrpc":"2.0","method":"{{method}}","params":{},"id":1}""";

	[Test]
	public async Task Two_users_call_Asana_with_their_own_tokens()
	{
		var asana = new FakeAsana(concurrentUsers: 2);
		var deployment = new FakeDeployment { AsanaHttpClient = new HttpClient(asana) };
		await using var host = await deployment.StartAsync();
		using var client = new HttpClient();

		var ada = SendAsync(client, host.Url, "/rpc", deployment.Signing.Token(user: Ada), "pat-ada", Call("listExternalTrackerBoards"));
		var grace = SendAsync(client, host.Url, "/api/external-tracker/boards", deployment.Signing.Token(user: Grace), "pat-grace");

		using var adaAnswer = JsonDocument.Parse((await ada).Body);
		using var graceAnswer = JsonDocument.Parse((await grace).Body);
		await Assert.That(adaAnswer.RootElement.GetProperty("result").GetProperty("boards")[0].GetProperty("name").GetString()).IsEqualTo("pat-ada");
		await Assert.That(graceAnswer.RootElement.GetProperty("boards")[0].GetProperty("name").GetString()).IsEqualTo("pat-grace");
		await Assert.That(asana.Tokens.Order()).IsEquivalentTo(["pat-ada", "pat-ada", "pat-grace", "pat-grace"]);
	}

	[Test]
	public async Task A_request_without_the_header_uses_no_token_of_the_server()
	{
		// The server has both local sources of a token. A hosted request must not use either.
		var folder = Directory.CreateTempSubdirectory("alog-asana-").FullName;
		var environment = new Dictionary<string, string?>
		{
			[ShipyardLogbookFolder.HomeVariable] = folder,
			[LocalAsanaCredentialProvider.EnvironmentVariableName] = "pat-server-environment",
		};
		var before = environment.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
		try
		{
			foreach (var (name, value) in environment)
			{
				Environment.SetEnvironmentVariable(name, value);
			}

			await new LocalAsanaCredentialProvider(ShipyardLogbookFolder.Resolve(Environment.GetEnvironmentVariable, folder))
				.SetLocalTokenAsync("pat-server-file");
			var asana = new FakeAsana();
			var deployment = new FakeDeployment { AsanaHttpClient = new HttpClient(asana) };
			await using var host = await deployment.StartAsync();
			using var client = new HttpClient();
			var login = deployment.Signing.Token(user: Ada);

			var boards = await SendAsync(client, host.Url, "/api/external-tracker/boards", login, asanaToken: null);
			var status = await SendAsync(client, host.Url, "/api/external-tracker/credential-status", login, asanaToken: null);

			await Assert.That(boards.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity);
			await Assert.That(boards.Body).Contains("X-Asana-Access-Token");
			await Assert.That(asana.Tokens).IsEmpty();
			await Assert.That(status.Body.Trim()).IsEqualTo(
				"""{"provider":"asana","configured":false,"source":"none","environmentConfigured":false,"localFileConfigured":false}""");
		}
		finally
		{
			foreach (var (name, value) in before)
			{
				Environment.SetEnvironmentVariable(name, value);
			}

			Directory.Delete(folder, recursive: true);
		}
	}

	[Test]
	public async Task The_credential_status_names_the_request_header_and_returns_no_token_and_no_server_path()
	{
		var deployment = new FakeDeployment();
		await using var host = await deployment.StartAsync();
		using var client = new HttpClient();
		var login = deployment.Signing.Token(user: Ada);
		const string expected = """{"provider":"asana","configured":true,"source":"requestHeader","environmentConfigured":false,"localFileConfigured":false}""";

		var site = await SendAsync(client, host.Url, "/api/external-tracker/credential-status", login, "pat-ada");
		var rpc = await SendAsync(client, host.Url, "/rpc", login, "pat-ada", Call("getExternalTrackerCredentialStatus"));

		await Assert.That(site.Body.Trim()).IsEqualTo(expected);
		using var answer = JsonDocument.Parse(rpc.Body);
		await Assert.That(answer.RootElement.GetProperty("result").GetRawText()).IsEqualTo(expected);
	}
}
