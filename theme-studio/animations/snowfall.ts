// Canvas Animation Script (TypeScript)
// Layered 6-armed snow crystals that drift slowly and react to pointer motion in native WebGPU.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  density: { type: 'number', label: 'Snow Density', default: 1, min: 0.4, max: 2, step: 0.1 },
  speed: { type: 'number', label: 'Fall Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  wind: { type: 'number', label: 'Wind Drift', default: 0, min: -1.5, max: 1.5, step: 0.1 },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
};

interface Flake {
  x: number;
  y: number;
  radius: number;
  fallSpeed: number;
  drift: number;
  wobble: number;
  phase: number;
  alpha: number;
  depth: number;
  lateralVelocity: number;
}

interface SavedSnowfallState {
  width: number;
  height: number;
  flakes: [number, number, number, number, number, number, number, number, number, number][];
}

const MAX_FLAKES = 420;
const TAU = Math.PI * 2;

const SNOWFLAKE_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport, z = 0, w = 0
  colors: vec4<f32>,   // rgb = crystal color, w = 0
  haloColor: vec4<f32>,// rgb = soft ambient halo color, w = 0
};

struct FlakeInstance {
  geom: vec4<f32>,  // xy = pos (CSS px), z = baseRadius (CSS px), w = rotation (rad)
  style: vec4<f32>, // x = crystalAlpha, y = depth, z = 0, w = 0
};

struct FlakeOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) localPx: vec2<f32>, // rotated local coords in CSS px
  @location(1) baseRadius: f32,
  @location(2) alpha: f32,
  @location(3) depth: f32,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> flakes: array<FlakeInstance>;

const PI: f32 = 3.14159265359;
const SECTOR: f32 = 1.04719755120; // PI / 3

fn sdSegment(p: vec2<f32>, a: vec2<f32>, b: vec2<f32>) -> f32 {
  let pa = p - a;
  let ba = b - a;
  let h = clamp(dot(pa, ba) / max(0.0001, dot(ba, ba)), 0.0, 1.0);
  return length(pa - ba * h);
}

@vertex
fn vs_flake(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> FlakeOut {
  let f = flakes[iid];
  let r = f.geom.z;
  let extent = r * 2.8 + 2.0;

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid] * extent;
  let worldPos = f.geom.xy + c;
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  let rot = f.geom.w;
  let cs = cos(rot);
  let sn = sin(rot);
  let localRot = vec2<f32>(c.x * cs + c.y * sn, -c.x * sn + c.y * cs);

  var out: FlakeOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.localPx = localRot;
  out.baseRadius = r;
  out.alpha = f.style.x;
  out.depth = f.style.y;
  return out;
}

@fragment
fn fs_flake(in: FlakeOut) -> @location(0) vec4<f32> {
  let r = in.baseRadius;
  let crystalR = r * 2.1;
  let dCenter = length(in.localPx);

  // Fold into 6-fold rotational symmetry with bilateral mirror across each crystal arm.
  let angle = atan2(in.localPx.x, -in.localPx.y);
  let wrapped = angle - SECTOR * floor((angle + SECTOR * 0.5) / SECTOR);
  let folded = vec2<f32>(abs(sin(wrapped)) * dCenter, cos(wrapped) * dCenter);

  let armDist = sdSegment(folded, vec2<f32>(0.0, 0.0), vec2<f32>(0.0, crystalR));
  let barbDist = sdSegment(
    folded,
    vec2<f32>(0.0, crystalR * 0.55),
    vec2<f32>(crystalR * 0.22, crystalR * 0.72),
  );
  let minDist = min(armDist, barbDist);

  let halfStroke = max(0.45, crystalR * 0.12);
  let crystalMask = 1.0 - smoothstep(max(0.0, halfStroke - 0.35), halfStroke + 0.65, minDist);
  let coreMask = 1.0 - smoothstep(max(0.0, r * 0.55 - 0.4), r * 0.55 + 0.5, dCenter);
  let haloMask = 1.0 - smoothstep(0.0, r * 2.6, dCenter);

  let crystalA = crystalMask * in.alpha;
  let coreA = coreMask * (0.12 * in.depth);
  let haloA = haloMask * haloMask * (0.08 * in.depth);

  let totalA = clamp(crystalA + coreA + haloA, 0.0, 1.0);
  if (totalA < 0.002) {
    discard;
  }

  let rgb = v.colors.rgb * (crystalA + coreA) + v.haloColor.rgb * haloA;
  return vec4<f32>(rgb, totalA);
}
`;

class SnowfallAnimation extends CanvasKit.WebGPUAnimation<SavedSnowfallState> {
  protected static round(value: number, scale: number): number {
    return Math.round(value * scale) / scale;
  }

  protected static targetFlakeCount(width: number, height: number, density: number): number {
    const base = Math.max(90, Math.round((width * height) / 24000));
    return Math.min(MAX_FLAKES, Math.max(30, Math.round(base * density)));
  }

  protected static createFlake(width: number, height: number, startY?: number): Flake {
    const depth = 0.45 + Math.random() * 0.85;
    return {
      x: Math.random() * width,
      y: startY ?? Math.random() * height,
      radius: 1 + depth * 2.6,
      fallSpeed: (0.35 + depth * 1.05) * 60,
      drift: (Math.random() - 0.5) * 0.5 * 60,
      wobble: 0.6 + Math.random() * 1.4,
      phase: Math.random() * TAU,
      alpha: 0.24 + Math.random() * 0.36,
      depth,
      lateralVelocity: 0,
    };
  }

  constructor() {
    super({ maxGpuWidth: 1920, maxGpuHeight: 1200, targetFps: 60 });
    this.flakes = [];
    this.viewData = new Float32Array(12);
    this.flakeData = new Float32Array(MAX_FLAKES * 8);
    this.lastW = 1;
    this.lastH = 1;
    this.prevPtrX = 0;
    this.prevPtrY = 0;
    this.hadPrevPtr = false;
    this.palette = new CanvasKit.ThemePalette();

    this.pipeline = null;
    this.viewBuf = null;
    this.flakeBuf = null;
    this.bindGroup = null;
  }

  protected flakes: Flake[];
  protected viewData: Float32Array;
  protected flakeData: Float32Array;
  protected lastW: number;
  protected lastH: number;
  protected prevPtrX: number;
  protected prevPtrY: number;
  protected hadPrevPtr: boolean;
  protected palette: CanvasKit.ThemePalette;

  protected pipeline: any;
  protected viewBuf: any;
  protected flakeBuf: any;
  protected bindGroup: any;

  protected override onGpuInit(): void {
    this.pipeline = this.createRenderPipeline({
      code: SNOWFLAKE_WGSL,
      vertexEntryPoint: 'vs_flake',
      fragmentEntryPoint: 'fs_flake',
      blend: CanvasKit.GPUBlend.premultiplied,
    });
    this.viewBuf = this.createUniformBuffer(this.viewData.byteLength);
    this.flakeBuf = this.createStorageBuffer(this.flakeData.byteLength);
    this.bindGroup = this.createBindGroup(this.pipeline, [this.viewBuf, this.flakeBuf]);
  }

  protected override onGpuRelease(): void {
    this.viewBuf?.destroy();
    this.flakeBuf?.destroy();
    this.pipeline = null;
    this.viewBuf = null;
    this.flakeBuf = null;
    this.bindGroup = null;
  }

  public override setup(api: CanvasSetupApi<SavedSnowfallState>): void {
    super.setup(api);
    this.flakes.length = 0;
    this.hadPrevPtr = false;
    this.lastW = api.width;
    this.lastH = api.height;
    const density = Number(api.params.density ?? 1);

    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr);
    if (this.restoreSavedFlies(api.savedState, api.width, api.height, density)) {
      return;
    }
    this.adjustFlakeCount(api.width, api.height, density);
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    this.adjustFlakeCount(api.width, api.height, Number(api.params.density ?? 1));
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    this.scaleFlakes(api.previousWidth, api.previousHeight, api.width, api.height);
    this.adjustFlakeCount(api.width, api.height, Number(api.params.density ?? 1));
    this.lastW = api.width;
    this.lastH = api.height;
  }

  public override saveState(): SavedSnowfallState {
    return {
      width: this.lastW,
      height: this.lastH,
      flakes: this.flakes.map((f) => [
        SnowfallAnimation.round(f.x, 10),
        SnowfallAnimation.round(f.y, 10),
        SnowfallAnimation.round(f.radius, 100),
        SnowfallAnimation.round(f.fallSpeed, 10),
        SnowfallAnimation.round(f.drift, 10),
        SnowfallAnimation.round(f.wobble, 100),
        SnowfallAnimation.round(f.phase, 100),
        SnowfallAnimation.round(f.alpha, 100),
        SnowfallAnimation.round(f.depth, 100),
        SnowfallAnimation.round(f.lateralVelocity, 100),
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
    const wind = Number(params.wind ?? 0);
    const mouseEnabled = params.mouseInteraction !== false;
    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;

    let ptrDeltaX = 0;
    let ptrDeltaY = 0;
    if (mouseEnabled && pointer.active) {
      if (this.hadPrevPtr) {
        ptrDeltaX = Math.max(-45, Math.min(45, pointer.x - this.prevPtrX));
        ptrDeltaY = Math.max(-45, Math.min(45, pointer.y - this.prevPtrY));
      }
      this.prevPtrX = pointer.x;
      this.prevPtrY = pointer.y;
      this.hadPrevPtr = true;
    } else {
      this.hadPrevPtr = false;
    }

    const influenceRadius = Math.max(48, Math.min(width, height) * 0.085);
    const displacementRadius = influenceRadius * 0.52;
    this.advanceAndPackFlakes(
      width,
      height,
      safeDt,
      speed,
      wind,
      mouseEnabled && pointer.active,
      pointer.x,
      pointer.y,
      ptrDeltaX,
      ptrDeltaY,
      influenceRadius,
      displacementRadius,
    );

    const isDark = theme.baseMode === 'dark';
    const pal = this.palette.resolve(theme.accent, theme.bgCanvas, isDark);
    const crystalRgb = CanvasKit.parseCssColor(
      theme.textPrimary,
      isDark ? [0.93, 0.95, 0.98] : [0.22, 0.30, 0.42],
    );
    const haloRgb = CanvasKit.parseCssColor(theme.tokens['--bg-hover'], pal.crest);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr) && this.gpuDevice) {
      this.renderWebGpu(width, height, crystalRgb, haloRgb);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height, crystalRgb);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.flakes.length = 0;
    this.palette.reset();
    this.hadPrevPtr = false;
  }

  protected advanceAndPackFlakes(
    width: number,
    height: number,
    dt: number,
    speed: number,
    wind: number,
    ptrActive: boolean,
    ptrX: number,
    ptrY: number,
    ptrDeltaX: number,
    ptrDeltaY: number,
    influenceRadius: number,
    displacementRadius: number,
  ): void {
    const dtFrames = dt * 60;
    const lateralDecay = Math.pow(0.95, dtFrames);
    const count = Math.min(MAX_FLAKES, this.flakes.length);

    for (let i = 0; i < count; i++) {
      const f = this.flakes[i];
      f.phase = (f.phase + 0.6 * f.wobble * speed * dt) % TAU;

      const dx = ptrX - f.x;
      const dy = ptrY - f.y;
      const distance = Math.hypot(dx, dy);
      const influence = ptrActive ? Math.max(0, 1 - distance / influenceRadius) : 0;
      const safeDist = Math.max(distance, 0.001);
      const sway = Math.sin(f.phase) * 19.2 * f.depth;
      const gustX = ptrDeltaX * 4.8 * f.depth * influence;
      const gustY = Math.max(0, ptrDeltaY) * 0.72 * influence;
      const swirl = (-dy / safeDist) * Math.abs(ptrDeltaX) * 2.4 * influence;
      const touch = ptrActive && distance < displacementRadius;
      const touchInfluence = touch ? Math.max(0, 1 - distance / displacementRadius) : 0;

      if (touch) {
        const dir = ptrDeltaX !== 0
          ? Math.sign(ptrDeltaX)
          : dx !== 0
            ? -Math.sign(dx)
            : Math.sin(f.phase) >= 0 ? 1 : -1;
        const impulse = (7.2 + touchInfluence * 30 + Math.abs(ptrDeltaX) * 0.6) * f.depth;
        f.lateralVelocity += dir * impulse * dtFrames * 0.25;
      }

      f.lateralVelocity *= lateralDecay;
      f.lateralVelocity = Math.max(-72, Math.min(72, f.lateralVelocity));

      f.x += (f.drift + wind * 42 * f.depth + sway + gustX + swirl + f.lateralVelocity) * dt;
      f.y += (f.fallSpeed * speed + gustY + influence * 4.8) * dt;

      if (f.y - f.radius > height + 24 || f.x < -48 || f.x > width + 48) {
        const next = SnowfallAnimation.createFlake(width, height, -20 - Math.random() * height * 0.15);
        f.x = next.x;
        f.y = next.y;
        f.radius = next.radius;
        f.fallSpeed = next.fallSpeed;
        f.drift = next.drift;
        f.wobble = next.wobble;
        f.phase = next.phase;
        f.alpha = next.alpha;
        f.depth = next.depth;
        f.lateralVelocity = 0;
      }

      const base = i * 8;
      this.flakeData[base] = f.x;
      this.flakeData[base + 1] = f.y;
      this.flakeData[base + 2] = f.radius;
      this.flakeData[base + 3] = f.phase * 0.35;
      this.flakeData[base + 4] = Math.min(0.68, f.alpha + influence * 0.08 + touchInfluence * 0.04);
      this.flakeData[base + 5] = f.depth;
      this.flakeData[base + 6] = 0;
      this.flakeData[base + 7] = 0;
    }
  }

  protected renderWebGpu(
    width: number,
    height: number,
    crystalRgb: CanvasRgb,
    haloRgb: CanvasRgb,
  ): void {
    this.viewData[0] = Math.max(1, width);
    this.viewData[1] = Math.max(1, height);
    this.viewData[2] = 0;
    this.viewData[3] = 0;
    this.viewData[4] = crystalRgb[0];
    this.viewData[5] = crystalRgb[1];
    this.viewData[6] = crystalRgb[2];
    this.viewData[7] = 0;
    this.viewData[8] = haloRgb[0];
    this.viewData[9] = haloRgb[1];
    this.viewData[10] = haloRgb[2];
    this.viewData[11] = 0;
    this.gpuDevice.queue.writeBuffer(this.viewBuf, 0, this.viewData);

    const count = Math.min(MAX_FLAKES, this.flakes.length);
    if (count > 0) {
      this.gpuDevice.queue.writeBuffer(this.flakeBuf, 0, this.flakeData, 0, count * 8);
    }

    const encoder = this.gpuDevice.createCommandEncoder();
    const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
    if (!pass) return;

    if (count > 0) {
      pass.setPipeline(this.pipeline);
      pass.setBindGroup(0, this.bindGroup);
      pass.draw(6, count);
    }

    pass.end();
    this.gpuDevice.queue.submit([encoder.finish()]);
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
    crystalRgb: CanvasRgb,
  ): void {
    ctx.clearRect(0, 0, width, height);
    const r = Math.round(crystalRgb[0] * 255);
    const g = Math.round(crystalRgb[1] * 255);
    const b = Math.round(crystalRgb[2] * 255);
    ctx.strokeStyle = `rgb(${r},${g},${b})`;
    ctx.lineCap = 'round';
    for (let i = 0; i < this.flakes.length; i++) {
      const f = this.flakes[i];
      const cr = f.radius * 2.1;
      ctx.save();
      ctx.globalAlpha = f.alpha;
      ctx.translate(f.x, f.y);
      ctx.rotate(f.phase * 0.35);
      ctx.lineWidth = Math.max(0.85, cr * 0.14);
      for (let arm = 0; arm < 6; arm++) {
        ctx.rotate(Math.PI / 3);
        ctx.beginPath();
        ctx.moveTo(0, 0);
        ctx.lineTo(0, -cr);
        ctx.moveTo(0, -cr * 0.55);
        ctx.lineTo(cr * 0.22, -cr * 0.72);
        ctx.moveTo(0, -cr * 0.55);
        ctx.lineTo(-cr * 0.22, -cr * 0.72);
        ctx.stroke();
      }
      ctx.restore();
    }
    ctx.globalAlpha = 1;
  }

  protected restoreSavedFlies(
    saved: SavedSnowfallState | null,
    width: number,
    height: number,
    density: number,
  ): boolean {
    if (
      !saved
      || typeof saved !== 'object'
      || typeof saved.width !== 'number' || !Number.isFinite(saved.width) || saved.width <= 0
      || typeof saved.height !== 'number' || !Number.isFinite(saved.height) || saved.height <= 0
      || !Array.isArray(saved.flakes)
    ) {
      return false;
    }

    for (let i = 0; i < saved.flakes.length && this.flakes.length < MAX_FLAKES; i++) {
      const item = saved.flakes[i];
      if (
        Array.isArray(item)
        && item.length >= 10
        && item.slice(0, 10).every((n) => typeof n === 'number' && Number.isFinite(n))
        && item[2] > 0
      ) {
        this.flakes.push({
          x: item[0],
          y: item[1],
          radius: item[2],
          fallSpeed: item[3],
          drift: item[4],
          wobble: item[5],
          phase: item[6],
          alpha: item[7],
          depth: item[8],
          lateralVelocity: item[9],
        });
      }
    }

    if (this.flakes.length === 0) return false;
    if (saved.width !== width || saved.height !== height) {
      this.scaleFlakes(saved.width, saved.height, width, height);
    }
    this.adjustFlakeCount(width, height, density);
    return true;
  }

  protected scaleFlakes(prevW: number, prevH: number, width: number, height: number): void {
    const sx = width / Math.max(1, prevW);
    const sy = height / Math.max(1, prevH);
    for (let i = 0; i < this.flakes.length; i++) {
      const f = this.flakes[i];
      f.x = Math.min(width, Math.max(0, f.x * sx));
      f.y = Math.min(height, Math.max(0, f.y * sy));
    }
  }

  protected adjustFlakeCount(width: number, height: number, density: number): void {
    const target = SnowfallAnimation.targetFlakeCount(width, height, density);
    while (this.flakes.length < target) {
      this.flakes.push(SnowfallAnimation.createFlake(width, height));
    }
    if (this.flakes.length > target) {
      this.flakes.length = target;
    }
  }
}

const animation = new SnowfallAnimation();

export function setup(api: CanvasSetupApi<SavedSnowfallState>): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedSnowfallState {
  return animation.saveState();
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
