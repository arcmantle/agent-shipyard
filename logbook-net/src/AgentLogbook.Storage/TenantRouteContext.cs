using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>
/// Holds the routed tenant key for the current asynchronous flow. When no scope is active,
/// <see cref="Current"/> returns <see cref="RpcWire.DefaultTenantName"/> and <see cref="ActiveTenant"/> is null.
/// </summary>
public static class TenantRouteContext
{
	private static readonly AsyncLocal<string?> CurrentTenant = new();

	public static string Current => CurrentTenant.Value ?? RpcWire.DefaultTenantName;

	/// <summary>The active routed tenant key, or null when no scope has been entered.</summary>
	public static string? ActiveTenant => CurrentTenant.Value;

	public static IDisposable Enter(string tenantName)
	{
		ArgumentNullException.ThrowIfNull(tenantName);
		var previous = CurrentTenant.Value;
		CurrentTenant.Value = tenantName;
		return new Scope(previous);
	}

	private sealed class Scope(string? previous) : IDisposable
	{
		private int disposed;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref disposed, 1) == 0)
			{
				CurrentTenant.Value = previous;
			}
		}
	}
}
