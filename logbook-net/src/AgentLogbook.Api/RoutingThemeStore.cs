using AgentLogbook.Core.LocalApi;
using AgentLogbook.Storage;
using Arcmantle.ThemeStudio;

namespace AgentLogbook.Api;

/// <summary>
/// Routes each <see cref="IThemeStore"/> call to the per-database theme store of the active local tenant.
/// Each database keeps its own <see cref="PostgresThemeStore"/> and seeded-owner cache.
/// </summary>
internal sealed class RoutingThemeStore : IThemeStore
{
	private readonly Func<string, IThemeStore> resolveByTenantName;
	private readonly Func<string> currentTenantName;

	public RoutingThemeStore(IReadOnlyDictionary<string, IThemeStore> storesByTenant, Func<string>? currentTenantName = null)
	{
		ArgumentNullException.ThrowIfNull(storesByTenant);
		resolveByTenantName = name => storesByTenant.TryGetValue(name, out var found)
			? found
			: throw new UnknownLocalTenantException(name);
		this.currentTenantName = currentTenantName ?? (() => TenantRouteContext.Current);
	}

	public RoutingThemeStore(Func<string, IThemeStore> resolveByTenantName, Func<string>? currentTenantName = null)
	{
		this.resolveByTenantName = resolveByTenantName ?? throw new ArgumentNullException(nameof(resolveByTenantName));
		this.currentTenantName = currentTenantName ?? (() => TenantRouteContext.Current);
	}

	public IThemeStore Resolve(string tenantName) => resolveByTenantName(tenantName);

	private IThemeStore Current() => resolveByTenantName(currentTenantName());

	public Task EnsureSeededAsync(string ownerId, CancellationToken cancellationToken = default) =>
		Current().EnsureSeededAsync(ownerId, cancellationToken);

	public Task<ThemeDefinitionRecord?> GetActiveThemeAsync(string ownerId, CancellationToken cancellationToken = default) =>
		Current().GetActiveThemeAsync(ownerId, cancellationToken);

	public Task<IReadOnlyList<ThemeDefinitionRecord>> ListThemesAsync(string ownerId, CancellationToken cancellationToken = default) =>
		Current().ListThemesAsync(ownerId, cancellationToken);

	public Task<ThemeDefinitionRecord?> GetThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().GetThemeAsync(ownerId, id, cancellationToken);

	public Task<ThemeDefinitionRecord> CreateThemeAsync(string ownerId, ThemeUpsertInput input, CancellationToken cancellationToken = default) =>
		Current().CreateThemeAsync(ownerId, input, cancellationToken);

	public Task<ThemeDefinitionRecord?> UpdateThemeAsync(string ownerId, Guid id, ThemeUpsertInput input, CancellationToken cancellationToken = default) =>
		Current().UpdateThemeAsync(ownerId, id, input, cancellationToken);

	public Task<ThemeDefinitionRecord?> ActivateThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().ActivateThemeAsync(ownerId, id, cancellationToken);

	public Task<ThemeDeleteOutcome> DeleteThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().DeleteThemeAsync(ownerId, id, cancellationToken);

	public Task<IReadOnlyList<BackgroundAssetRecord>> ListBackgroundsAsync(string ownerId, CancellationToken cancellationToken = default) =>
		Current().ListBackgroundsAsync(ownerId, cancellationToken);

	public Task<BackgroundAssetRecord?> GetBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().GetBackgroundAsync(ownerId, id, cancellationToken);

	public Task<BackgroundAssetRecord> CreateBackgroundAsync(string ownerId, BackgroundAssetRecord asset, CancellationToken cancellationToken = default) =>
		Current().CreateBackgroundAsync(ownerId, asset, cancellationToken);

	public Task<BackgroundAssetRecord?> DeleteBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().DeleteBackgroundAsync(ownerId, id, cancellationToken);

	public Task<IReadOnlyList<CanvasScriptRecord>> ListCanvasScriptsAsync(string ownerId, CancellationToken cancellationToken = default) =>
		Current().ListCanvasScriptsAsync(ownerId, cancellationToken);

	public Task<CanvasScriptRecord?> GetCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().GetCanvasScriptAsync(ownerId, id, cancellationToken);

	public Task<CanvasScriptRecord> CreateCanvasScriptAsync(string ownerId, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default) =>
		Current().CreateCanvasScriptAsync(ownerId, input, cancellationToken);

	public Task<CanvasScriptRecord?> UpdateCanvasScriptAsync(string ownerId, Guid id, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default) =>
		Current().UpdateCanvasScriptAsync(ownerId, id, input, cancellationToken);

	public Task<ThemeDeleteOutcome> DeleteCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default) =>
		Current().DeleteCanvasScriptAsync(ownerId, id, cancellationToken);
}
