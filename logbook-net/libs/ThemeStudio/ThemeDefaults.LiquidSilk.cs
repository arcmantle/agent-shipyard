namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string LiquidSilkSlug = "liquid-silk";

	public const string LiquidSilkSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Slow, velvety domain-warped fluid silk currents rendered in WebGL2
		// using two-stage FBM warping tinted by the active theme palette.

		export const parameters: QuartermasterCanvasParameters = {
		  speed: { type: 'number', label: 'Flow Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
		};

		type Rgb = readonly [number, number, number];

		const MAX_GL_WIDTH = 1280;
		const MAX_GL_HEIGHT = 800;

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
		  float v = 0.0;
		  float amp = 0.5;
		  for (int i = 0; i < 4; i++) {
		    v += amp * gnoise(p);
		    p = ROT * p * 2.02 + vec2(3.1, 1.7);
		    amp *= 0.5;
		  }
		  return v;
		}

		void main() {
		  float minDim = min(uResolution.x, uResolution.y);
		  vec2 uv = (gl_FragCoord.xy - 0.5 * uResolution) / minDim;

		  float t = uTime * 0.045;
		  vec2 p = uv * 1.45;

		  // Gentle fluid displacement around the pointer
		  if (uPointerActive > 0.01) {
		    vec2 ptrUv = (uPointer - 0.5) * (uResolution / minDim);
		    ptrUv.y = -ptrUv.y;
		    vec2 diff = uv - ptrUv;
		    float r2 = dot(diff, diff);
		    p -= diff * exp(-r2 * 4.5) * 0.28 * uPointerActive;
		  }

		  // Two-stage domain warping (q -> r -> f) creates folding silk & ink currents
		  vec2 q = vec2(
		    fbm(p + vec2(0.0, 0.0) + vec2(t * 0.6, -t * 0.35)),
		    fbm(p + vec2(5.2, 1.3) + vec2(-t * 0.45, t * 0.5))
		  );

		  vec2 r = vec2(
		    fbm(p + 1.85 * q + vec2(1.7, 9.2) + vec2(t * 0.32, t * 0.24)),
		    fbm(p + 1.85 * q + vec2(8.3, 2.8) + vec2(-t * 0.28, t * 0.38))
		  );

		  float f = fbm(p + 1.55 * r);
		  // Scale zero-mean gradient FBM (~[-0.28, 0.28]) cleanly across [0, 1]
		  float fold = clamp(f * 1.95 + 0.52, 0.0, 1.0);
		  float flowMag = clamp(length(r) * 3.1, 0.0, 1.0);
		  float qMix = clamp(q.x * 1.85 + 0.5, 0.0, 1.0);
		  float silkCrest = smoothstep(0.60, 0.94, fold) * smoothstep(0.32, 0.85, flowMag);

		  vec3 col;
		  float alpha;

		  if (uIsDark > 0.5) {
		    col = mix(uColorBg, uColorDeep, smoothstep(0.08, 0.72, fold));
		    col = mix(col, uColorAccent, smoothstep(0.22, 0.86, flowMag) * 0.74);
		    col = mix(col, uColorComp, qMix * smoothstep(0.30, 0.90, fold) * 0.58);
		    col = mix(col, uColorCrest, silkCrest * 0.44);
		    alpha = clamp(0.22 + 0.44 * fold + 0.22 * flowMag, 0.0, 0.86);
		  } else {
		    col = mix(uColorBg, uColorDeep, smoothstep(0.15, 0.78, fold) * 0.55);
		    col = mix(col, uColorAccent, smoothstep(0.26, 0.88, flowMag) * 0.44);
		    col = mix(col, uColorComp, qMix * smoothstep(0.36, 0.90, fold) * 0.34);
		    col = mix(col, uColorCrest, silkCrest * 0.26);
		    alpha = clamp(0.10 + 0.24 * fold + 0.14 * flowMag, 0.0, 0.48);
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
		  deep: [0.09, 0.15, 0.30],
		  accent: [0.18, 0.44, 0.90],
		  comp: [0.38, 0.32, 0.90],
		  crest: [0.88, 0.94, 1.0],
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
		    ? hslToRgb(h - 0.08, Math.min(0.72, s * 0.78 + 0.12), Math.max(0.14, l * 0.32))
		    : hslToRgb(h - 0.06, Math.min(0.48, s * 0.62 + 0.06), Math.min(0.78, l + 0.26));
		  const comp = isDark
		    ? hslToRgb(h + 0.14, Math.min(0.86, s * 0.88 + 0.10), Math.min(0.62, Math.max(0.40, l + 0.04)))
		    : hslToRgb(h + 0.14, Math.min(0.66, s * 0.74 + 0.06), Math.max(0.36, Math.min(0.56, l + 0.05)));
		  const crest = isDark
		    ? lerpRgb(hslToRgb(h + 0.04, Math.min(0.70, s * 0.65 + 0.08), 0.84), [0.95, 0.98, 1.0], 0.48)
		    : lerpRgb(hslToRgb(h - 0.04, Math.min(0.76, s + 0.10), 0.28), [0.08, 0.12, 0.20], 0.24);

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
		  const grad = ctx.createLinearGradient(0, 0, width, height);
		  grad.addColorStop(0, accent);
		  grad.addColorStop(1, isDark ? '#4f46e5' : '#60a5fa');
		  ctx.fillStyle = grad;
		  ctx.globalAlpha = isDark ? 0.22 : 0.12;
		  ctx.beginPath();
		  ctx.moveTo(0, height);
		  for (let x = 0; x <= width; x += 32) {
		    const y = height * 0.5 + Math.sin(x * 0.0025 + time * 0.25) * height * 0.18;
		    ctx.lineTo(x, y);
		  }
		  ctx.lineTo(width, height);
		  ctx.closePath();
		  ctx.fill();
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
		  const ease = Math.min(1, dt * 2.4);
		  if (ptrActive) {
		    smoothPtrX += (pointer.x / Math.max(1, width) - smoothPtrX) * ease;
		    smoothPtrY += (pointer.y / Math.max(1, height) - smoothPtrY) * ease;
		  }
		  smoothPtrActive += ((ptrActive ? 1 : 0) - smoothPtrActive) * Math.min(1, dt * 1.8);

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
