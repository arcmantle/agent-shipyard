// Canvas Animation Script (TypeScript)
// Sweeping alpine wind ribbons that sway, bend around the pointer, and fade into the backdrop
// rendered in native WebGPU with instanced anti-aliased ribbon segments.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  density: { type: 'number', label: 'Gust Density', default: 1, min: 0.4, max: 2, step: 0.1 },
  speed: { type: 'number', label: 'Wind Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  turbulence: { type: 'number', label: 'Turbulence', default: 1, min: 0.2, max: 2.2, step: 0.1 },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
};

interface WindRibbon {
  x: number;
  y: number;
  speed: number;
  thickness: number;
  amplitude: number;
  frequency: number;
  phase: number;
  tilt: number;
  tailFade: number;
  alpha: number;
  accentBlend: number;
}

interface SavedWindState {
  width: number;
  height: number;
  ribbons: [number, number, number, number, number, number, number, number, number, number, number][];
}

const MAX_RIBBONS = 48;
const SEGMENTS_PER_RIBBON = 28;
const MAX_SEGMENTS = MAX_RIBBONS * SEGMENTS_PER_RIBBON;
const TAU = Math.PI * 2;
const POINTER_RADIUS = 190;

const RIBBON_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport, z = 0, w = 0
};

struct SegmentInstance {
  pts: vec4<f32>,   // xy = p0, zw = p1 (CSS px)
  style: vec4<f32>, // x = halfWidth0, y = halfWidth1, z = alpha0, w = alpha1
  color: vec4<f32>, // rgb = blended ribbon color, w = 0
};

struct SegOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) local: vec2<f32>, // x = along [0..1], y = signed perp distance in CSS px
  @location(1) halfW: f32,
  @location(2) alpha: f32,
  @location(3) color: vec3<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> segments: array<SegmentInstance>;

@vertex
fn vs_seg(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> SegOut {
  let seg = segments[iid];
  let p0 = seg.pts.xy;
  let p1 = seg.pts.zw;
  let delta = p1 - p0;
  let len = max(length(delta), 0.001);
  let dir = delta / len;
  let perp = vec2<f32>(-dir.y, dir.x);

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(0.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(0.0, 1.0),
    vec2<f32>(0.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid];
  let halfW = mix(seg.style.x, seg.style.y, c.x);
  let pad = halfW + 1.4;

  // Small lengthwise overlap prevents hairline seams between joined curve segments.
  let overlap = dir * ((c.x - 0.5) * 1.2);
  let worldPos = mix(p0, p1, c.x) + overlap + perp * (c.y * pad);
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: SegOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.local = vec2<f32>(c.x, c.y * pad);
  out.halfW = halfW;
  out.alpha = mix(seg.style.z, seg.style.w, c.x);
  out.color = seg.color.rgb;
  return out;
}

@fragment
fn fs_seg(in: SegOut) -> @location(0) vec4<f32> {
  let aa = 1.0 - smoothstep(max(0.0, in.halfW - 0.45), in.halfW + 1.05, abs(in.local.y));
  let a = in.alpha * aa;
  if (a < 0.002) {
    discard;
  }
  return vec4<f32>(in.color * a, a);
}
`;

class GustsOfWindAnimation extends CanvasKit.WebGPUAnimation<SavedWindState> {
  protected static round(value: number, scale: number): number {
    return Math.round(value * scale) / scale;
  }

  protected static targetRibbonCount(height: number, density: number): number {
    const base = Math.max(12, Math.round(height / 60));
    return Math.min(MAX_RIBBONS, Math.max(6, Math.round(base * density)));
  }

  protected static createRibbon(width: number, height: number, startX?: number): WindRibbon {
    const depth = 0.45 + Math.random() * 0.85;
    return {
      x: startX ?? Math.random() * width,
      y: Math.random() * height,
      speed: (1.1 + depth * 2.8) * 60,
      thickness: 1.2 + depth * 2.2,
      amplitude: 8 + depth * 24,
      frequency: (0.008 + Math.random() * 0.02) * 60,
      phase: Math.random() * TAU,
      tilt: (Math.random() - 0.5) * 24,
      tailFade: 0.2 + Math.random() * 0.45,
      alpha: 0.14 + Math.random() * 0.24,
      accentBlend: 0.2 + Math.random() * 0.55,
    };
  }

  constructor() {
    super({ maxGpuWidth: 1920, maxGpuHeight: 1200, targetFps: 60 });
    this.ribbons = [];
    this.viewData = new Float32Array(4);
    this.segData = new Float32Array(MAX_SEGMENTS * 12);
    this.segCount = 0;
    this.lastW = 1;
    this.lastH = 1;
    this.lastViewW = 0;
    this.lastViewH = 0;
    this.palette = new CanvasKit.ThemePalette();
    this.smoothPointer = new CanvasKit.SmoothPointer();

    this.pipeline = null;
    this.viewBuf = null;
    this.segBuf = null;
    this.bindGroup = null;
  }

  protected ribbons: WindRibbon[];
  protected viewData: Float32Array;
  protected segData: Float32Array;
  protected segCount: number;
  protected lastW: number;
  protected lastH: number;
  protected lastViewW: number;
  protected lastViewH: number;
  protected palette: CanvasKit.ThemePalette;
  protected smoothPointer: CanvasKit.SmoothPointer;

  protected pipeline: any;
  protected viewBuf: any;
  protected segBuf: any;
  protected bindGroup: any;

  protected override onGpuInit(): void {
    this.pipeline = this.createRenderPipeline({
      code: RIBBON_WGSL,
      vertexEntryPoint: 'vs_seg',
      fragmentEntryPoint: 'fs_seg',
      blend: CanvasKit.GPUBlend.premultiplied,
    });
    this.viewBuf = this.createUniformBuffer(this.viewData.byteLength);
    this.segBuf = this.createStorageBuffer(this.segData.byteLength);
    this.bindGroup = this.createBindGroup(this.pipeline, [this.viewBuf, this.segBuf]);
  }

  protected override onGpuRelease(): void {
    this.viewBuf?.destroy();
    this.segBuf?.destroy();
    this.pipeline = null;
    this.viewBuf = null;
    this.segBuf = null;
    this.bindGroup = null;
    this.lastViewW = 0;
    this.lastViewH = 0;
  }

  public override setup(api: CanvasSetupApi<SavedWindState>): void {
    super.setup(api);
    this.ribbons.length = 0;
    this.smoothPointer.reset();
    this.lastW = api.width;
    this.lastH = api.height;
    const density = Number(api.params.density ?? 1);

    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr);
    if (this.restoreSavedRibbons(api.savedState, api.width, api.height, density)) {
      return;
    }
    this.adjustRibbonCount(api.width, api.height, density);
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    this.adjustRibbonCount(api.width, api.height, Number(api.params.density ?? 1));
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    this.scaleRibbons(api.previousWidth, api.previousHeight, api.width, api.height);
    this.adjustRibbonCount(api.width, api.height, Number(api.params.density ?? 1));
    this.lastW = api.width;
    this.lastH = api.height;
  }

  public override saveState(): SavedWindState {
    return {
      width: this.lastW,
      height: this.lastH,
      ribbons: this.ribbons.map((r) => [
        GustsOfWindAnimation.round(r.x, 10),
        GustsOfWindAnimation.round(r.y, 10),
        GustsOfWindAnimation.round(r.speed, 10),
        GustsOfWindAnimation.round(r.thickness, 100),
        GustsOfWindAnimation.round(r.amplitude, 10),
        GustsOfWindAnimation.round(r.frequency, 1000),
        GustsOfWindAnimation.round(r.phase, 100),
        GustsOfWindAnimation.round(r.tilt, 10),
        GustsOfWindAnimation.round(r.tailFade, 100),
        GustsOfWindAnimation.round(r.alpha, 100),
        GustsOfWindAnimation.round(r.accentBlend, 100),
      ]),
    };
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, ctx, gpu, width, height, dpr, dt, theme, pointer, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    this.lastW = width;
    this.lastH = height;

    const speed = Math.max(0.1, Number(params.speed ?? 1));
    const turbulence = Math.max(0.1, Number(params.turbulence ?? 1));
    const mouseEnabled = params.mouseInteraction !== false;
    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;

    this.smoothPointer.update(pointer, width, height, safeDt, mouseEnabled);

    const trailLength = Math.max(160, Math.round(width * 0.24));
    this.advanceRibbons(width, height, safeDt, speed, trailLength);

    const isDark = theme.baseMode === 'dark';
    const pal = this.palette.resolve(theme.accent, theme.bgCanvas, isDark);
    const textRgb = CanvasKit.parseCssColor(
      theme.textPrimary,
      isDark ? [0.89, 0.87, 0.87] : [0.16, 0.22, 0.32],
    );
    const accentRgb = CanvasKit.parseCssColor(theme.accent, pal.accent);

    this.packSegments(trailLength, turbulence, textRgb, accentRgb, mouseEnabled);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr) && this.gpuDevice) {
      this.renderWebGpu(width, height);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.ribbons.length = 0;
    this.segCount = 0;
    this.palette.reset();
    this.smoothPointer.reset();
  }

  protected advanceRibbons(
    width: number,
    height: number,
    dt: number,
    speed: number,
    trailLength: number,
  ): void {
    const t = this.simTime;
    for (let i = 0; i < this.ribbons.length; i++) {
      const r = this.ribbons[i];
      const drift = Math.sin(t * 0.7 + r.phase) * 21;
      r.x += (r.speed + drift) * speed * dt;
      r.phase = (r.phase + r.frequency * speed * dt) % TAU;

      if (r.x > width + 80) {
        const next = GustsOfWindAnimation.createRibbon(width, height, -trailLength - Math.random() * 140);
        r.x = next.x;
        r.y = next.y;
        r.speed = next.speed;
        r.thickness = next.thickness;
        r.amplitude = next.amplitude;
        r.frequency = next.frequency;
        r.phase = next.phase;
        r.tilt = next.tilt;
        r.tailFade = next.tailFade;
        r.alpha = next.alpha;
        r.accentBlend = next.accentBlend;
      }

      if (r.y < -80) r.y = height + 40;
      if (r.y > height + 80) r.y = -40;
    }
  }

  protected sampleRibbonY(
    ribbon: WindRibbon,
    progress: number,
    x: number,
    turbulence: number,
    ptrActive: boolean,
    ptrX: number,
    ptrY: number,
    ptrWeight: number,
  ): number {
    const t = this.simTime;
    const sway = Math.sin(t * 1.8 + ribbon.phase + progress * 5.2) * ribbon.amplitude * turbulence;
    const gust = Math.sin(t * 2.5 + progress * 7.0 + ribbon.phase) * 6 * turbulence;
    let y = ribbon.y + sway + gust + progress * ribbon.tilt;

    if (ptrActive) {
      const dx = x - ptrX;
      const dy = y - ptrY;
      const dist = Math.hypot(dx, dy);
      if (dist < POINTER_RADIUS) {
        const falloff = 1 - dist / POINTER_RADIUS;
        const bendSign = dy >= 0 ? 1 : -1;
        y += bendSign * falloff * falloff * 38 * ptrWeight;
      }
    }
    return y;
  }

  protected ribbonProfileAlpha(ribbon: WindRibbon, progress: number): number {
    // Smooth ramp from 0 at tail, peak near 30%, soft fade toward leading tip.
    const headFade = Math.sin(progress * Math.PI);
    const body = progress < 0.25
      ? progress / 0.25
      : 1 - ((progress - 0.25) / 0.75) * (1 - ribbon.tailFade * 0.35);
    return ribbon.alpha * Math.max(0, body) * Math.pow(Math.max(0, headFade), 0.55);
  }

  protected packSegments(
    trailLength: number,
    turbulence: number,
    textRgb: CanvasRgb,
    accentRgb: CanvasRgb,
    mouseEnabled: boolean,
  ): void {
    const ptrActive = mouseEnabled && this.smoothPointer.active > 0.02;
    const ptrX = this.smoothPointer.x;
    const ptrY = this.smoothPointer.y;
    const ptrWeight = this.smoothPointer.active;
    const out = this.segData;
    let count = 0;

    for (let rIdx = 0; rIdx < this.ribbons.length; rIdx++) {
      const ribbon = this.ribbons[rIdx];
      const rgb = CanvasKit.lerpRgb(textRgb, accentRgb, ribbon.accentBlend);

      let prevX = ribbon.x;
      let prevY = this.sampleRibbonY(ribbon, 0, prevX, turbulence, ptrActive, ptrX, ptrY, ptrWeight);
      let prevHalfW = ribbon.thickness * 0.2;
      let prevAlpha = this.ribbonProfileAlpha(ribbon, 0);

      for (let step = 1; step <= SEGMENTS_PER_RIBBON; step++) {
        if (count >= MAX_SEGMENTS) break;
        const progress = step / SEGMENTS_PER_RIBBON;
        const x = ribbon.x + progress * trailLength;
        const y = this.sampleRibbonY(ribbon, progress, x, turbulence, ptrActive, ptrX, ptrY, ptrWeight);
        const taper = 0.25 + 0.75 * Math.sin(progress * Math.PI);
        const halfW = ribbon.thickness * 0.5 * taper;
        const alpha = this.ribbonProfileAlpha(ribbon, progress);

        const base = count * 12;
        out[base] = prevX;
        out[base + 1] = prevY;
        out[base + 2] = x;
        out[base + 3] = y;
        out[base + 4] = prevHalfW;
        out[base + 5] = halfW;
        out[base + 6] = prevAlpha;
        out[base + 7] = alpha;
        out[base + 8] = rgb[0];
        out[base + 9] = rgb[1];
        out[base + 10] = rgb[2];
        out[base + 11] = 0;
        count++;

        prevX = x;
        prevY = y;
        prevHalfW = halfW;
        prevAlpha = alpha;
      }
      if (count >= MAX_SEGMENTS) break;
    }

    this.segCount = count;
  }

  protected renderWebGpu(width: number, height: number): void {
    const viewW = Math.max(1, width);
    const viewH = Math.max(1, height);
    if (viewW !== this.lastViewW || viewH !== this.lastViewH) {
      this.lastViewW = viewW;
      this.lastViewH = viewH;
      this.viewData[0] = viewW;
      this.viewData[1] = viewH;
      this.viewData[2] = 0;
      this.viewData[3] = 0;
      this.gpuDevice.queue.writeBuffer(this.viewBuf, 0, this.viewData);
    }

    if (this.segCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.segBuf, 0, this.segData, 0, this.segCount * 12);
    }

    const encoder = this.gpuDevice.createCommandEncoder();
    const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
    if (!pass) return;

    if (this.segCount > 0) {
      pass.setPipeline(this.pipeline);
      pass.setBindGroup(0, this.bindGroup);
      pass.draw(6, this.segCount);
    }

    pass.end();
    this.gpuDevice.queue.submit([encoder.finish()]);
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
  ): void {
    ctx.clearRect(0, 0, width, height);
    ctx.lineCap = 'round';
    for (let i = 0; i < this.segCount; i++) {
      const base = i * 12;
      const alpha = (this.segData[base + 6] + this.segData[base + 7]) * 0.5;
      if (alpha < 0.005) continue;
      const r = Math.round(this.segData[base + 8] * 255);
      const g = Math.round(this.segData[base + 9] * 255);
      const b = Math.round(this.segData[base + 10] * 255);
      ctx.strokeStyle = `rgba(${r},${g},${b},${alpha.toFixed(3)})`;
      ctx.lineWidth = this.segData[base + 4] + this.segData[base + 5];
      ctx.beginPath();
      ctx.moveTo(this.segData[base], this.segData[base + 1]);
      ctx.lineTo(this.segData[base + 2], this.segData[base + 3]);
      ctx.stroke();
    }
  }

  protected restoreSavedRibbons(
    saved: SavedWindState | null,
    width: number,
    height: number,
    density: number,
  ): boolean {
    if (
      !saved
      || typeof saved !== 'object'
      || typeof saved.width !== 'number' || !Number.isFinite(saved.width) || saved.width <= 0
      || typeof saved.height !== 'number' || !Number.isFinite(saved.height) || saved.height <= 0
      || !Array.isArray(saved.ribbons)
    ) {
      return false;
    }

    for (let i = 0; i < saved.ribbons.length && this.ribbons.length < MAX_RIBBONS; i++) {
      const item = saved.ribbons[i];
      if (
        Array.isArray(item)
        && item.length >= 11
        && item.slice(0, 11).every((n) => typeof n === 'number' && Number.isFinite(n))
        && item[3] > 0
      ) {
        this.ribbons.push({
          x: item[0],
          y: item[1],
          speed: item[2],
          thickness: item[3],
          amplitude: item[4],
          frequency: item[5],
          phase: item[6],
          tilt: item[7],
          tailFade: item[8],
          alpha: item[9],
          accentBlend: item[10],
        });
      }
    }

    if (this.ribbons.length === 0) return false;
    if (saved.width !== width || saved.height !== height) {
      this.scaleRibbons(saved.width, saved.height, width, height);
    }
    this.adjustRibbonCount(width, height, density);
    return true;
  }

  protected scaleRibbons(prevW: number, prevH: number, width: number, height: number): void {
    const sx = width / Math.max(1, prevW);
    const sy = height / Math.max(1, prevH);
    for (let i = 0; i < this.ribbons.length; i++) {
      const r = this.ribbons[i];
      r.x *= sx;
      r.y = Math.min(height, Math.max(0, r.y * sy));
    }
  }

  protected adjustRibbonCount(width: number, height: number, density: number): void {
    const target = GustsOfWindAnimation.targetRibbonCount(height, density);
    while (this.ribbons.length < target) {
      this.ribbons.push(GustsOfWindAnimation.createRibbon(width, height));
    }
    if (this.ribbons.length > target) {
      this.ribbons.length = target;
    }
  }
}

const animation = new GustsOfWindAnimation();

export function setup(api: CanvasSetupApi<SavedWindState>): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedWindState {
  return animation.saveState();
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
