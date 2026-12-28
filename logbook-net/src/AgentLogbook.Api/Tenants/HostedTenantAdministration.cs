using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// What tenant and membership management needs from a hosted deployment. A host without a control database has none, and
/// serves no management method or route.
/// </summary>
/// <param name="Control">The control database.</param>
/// <param name="RegisterDedicatedTenant">
/// Registers a tenant on a database that an operator created, after the checks of that database. Null as database name
/// takes the default name of the slug.
/// </param>
internal sealed record HostedTenantAdministration(
	IControlStore Control,
	Func<NewTenant, string?, CancellationToken, Task<ControlTenant>> RegisterDedicatedTenant);
