// Canvas Animation Script (TypeScript)
// Slow, living topographic elevation contours rendered with native WebGPU WGSL
// domain-warped FBM isolines, subtle shaded bands, and gentle pointer ripples.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  speed: { type: 'number', label: 'Drift Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  resolutionScale: { type: 'number', label: 'Resolution Scale', default: 0.85, min: 0.35, max: 1, step: 0.05 },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: false },
};

const SHADER_WGSL = `
struct Uniforms {
  resTime: vec4<f32>,     // xy = resolution, z = time, w = isDark
  ptrInfo: vec4<f32>,     // xy = pointer (0..1), z = pointerActive
  colorBg: vec4<f32>,
  colorDeep: vec4<f32>,
  colorAccent: vec4<f32>,
  colorComp: vec4<f32>,
  colorCrest: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u: Uniforms;

fn hash2(pIn: vec2<f32>) -> vec2<f32> {
  let p = vec2<f32>(
    dot(pIn, vec2<f32>(127.1, 311.7)),
    dot(pIn, vec2<f32>(269.5, 183.3)),
  );
  return -1.0 + 2.0 * fract(sin(p) * 43758.5453123);
}

fn gnoise(p: vec2<f32>) -> f32 {
  let i = floor(p);
  let f = fract(p);
  let w = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

  let a = dot(hash2(i + vec2<f32>(0.0, 0.0)), f - vec2<f32>(0.0, 0.0));
  let b = dot(hash2(i + vec2<f32>(1.0, 0.0)), f - vec2<f32>(1.0, 0.0));
  let c = dot(hash2(i + vec2<f32>(0.0, 1.0)), f - vec2<f32>(0.0, 1.0));
  let d = dot(hash2(i + vec2<f32>(1.0, 1.0)), f - vec2<f32>(1.0, 1.0));

  return mix(mix(a, b, w.x), mix(c, d, w.x), w.y);
}

fn rot2(p: vec2<f32>) -> vec2<f32> {
  return vec2<f32>(0.80 * p.x + 0.60 * p.y, -0.60 * p.x + 0.80 * p.y);
}

fn fbmWarp(pIn: vec2<f32>) -> f32 {
  var p = pIn;
  var value: f32 = 0.0;
  var amp: f32 = 0.54;
  for (var i: i32 = 0; i < 3; i = i + 1) {
    value = value + amp * gnoise(p);
    p = rot2(p) * 1.92 + vec2<f32>(1.7, 9.2);
    amp = amp * 0.5;
  }
  return value;
}

fn fbm(pIn: vec2<f32>) -> f32 {
  var p = pIn;
  var value: f32 = 0.0;
  var amp: f32 = 0.52;
  for (var i: i32 = 0; i < 4; i = i + 1) {
    value = value + amp * gnoise(p);
    p = rot2(p) * 1.92 + vec2<f32>(1.7, 9.2);
    amp = amp * 0.5;
  }
  return value;
}

@fragment
fn fs_main(@builtin(position) fragCoord: vec4<f32>) -> @location(0) vec4<f32> {
  let res = u.resTime.xy;
  let minDim = min(res.x, res.y);
  let uv = (fragCoord.xy - 0.5 * res) / minDim;

  // Slow, endless nautical chart drift
  let t = u.resTime.z * 0.038;
  let p = uv * 2.15 + vec2<f32>(t * 0.9, t * 0.55);

  // Gentle 3-octave domain warp so elevation ridges curve organically
  let warp = vec2<f32>(
    fbmWarp(p * 0.72 + vec2<f32>(0.0, t * 0.45)),
    fbmWarp(p * 0.72 + vec2<f32>(5.2, -t * 0.35)),
  );
  var h = fbm(p + warp * 0.68);

  // Subtle elevation swell under the pointer (top-left origin matches pointer directly)
  let ptrActive = u.ptrInfo.z;
  if (ptrActive > 0.01) {
    let ptrUv = (u.ptrInfo.xy - 0.5) * (res / minDim);
    let pd = length(uv - ptrUv);
    h = h + exp(-pd * pd * 7.5) * 0.16 * ptrActive;
  }

  // Screen-space derivative anti-aliased major & minor topographic isolines
  let minorFreq: f32 = 18.0;
  let majorFreq: f32 = 4.5;

  let mVal = h * minorFreq;
  let mDist = abs(fract(mVal - 0.5) - 0.5) / max(fwidth(mVal), 1e-4);
  let minorLine = 1.0 - smoothstep(0.55, 1.55, mDist);

  let MVal = h * majorFreq;
  let MDist = abs(fract(MVal - 0.5) - 0.5) / max(fwidth(MVal), 1e-4);
  let majorLine = 1.0 - smoothstep(0.65, 1.85, MDist);

  // Soft terraced elevation shading between contours
  let elev = clamp(h * 0.85 + 0.52, 0.0, 1.0);
  let terrace = floor(h * majorFreq) / majorFreq;
  let bandTint = clamp(terrace * 0.75 + 0.5, 0.0, 1.0);

  var col = vec3<f32>(0.0);
  var alpha: f32 = 0.0;

  if (u.resTime.w > 0.5) {
    let terrain = mix(u.colorBg.rgb, u.colorDeep.rgb, 0.45 + 0.45 * bandTint);
    let minorCol = mix(u.colorDeep.rgb, u.colorAccent.rgb, 0.55 + 0.35 * elev);
    let majorCol = mix(u.colorAccent.rgb, u.colorCrest.rgb, 0.42 + 0.35 * elev);
    col = terrain;
    col = mix(col, minorCol, minorLine * 0.72);
    col = mix(col, majorCol, majorLine * 0.92);
    col = col + u.colorComp.rgb * smoothstep(0.58, 0.95, elev) * 0.08;
    alpha = clamp(0.14 * bandTint + minorLine * 0.36 + majorLine * 0.74, 0.0, 0.92);
  } else {
    let terrain = mix(u.colorBg.rgb, u.colorDeep.rgb, 0.20 * bandTint);
    let minorCol = mix(u.colorDeep.rgb, u.colorAccent.rgb, 0.52);
    let majorCol = mix(u.colorAccent.rgb, u.colorCrest.rgb, 0.45);
    col = terrain;
    col = mix(col, minorCol, minorLine * 0.55);
    col = mix(col, majorCol, majorLine * 0.85);
    alpha = clamp(0.06 * bandTint + minorLine * 0.22 + majorLine * 0.54, 0.0, 0.66);
  }

  col = clamp(col, vec3<f32>(0.0), vec3<f32>(1.0));
  return vec4<f32>(col * alpha, alpha);
}
`;

class TopographicContoursAnimation extends CanvasKit.WebGPUShaderAnimation {
  constructor() {
    super({
      shaderCode: SHADER_WGSL,
      maxGpuWidth: 2560,
      maxGpuHeight: 1600,
      targetFps: 60,
    });
    this.palette = new CanvasKit.ThemePalette();
    this.pointer = new CanvasKit.SmoothPointer();
    this.uniformData = new Float32Array(28);
    this.uniformBuffer = null;
    this.bindGroup = null;
  }

  protected palette: CanvasKit.ThemePalette;
  protected pointer: CanvasKit.SmoothPointer;
  protected uniformData: Float32Array;
  protected uniformBuffer: any;
  protected bindGroup: any;

  protected override onGpuInit(): void {
    super.onGpuInit(this.gpuW, this.gpuH);
    this.uniformBuffer = this.createUniformBuffer(this.uniformData.byteLength);
    this.bindGroup = this.createBindGroup(this.gpuPipeline, [this.uniformBuffer]);
  }

  protected override onGpuRelease(): void {
    this.uniformBuffer?.destroy();
    this.uniformBuffer = null;
    this.bindGroup = null;
    super.onGpuRelease();
  }

  public override setup(api: CanvasSetupApi): void {
    super.setup(api);
    const scale = Number(api.params.resolutionScale ?? 0.85);
    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr, scale);
    this.palette.resolve(
      api.theme.accent || '#d6ad4f',
      api.theme.bgCanvas || '#0f141d',
      api.theme.baseMode === 'dark',
    );
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, ctx, gpu, width, height, dpr, dt, theme, pointer, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    const speed = Number(params.speed ?? 1);
    const scale = Number(params.resolutionScale ?? 0.85);
    const mouseEnabled = Boolean(params.mouseInteraction);
    const isDark = theme.baseMode === 'dark';
    const accent = theme.accent || '#d6ad4f';
    const bgCanvas = theme.bgCanvas || (isDark ? '#0f141d' : '#f0f4f9');

    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;
    this.simTime += safeDt * speed;
    this.pointer.update(pointer, width, height, safeDt, mouseEnabled);

    const palette = this.palette.resolve(accent, bgCanvas, isDark);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr, scale) && this.gpuDevice && this.gpuPipeline) {
      if (this.uniformBuffer && this.bindGroup) {
        const u = this.uniformData;
        u[0] = this.gpuW;
        u[1] = this.gpuH;
        u[2] = this.simTime;
        u[3] = isDark ? 1.0 : 0.0;
        u[4] = this.pointer.x;
        u[5] = this.pointer.y;
        u[6] = this.pointer.active;
        u[7] = 0;
        u[8] = palette.bg[0];
        u[9] = palette.bg[1];
        u[10] = palette.bg[2];
        u[11] = 0;
        u[12] = palette.deep[0];
        u[13] = palette.deep[1];
        u[14] = palette.deep[2];
        u[15] = 0;
        u[16] = palette.accent[0];
        u[17] = palette.accent[1];
        u[18] = palette.accent[2];
        u[19] = 0;
        u[20] = palette.comp[0];
        u[21] = palette.comp[1];
        u[22] = palette.comp[2];
        u[23] = 0;
        u[24] = palette.crest[0];
        u[25] = palette.crest[1];
        u[26] = palette.crest[2];
        u[27] = 0;

        this.gpuDevice.queue.writeBuffer(this.uniformBuffer, 0, u);
        const encoder = this.gpuDevice.createCommandEncoder();
        const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
        if (pass) {
          pass.setPipeline(this.gpuPipeline);
          pass.setBindGroup(0, this.bindGroup);
          pass.draw(3);
          pass.end();
          this.gpuDevice.queue.submit([encoder.finish()]);
        }
      }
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

export function setup(api: CanvasSetupApi): void {
  animation.setup(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
