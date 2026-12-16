namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string TopographicContoursSlug = "topographic-contours";

	public const string TopographicContoursSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Slow, living topographic elevation contours rendered at native resolution with WebGL2
		// domain-warped FBM isolines, subtle shaded bands, and gentle pointer ripples.

		export const parameters: QuartermasterCanvasParameters = {
		  speed: { type: 'number', label: 'Drift Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: false },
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

		vec2 hash2(vec2 p) {
		  p = vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)));
		  return -1.0 + 2.0 * fract(sin(p) * 43758.5453123);
		}

		// Smooth 2D gradient noise
		float gnoise(vec2 p) {
		  vec2 i = floor(p);
		  vec2 f = fract(p);
		  vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

		  float a = dot(hash2(i + vec2(0.0, 0.0)), f - vec2(0.0, 0.0));
		  float b = dot(hash2(i + vec2(1.0, 0.0)), f - vec2(1.0, 0.0));
		  float c = dot(hash2(i + vec2(0.0, 1.0)), f - vec2(0.0, 1.0));
		  float d = dot(hash2(i + vec2(1.0, 1.0)), f - vec2(1.0, 1.0));

		  return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
		}

		const mat2 ROT = mat2(0.80, -0.60, 0.60, 0.80);

		float fbm(vec2 p) {
		  float value = 0.0;
		  float amp = 0.52;
		  for (int i = 0; i < 4; i++) {
		    value += amp * gnoise(p);
		    p = ROT * p * 1.92 + vec2(1.7, 9.2);
		    amp *= 0.5;
		  }
		  return value;
		}

		void main() {
		  float minDim = min(uResolution.x, uResolution.y);
		  vec2 uv = (gl_FragCoord.xy - 0.5 * uResolution) / minDim;

		  // Slow, endless nautical chart drift
		  float t = uTime * 0.038;
		  vec2 p = uv * 2.15 + vec2(t * 0.9, -t * 0.55);

		  // Gentle domain warp so elevation ridges curve organically
		  vec2 warp = vec2(
		    fbm(p * 0.72 + vec2(0.0, t * 0.45)),
		    fbm(p * 0.72 + vec2(5.2, -t * 0.35))
		  );
		  float h = fbm(p + warp * 0.68);

		  // Subtle elevation swell under the pointer
		  if (uPointerActive > 0.01) {
		    vec2 ptrUv = (uPointer - 0.5) * (uResolution / minDim);
		    ptrUv.y = -ptrUv.y;
		    float pd = length(uv - ptrUv);
		    h += exp(-pd * pd * 7.5) * 0.16 * uPointerActive;
		  }

		  // Screen-space derivative anti-aliased major & minor topographic isolines
		  float minorFreq = 18.0;
		  float majorFreq = 4.5;

		  float mVal = h * minorFreq;
		  float mDist = abs(fract(mVal - 0.5) - 0.5) / max(fwidth(mVal), 1e-4);
		  float minorLine = 1.0 - smoothstep(0.55, 1.55, mDist);

		  float MVal = h * majorFreq;
		  float MDist = abs(fract(MVal - 0.5) - 0.5) / max(fwidth(MVal), 1e-4);
		  float majorLine = 1.0 - smoothstep(0.65, 1.85, MDist);

		  // Soft terraced elevation shading between contours
		  float elev = clamp(h * 0.85 + 0.52, 0.0, 1.0);
		  float terrace = floor(h * majorFreq) / majorFreq;
		  float bandTint = clamp(terrace * 0.75 + 0.5, 0.0, 1.0);

		  vec3 col;
		  float alpha;

		  if (uIsDark > 0.5) {
		    vec3 terrain = mix(uColorBg, uColorDeep, 0.45 + 0.45 * bandTint);
		    vec3 minorCol = mix(uColorDeep, uColorAccent, 0.55 + 0.35 * elev);
		    vec3 majorCol = mix(uColorAccent, uColorCrest, 0.42 + 0.35 * elev);
		    col = terrain;
		    col = mix(col, minorCol, minorLine * 0.72);
		    col = mix(col, majorCol, majorLine * 0.92);
		    col += uColorComp * smoothstep(0.58, 0.95, elev) * 0.08;
		    alpha = clamp(0.14 * bandTint + minorLine * 0.36 + majorLine * 0.74, 0.0, 0.92);
		  } else {
		    vec3 terrain = mix(uColorBg, uColorDeep, 0.20 * bandTint);
		    vec3 minorCol = mix(uColorDeep, uColorAccent, 0.52);
		    vec3 majorCol = mix(uColorAccent, uColorCrest, 0.45);
		    col = terrain;
		    col = mix(col, minorCol, minorLine * 0.55);
		    col = mix(col, majorCol, majorLine * 0.85);
		    alpha = clamp(0.06 * bandTint + minorLine * 0.22 + majorLine * 0.54, 0.0, 0.66);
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
		  bg: [0.06, 0.08, 0.11],
		  deep: [0.09, 0.16, 0.32],
		  accent: [0.18, 0.44, 0.90],
		  comp: [0.34, 0.36, 0.92],
		  crest: [0.86, 0.93, 1.0],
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
		    ? hslToRgb(h - 0.06, Math.min(0.68, s * 0.72 + 0.10), Math.max(0.15, l * 0.34))
		    : hslToRgb(h - 0.05, Math.min(0.46, s * 0.60 + 0.06), Math.min(0.76, l + 0.24));
		  const comp = isDark
		    ? hslToRgb(h + 0.11, Math.min(0.84, s * 0.86 + 0.12), Math.min(0.64, Math.max(0.44, l + 0.06)))
		    : hslToRgb(h + 0.11, Math.min(0.68, s * 0.76 + 0.08), Math.max(0.34, Math.min(0.54, l + 0.03)));
		  const crest = isDark
		    ? lerpRgb(hslToRgb(h + 0.02, Math.min(0.72, s * 0.65 + 0.1), 0.82), [0.94, 0.97, 1.0], 0.45)
		    : lerpRgb(hslToRgb(h - 0.04, Math.min(0.82, s + 0.12), 0.24), [0.06, 0.09, 0.16], 0.26);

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
		  const lines = 14;
		  for (let i = 0; i < lines; i++) {
		    const baseY = ((i + 0.5) / lines) * height;
		    ctx.globalAlpha = (i % 3 === 0 ? 0.34 : 0.16) * (isDark ? 1 : 0.72);
		    ctx.lineWidth = i % 3 === 0 ? 1.4 : 0.9;
		    ctx.beginPath();
		    for (let x = 0; x <= width; x += 28) {
		      const y = baseY
		        + Math.sin(x * 0.0032 + time * 0.18 + i * 0.55) * 34
		        + Math.cos(x * 0.0017 - time * 0.11 + i * 0.9) * 22;
		      if (x === 0) ctx.moveTo(x, y);
		      else ctx.lineTo(x, y);
		    }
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
		  const mouseEnabled = Boolean(params.mouseInteraction);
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
		  smoothPtrActive += ((ptrActive ? 1 : 0) - smoothPtrActive) * Math.min(1, dt * 2.2);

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
