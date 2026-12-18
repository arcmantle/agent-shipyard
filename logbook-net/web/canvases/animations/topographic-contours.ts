// Quartermaster Canvas Animation Script (TypeScript)
// Slow, living topographic elevation contours rendered with direct WebGL2
// domain-warped FBM isolines, subtle shaded bands, and gentle pointer ripples.

export const contextType: QuartermasterCanvasContextType = 'webgl2';

export const parameters: QuartermasterCanvasParameters = {
  speed: { type: 'number', label: 'Drift Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  resolutionScale: { type: 'number', label: 'Resolution Scale', default: 0.75, min: 0.35, max: 1, step: 0.05 },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: false },
};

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

float fbmWarp(vec2 p) {
  float value = 0.0;
  float amp = 0.54;
  for (int i = 0; i < 3; i++) {
    value += amp * gnoise(p);
    p = ROT * p * 1.92 + vec2(1.7, 9.2);
    amp *= 0.5;
  }
  return value;
}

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

  // Gentle 3-octave domain warp so elevation ridges curve organically
  vec2 warp = vec2(
    fbmWarp(p * 0.72 + vec2(0.0, t * 0.45)),
    fbmWarp(p * 0.72 + vec2(5.2, -t * 0.35))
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

class TopographicContoursAnimation extends CanvasKit.WebGL2ShaderAnimation {
  constructor() {
    super({
      fragmentShader: FRAGMENT_SHADER_SRC,
      maxGlWidth: 1920,
      maxGlHeight: 1200,
      targetFps: 30,
    });
    this.palette = new CanvasKit.ThemePalette();
    this.pointer = new CanvasKit.SmoothPointer();
    this.lastModeKey = '';
  }

  protected palette: CanvasKit.ThemePalette;
  protected pointer: CanvasKit.SmoothPointer;
  protected lastModeKey: string;

  public override setup(api: QuartermasterCanvasSetupApi): void {
    super.setup(api);
    this.lastModeKey = '';
    const scale = Number(api.params.resolutionScale ?? 0.75);
    this.ensureWebGl(api.canvas, api.gl ?? null, api.width, api.height, api.dpr, scale);
    this.palette.resolve(
      api.theme.accent || '#d6ad4f',
      api.theme.bgCanvas || '#0f141d',
      api.theme.baseMode === 'dark',
    );
  }

  public override render(frame: QuartermasterCanvasFrame): void {
    const { canvas, ctx, gl: hostGl, width, height, dpr, dt, theme, pointer, params } = frame;
    const speed = Number(params.speed ?? 1);
    const scale = Number(params.resolutionScale ?? 0.75);
    const mouseEnabled = Boolean(params.mouseInteraction);
    const isDark = theme.baseMode === 'dark';
    const accent = theme.accent || '#d6ad4f';
    const bgCanvas = theme.bgCanvas || (isDark ? '#0f141d' : '#f0f4f9');
    const modeKey = `${isDark ? 'd' : 'l'}|${accent}|${bgCanvas}|${scale}|${width}x${height}@${dpr}`;
    const forceDraw = !this.hasRenderedFrame || dt <= 0 || modeKey !== this.lastModeKey;

    const stepDt = this.consumeFrameStep(dt, forceDraw);
    if (stepDt === null) return;

    this.lastModeKey = modeKey;
    this.simTime += stepDt * speed;
    this.pointer.update(pointer, width, height, stepDt, mouseEnabled);

    const palette = this.palette.resolve(accent, bgCanvas, isDark);

    if (this.ensureWebGl(canvas, hostGl ?? null, width, height, dpr, scale) && this.program && this.quad) {
      this.program.use();
      this.program.set2f('uResolution', this.glW, this.glH);
      this.program.set1f('uTime', this.simTime);
      this.program.set2f('uPointer', this.pointer.x, this.pointer.y);
      this.program.set1f('uPointerActive', this.pointer.active);
      this.program.set1f('uIsDark', isDark ? 1.0 : 0.0);
      this.program.set3f('uColorBg', palette.bg[0], palette.bg[1], palette.bg[2]);
      this.program.set3f('uColorDeep', palette.deep[0], palette.deep[1], palette.deep[2]);
      this.program.set3f('uColorAccent', palette.accent[0], palette.accent[1], palette.accent[2]);
      this.program.set3f('uColorComp', palette.comp[0], palette.comp[1], palette.comp[2]);
      this.program.set3f('uColorCrest', palette.crest[0], palette.crest[1], palette.crest[2]);

      this.quad.draw();
      this.presentWebGl(frame);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      ctx.clearRect(0, 0, width, height);
      this.renderFallback2D(ctx, width, height, accent, isDark);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.palette.reset();
    this.pointer.reset();
    this.lastModeKey = '';
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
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
          + Math.sin(x * 0.0032 + this.simTime * 0.18 + i * 0.55) * 34
          + Math.cos(x * 0.0017 - this.simTime * 0.11 + i * 0.9) * 22;
        if (x === 0) ctx.moveTo(x, y);
        else ctx.lineTo(x, y);
      }
      ctx.stroke();
    }
    ctx.restore();
  }
}

const animation = new TopographicContoursAnimation();

export function setup(api: QuartermasterCanvasSetupApi): void {
  animation.setup(api);
}

export function resize(api: QuartermasterCanvasResizeApi): void {
  animation.resize(api);
}

export function onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function render(frame: QuartermasterCanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
