using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Storage;
using Microsoft.AspNetCore.Http;
using Testcontainers.PostgreSql;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The HTTP shape and the mode boundary of the direct query endpoint, through real API requests and a fake <see cref="IDirectQueryStore"/>.
/// The database behavior (read-only transaction, one statement, row limit, SQL state, value types) is in the storage tests.
/// </summary>
public class DirectQueryTests
{
	/// <summary>A deployment provider: it authenticates a user with the admin role and never runs without a login.</summary>
	private sealed class DeploymentAuthProvider : IAuthProvider
	{
		public object Metadata => new { provider = "entra" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) => ValueTask.FromResult<ApiIdentity?>(new ApiIdentity("tenant", "admin"));
	}

	/// <summary>Answers each statement with the result or the failure that the test sets, and records the statements.</summary>
	private sealed class FakeDirectQueryStore(Func<string, IReadOnlyList<DirectQueryRow>> answer) : IDirectQueryStore
	{
		public List<string> Statements { get; } = [];

		public Task<IReadOnlyList<DirectQueryRow>> RunAsync(string statement, CancellationToken cancellationToken = default)
		{
			Statements.Add(statement);
			return Task.FromResult(answer(statement));
		}
	}

#pragma warning disable CA1852 // DispatchProxy creates a subclass, so the type cannot be sealed.
	private class UnusedStore : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
			throw new InvalidOperationException($"{targetMethod?.DeclaringType?.Name}.{targetMethod?.Name} is not part of this test.");
	}

#pragma warning restore CA1852

	private sealed class UnusedStores : ILogbookStores
	{
		public IEntityStore Entities { get; } = DispatchProxy.Create<IEntityStore, UnusedStore>();
		public ICanonicalChainStore CanonicalChains { get; } = DispatchProxy.Create<ICanonicalChainStore, UnusedStore>();
		public IMigrationBundleStore Migrations { get; } = DispatchProxy.Create<IMigrationBundleStore, UnusedStore>();
		public IWorkspaceInitializer Workspaces { get; } = DispatchProxy.Create<IWorkspaceInitializer, UnusedStore>();
		public IProspectorSettingsStore ProspectorSettings { get; } = DispatchProxy.Create<IProspectorSettingsStore, UnusedStore>();
		public IInstructionStore Instructions { get; } = DispatchProxy.Create<IInstructionStore, UnusedStore>();
		public ITenantAdmin Tenants { get; } = DispatchProxy.Create<ITenantAdmin, UnusedStore>();
	}

	private static DirectQueryRow Row(params (string Name, object? Value)[] columns) =>
		new(columns.Select(column => new KeyValuePair<string, object?>(column.Name, column.Value)).ToArray());

	private static Task<RunningApiHost> StartAsync(IAuthProvider auth, IDirectQueryStore store) =>
		ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = auth,
			Stores = new UnusedStores(),
			DirectQueryStore = store,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});

	private static Task<RunningApiHost> StartLocalAsync(IDirectQueryStore store) => StartAsync(LocalNoAuthProvider.Enable("tester"), store);

	private static async Task<HttpResponseMessage> QueryAsync(RunningApiHost host, string statement)
	{
		using var client = new HttpClient { BaseAddress = host.Url };
		return await client.PostAsJsonAsync("/direct-query", new { statement });
	}

	private static async Task<JsonElement> ErrorAsync(HttpResponseMessage response)
	{
		using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		return body.RootElement.GetProperty("error").Clone();
	}

	[Test]
	public async Task The_explicitly_enabled_local_host_passes_the_statement_to_the_store_and_returns_typed_rows()
	{
		var store = new FakeDirectQueryStore(_ => [Row(("one", 1), ("text", "a"), ("nothing", null), ("flag", true))]);
		await using var host = await StartLocalAsync(store);

		var response = await QueryAsync(host, "SELECT the statement");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(store.Statements.Single()).IsEqualTo("SELECT the statement");
		using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var row = body.RootElement.GetProperty("rows")[0];
		await Assert.That(row.GetProperty("one").GetInt32()).IsEqualTo(1);
		await Assert.That(row.GetProperty("text").GetString()).IsEqualTo("a");
		await Assert.That(row.GetProperty("nothing").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(row.GetProperty("flag").GetBoolean()).IsTrue();
	}

	[Test]
	public async Task A_statement_without_rows_returns_an_empty_rows_array()
	{
		await using var host = await StartLocalAsync(new FakeDirectQueryStore(_ => []));

		var response = await QueryAsync(host, "SELECT 1 WHERE false");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("""{"rows":[]}""");
	}

	[Test]
	public async Task A_deployment_host_has_no_direct_query_endpoint_even_for_an_authenticated_admin()
	{
		var store = new FakeDirectQueryStore(_ => [Row(("one", 1))]);
		await using var host = await StartAsync(new DeploymentAuthProvider(), store);

		var response = await QueryAsync(host, "SELECT 1");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(await response.Content.ReadAsStringAsync()).DoesNotContain("rows");
		await Assert.That(store.Statements).IsEmpty();
	}

	[Test]
	public async Task A_store_refusal_is_a_bad_request_with_the_message_and_the_SQL_state()
	{
		await using var host = await StartLocalAsync(new FakeDirectQueryStore(_ => throw new DirectQueryException("relation does not exist", "42P01")));

		var response = await QueryAsync(host, "SELECT 1");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		var error = await ErrorAsync(response);
		await Assert.That(error.GetProperty("sqlState").GetString()).IsEqualTo("42P01");
		await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("relation does not exist");
	}

	[Test]
	public async Task A_store_refusal_without_a_SQL_state_has_a_null_SQL_state()
	{
		await using var host = await StartLocalAsync(new FakeDirectQueryStore(_ => throw new DirectQueryException("Add a LIMIT clause.")));

		var response = await QueryAsync(host, "SELECT 1");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		var error = await ErrorAsync(response);
		await Assert.That(error.GetProperty("sqlState").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(error.GetProperty("message").GetString()).Contains("LIMIT");
	}

	[Test]
	public async Task A_store_timeout_is_a_request_timeout()
	{
		await using var host = await StartLocalAsync(new FakeDirectQueryStore(_ => throw new DirectQueryTimeoutException("The statement did not finish.")));

		var response = await QueryAsync(host, "SELECT 1");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.RequestTimeout);
		await Assert.That((await ErrorAsync(response)).GetProperty("message").GetString()).IsEqualTo("The statement did not finish.");
	}

	[Test]
	public async Task An_unexpected_store_failure_is_an_internal_error_with_a_structured_body()
	{
		await using var host = await StartLocalAsync(new FakeDirectQueryStore(_ => throw new InvalidOperationException("store is broken")));

		var response = await QueryAsync(host, "SELECT 1");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
		await Assert.That((await ErrorAsync(response)).GetProperty("message").GetString()).IsEqualTo("store is broken");
	}

	[Test]
	public async Task A_value_that_cannot_be_written_as_JSON_is_a_structured_failure_not_an_empty_error()
	{
		await using var host = await StartLocalAsync(new FakeDirectQueryStore(_ => [Row(("loop", new Cycle()))]));

		var response = await QueryAsync(host, "SELECT 1");

		await Assert.That(response.IsSuccessStatusCode).IsFalse();
		await Assert.That((await ErrorAsync(response)).GetProperty("message").GetString()).IsNotNull();
	}

	private sealed class Cycle
	{
		public Cycle Self => this;
	}

	[Test]
	public async Task The_started_Local_API_host_serves_the_direct_query_on_loopback()
	{
		var container = await ApiPostgresServer.Container();
		var home = Directory.CreateTempSubdirectory("direct-query-shipyard-").FullName;
		var url = $"postgres://{PostgreSqlBuilder.DefaultUsername}:{PostgreSqlBuilder.DefaultPassword}@{container.Hostname}:{container.GetMappedPublicPort(5432)}/{PostgreSqlBuilder.DefaultDatabase}";
		string? Environment(string name) => name switch
		{
			"AGENT_SHIPYARD_HOME" => home,
			"AGENT_LOGBOOK_LOCAL_PG_URL" => url,
			_ => null,
		};

		try
		{
			await using var host = await LocalApiHost.StartAsync("9.9.9", Environment, "tester");
			using var client = new HttpClient { BaseAddress = new Uri(host.Discovery.Url) };

			var response = await client.PostAsJsonAsync("/direct-query", new { statement = "SELECT 1 AS one" });

			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
			using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
			await Assert.That(body.RootElement.GetProperty("rows")[0].GetProperty("one").GetInt32()).IsEqualTo(1);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public async Task A_cross_origin_style_request_is_refused()
	{
		var store = new FakeDirectQueryStore(_ => []);
		await using var host = await StartLocalAsync(store);
		using var client = new HttpClient { BaseAddress = host.Url };

		var plainText = await client.PostAsync("/direct-query", new StringContent("""{"statement":"SELECT 1"}""", System.Text.Encoding.UTF8, "text/plain"));
		using var rebound = new HttpRequestMessage(HttpMethod.Post, "/direct-query")
		{
			Content = new StringContent("""{"statement":"SELECT 1"}""", System.Text.Encoding.UTF8, "application/json"),
		};
		rebound.Headers.Host = "evil.example";
		var rebindResponse = await client.SendAsync(rebound);

		await Assert.That(plainText.StatusCode).IsEqualTo(HttpStatusCode.UnsupportedMediaType);
		await Assert.That(rebindResponse.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(store.Statements).IsEmpty();
	}

	[Test]
	[Arguments("""{"other":1}""")]
	[Arguments("""{"statement":"  "}""")]
	[Arguments("not json")]
	public async Task A_request_without_a_statement_is_a_structured_failure(string requestBody)
	{
		var store = new FakeDirectQueryStore(_ => []);
		await using var host = await StartLocalAsync(store);
		using var client = new HttpClient { BaseAddress = host.Url };

		var response = await client.PostAsync("/direct-query", new StringContent(requestBody, System.Text.Encoding.UTF8, "application/json"));

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That((await ErrorAsync(response)).GetProperty("message").GetString()).IsNotNull();
		await Assert.That(store.Statements).IsEmpty();
	}
}
