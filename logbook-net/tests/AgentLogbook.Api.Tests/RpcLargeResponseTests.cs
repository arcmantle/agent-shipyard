using System.Net;
using System.Text;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Testing;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// A large result (the export of a whole tenant) must not be copied as a string and as text before it goes to the client. Such copies make the host
/// allocate a multiple of the answer size, and the garbage collector then stops every other request of the host while it works.
/// </summary>
public class RpcLargeResponseTests
{
	private const int Items = 200_000;
	private const int ItemLength = 300;

	[Test]
	[NotInParallel]
	public async Task A_large_result_is_written_to_the_client_without_a_copy_of_the_whole_answer_in_memory()
	{
		var items = Enumerable.Range(0, Items).Select(index => index.ToString("D8", System.Globalization.CultureInfo.InvariantCulture) + new string('x', ItemLength)).ToList();
		var registry = new RpcMethodRegistry().Add("large", _ => Task.FromResult<object?>(items));
		await using var host = await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable("tester"),
			Stores = new FakeStores(),
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
			Rpc = registry,
		});
		using var client = new HttpClient { BaseAddress = host.Url };
		await Send(client);

		GC.Collect();
		var before = GC.GetTotalAllocatedBytes(precise: true);
		var received = await Send(client);
		var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

		Console.WriteLine($"LARGE-RESPONSE received={received / 1048576}MB allocated={allocated / 1048576}MB");
		await Assert.That(received).IsGreaterThan(Items * ItemLength);
		// A string of the whole answer takes two bytes for each character and the text of the answer is a second copy: that was 4.2 times the size of the answer.
		// The serializer still holds the generated UTF-8 of one result before it flushes (the generated fast path cannot stop in the middle), so the bound is three times.
		await Assert.That(allocated).IsLessThan(received * 3);
	}

	private static async Task<long> Send(HttpClient client)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"large"}""", Encoding.UTF8, "application/json"),
		};
		using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
		await using var body = await response.Content.ReadAsStreamAsync();
		var buffer = new byte[81920];
		long total = 0;
		int read;
		while ((read = await body.ReadAsync(buffer)) > 0)
		{
			total += read;
		}

		return total;
	}
}
