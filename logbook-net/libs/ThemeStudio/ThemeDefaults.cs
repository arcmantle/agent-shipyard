using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string DefaultCanvasScriptSlug = "constellation-mesh";

	public const string AuroraDriftSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Export `parameters`, `render(frame)` and optionally `setup(api)`, `resize(api)`, `onParamsChange(api)`, and `saveState()`.

		export const parameters: QuartermasterCanvasParameters = {
		  orbCount: { type: 'number', label: 'Orb Count', default: 6, min: 2, max: 12, step: 1 },
		  speed: { type: 'number', label: 'Drift Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  intensity: { type: 'number', label: 'Glow Intensity', default: 1, min: 0.3, max: 2, step: 0.1 },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
		};

		interface Orb {
		  x: number;
		  y: number;
		  vx: number;
		  vy: number;
		  radius: number;
		  hueShift: number;
		}

		interface SavedAuroraState {
		  width: number;
		  height: number;
		  orbs: [number, number, number, number, number, number][];
		}

		const orbs: Orb[] = [];
		let lastW = 1;
		let lastH = 1;

		function round(value: number, scale: number): number {
		  return Math.round(value * scale) / scale;
		}

		function createOrb(width: number, height: number, index: number): Orb {
		  return {
		    x: Math.random() * width,
		    y: Math.random() * height,
		    vx: (Math.random() - 0.5) * 28,
		    vy: (Math.random() - 0.5) * 24,
		    radius: Math.max(width, height) * (0.22 + Math.random() * 0.16),
		    hueShift: index * 42,
		  };
		}

		function adjustOrbCount(width: number, height: number, targetCount: number): void {
		  const target = Math.max(2, Math.min(12, Math.round(targetCount)));
		  while (orbs.length < target) {
		    orbs.push(createOrb(width, height, orbs.length));
		  }
		  if (orbs.length > target) {
		    orbs.length = target;
		  }
		}

		function scaleOrbs(prevW: number, prevH: number, width: number, height: number): void {
		  const sx = width / Math.max(1, prevW);
		  const sy = height / Math.max(1, prevH);
		  const sr = Math.max(width, height) / Math.max(1, Math.max(prevW, prevH));
		  for (let i = 0; i < orbs.length; i++) {
		    const o = orbs[i];
		    o.x *= sx;
		    o.y *= sy;
		    o.radius *= sr;
		  }
		}

		export function setup(api: QuartermasterCanvasSetupApi<SavedAuroraState>): void {
		  orbs.length = 0;
		  lastW = api.width;
		  lastH = api.height;
		  const targetCount = Number(api.params.orbCount ?? 6);

		  const saved = api.savedState;
		  if (
		    saved
		    && typeof saved === 'object'
		    && typeof saved.width === 'number'
		    && Number.isFinite(saved.width)
		    && saved.width > 0
		    && typeof saved.height === 'number'
		    && Number.isFinite(saved.height)
		    && saved.height > 0
		    && Array.isArray(saved.orbs)
		  ) {
		    for (let i = 0; i < saved.orbs.length && orbs.length < 12; i++) {
		      const item = saved.orbs[i];
		      if (
		        Array.isArray(item)
		        && item.length >= 6
		        && item.slice(0, 6).every((n) => typeof n === 'number' && Number.isFinite(n))
		        && item[4] > 0
		      ) {
		        orbs.push({
		          x: item[0],
		          y: item[1],
		          vx: item[2],
		          vy: item[3],
		          radius: item[4],
		          hueShift: item[5],
		        });
		      }
		    }
		    if (orbs.length > 0) {
		      if (saved.width !== api.width || saved.height !== api.height) {
		        scaleOrbs(saved.width, saved.height, api.width, api.height);
		      }
		      adjustOrbCount(api.width, api.height, targetCount);
		      return;
		    }
		  }

		  adjustOrbCount(api.width, api.height, targetCount);
		}

		export function onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
		  adjustOrbCount(api.width, api.height, Number(api.params.orbCount ?? 6));
		}

		export function resize(api: QuartermasterCanvasResizeApi): void {
		  scaleOrbs(api.previousWidth, api.previousHeight, api.width, api.height);
		  lastW = api.width;
		  lastH = api.height;
		}

		export function saveState(): SavedAuroraState {
		  return {
		    width: lastW,
		    height: lastH,
		    orbs: orbs.map((o) => [
		      round(o.x, 10),
		      round(o.y, 10),
		      round(o.vx, 100),
		      round(o.vy, 100),
		      round(o.radius, 10),
		      o.hueShift,
		    ]),
		  };
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  const { ctx, width, height, dt, theme, pointer, params } = frame;
		  lastW = width;
		  lastH = height;
		  ctx.clearRect(0, 0, width, height);

		  const speed = Number(params.speed ?? 1);
		  const intensity = Number(params.intensity ?? 1);
		  const mouseEnabled = params.mouseInteraction !== false;
		  const accent = theme.accent || '#d6ad4f';
		  const isDark = theme.baseMode === 'dark';
		  ctx.globalCompositeOperation = isDark ? 'lighter' : 'multiply';

		  for (let i = 0; i < orbs.length; i++) {
		    const o = orbs[i];
		    o.x += o.vx * dt * speed;
		    o.y += o.vy * dt * speed;

		    if (mouseEnabled && pointer.active) {
		      o.x += (pointer.x - o.x) * 0.08 * dt * speed;
		      o.y += (pointer.y - o.y) * 0.08 * dt * speed;
		    }

		    if (o.x < -o.radius) o.x = width + o.radius;
		    if (o.x > width + o.radius) o.x = -o.radius;
		    if (o.y < -o.radius) o.y = height + o.radius;
		    if (o.y > height + o.radius) o.y = -o.radius;

		    const grad = ctx.createRadialGradient(o.x, o.y, 0, o.x, o.y, o.radius);
		    if (i % 2 === 0) {
		      ctx.globalAlpha = Math.min(1, (isDark ? 0.27 : 0.15) * intensity);
		      grad.addColorStop(0, accent);
		      grad.addColorStop(1, 'transparent');
		    } else {
		      ctx.globalAlpha = Math.min(1, (isDark ? 0.22 : 0.13) * intensity);
		      grad.addColorStop(0, isDark ? '#b9d77a' : '#c9a227');
		      grad.addColorStop(1, 'transparent');
		    }

		    ctx.fillStyle = grad;
		    ctx.beginPath();
		    ctx.arc(o.x, o.y, o.radius, 0, Math.PI * 2);
		    ctx.fill();
		  }

		  ctx.globalAlpha = 1;
		  ctx.globalCompositeOperation = 'source-over';
		}
		""";

	public const string ConstellationMeshSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		export const parameters: QuartermasterCanvasParameters = {
		  density: { type: 'number', label: 'Star Density', default: 1, min: 0.4, max: 1.8, step: 0.1 },
		  speed: { type: 'number', label: 'Drift Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  linkDistance: { type: 'number', label: 'Link Distance', default: 145, min: 60, max: 260, step: 5 },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
		};

		interface Star {
		  x: number;
		  y: number;
		  vx: number;
		  vy: number;
		  size: number;
		}

		interface SavedMeshState {
		  width: number;
		  height: number;
		  stars: [number, number, number, number, number][];
		}

		const stars: Star[] = [];
		let lastW = 1;
		let lastH = 1;

		function round(value: number, scale: number): number {
		  return Math.round(value * scale) / scale;
		}

		function targetStarCount(width: number, height: number, density: number): number {
		  const base = Math.min(95, Math.max(40, Math.floor((width * height) / 18000)));
		  return Math.min(160, Math.max(16, Math.round(base * density)));
		}

		function createStar(width: number, height: number): Star {
		  return {
		    x: Math.random() * width,
		    y: Math.random() * height,
		    vx: (Math.random() - 0.5) * 22,
		    vy: (Math.random() - 0.5) * 22,
		    size: 1.2 + Math.random() * 1.8,
		  };
		}

		function scaleStars(prevW: number, prevH: number, width: number, height: number): void {
		  const sx = width / Math.max(1, prevW);
		  const sy = height / Math.max(1, prevH);
		  for (let i = 0; i < stars.length; i++) {
		    const s = stars[i];
		    s.x = Math.min(width, Math.max(0, s.x * sx));
		    s.y = Math.min(height, Math.max(0, s.y * sy));
		  }
		}

		function adjustStarCount(width: number, height: number, density: number): void {
		  const target = targetStarCount(width, height, density);
		  while (stars.length < target) {
		    stars.push(createStar(width, height));
		  }
		  if (stars.length > target) {
		    stars.length = target;
		  }
		}

		export function setup(api: QuartermasterCanvasSetupApi<SavedMeshState>): void {
		  stars.length = 0;
		  lastW = api.width;
		  lastH = api.height;
		  const density = Number(api.params.density ?? 1);

		  const saved = api.savedState;
		  if (
		    saved
		    && typeof saved === 'object'
		    && typeof saved.width === 'number'
		    && Number.isFinite(saved.width)
		    && saved.width > 0
		    && typeof saved.height === 'number'
		    && Number.isFinite(saved.height)
		    && saved.height > 0
		    && Array.isArray(saved.stars)
		  ) {
		    for (let i = 0; i < saved.stars.length && stars.length < 160; i++) {
		      const item = saved.stars[i];
		      if (
		        Array.isArray(item)
		        && item.length >= 5
		        && item.slice(0, 5).every((n) => typeof n === 'number' && Number.isFinite(n))
		        && item[4] > 0
		      ) {
		        stars.push({
		          x: item[0],
		          y: item[1],
		          vx: item[2],
		          vy: item[3],
		          size: item[4],
		        });
		      }
		    }
		    if (stars.length > 0) {
		      if (saved.width !== api.width || saved.height !== api.height) {
		        scaleStars(saved.width, saved.height, api.width, api.height);
		      }
		      adjustStarCount(api.width, api.height, density);
		      return;
		    }
		  }

		  adjustStarCount(api.width, api.height, density);
		}

		export function onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
		  adjustStarCount(api.width, api.height, Number(api.params.density ?? 1));
		}

		export function resize(api: QuartermasterCanvasResizeApi): void {
		  scaleStars(api.previousWidth, api.previousHeight, api.width, api.height);
		  adjustStarCount(api.width, api.height, Number(api.params.density ?? 1));
		  lastW = api.width;
		  lastH = api.height;
		}

		export function saveState(): SavedMeshState {
		  return {
		    width: lastW,
		    height: lastH,
		    stars: stars.map((s) => [
		      round(s.x, 10),
		      round(s.y, 10),
		      round(s.vx, 100),
		      round(s.vy, 100),
		      round(s.size, 100),
		    ]),
		  };
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  const { ctx, width, height, dt, theme, pointer, params } = frame;
		  lastW = width;
		  lastH = height;
		  ctx.clearRect(0, 0, width, height);

		  const speed = Number(params.speed ?? 1);
		  const maxDist = Number(params.linkDistance ?? 145);
		  const mouseEnabled = params.mouseInteraction !== false;
		  const accent = theme.accent || '#d6ad4f';
		  const isDark = theme.baseMode === 'dark';
		  const dotColor = isDark ? 'rgba(241,245,249,0.55)' : 'rgba(15,23,42,0.35)';

		  for (const s of stars) {
		    s.x += s.vx * dt * speed;
		    s.y += s.vy * dt * speed;
		    if (s.x < 0) {
		      s.x = 0;
		      s.vx = Math.abs(s.vx);
		    } else if (s.x > width) {
		      s.x = width;
		      s.vx = -Math.abs(s.vx);
		    }
		    if (s.y < 0) {
		      s.y = 0;
		      s.vy = Math.abs(s.vy);
		    } else if (s.y > height) {
		      s.y = height;
		      s.vy = -Math.abs(s.vy);
		    }
		  }

		  for (let i = 0; i < stars.length; i++) {
		    const a = stars[i];
		    for (let j = i + 1; j < stars.length; j++) {
		      const b = stars[j];
		      const d = Math.hypot(a.x - b.x, a.y - b.y);
		      if (d < maxDist) {
		        ctx.strokeStyle = isDark
		          ? `rgba(148,163,184,${(1 - d / maxDist) * 0.25})`
		          : `rgba(100,116,139,${(1 - d / maxDist) * 0.2})`;
		        ctx.lineWidth = 1;
		        ctx.beginPath();
		        ctx.moveTo(a.x, a.y);
		        ctx.lineTo(b.x, b.y);
		        ctx.stroke();
		      }
		    }

		    if (mouseEnabled && pointer.active) {
		      const pd = Math.hypot(a.x - pointer.x, a.y - pointer.y);
		      if (pd < 180) {
		        ctx.strokeStyle = accent;
		        ctx.globalAlpha = (1 - pd / 180) * 0.55;
		        ctx.beginPath();
		        ctx.moveTo(a.x, a.y);
		        ctx.lineTo(pointer.x, pointer.y);
		        ctx.stroke();
		        ctx.globalAlpha = 1;
		      }
		    }

		    ctx.fillStyle = dotColor;
		    ctx.beginPath();
		    ctx.arc(a.x, a.y, a.size, 0, Math.PI * 2);
		    ctx.fill();
		  }
		}
		""";

	public const string QuartermasterDarkTokensJson = """
		{
		  "--bg-canvas": "#0f141d",
		  "--bg-surface": "#1b2433",
		  "--bg-elevated": "#243145",
		  "--bg-hover": "#2e3d55",
		  "--bg-active": "#1b314e",
		  "--border-subtle": "#202b3c",
		  "--border-strong": "#4d6280",
		  "--text-primary": "#edf2f8",
		  "--text-secondary": "#9aaac0",
		  "--text-muted": "#7b8ea9",
		  "--accent": "#d6ad4f",
		  "--accent-soft": "rgba(214, 173, 79, 0.16)",
		  "--accent-hover": "#e8c46a",
		  "--success": "#6ee7a8",
		  "--warning": "#f3cb74",
		  "--danger": "#ff9b91"
		}
		""";

	public const string QuartermasterLightTokensJson = """
		{
		  "--bg-canvas": "#f0f4f9",
		  "--bg-surface": "#ffffff",
		  "--bg-elevated": "#f6f9fc",
		  "--bg-hover": "#e8eff8",
		  "--bg-active": "#e2edfc",
		  "--border-subtle": "#dfe7f1",
		  "--border-strong": "#94a7c0",
		  "--text-primary": "#0f1c2e",
		  "--text-secondary": "#465870",
		  "--text-muted": "#556882",
		  "--accent": "#8a6410",
		  "--accent-soft": "rgba(138, 100, 16, 0.14)",
		  "--accent-hover": "#755309",
		  "--success": "#186342",
		  "--warning": "#85550e",
		  "--danger": "#b42b2b"
		}
		""";

	public static IReadOnlyList<CanvasScriptRecord> CreateDefaultScripts(string ownerId, DateTimeOffset now)
	{
		var normalizedOwner = NormalizeOwnerId(ownerId);
		return
		[
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Aurora Drift",
				Slug: "aurora-drift",
				Description: "Luminous slow-drifting aurora orbs tinted by the active theme accent.",
				SourceTs: AuroraDriftSourceTs,
				IsSystem: true,
				CreatedAt: now,
				UpdatedAt: now),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Constellation Mesh",
				Slug: DefaultCanvasScriptSlug,
				Description: "Interactive floating particle constellation that responds subtly to pointer motion.",
				SourceTs: ConstellationMeshSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(1),
				UpdatedAt: now.AddMilliseconds(1)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Curl Flow Ribbons",
				Slug: CurlFlowRibbonsSlug,
				Description: "Silky curl-noise light ribbons drifting slowly along a laminar wind field that parts gently around the pointer.",
				SourceTs: CurlFlowRibbonsSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(2),
				UpdatedAt: now.AddMilliseconds(2)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Liquid Silk",
				Slug: LiquidSilkSlug,
				Description: "Slow-folding domain-warped fluid currents tinted smoothly by the active theme palette.",
				SourceTs: LiquidSilkSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(3),
				UpdatedAt: now.AddMilliseconds(3)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Milky Way Constellations",
				Slug: MilkyWayConstellationsSlug,
				Description: "Real Milky Way and famous night-sky constellations with accurate star patterns, subtle galactic drift, and interactive pointer highlights.",
				SourceTs: MilkyWayConstellationsSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(4),
				UpdatedAt: now.AddMilliseconds(4)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Ocean Caustics",
				Slug: OceanCausticsSlug,
				Description: "Slow, shimmering underwater caustic light webs with parallax swell drift and gentle pointer ripples.",
				SourceTs: OceanCausticsSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(5),
				UpdatedAt: now.AddMilliseconds(5)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Topographic Contours",
				Slug: TopographicContoursSlug,
				Description: "Living nautical elevation contour lines drifting smoothly over shaded terrain bands with subtle pointer swells.",
				SourceTs: TopographicContoursSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(6),
				UpdatedAt: now.AddMilliseconds(6)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Voronoi Glass",
				Slug: VoronoiGlassSlug,
				Description: "Large, slow-drifting translucent crystal glass cells with glowing edges and soft faceted shading.",
				SourceTs: VoronoiGlassSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(7),
				UpdatedAt: now.AddMilliseconds(7)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Slime Simulation",
				Slug: SlimeSimulationSlug,
				Description: "GPU-accelerated emerald-green Physarum slime mold simulation weaving thin branching networks that continuously migrate toward a relocating food source.",
				SourceTs: SlimeSimulationSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(8),
				UpdatedAt: now.AddMilliseconds(8)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Solar System",
				Slug: SolarSystemSlug,
				Description: "Top-down heliocentric Solar System with elliptical Keplerian planet orbits, orbiting moons, Saturn's rings, asteroid belts, and interactive planet inspection.",
				SourceTs: SolarSystemSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(9),
				UpdatedAt: now.AddMilliseconds(9)),
		];
	}

	public static IReadOnlyList<ThemeDefinitionRecord> CreateDefaultThemes(
		string ownerId,
		DateTimeOffset now,
		Guid? defaultCanvasScriptId = null)
	{
		var normalizedOwner = NormalizeOwnerId(ownerId);
		var backgroundMode = defaultCanvasScriptId is not null ? "canvas" : "none";
		return
		[
			new ThemeDefinitionRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Quartermaster Dark",
				Slug: "dark",
				BaseMode: "dark",
				IsSystem: true,
				IsActive: true,
				TokensJson: QuartermasterDarkTokensJson,
				BackgroundMode: backgroundMode,
				BackgroundImageId: null,
				CanvasScriptId: defaultCanvasScriptId,
				BackgroundOpacity: 0.85,
				BackgroundBlurPx: 0,
				SurfaceOpacity: 0.74,
				SurfaceBlurPx: 14,
				CreatedAt: now,
				UpdatedAt: now),
			new ThemeDefinitionRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Quartermaster Light",
				Slug: "light",
				BaseMode: "light",
				IsSystem: true,
				IsActive: false,
				TokensJson: QuartermasterLightTokensJson,
				BackgroundMode: backgroundMode,
				BackgroundImageId: null,
				CanvasScriptId: defaultCanvasScriptId,
				BackgroundOpacity: 0.75,
				BackgroundBlurPx: 0,
				SurfaceOpacity: 0.78,
				SurfaceBlurPx: 14,
				CreatedAt: now.AddMilliseconds(1),
				UpdatedAt: now.AddMilliseconds(1)),
		];
	}

	public static string NormalizeOwnerId(string? ownerId)
	{
		var normalized = ownerId?.Trim() ?? "";
		if (normalized.Length == 0 || normalized.Length > ThemeLimits.MaxOwnerIdLength)
		{
			throw new ThemeValidationException($"Owner ID must be between 1 and {ThemeLimits.MaxOwnerIdLength} characters.");
		}

		return normalized;
	}

	public static BackgroundAssetRecord ValidateBackgroundAsset(string ownerId, BackgroundAssetRecord asset)
	{
		ArgumentNullException.ThrowIfNull(asset);
		var normalizedOwner = NormalizeOwnerId(ownerId);
		var data = asset.Data;
		if (data is null || data.Length == 0)
		{
			throw new ThemeValidationException("Background image data is required.");
		}

		if (data.Length > ThemeLimits.MaxBackgroundImageBytes || asset.SizeBytes > ThemeLimits.MaxBackgroundImageBytes)
		{
			throw new ThemeValidationException("Image exceeds maximum allowed size (5 MB).");
		}

		if (asset.SizeBytes <= 0)
		{
			throw new ThemeValidationException("Background image size must be greater than zero.");
		}

		var mediaType = NormalizeMediaType(asset.ContentType);
		if (!ThemeLimits.AllowedImageTypes.TryGetValue(mediaType, out var extension))
		{
			throw new ThemeValidationException("Unsupported image format. Use PNG, JPEG, WebP, GIF, or AVIF.");
		}

		var fileName = Path.GetFileName(asset.FileName ?? "");
		if (string.IsNullOrWhiteSpace(fileName))
		{
			fileName = $"background-{asset.Id:N}";
		}

		var storedFileName = string.IsNullOrWhiteSpace(asset.StoredFileName)
			? $"{asset.Id:N}{extension}"
			: Path.GetFileName(asset.StoredFileName);

		return asset with
		{
			OwnerId = normalizedOwner,
			FileName = fileName,
			StoredFileName = storedFileName,
			ContentType = mediaType,
			SizeBytes = data.Length,
		};
	}

	public static string NormalizeMediaType(string? contentType)
	{
		if (string.IsNullOrWhiteSpace(contentType))
		{
			return "";
		}

		var semicolon = contentType.IndexOf(';', StringComparison.Ordinal);
		var raw = semicolon >= 0 ? contentType[..semicolon] : contentType;
		return raw.Trim().ToLowerInvariant();
	}

	public static string ValidateCanvasScriptSource(string? sourceTs)
	{
		var source = sourceTs ?? "";
		if (Encoding.UTF8.GetByteCount(source) > ThemeLimits.MaxCanvasScriptBytes)
		{
			throw new ThemeValidationException("Script exceeds 512 KB limit.");
		}

		return source;
	}

	public static Dictionary<string, string> ParseTokens(string json)
	{
		try
		{
			return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>(StringComparer.Ordinal);
		}
		catch (JsonException)
		{
			return new Dictionary<string, string>(StringComparer.Ordinal);
		}
	}

	public static Dictionary<string, string> SanitizeTokens(Dictionary<string, string>? tokens)
	{
		var clean = new Dictionary<string, string>(StringComparer.Ordinal);
		if (tokens is null)
		{
			return clean;
		}

		foreach (var (key, value) in tokens)
		{
			if (key.StartsWith("--", StringComparison.Ordinal)
				&& key.Length <= 64
				&& !string.IsNullOrWhiteSpace(value)
				&& value.Length <= 120)
			{
				clean[key.Trim()] = value.Trim();
			}
		}

		return clean;
	}

	public static Dictionary<string, object> SanitizeCanvasScriptParams(Dictionary<string, JsonElement>? raw)
	{
		var clean = new Dictionary<string, object>(StringComparer.Ordinal);
		if (raw is null)
		{
			return clean;
		}

		foreach (var (rawKey, value) in raw)
		{
			if (clean.Count >= 64)
			{
				break;
			}

			var key = (rawKey ?? "").Trim();
			if (key.Length == 0 || key.Length > 64)
			{
				continue;
			}

			switch (value.ValueKind)
			{
				case JsonValueKind.True:
					clean[key] = true;
					break;
				case JsonValueKind.False:
					clean[key] = false;
					break;
				case JsonValueKind.Number:
					if (value.TryGetDouble(out var number) && double.IsFinite(number))
					{
						clean[key] = number;
					}
					break;
				case JsonValueKind.String:
					var text = value.GetString();
					if (text is not null && text.Length <= 500)
					{
						clean[key] = text;
					}
					break;
			}
		}

		return clean;
	}

	public static Dictionary<string, object> ParseCanvasScriptParams(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return new Dictionary<string, object>(StringComparer.Ordinal);
		}

		try
		{
			var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
			return SanitizeCanvasScriptParams(raw);
		}
		catch (JsonException)
		{
			return new Dictionary<string, object>(StringComparer.Ordinal);
		}
	}

	public static string SanitizeBaseMode(string? mode) =>
		string.Equals(mode?.Trim(), "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";

	public static string SanitizeBackgroundMode(string? mode) =>
		(mode ?? "none").Trim().ToLowerInvariant() switch
		{
			"image" => "image",
			"canvas" => "canvas",
			_ => "none",
		};

	public static double ClampBackgroundOpacity(double value) =>
		double.IsFinite(value) ? Math.Clamp(value, 0.05, 1.0) : 0.85;

	public static int ClampBackgroundBlurPx(int value) => Math.Clamp(value, 0, 40);

	public static double ClampSurfaceOpacity(double value) =>
		double.IsFinite(value) ? Math.Clamp(value, 0.35, 1.0) : 0.88;

	public static int ClampSurfaceBlurPx(int value) => Math.Clamp(value, 0, 32);

	private static readonly Dictionary<string, string[]> LegacySystemScriptHashes = new(StringComparer.Ordinal)
	{
		["aurora-drift"] =
		[
			"91899c56415c61f5484903963e02bc494a46e0bdd769d84148e77a9e185ccbf8",
			"988e6ea27d523e280dae2fc0faa65b6bf597493b3260aaf0ffff416cdacffe06",
			"f056c91ca05b94cee7d48481be44aa61eea57d697f1abd96c40ddaccd63459fc",
		],
		[DefaultCanvasScriptSlug] =
		[
			"7f185faeb07812d1cf7949a80837bc480e347c06a99d64b15f812e8b0bb46fcf",
			"8c29f9a6886e053ea90b76771c6c9928ea4d6c20cdc8bfa13795d6b3d64643ce",
			"1f329dfe88c0931f63151850e078d8928de2773d2235ca6da294542404c718e9",
		],
		[CurlFlowRibbonsSlug] =
		[
			"06fd2743e69c25d0ded22a67c77979fc0cba7e68a8e17388b49559d0bbeede23",
			"6f0d93f4394f6be881b55031a42d86b0d24a43f97c952bc684e337820c36b490",
			"5609c530d465e4c48cdd17ca29b90efd7732cfc1af84cdfcc3d446122ccfddb3",
		],
		[LiquidSilkSlug] = ["9d9a70e183e437ee3af7170a27395c554c5a1b886006ad7d00c16a7e503e8f95", "9aef9067156d8abbac1c1fad3ad6a79e617dc4e7c0c00595aa512fe87520b978"],
		[MilkyWayConstellationsSlug] = ["02118ac2a6975f8bf2a382e2ea3893dc00f60a2930eea4f259679a86f1a9cdb7", "519d16faf91b3232cc3692eee3ca0582ee8533756a1e42df5cb4ef3567ecbdd6"],
		[OceanCausticsSlug] = ["37a32bfacc35f55096f78a628f2e2ea824d3f2253c872afe46735c36c22b34f4", "13a68b231aba1070cd206fa57e6f601299000b81bc776ced318a86a5968ddd12"],
		[TopographicContoursSlug] = ["00a66127d21ae4c549e9f0a34fbea14646e9f5bd7ec9b5907a6a4c59ed5c11a9", "a02bbd89d1c4976b60a08b594dc68111b6ea47cd8279e1791ad3ae76df638619"],
		[VoronoiGlassSlug] = ["885be8547a5b2a28f1165b378d8010de9308f67405fe2361c524f28a5f3db4b5", "57cd073d861a0e0e14214e86ae5bc8ceddb43d40ce5b067fb01b4820ff07b87f"],
		[SlimeSimulationSlug] = ["85569225e1427ca79609dc472bb68892715bdff499f948e6a9281b82432396a9"],
		[SolarSystemSlug] = ["3503e4e55934c3805a714035e4eb3ff11e28bdb7a00b4d8acaed476a0107e095", "402267152f392257e3255a721b18ab6ccc5a333fe8b3e2df6e42396145eda838"],
	};

private static readonly Dictionary<string, Dictionary<string, string>> LegacyAccentTokens = new(StringComparer.Ordinal)
	{
		["dark"] = new(StringComparer.Ordinal)
		{
			["--accent"] = "#2e70e5",
			["--accent-soft"] = "rgba(108, 180, 255, 0.16)",
			["--accent-hover"] = "#4285f4",
		},
		["light"] = new(StringComparer.Ordinal)
		{
			["--accent"] = "#1d58c4",
			["--accent-soft"] = "rgba(29, 88, 196, 0.14)",
			["--accent-hover"] = "#1a4db0",
		},
	};

	/// <summary>
	/// Returns the stored tokens of a built-in theme with its accent keys moved to the current defaults, or <c>null</c> when nothing changes.
	/// A key moves only when it still has the value of an earlier built-in theme, so a color that the user chose stays. Other keys are never touched.
	/// </summary>
	public static string? UpgradeLegacyAccentTokens(string slug, string tokensJson)
	{
		if (!LegacyAccentTokens.TryGetValue(slug, out var legacy))
		{
			return null;
		}

		Dictionary<string, string>? stored;
		Dictionary<string, string>? current;
		try
		{
			stored = JsonSerializer.Deserialize<Dictionary<string, string>>(tokensJson);
			current = JsonSerializer.Deserialize<Dictionary<string, string>>(slug == "dark" ? QuartermasterDarkTokensJson : QuartermasterLightTokensJson);
		}
		catch (JsonException)
		{
			return null;
		}

		if (stored is null || current is null)
		{
			return null;
		}

		var changed = false;
		foreach (var (key, legacyValue) in legacy)
		{
			if (stored.TryGetValue(key, out var value) && string.Equals(value, legacyValue, StringComparison.OrdinalIgnoreCase) && current.TryGetValue(key, out var next))
			{
				stored[key] = next;
				changed = true;
			}
		}

		return changed ? JsonSerializer.Serialize(stored) : null;
	}

	public static bool HasLegacyDefaultSource(string slug) =>
		LegacySystemScriptHashes.ContainsKey(slug);

	public static bool MatchesLegacyDefaultSource(string slug, string sourceTs)
	{
		if (!LegacySystemScriptHashes.TryGetValue(slug, out var legacyHashes))
		{
			return false;
		}

		var normalized = (sourceTs ?? "").Replace("\r\n", "\n", StringComparison.Ordinal);
		var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
		return legacyHashes.Contains(hash, StringComparer.Ordinal);
	}

	public static string Slugify(string? input) =>
		NonSlugRegex().Replace((input ?? "").Trim().ToLowerInvariant(), "-").Trim('-');

	[GeneratedRegex(@"[^a-z0-9]+")]
	private static partial Regex NonSlugRegex();
}
