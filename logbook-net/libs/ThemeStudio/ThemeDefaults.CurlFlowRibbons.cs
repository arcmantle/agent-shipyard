namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string CurlFlowRibbonsSlug = "curl-flow-ribbons";

	public const string CurlFlowRibbonsSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Silky, slow-drifting curl-noise flow ribbons that glide along a divergence-free
		// vector field and part gently around the pointer.

		export const parameters: QuartermasterCanvasParameters = {
		  speed: { type: 'number', label: 'Flow Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  ribbonWidth: { type: 'number', label: 'Ribbon Width', default: 1, min: 0.5, max: 2.5, step: 0.1 },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
		};

		type Rgb = readonly [number, number, number];

		interface Ribbon {
		  xs: Float32Array;
		  ys: Float32Array;
		  headX: number;
		  headY: number;
		  head: number;
		  count: number;
		  sampleAccum: number;
		  age: number;
		  life: number;
		  speed: number;
		  width: number;
		  tone: number;
		}

		interface SavedRibbonData {
		  pts: number[];
		  headX: number;
		  headY: number;
		  sampleAccum: number;
		  age: number;
		  life: number;
		  speed: number;
		  width: number;
		  tone: number;
		}

		interface SavedRibbonsState {
		  width: number;
		  height: number;
		  rngState: number;
		  ribbons: SavedRibbonData[];
		}

		const TRAIL_POINTS = 18;
		const SAMPLE_INTERVAL = 0.11; // ~1.9s of trail regardless of 60Hz/120Hz/240Hz refresh rate
		const ribbons: Ribbon[] = [];
		let lastW = 0;
		let lastH = 0;
		let rngState = 2463534242;

		function round(value: number, scale: number): number {
		  return Math.round(value * scale) / scale;
		}

		let paletteSignature = '';
		let paletteHex: [string, string, string] = ['#d6ad4f', '#b9d77a', '#f0d98a'];

		let smoothPtrX = 0;
		let smoothPtrY = 0;
		let smoothPtrActive = 0;

		function rand(): number {
		  rngState = (rngState + 0x6d2b79f5) >>> 0;
		  let t = Math.imul(rngState ^ (rngState >>> 15), 1 | rngState);
		  t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
		  return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
		}

		function clamp01(value: number): number {
		  return value < 0 ? 0 : value > 1 ? 1 : value;
		}

		function parseCssColor(raw: string | undefined, fallback: Rgb): Rgb {
		  if (!raw) return fallback;
		  const s = raw.trim();
		  if (s.startsWith('#')) {
		    const hex = s.slice(1);
		    if (hex.length === 3 || hex.length === 4) {
		      const r = parseInt(hex[0] + hex[0], 16);
		      const g = parseInt(hex[1] + hex[1], 16);
		      const b = parseInt(hex[2] + hex[2], 16);
		      if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
		        return [r / 255, g / 255, b / 255];
		      }
		    } else if (hex.length === 6 || hex.length === 8) {
		      const r = parseInt(hex.slice(0, 2), 16);
		      const g = parseInt(hex.slice(2, 4), 16);
		      const b = parseInt(hex.slice(4, 6), 16);
		      if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
		        return [r / 255, g / 255, b / 255];
		      }
		    }
		  }
		  const rgbMatch = /^rgba?\(\s*([\d.]+)\s*[,\s]\s*([\d.]+)\s*[,\s]\s*([\d.]+)/i.exec(s);
		  if (rgbMatch) {
		    const r = clamp01(Number(rgbMatch[1]) / 255);
		    const g = clamp01(Number(rgbMatch[2]) / 255);
		    const b = clamp01(Number(rgbMatch[3]) / 255);
		    if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
		      return [r, g, b];
		    }
		  }
		  return fallback;
		}

		function rgbToHsl(rgb: Rgb): [number, number, number] {
		  const [r, g, b] = rgb;
		  const max = Math.max(r, g, b);
		  const min = Math.min(r, g, b);
		  const l = (max + min) * 0.5;
		  if (max === min) return [0, 0, l];
		  const d = max - min;
		  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
		  let h = 0;
		  if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
		  else if (max === g) h = ((b - r) / d + 2) / 6;
		  else h = ((r - g) / d + 4) / 6;
		  return [h, s, l];
		}

		function hueToChannel(p: number, q: number, tInput: number): number {
		  let t = tInput;
		  if (t < 0) t += 1;
		  if (t > 1) t -= 1;
		  if (t < 1 / 6) return p + (q - p) * 6 * t;
		  if (t < 0.5) return q;
		  if (t < 2 / 3) return p + (q - p) * (2 / 3 - t) * 6;
		  return p;
		}

		function hslToCss(h: number, s: number, l: number): string {
		  const hue = ((h % 1) + 1) % 1;
		  const sat = clamp01(s);
		  const light = clamp01(l);
		  let r = light;
		  let g = light;
		  let b = light;
		  if (sat > 0) {
		    const q = light < 0.5 ? light * (1 + sat) : light + sat - light * sat;
		    const p = 2 * light - q;
		    r = hueToChannel(p, q, hue + 1 / 3);
		    g = hueToChannel(p, q, hue);
		    b = hueToChannel(p, q, hue - 1 / 3);
		  }
		  return `rgb(${Math.round(r * 255)}, ${Math.round(g * 255)}, ${Math.round(b * 255)})`;
		}

		function updatePalette(accentStr: string, isDark: boolean): void {
		  const sig = `${isDark ? 'd' : 'l'}|${accentStr}`;
		  if (sig === paletteSignature) return;
		  paletteSignature = sig;

		  const accent = parseCssColor(accentStr, isDark ? [0.18, 0.44, 0.9] : [0.11, 0.35, 0.77]);
		  const [h, s, l] = rgbToHsl(accent);
		  paletteHex = isDark
		    ? [
		        hslToCss(h, Math.min(0.92, s + 0.08), Math.min(0.68, Math.max(0.48, l + 0.06))),
		        hslToCss(h + 0.11, Math.min(0.86, s * 0.9 + 0.10), Math.min(0.66, Math.max(0.46, l + 0.04))),
		        hslToCss(h - 0.06, Math.min(0.75, s * 0.7 + 0.08), 0.78),
		      ]
		    : [
		        hslToCss(h, Math.min(0.82, s + 0.05), Math.max(0.32, Math.min(0.50, l))),
		        hslToCss(h + 0.11, Math.min(0.70, s * 0.8 + 0.06), Math.max(0.36, Math.min(0.54, l + 0.04))),
		        hslToCss(h - 0.06, Math.min(0.55, s * 0.65 + 0.05), 0.44),
		      ];
		}

		// Smooth stream-function potential psi(x, y, t) -> curl = (dPsi/dy, -dPsi/dx)
		function potential(x: number, y: number, t: number): number {
		  const p1 = Math.sin(x * 1.35 + t * 0.18) * Math.cos(y * 1.15 - t * 0.14);
		  const p2 = 0.55 * Math.sin((x * 0.85 - y * 0.95) * 1.9 - t * 0.11 + 1.2);
		  const p3 = 0.32 * Math.cos((x * 0.6 + y * 1.1) * 2.6 + t * 0.15 - 0.7);
		  return p1 + p2 + p3;
		}

		function sampleVelocity(
		  x: number,
		  y: number,
		  width: number,
		  height: number,
		  time: number,
		): [number, number] {
		  const scale = 2.4 / Math.max(1, Math.min(width, height));
		  const nx = (x - width * 0.5) * scale;
		  const ny = (y - height * 0.5) * scale;
		  const eps = 0.025;
		  const dPsiDy = (potential(nx, ny + eps, time) - potential(nx, ny - eps, time)) / (2 * eps);
		  const dPsiDx = (potential(nx + eps, ny, time) - potential(nx - eps, ny, time)) / (2 * eps);

		  let vx = dPsiDy * 18 + 6;
		  let vy = -dPsiDx * 18;

		  // Gentle laminar parting around the pointer
		  if (smoothPtrActive > 0.01) {
		    const dx = x - smoothPtrX;
		    const dy = y - smoothPtrY;
		    const r2 = dx * dx + dy * dy;
		    const radius = 210;
		    if (r2 < radius * radius && r2 > 1) {
		      const dist = Math.sqrt(r2);
		      const falloff = (1 - dist / radius);
		      const push = falloff * falloff * 52 * smoothPtrActive;
		      vx += (dx / dist) * push;
		      vy += (dy / dist) * push;
		    }
		  }

		  return [vx, vy];
		}

		function respawnRibbon(ribbon: Ribbon, width: number, height: number, initialAge: number): void {
		  const margin = 48;
		  const x = -margin + rand() * (width + margin * 2);
		  const y = -margin + rand() * (height + margin * 2);
		  ribbon.xs[0] = x;
		  ribbon.ys[0] = y;
		  ribbon.headX = x;
		  ribbon.headY = y;
		  ribbon.head = 0;
		  ribbon.count = 1;
		  ribbon.sampleAccum = 0;
		  ribbon.age = initialAge;
		  ribbon.life = 9 + rand() * 9;
		  ribbon.speed = 0.75 + rand() * 0.55;
		  ribbon.width = 1.0 + rand() * 1.5;
		  ribbon.tone = Math.floor(rand() * 3);
		}

		function advanceRibbon(ribbon: Ribbon, dt: number, width: number, height: number, time: number): void {
		  ribbon.age += dt;
		  const cx = ribbon.headX;
		  const cy = ribbon.headY;
		  const margin = 96;
		  if (
		    ribbon.age >= ribbon.life
		    || cx < -margin
		    || cx > width + margin
		    || cy < -margin
		    || cy > height + margin
		  ) {
		    respawnRibbon(ribbon, width, height, 0);
		    return;
		  }

		  const [vx, vy] = sampleVelocity(cx, cy, width, height, time);
		  const nx = cx + vx * ribbon.speed * dt;
		  const ny = cy + vy * ribbon.speed * dt;
		  ribbon.headX = nx;
		  ribbon.headY = ny;
		  ribbon.sampleAccum += dt;
		  if (ribbon.sampleAccum >= SAMPLE_INTERVAL) {
		    ribbon.sampleAccum -= SAMPLE_INTERVAL;
		    const nextHead = (ribbon.head + 1) % TRAIL_POINTS;
		    ribbon.xs[nextHead] = nx;
		    ribbon.ys[nextHead] = ny;
		    ribbon.head = nextHead;
		    if (ribbon.count < TRAIL_POINTS) ribbon.count++;
		  }
		}

		function targetRibbonCount(width: number, height: number): number {
		  return Math.min(165, Math.max(85, Math.round((width * height) / 10500)));
		}

		function createPrewarmedRibbon(width: number, height: number, time: number, index: number): Ribbon {
		  const r: Ribbon = {
		    xs: new Float32Array(TRAIL_POINTS),
		    ys: new Float32Array(TRAIL_POINTS),
		    headX: 0,
		    headY: 0,
		    head: 0,
		    count: 0,
		    sampleAccum: 0,
		    age: 0,
		    life: 12,
		    speed: 1,
		    width: 1.4,
		    tone: index % 3,
		  };
		  respawnRibbon(r, width, height, rand() * 10);
		  // Pre-warm each trail so frame 0 (and reduced-motion) already shows smooth curving ribbons
		  for (let s = 0; s < TRAIL_POINTS - 2; s++) {
		    advanceRibbon(r, SAMPLE_INTERVAL, width, height, time);
		  }
		  return r;
		}

		function scaleRibbons(prevW: number, prevH: number, width: number, height: number): void {
		  const sx = width / Math.max(1, prevW);
		  const sy = height / Math.max(1, prevH);
		  for (let i = 0; i < ribbons.length; i++) {
		    const r = ribbons[i];
		    r.headX *= sx;
		    r.headY *= sy;
		    const oldest = (r.head - r.count + 1 + TRAIL_POINTS) % TRAIL_POINTS;
		    for (let k = 0; k < r.count; k++) {
		      const idx = (oldest + k) % TRAIL_POINTS;
		      r.xs[idx] *= sx;
		      r.ys[idx] *= sy;
		    }
		  }
		}

		function adjustRibbonCount(width: number, height: number, time: number): void {
		  const target = targetRibbonCount(width, height);
		  while (ribbons.length < target) {
		    ribbons.push(createPrewarmedRibbon(width, height, time, ribbons.length));
		  }
		  if (ribbons.length > target) {
		    ribbons.length = target;
		  }
		}

		function initRibbons(width: number, height: number, time: number): void {
		  lastW = width;
		  lastH = height;
		  rngState = 2463534242;
		  ribbons.length = 0;
		  adjustRibbonCount(width, height, time);
		}

		export function setup(api: QuartermasterCanvasSetupApi<SavedRibbonsState>): void {
		  updatePalette(api.theme.accent || '#d6ad4f', api.theme.baseMode === 'dark');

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
		    && typeof saved.rngState === 'number'
		    && Number.isFinite(saved.rngState)
		    && Array.isArray(saved.ribbons)
		  ) {
		    ribbons.length = 0;
		    rngState = saved.rngState >>> 0;
		    lastW = api.width;
		    lastH = api.height;

		    for (let i = 0; i < saved.ribbons.length && ribbons.length < 165; i++) {
		      const item = saved.ribbons[i];
		      if (
		        !item
		        || typeof item !== 'object'
		        || !Array.isArray(item.pts)
		        || item.pts.length < 2
		        || item.pts.length % 2 !== 0
		        || typeof item.headX !== 'number' || !Number.isFinite(item.headX)
		        || typeof item.headY !== 'number' || !Number.isFinite(item.headY)
		        || typeof item.sampleAccum !== 'number' || !Number.isFinite(item.sampleAccum)
		        || typeof item.age !== 'number' || !Number.isFinite(item.age)
		        || typeof item.life !== 'number' || !Number.isFinite(item.life) || item.life <= 0
		        || typeof item.speed !== 'number' || !Number.isFinite(item.speed) || item.speed <= 0
		        || typeof item.width !== 'number' || !Number.isFinite(item.width) || item.width <= 0
		        || typeof item.tone !== 'number' || !Number.isFinite(item.tone)
		      ) {
		        continue;
		      }

		      const xs = new Float32Array(TRAIL_POINTS);
		      const ys = new Float32Array(TRAIL_POINTS);
		      const pointCount = Math.min(TRAIL_POINTS, item.pts.length / 2);
		      const startOffset = item.pts.length - pointCount * 2;
		      let validPts = true;
		      for (let k = 0; k < pointCount; k++) {
		        const px = item.pts[startOffset + k * 2];
		        const py = item.pts[startOffset + k * 2 + 1];
		        if (typeof px !== 'number' || !Number.isFinite(px) || typeof py !== 'number' || !Number.isFinite(py)) {
		          validPts = false;
		          break;
		        }
		        xs[k] = px;
		        ys[k] = py;
		      }
		      if (!validPts) continue;

		      ribbons.push({
		        xs,
		        ys,
		        headX: item.headX,
		        headY: item.headY,
		        head: pointCount - 1,
		        count: pointCount,
		        sampleAccum: Math.max(0, item.sampleAccum),
		        age: Math.max(0, item.age),
		        life: item.life,
		        speed: item.speed,
		        width: item.width,
		        tone: Math.abs(Math.floor(item.tone)) % 3,
		      });
		    }

		    if (ribbons.length > 0) {
		      if (saved.width !== api.width || saved.height !== api.height) {
		        scaleRibbons(saved.width, saved.height, api.width, api.height);
		      }
		      adjustRibbonCount(api.width, api.height, api.time);
		      return;
		    }
		  }

		  initRibbons(api.width, api.height, api.time);
		}

		export function resize(api: QuartermasterCanvasResizeApi): void {
		  if (ribbons.length === 0) {
		    initRibbons(api.width, api.height, api.time);
		    return;
		  }
		  scaleRibbons(api.previousWidth, api.previousHeight, api.width, api.height);
		  lastW = api.width;
		  lastH = api.height;
		  adjustRibbonCount(api.width, api.height, api.time);
		}

		export function saveState(): SavedRibbonsState {
		  return {
		    width: lastW || 1,
		    height: lastH || 1,
		    rngState,
		    ribbons: ribbons.map((r) => {
		      const pts: number[] = [];
		      const oldest = (r.head - r.count + 1 + TRAIL_POINTS) % TRAIL_POINTS;
		      for (let k = 0; k < r.count; k++) {
		        const idx = (oldest + k) % TRAIL_POINTS;
		        pts.push(round(r.xs[idx], 10), round(r.ys[idx], 10));
		      }
		      return {
		        pts,
		        headX: round(r.headX, 10),
		        headY: round(r.headY, 10),
		        sampleAccum: round(r.sampleAccum, 1000),
		        age: round(r.age, 100),
		        life: round(r.life, 100),
		        speed: round(r.speed, 100),
		        width: round(r.width, 100),
		        tone: r.tone,
		      };
		    }),
		  };
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  const { ctx, width, height, time, dt, theme, pointer, params } = frame;
		  if (ribbons.length === 0) {
		    initRibbons(width, height, time);
		  } else if (Math.abs(width - lastW) > 1 || Math.abs(height - lastH) > 1) {
		    scaleRibbons(lastW || width, lastH || height, width, height);
		    lastW = width;
		    lastH = height;
		    adjustRibbonCount(width, height, time);
		  }

		  const speedScale = Number(params.speed ?? 1);
		  const widthScale = Number(params.ribbonWidth ?? 1);
		  const mouseEnabled = params.mouseInteraction !== false;
		  const isDark = theme.baseMode === 'dark';
		  updatePalette(theme.accent || '#d6ad4f', isDark);

		  const ptrActive = mouseEnabled && pointer.active;
		  const ptrEase = Math.min(1, dt * 4.5);
		  if (ptrActive) {
		    smoothPtrX += (pointer.x - smoothPtrX) * ptrEase;
		    smoothPtrY += (pointer.y - smoothPtrY) * ptrEase;
		  }
		  smoothPtrActive += ((ptrActive ? 1 : 0) - smoothPtrActive) * Math.min(1, dt * 2.5);

		  ctx.clearRect(0, 0, width, height);
		  ctx.lineCap = 'round';
		  ctx.lineJoin = 'round';

		  const baseAlpha = isDark ? 0.42 : 0.28;

		  for (let i = 0; i < ribbons.length; i++) {
		    const r = ribbons[i];
		    if (dt > 0) {
		      advanceRibbon(r, dt * speedScale, width, height, time);
		    }
		    if (r.count < 3) continue;

		    const lifePhase = Math.sin(clamp01(r.age / r.life) * Math.PI);
		    const alpha = lifePhase * baseAlpha;
		    if (alpha < 0.01) continue;

		    ctx.strokeStyle = paletteHex[r.tone];
		    ctx.lineWidth = r.width * widthScale;
		    ctx.globalAlpha = alpha;

		    const oldest = (r.head - r.count + 1 + TRAIL_POINTS) % TRAIL_POINTS;
		    ctx.beginPath();
		    let prevX = r.xs[oldest];
		    let prevY = r.ys[oldest];
		    ctx.moveTo(prevX, prevY);
		    for (let k = 1; k < r.count; k++) {
		      const idx = (oldest + k) % TRAIL_POINTS;
		      const px = r.xs[idx];
		      const py = r.ys[idx];
		      const midX = (prevX + px) * 0.5;
		      const midY = (prevY + py) * 0.5;
		      ctx.quadraticCurveTo(prevX, prevY, midX, midY);
		      prevX = px;
		      prevY = py;
		    }
		    ctx.quadraticCurveTo(prevX, prevY, r.headX, r.headY);
		    ctx.stroke();
		  }

		  ctx.globalAlpha = 1;
		}

		export function cleanup(): void {
		  ribbons.length = 0;
		  lastW = 0;
		  lastH = 0;
		  paletteSignature = '';
		}
		""";
}
