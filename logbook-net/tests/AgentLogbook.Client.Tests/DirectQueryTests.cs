using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Client.Tests;

/// <summary>The client side of the direct query endpoint. The host side (the mode boundary) is covered by the API tests.</summary>
public class DirectQueryTests
{
	private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
	{
		public HttpRequestMessage? Request { get; private set; }

		public string? RequestBody { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Request = request;
			RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
			return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
		}
	}

	private static HttpStore Store(HttpMessageHandler handler) =>
		new(new HttpStoreOptions { BaseUrl = new Uri("http://127.0.0.1:1234/"), HttpClient = new HttpClient(handler) });

	[Test]
	public async Task The_statement_goes_to_the_direct_query_route_as_json_and_the_rows_come_back()
	{
		var handler = new StubHandler(HttpStatusCode.OK, """{"rows":[{"one":1,"text":"a"},{"one":2,"text":null}]}""");
		using var store = Store(handler);

		var rows = await store.DirectQueryAsync("SELECT 1 AS one");

		await Assert.That(handler.Request!.RequestUri!.AbsolutePath).IsEqualTo("/direct-query");
		await Assert.That(handler.Request.Content!.Headers.ContentType!.MediaType).IsEqualTo("application/json");
		await Assert.That(JsonElement.Parse(handler.RequestBody!).GetProperty("statement").GetString()).IsEqualTo("SELECT 1 AS one");
		await Assert.That(rows.Count).IsEqualTo(2);
		await Assert.That(rows[1].GetProperty("text").ValueKind).IsEqualTo(JsonValueKind.Null);
	}

	[Test]
	public async Task A_host_without_the_endpoint_is_reported_as_unavailable_in_this_mode()
	{
		using var store = Store(new StubHandler(HttpStatusCode.NotFound, ""));

		var failure = await Assert.That(async () => await store.DirectQueryAsync("SELECT 1")).Throws<DirectQueryUnavailableException>();

		await Assert.That(failure!.Message).Contains("local no-auth mode");
	}

	[Test]
	public async Task A_refused_statement_carries_the_database_message_and_state()
	{
		using var store = Store(new StubHandler(HttpStatusCode.BadRequest, """{"error":{"message":"relation \"x\" does not exist","sqlState":"42P01"}}"""));

		var failure = await Assert.That(async () => await store.DirectQueryAsync("SELECT * FROM x")).Throws<DirectQueryException>();

		await Assert.That(failure!.Message).IsEqualTo("relation \"x\" does not exist");
		await Assert.That(failure.SqlState).IsEqualTo("42P01");
	}

	[Test]
	public async Task Direct_query_sends_the_tenant_header_only_when_configured()
	{
		var plainHandler = new StubHandler(HttpStatusCode.OK, """{"rows":[]}""");
		var tenantHandler = new StubHandler(HttpStatusCode.OK, """{"rows":[]}""");
		using var plain = new HttpStore(new HttpStoreOptions { BaseUrl = new Uri("http://127.0.0.1:1234/"), HttpClient = new HttpClient(plainHandler) });
		using var tenant = new HttpStore(new HttpStoreOptions { BaseUrl = new Uri("http://127.0.0.1:1234/"), HttpClient = new HttpClient(tenantHandler), Tenant = "work", DevUser = "alice" });

		await plain.DirectQueryAsync("SELECT 1");
		await tenant.DirectQueryAsync("SELECT 1");

		await Assert.That(plainHandler.Request!.Headers.Contains(RpcWire.TenantHeader)).IsFalse();
		await Assert.That(plainHandler.Request.Headers.Contains(RpcWire.DevUserHeader)).IsFalse();
		await Assert.That(tenantHandler.Request!.Headers.GetValues(RpcWire.TenantHeader).Single()).IsEqualTo("work");
		await Assert.That(tenantHandler.Request.Headers.GetValues(RpcWire.DevUserHeader).Single()).IsEqualTo("alice");
	}
}
