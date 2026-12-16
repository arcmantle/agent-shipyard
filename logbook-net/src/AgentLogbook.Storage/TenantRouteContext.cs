using AgentLogbook.Core.LocalApi;

namespace AgentLogbook.Storage;

/// <summary>
/// Holds the registered local tenant name for the current asynchronous flow. When no scope is active,
/// <see cref="Current"/> returns <see cref="LocalTenantRegistry.DefaultTenantName"/>.
/// </summary>
public static class TenantRouteContext
{
	private static readonly AsyncLocal<string?> CurrentTenant = new();

	public static string Current => CurrentTenant.Value ?? LocalTenantRegistry.DefaultTenantName;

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
