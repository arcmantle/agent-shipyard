namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string OceanCausticsSlug = "ocean-caustics";

	public const string OceanCausticsSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Slow, shimmering underwater ocean caustics rendered in WebGL2 using dual-layer
		// refracted wave interference with gentle swell drift and pointer ripples.

		export const parameters: QuartermasterCanvasParameters = {
		  speed: { type: 'number', label: 'Wave Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
		};

		type Rgb = readonly [number, number, number];

		const MAX_GL_WIDTH = 1440;
		const MAX_GL_HEIGHT = 900;

		const VERTEX_SHADER_SRC = `#version 300 es
		in vec2 aPos;
		void main() {
		  gl_Position = vec4(aPos, 0.0, 1.0);
		}
		`;

		const FRAGMENT_SHADER_SRC = `#version 300 es
		precision highp float;

		uniform vec2 uResolution;
		uniform float uTime;
		uniform vec2 uPointer;
		uniform float uPointerActive;
		uniform float uIsDark;
		uniform vec3 uColorBg;
		uniform vec3 uColorDeep;
		uniform vec3 uColorAccent;
		uniform vec3 uColorComp;
		uniform vec3 uColorCrest;

		out vec4 outColor;

		// Periodic iterative wave-refraction caustic field (translation-invariant & zero-guarded)
		float causticLayer(vec2 p, float t) {
		  const float TAU = 6.28318530718;
		  vec2 q = mod(p, TAU) - 250.0;
		  vec2 i = q;
		  float accum = 1.0;
		  float inten = 0.005;
		  for (int n = 0; n < 4; n++) {
		    float phase = t * (1.0 - 2.6 / float(n + 2));
		    i = q + vec2(
		      cos(phase - i.x) + sin(phase + i.y),
		      sin(phase - i.y) + cos(phase + i.x)
		    );
		    float sx = sin(i.x + phase);
		    float cy = cos(i.y + phase);
		    sx = abs(sx) < 1e-4 ? (sx < 0.0 ? -1e-4 : 1e-4) : sx;
		    cy = abs(cy) < 1e-4 ? (cy < 0.0 ? -1e-4 : 1e-4) : cy;
		    float denom = length(vec2(q.x / (sx / inten), q.y / (cy / inten)));
		    accum += 1.0 / max(denom, 0.05);
		  }
		  accum /= 4.0;
		  float v = 1.17 - pow(clamp(accum, 0.0, 2.0), 1.4);
		  return pow(clamp(v, 0.0, 1.0), 7.5);
		}

		void main() {
		  float minDim = min(uResolution.x, uResolution.y);
		  vec2 uv = (gl_FragCoord.xy - 0.5 * uResolution) / minDim;

		  float t = uTime * 0.24;
		  vec2 p = uv * 2.85 + vec2(t * 0.14, -t * 0.09);

		  // Gentle concentric water ripple near the pointer
		  if (uPointerActive > 0.01) {
		    vec2 ptrUv = (uPointer - 0.5) * (uResolution / minDim);
		    ptrUv.y = -ptrUv.y;
		    vec2 d = uv - ptrUv;
		    float dist = length(d);
		    float ripple = sin(dist * 16.0 - uTime * 2.2) * exp(-dist * 3.8) * 0.12 * uPointerActive;
		    p += normalize(d + vec2(1e-4)) * ripple;
		  }

		  // Dual offset depth layers create parallax underwater light webs
		  float cPrimary = causticLayer(p, t);
		  float cSecondary = causticLayer(p * 0.72 + vec2(3.7, -2.1), t * 0.78 + 1.4);
		  float web = clamp(cPrimary * 0.78 + cSecondary * 0.45, 0.0, 1.0);
		  float softGlow = clamp(pow(cPrimary, 0.45) * 0.45 + pow(cSecondary, 0.5) * 0.35, 0.0, 1.0);

		  // Subtle sunlit depth gradient from upper water column downward
		  float depthLight = clamp(0.65 + uv.y * 0.45, 0.25, 1.0);

		  vec3 col;
		  float alpha;

		  if (uIsDark > 0.5) {
		    vec3 water = mix(uColorBg, uColorDeep, 0.42 * depthLight);
		    vec3 shimmer = mix(uColorAccent, uColorComp, 0.38 + 0.32 * cSecondary);
		    col = mix(water, shimmer, smoothstep(0.05, 0.82, softGlow));
		    col = mix(col, uColorCrest, smoothstep(0.20, 0.92, web) * 0.85);
		    alpha = clamp((0.12 * depthLight + softGlow * 0.34 + web * 0.62) * depthLight, 0.0, 0.92);
		  } else {
		    vec3 water = mix(uColorBg, uColorDeep, 0.22 * depthLight);
		    vec3 shimmer = mix(uColorAccent, uColorComp, 0.35);
		    col = mix(water, shimmer, smoothstep(0.08, 0.85, softGlow));
		    col = mix(col, uColorCrest, smoothstep(0.24, 0.92, web) * 0.68);
		    alpha = clamp((0.06 + softGlow * 0.20 + web * 0.44) * depthLight, 0.0, 0.60);
		  }

		  col = clamp(col, 0.0, 1.0);
		  outColor = vec4(col * alpha, alpha);
		}
		`;

		interface GlUniforms {
		  resolution: WebGLUniformLocation | null;
		  time: WebGLUniformLocation | null;
		  pointer: WebGLUniformLocation | null;
		  pointerActive: WebGLUniformLocation | null;
		  isDark: WebGLUniformLocation | null;
		  colorBg: WebGLUniformLocation | null;
		  colorDeep: WebGLUniformLocation | null;
		  colorAccent: WebGLUniformLocation | null;
		  colorComp: WebGLUniformLocation | null;
		  colorCrest: WebGLUniformLocation | null;
		}

		interface ThemePaletteVec3 {
		  bg: Rgb;
		  deep: Rgb;
		  accent: Rgb;
		  comp: Rgb;
		  crest: Rgb;
		}

		let glCanvas: OffscreenCanvas | null = null;
		let gl: WebGL2RenderingContext | null = null;
		let glProgram: WebGLProgram | null = null;
		let glBuffer: WebGLBuffer | null = null;
		let uniforms: GlUniforms | null = null;
		let glFailed = false;
		let glRetries = 0;
		let glRetryAfter = 0;
		let glW = 0;
		let glH = 0;

		let paletteSignature = '';
		let cachedPalette: ThemePaletteVec3 = {
		  bg: [0.05, 0.08, 0.12],
		  deep: [0.07, 0.18, 0.32],
		  accent: [0.18, 0.48, 0.90],
		  comp: [0.16, 0.66, 0.82],
		  crest: [0.88, 0.96, 1.0],
		};

		let smoothPtrX = 0.5;
		let smoothPtrY = 0.5;
		let smoothPtrActive = 0;
		let simTime = 0;

		function clamp01(value: number): number {
		  return value < 0 ? 0 : value > 1 ? 1 : value;
		}

		function lerp(a: number, b: number, t: number): number {
		  return a + (b - a) * t;
		}

		function lerpRgb(a: Rgb, b: Rgb, t: number): Rgb {
		  const k = clamp01(t);
		  return [lerp(a[0], b[0], k), lerp(a[1], b[1], k), lerp(a[2], b[2], k)];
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
		  if (max === r) {
		    h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
		  } else if (max === g) {
		    h = ((b - r) / d + 2) / 6;
		  } else {
		    h = ((r - g) / d + 4) / 6;
		  }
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

		function hslToRgb(h: number, s: number, l: number): Rgb {
		  const hue = ((h % 1) + 1) % 1;
		  const sat = clamp01(s);
		  const light = clamp01(l);
		  if (sat === 0) return [light, light, light];
		  const q = light < 0.5 ? light * (1 + sat) : light + sat - light * sat;
		  const p = 2 * light - q;
		  return [
		    hueToChannel(p, q, hue + 1 / 3),
		    hueToChannel(p, q, hue),
		    hueToChannel(p, q, hue - 1 / 3),
		  ];
		}

		function updatePalette(accentStr: string, bgStr: string, isDark: boolean): ThemePaletteVec3 {
		  const sig = `${isDark ? 'd' : 'l'}|${accentStr}|${bgStr}`;
		  if (sig === paletteSignature) return cachedPalette;
		  paletteSignature = sig;

		  const accent = parseCssColor(accentStr, isDark ? [0.18, 0.44, 0.9] : [0.11, 0.35, 0.77]);
		  const bg = parseCssColor(bgStr, isDark ? [0.06, 0.08, 0.11] : [0.94, 0.96, 0.98]);
		  const [h, s, l] = rgbToHsl(accent);

		  const deep = isDark
		    ? hslToRgb(h - 0.05, Math.min(0.76, s * 0.8 + 0.12), Math.max(0.15, l * 0.34))
		    : hslToRgb(h - 0.04, Math.min(0.50, s * 0.65 + 0.06), Math.min(0.78, l + 0.24));
		  // Shift slightly toward sea-glass aqua for caustic refraction shimmer
		  const comp = isDark
		    ? hslToRgb(h - 0.09, Math.min(0.84, s * 0.84 + 0.12), Math.min(0.66, Math.max(0.46, l + 0.08)))
		    : hslToRgb(h - 0.08, Math.min(0.68, s * 0.76 + 0.08), Math.max(0.34, Math.min(0.54, l + 0.04)));
		  const crest = isDark
		    ? lerpRgb(hslToRgb(h - 0.03, Math.min(0.75, s * 0.65 + 0.1), 0.86), [0.94, 0.99, 1.0], 0.55)
		    : lerpRgb(hslToRgb(h - 0.04, Math.min(0.82, s + 0.12), 0.26), [0.06, 0.12, 0.22], 0.24);

		  cachedPalette = { bg, deep, accent, comp, crest };
		  return cachedPalette;
		}

		function compileShader(
		  ctxGl: WebGL2RenderingContext,
		  type: number,
		  source: string,
		): WebGLShader | null {
		  const shader = ctxGl.createShader(type);
		  if (!shader) return null;
		  ctxGl.shaderSource(shader, source);
		  ctxGl.compileShader(shader);
		  if (!ctxGl.getShaderParameter(shader, ctxGl.COMPILE_STATUS)) {
		    ctxGl.deleteShader(shader);
		    return null;
		  }
		  return shader;
		}

		function releaseWebGl(loseContext: boolean): void {
		  const currentGl = gl;
		  if (currentGl && !currentGl.isContextLost()) {
		    if (glBuffer) currentGl.deleteBuffer(glBuffer);
		    if (glProgram) currentGl.deleteProgram(glProgram);
		    if (loseContext) {
		      currentGl.getExtension('WEBGL_lose_context')?.loseContext();
		    }
		  }
		  gl = null;
		  glCanvas = null;
		  glProgram = null;
		  glBuffer = null;
		  uniforms = null;
		  glW = 0;
		  glH = 0;
		}

		function ensureWebGl(width: number, height: number): boolean {
		  if (glFailed || typeof OffscreenCanvas !== 'function') return false;

		  const scaleCap = Math.min(
		    1,
		    MAX_GL_WIDTH / Math.max(1, width),
		    MAX_GL_HEIGHT / Math.max(1, height),
		  );
		  const targetW = Math.max(64, Math.round(width * scaleCap));
		  const targetH = Math.max(64, Math.round(height * scaleCap));

		  if (gl && glCanvas && glProgram && uniforms) {
		    if (gl.isContextLost()) {
		      releaseWebGl(false);
		      glRetries++;
		      if (glRetries > 4) {
		        glFailed = true;
		      } else {
		        glRetryAfter = performance.now() + 500 * glRetries;
		      }
		      return false;
		    }
		    if (targetW !== glW || targetH !== glH) {
		      glW = targetW;
		      glH = targetH;
		      glCanvas.width = glW;
		      glCanvas.height = glH;
		      gl.viewport(0, 0, glW, glH);
		    }
		    return true;
		  }

		  if (glRetryAfter > 0 && performance.now() < glRetryAfter) return false;

		  let context: WebGL2RenderingContext | null = null;
		  try {
		    glW = targetW;
		    glH = targetH;
		    glCanvas = new OffscreenCanvas(glW, glH);
		    const attrs: WebGLContextAttributes = {
		      alpha: true,
		      antialias: false,
		      depth: false,
		      stencil: false,
		      premultipliedAlpha: true,
		      preserveDrawingBuffer: false,
		      powerPreference: 'default',
		    };
		    context = glCanvas.getContext('webgl2', attrs) as WebGL2RenderingContext | null;
		    if (!context || context.isContextLost()) {
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }

		    const vs = compileShader(context, context.VERTEX_SHADER, VERTEX_SHADER_SRC);
		    const fs = compileShader(context, context.FRAGMENT_SHADER, FRAGMENT_SHADER_SRC);
		    if (!vs || !fs) {
		      if (vs) context.deleteShader(vs);
		      if (fs) context.deleteShader(fs);
		      context.getExtension('WEBGL_lose_context')?.loseContext();
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }

		    const program = context.createProgram();
		    if (!program) {
		      context.deleteShader(vs);
		      context.deleteShader(fs);
		      context.getExtension('WEBGL_lose_context')?.loseContext();
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }
		    context.attachShader(program, vs);
		    context.attachShader(program, fs);
		    context.linkProgram(program);
		    context.deleteShader(vs);
		    context.deleteShader(fs);

		    if (!context.getProgramParameter(program, context.LINK_STATUS)) {
		      context.deleteProgram(program);
		      context.getExtension('WEBGL_lose_context')?.loseContext();
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }

		    const buffer = context.createBuffer();
		    const posLoc = context.getAttribLocation(program, 'aPos');
		    if (!buffer || posLoc < 0) {
		      if (buffer) context.deleteBuffer(buffer);
		      context.deleteProgram(program);
		      context.getExtension('WEBGL_lose_context')?.loseContext();
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }
		    context.bindBuffer(context.ARRAY_BUFFER, buffer);
		    context.bufferData(
		      context.ARRAY_BUFFER,
		      new Float32Array([-1, -1, 1, -1, -1, 1, -1, 1, 1, -1, 1, 1]),
		      context.STATIC_DRAW,
		    );
		    context.enableVertexAttribArray(posLoc);
		    context.vertexAttribPointer(posLoc, 2, context.FLOAT, false, 0, 0);

		    gl = context;
		    glProgram = program;
		    glBuffer = buffer;
		    uniforms = {
		      resolution: context.getUniformLocation(program, 'uResolution'),
		      time: context.getUniformLocation(program, 'uTime'),
		      pointer: context.getUniformLocation(program, 'uPointer'),
		      pointerActive: context.getUniformLocation(program, 'uPointerActive'),
		      isDark: context.getUniformLocation(program, 'uIsDark'),
		      colorBg: context.getUniformLocation(program, 'uColorBg'),
		      colorDeep: context.getUniformLocation(program, 'uColorDeep'),
		      colorAccent: context.getUniformLocation(program, 'uColorAccent'),
		      colorComp: context.getUniformLocation(program, 'uColorComp'),
		      colorCrest: context.getUniformLocation(program, 'uColorCrest'),
		    };
		    context.viewport(0, 0, glW, glH);
		    glRetries = 0;
		    glRetryAfter = 0;
		    return true;
		  } catch {
		    context?.getExtension('WEBGL_lose_context')?.loseContext();
		    glFailed = true;
		    glCanvas = null;
		    gl = null;
		    return false;
		  }
		}

		function renderFallback2D(
		  ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
		  width: number,
		  height: number,
		  time: number,
		  accent: string,
		  isDark: boolean,
		): void {
		  ctx.save();
		  ctx.strokeStyle = accent;
		  ctx.lineWidth = 1.2;
		  for (let i = 0; i < 8; i++) {
		    const cx = width * (0.15 + ((i * 0.27 + time * 0.015) % 0.75));
		    const cy = height * (0.2 + ((i * 0.31) % 0.6));
		    const r = Math.min(width, height) * (0.12 + 0.04 * Math.sin(time * 0.4 + i));
		    ctx.globalAlpha = isDark ? 0.24 : 0.14;
		    ctx.beginPath();
		    ctx.arc(cx, cy, r, 0, Math.PI * 2);
		    ctx.stroke();
		  }
		  ctx.restore();
		}

		export function setup(api: QuartermasterCanvasSetupApi): void {
		  simTime = api.time;
		  ensureWebGl(api.width, api.height);
		  updatePalette(
		    api.theme.accent || '#d6ad4f',
		    api.theme.bgCanvas || '#0f141d',
		    api.theme.baseMode === 'dark',
		  );
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  const { ctx, width, height, dt, theme, pointer, params } = frame;
		  ctx.clearRect(0, 0, width, height);

		  const speed = Number(params.speed ?? 1);
		  const mouseEnabled = params.mouseInteraction !== false;
		  simTime += dt * speed;

		  const isDark = theme.baseMode === 'dark';
		  const accent = theme.accent || '#d6ad4f';
		  const palette = updatePalette(
		    accent,
		    theme.bgCanvas || (isDark ? '#0f141d' : '#f0f4f9'),
		    isDark,
		  );

		  const ptrActive = mouseEnabled && pointer.active;
		  const ease = Math.min(1, dt * 3.0);
		  if (ptrActive) {
		    smoothPtrX += (pointer.x / Math.max(1, width) - smoothPtrX) * ease;
		    smoothPtrY += (pointer.y / Math.max(1, height) - smoothPtrY) * ease;
		  }
		  smoothPtrActive += ((ptrActive ? 1 : 0) - smoothPtrActive) * Math.min(1, dt * 2.0);

		  if (ensureWebGl(width, height) && gl && glCanvas && glProgram && uniforms) {
		    gl.useProgram(glProgram);
		    gl.uniform2f(uniforms.resolution, glW, glH);
		    gl.uniform1f(uniforms.time, simTime);
		    gl.uniform2f(uniforms.pointer, smoothPtrX, smoothPtrY);
		    gl.uniform1f(uniforms.pointerActive, smoothPtrActive);
		    gl.uniform1f(uniforms.isDark, isDark ? 1.0 : 0.0);
		    gl.uniform3f(uniforms.colorBg, palette.bg[0], palette.bg[1], palette.bg[2]);
		    gl.uniform3f(uniforms.colorDeep, palette.deep[0], palette.deep[1], palette.deep[2]);
		    gl.uniform3f(uniforms.colorAccent, palette.accent[0], palette.accent[1], palette.accent[2]);
		    gl.uniform3f(uniforms.colorComp, palette.comp[0], palette.comp[1], palette.comp[2]);
		    gl.uniform3f(uniforms.colorCrest, palette.crest[0], palette.crest[1], palette.crest[2]);

		    gl.drawArrays(gl.TRIANGLES, 0, 6);

		    ctx.imageSmoothingEnabled = true;
		    ctx.drawImage(glCanvas, 0, 0, width, height);
		    return;
		  }

		  renderFallback2D(ctx, width, height, simTime, accent, isDark);
		}

		export function cleanup(): void {
		  releaseWebGl(true);
		  glFailed = false;
		  glRetries = 0;
		  glRetryAfter = 0;
		  paletteSignature = '';
		}
		""";
}
