using System.Text.Json;

namespace Arcmantle.ThemeStudio;

/// <summary>Thread-safe in-memory implementation of <see cref="IThemeStore"/>.</summary>
public sealed class InMemoryThemeStore(TimeProvider? clock = null, ThemeDefaultsOptions? defaultsOptions = null) : IThemeStore
{
	private readonly TimeProvider time = clock ?? TimeProvider.System;
	private readonly Lock sync = new();
	private readonly HashSet<string> seededOwners = new(StringComparer.Ordinal);
	private readonly Dictionary<Guid, ThemeDefinitionRecord> themes = [];
	private readonly Dictionary<Guid, BackgroundAssetRecord> backgrounds = [];
	private readonly Dictionary<Guid, CanvasScriptRecord> scripts = [];

	public Task EnsureSeededAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
		}

		return Task.CompletedTask;
	}

	private void EnsureSeededLocked(string ownerId)
	{
		if (!seededOwners.Add(ownerId))
		{
			return;
		}

		var now = time.GetUtcNow();
		foreach (var script in ThemeDefaults.CreateDefaultScripts(ownerId, now))
		{
			if (!scripts.Values.Any(existing =>
				string.Equals(existing.OwnerId, ownerId, StringComparison.Ordinal)
				&& string.Equals(existing.Slug, script.Slug, StringComparison.Ordinal)))
			{
				scripts[script.Id] = script;
			}
		}

		if (!themes.Values.Any(existing => string.Equals(existing.OwnerId, ownerId, StringComparison.Ordinal)))
		{
			var ownerScriptsBySlug = scripts.Values
				.Where(script => string.Equals(script.OwnerId, ownerId, StringComparison.Ordinal))
				.ToDictionary(script => script.Slug, script => script.Id, StringComparer.Ordinal);
			var targetScriptSlug = defaultsOptions?.DefaultCanvasScriptSlug;
			if (defaultsOptions is null)
			{
				targetScriptSlug = ThemeDefaults.DefaultCanvasScriptSlug;
			}

			Guid? defaultCanvasScriptId = !string.IsNullOrWhiteSpace(targetScriptSlug)
				&& ownerScriptsBySlug.TryGetValue(targetScriptSlug.Trim(), out var matchedScriptId)
					? matchedScriptId
					: null;
			foreach (var theme in ThemeDefaults.CreateDefaultThemes(ownerId, now, defaultCanvasScriptId, defaultsOptions, ownerScriptsBySlug))
			{
				themes[theme.Id] = theme;
			}
		}
	}

	public Task<ThemeDefinitionRecord?> GetActiveThemeAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			var active = themes.Values
				.Where(theme => string.Equals(theme.OwnerId, normalizedOwner, StringComparison.Ordinal))
				.OrderByDescending(theme => theme.IsActive)
				.ThenBy(theme => theme.CreatedAt)
				.FirstOrDefault();
			return Task.FromResult(active);
		}
	}

	public Task<IReadOnlyList<ThemeDefinitionRecord>> ListThemesAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			IReadOnlyList<ThemeDefinitionRecord> list = themes.Values
				.Where(theme => string.Equals(theme.OwnerId, normalizedOwner, StringComparison.Ordinal))
				.OrderByDescending(theme => theme.IsSystem)
				.ThenBy(theme => theme.Name, StringComparer.OrdinalIgnoreCase)
				.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<ThemeDefinitionRecord?> GetThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			return Task.FromResult(
				themes.TryGetValue(id, out var existing) && string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal)
					? existing
					: null);
		}
	}

	public Task<ThemeDefinitionRecord> CreateThemeAsync(string ownerId, ThemeUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		if (string.IsNullOrWhiteSpace(input.Name))
		{
			throw new ThemeValidationException("Theme name is required.");
		}

		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			var now = time.GetUtcNow();
			var id = Guid.NewGuid();
			var baseSlug = ThemeDefaults.Slugify(input.Name);
			if (string.IsNullOrWhiteSpace(baseSlug))
			{
				baseSlug = $"theme-{id:N}"[..16];
			}

			var slug = baseSlug;
			var suffix = 2;
			while (themes.Values.Any(theme =>
				string.Equals(theme.OwnerId, normalizedOwner, StringComparison.Ordinal)
				&& string.Equals(theme.Slug, slug, StringComparison.Ordinal)))
			{
				slug = $"{baseSlug}-{suffix++}";
			}

			var record = new ThemeDefinitionRecord(
				Id: id,
				OwnerId: normalizedOwner,
				Name: input.Name.Trim(),
				Slug: slug,
				BaseMode: ThemeDefaults.SanitizeBaseMode(input.BaseMode),
				IsSystem: false,
				IsActive: false,
				TokensJson: JsonSerializer.Serialize(ThemeDefaults.SanitizeTokens(input.Tokens)),
				BackgroundMode: ThemeDefaults.SanitizeBackgroundMode(input.BackgroundMode),
				BackgroundImageId: input.BackgroundImageId,
				CanvasScriptId: input.CanvasScriptId,
				BackgroundOpacity: ThemeDefaults.ClampBackgroundOpacity(input.BackgroundOpacity),
				BackgroundBlurPx: ThemeDefaults.ClampBackgroundBlurPx(input.BackgroundBlurPx),
				SurfaceOpacity: ThemeDefaults.ClampSurfaceOpacity(input.SurfaceOpacity),
				SurfaceBlurPx: ThemeDefaults.ClampSurfaceBlurPx(input.SurfaceBlurPx),
				CreatedAt: now,
				UpdatedAt: now,
				CanvasScriptParamsJson: JsonSerializer.Serialize(ThemeDefaults.SanitizeCanvasScriptParams(input.CanvasScriptParams)),
				BackgroundImageFit: ThemeDefaults.SanitizeBackgroundImageFit(input.BackgroundImageFit),
				BackgroundImageCropJson: ThemeDefaults.SerializeBackgroundImageCrop(input.BackgroundImageCrop));
			themes[id] = record;
			return Task.FromResult(record);
		}
	}

	public Task<ThemeDefinitionRecord?> UpdateThemeAsync(string ownerId, Guid id, ThemeUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			if (!themes.TryGetValue(id, out var existing) || !string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal))
			{
				return Task.FromResult<ThemeDefinitionRecord?>(null);
			}

			var canvasScriptParamsJson = input.CanvasScriptParams is not null
				? JsonSerializer.Serialize(ThemeDefaults.SanitizeCanvasScriptParams(input.CanvasScriptParams))
				: (input.CanvasScriptId == existing.CanvasScriptId ? existing.CanvasScriptParamsJson : "{}");
			var (backgroundImageFit, backgroundImageCropJson) = ThemeDefaults.ResolveBackgroundImageLayout(input, existing);

			var updated = existing with
			{
				BackgroundImageFit = backgroundImageFit,
				BackgroundImageCropJson = backgroundImageCropJson,
				Name = string.IsNullOrWhiteSpace(input.Name) ? existing.Name : input.Name.Trim(),
				BaseMode = ThemeDefaults.SanitizeBaseMode(input.BaseMode),
				TokensJson = JsonSerializer.Serialize(ThemeDefaults.SanitizeTokens(input.Tokens)),
				BackgroundMode = ThemeDefaults.SanitizeBackgroundMode(input.BackgroundMode),
				BackgroundImageId = input.BackgroundImageId,
				CanvasScriptId = input.CanvasScriptId,
				CanvasScriptParamsJson = canvasScriptParamsJson,
				BackgroundOpacity = ThemeDefaults.ClampBackgroundOpacity(input.BackgroundOpacity),
				BackgroundBlurPx = ThemeDefaults.ClampBackgroundBlurPx(input.BackgroundBlurPx),
				SurfaceOpacity = ThemeDefaults.ClampSurfaceOpacity(input.SurfaceOpacity),
				SurfaceBlurPx = ThemeDefaults.ClampSurfaceBlurPx(input.SurfaceBlurPx),
				UpdatedAt = time.GetUtcNow(),
			};
			themes[id] = updated;
			return Task.FromResult<ThemeDefinitionRecord?>(updated);
		}
	}

	public Task<ThemeDefinitionRecord?> ActivateThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			if (!themes.TryGetValue(id, out var target) || !string.Equals(target.OwnerId, normalizedOwner, StringComparison.Ordinal))
			{
				return Task.FromResult<ThemeDefinitionRecord?>(null);
			}

			foreach (var key in themes.Keys.ToList())
			{
				if (string.Equals(themes[key].OwnerId, normalizedOwner, StringComparison.Ordinal))
				{
					themes[key] = themes[key] with { IsActive = key == id };
				}
			}

			return Task.FromResult<ThemeDefinitionRecord?>(themes[id]);
		}
	}

	public Task<ThemeDeleteOutcome> DeleteThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			if (!themes.TryGetValue(id, out var existing) || !string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal))
			{
				return Task.FromResult(ThemeDeleteOutcome.NotFound);
			}

			if (existing.IsSystem)
			{
				return Task.FromResult(ThemeDeleteOutcome.SystemProtected);
			}

			themes.Remove(id);
			if (existing.IsActive)
			{
				var fallback = themes.Values
					.Where(theme => string.Equals(theme.OwnerId, normalizedOwner, StringComparison.Ordinal))
					.OrderByDescending(theme => string.Equals(theme.Slug, "dark", StringComparison.Ordinal))
					.ThenByDescending(theme => theme.IsSystem)
					.ThenBy(theme => theme.CreatedAt)
					.FirstOrDefault();
				if (fallback is not null)
				{
					themes[fallback.Id] = fallback with { IsActive = true };
				}
			}

			return Task.FromResult(ThemeDeleteOutcome.Deleted);
		}
	}

	public Task<IReadOnlyList<BackgroundAssetRecord>> ListBackgroundsAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			IReadOnlyList<BackgroundAssetRecord> list = backgrounds.Values
				.Where(asset => string.Equals(asset.OwnerId, normalizedOwner, StringComparison.Ordinal))
				.OrderByDescending(asset => asset.CreatedAt)
				.Select(asset => asset with { Data = null })
				.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<BackgroundAssetRecord?> GetBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			return Task.FromResult(
				backgrounds.TryGetValue(id, out var existing) && string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal)
					? existing with { Data = existing.Data?.ToArray() }
					: null);
		}
	}

	public Task<BackgroundAssetRecord> CreateBackgroundAsync(string ownerId, BackgroundAssetRecord asset, CancellationToken cancellationToken = default)
	{
		var validated = ThemeDefaults.ValidateBackgroundAsset(ownerId, asset);
		var stored = validated with { Data = validated.Data!.ToArray() };
		lock (sync)
		{
			backgrounds[stored.Id] = stored;
			return Task.FromResult(stored with { Data = stored.Data.ToArray() });
		}
	}

	public Task<BackgroundAssetRecord?> DeleteBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			if (!backgrounds.TryGetValue(id, out var existing) || !string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal))
			{
				return Task.FromResult<BackgroundAssetRecord?>(null);
			}

			backgrounds.Remove(id);
			var now = time.GetUtcNow();
			foreach (var key in themes.Keys.ToList())
			{
				var theme = themes[key];
				if (string.Equals(theme.OwnerId, normalizedOwner, StringComparison.Ordinal) && theme.BackgroundImageId == id)
				{
					themes[key] = theme with
					{
						BackgroundImageId = null,
						BackgroundImageCropJson = null,
						BackgroundMode = theme.BackgroundMode switch
						{
							"image" => "none",
							"image-canvas" => "canvas",
							var mode => mode,
						},
						UpdatedAt = now,
					};
				}
			}

			return Task.FromResult<BackgroundAssetRecord?>(existing with { Data = null });
		}
	}

	public Task<IReadOnlyList<CanvasScriptRecord>> ListCanvasScriptsAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			IReadOnlyList<CanvasScriptRecord> list = scripts.Values
				.Where(script => string.Equals(script.OwnerId, normalizedOwner, StringComparison.Ordinal))
				.OrderByDescending(script => script.IsSystem)
				.ThenBy(script => script.Name, StringComparer.OrdinalIgnoreCase)
				.Select(script => script with { SourceTs = string.Empty })
				.ToList();
			return Task.FromResult(list);
		}
	}

	public Task<CanvasScriptRecord?> GetCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			return Task.FromResult(
				scripts.TryGetValue(id, out var existing) && string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal)
					? existing
					: null);
		}
	}

	public Task<CanvasScriptRecord> CreateCanvasScriptAsync(string ownerId, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		if (string.IsNullOrWhiteSpace(input.Name))
		{
			throw new ThemeValidationException("Script name is required.");
		}

		var sourceTs = ThemeDefaults.ValidateCanvasScriptSource(input.SourceTs);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			var now = time.GetUtcNow();
			var id = Guid.NewGuid();
			var baseSlug = ThemeDefaults.Slugify(input.Name);
			if (string.IsNullOrWhiteSpace(baseSlug))
			{
				baseSlug = $"script-{id:N}"[..16];
			}

			var slug = baseSlug;
			var suffix = 2;
			while (scripts.Values.Any(script =>
				string.Equals(script.OwnerId, normalizedOwner, StringComparison.Ordinal)
				&& string.Equals(script.Slug, slug, StringComparison.Ordinal)))
			{
				slug = $"{baseSlug}-{suffix++}";
			}

			var record = new CanvasScriptRecord(
				Id: id,
				OwnerId: normalizedOwner,
				Name: input.Name.Trim(),
				Slug: slug,
				Description: input.Description?.Trim() ?? "",
				SourceTs: sourceTs,
				IsSystem: false,
				CreatedAt: now,
				UpdatedAt: now);
			scripts[id] = record;
			return Task.FromResult(record);
		}
	}

	public Task<CanvasScriptRecord?> UpdateCanvasScriptAsync(string ownerId, Guid id, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		var sourceTs = ThemeDefaults.ValidateCanvasScriptSource(input.SourceTs);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			if (!scripts.TryGetValue(id, out var existing) || !string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal))
			{
				return Task.FromResult<CanvasScriptRecord?>(null);
			}

			if (existing.IsSystem)
			{
				throw new ThemeValidationException("Built-in canvas scripts are read-only. Create a copy to customize them.");
			}

			var updated = existing with
			{
				Name = string.IsNullOrWhiteSpace(input.Name) ? existing.Name : input.Name.Trim(),
				Description = input.Description is not null ? input.Description.Trim() : existing.Description,
				SourceTs = sourceTs,
				UpdatedAt = time.GetUtcNow(),
			};
			scripts[id] = updated;
			return Task.FromResult<CanvasScriptRecord?>(updated);
		}
	}

	public Task<ThemeDeleteOutcome> DeleteCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		lock (sync)
		{
			EnsureSeededLocked(normalizedOwner);
			if (!scripts.TryGetValue(id, out var existing) || !string.Equals(existing.OwnerId, normalizedOwner, StringComparison.Ordinal))
			{
				return Task.FromResult(ThemeDeleteOutcome.NotFound);
			}

			if (existing.IsSystem)
			{
				return Task.FromResult(ThemeDeleteOutcome.SystemProtected);
			}

			scripts.Remove(id);
			var now = time.GetUtcNow();
			foreach (var key in themes.Keys.ToList())
			{
				var theme = themes[key];
				if (string.Equals(theme.OwnerId, normalizedOwner, StringComparison.Ordinal) && theme.CanvasScriptId == id)
				{
					themes[key] = theme with
					{
						CanvasScriptId = null,
						CanvasScriptParamsJson = "{}",
						BackgroundMode = theme.BackgroundMode switch
						{
							"canvas" => "none",
							"image-canvas" => "image",
							var mode => mode,
						},
						UpdatedAt = now,
					};
				}
			}

			return Task.FromResult(ThemeDeleteOutcome.Deleted);
		}
	}
}
