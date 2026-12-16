using System.Threading.Channels;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLogbook.Api.Site;

/// <summary>
/// Sends the change events of a tenant to the open <c>GET /events</c> streams of that tenant.
/// A stream that reads too slowly loses its oldest events: the website then loads its data again on the next event.
/// </summary>
internal sealed class ChangeEventBroadcaster
{
	private const int SubscriberCapacity = 256;

	private readonly Lock gate = new();
	private readonly Dictionary<string, List<Channel<string>>> subscribersByTenant = new(StringComparer.Ordinal);

	/// <summary>The broadcaster that the host registers. A route set that has no host, such as the OpenAPI tool, gets its own.</summary>
	public static ChangeEventBroadcaster From(IEndpointRouteBuilder endpoints) =>
		endpoints.ServiceProvider.GetService<ChangeEventBroadcaster>() ?? new ChangeEventBroadcaster();

	public Subscription Subscribe(string tenantId)
	{
		var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(SubscriberCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
		lock (gate)
		{
			if (!subscribersByTenant.TryGetValue(tenantId, out var subscribers))
			{
				subscribersByTenant[tenantId] = subscribers = [];
			}

			subscribers.Add(channel);
		}

		return new Subscription(this, tenantId, channel);
	}

	public bool HasSubscribers(string tenantId)
	{
		lock (gate)
		{
			return subscribersByTenant.TryGetValue(tenantId, out var subscribers) && subscribers.Count > 0;
		}
	}

	/// <summary>Sends the JSON of one event to every stream of the tenant.</summary>
	public void Publish(string tenantId, string eventJson)
	{
		Channel<string>[] targets;
		lock (gate)
		{
			targets = subscribersByTenant.TryGetValue(tenantId, out var subscribers) ? [.. subscribers] : [];
		}

		foreach (var target in targets)
		{
			target.Writer.TryWrite(eventJson);
		}
	}

	private void Unsubscribe(string tenantId, Channel<string> channel)
	{
		lock (gate)
		{
			if (subscribersByTenant.TryGetValue(tenantId, out var subscribers) && subscribers.Remove(channel) && subscribers.Count == 0)
			{
				subscribersByTenant.Remove(tenantId);
			}
		}

		channel.Writer.TryComplete();
	}

	/// <summary>One open stream. Dispose it when the stream closes.</summary>
	public sealed class Subscription(ChangeEventBroadcaster owner, string tenantId, Channel<string> channel) : IDisposable
	{
		public ChannelReader<string> Reader => channel.Reader;

		public void Dispose() => owner.Unsubscribe(tenantId, channel);
	}
}
