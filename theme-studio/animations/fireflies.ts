// Canvas Animation Script (TypeScript)
// Drifting bioluminescent firefly orbs with soft radial glow rendered in native WebGPU.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  count: { type: 'number', label: 'Firefly Count', default: 65, min: 20, max: 180, step: 5 },
  speed: { type: 'number', label: 'Drift Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  glowSize: { type: 'number', label: 'Glow Size', default: 1, min: 0.5, max: 2, step: 0.1 },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
};

interface Firefly {
  x: number;
  y: number;
  vx: number;
  vy: number;
  radius: number;
  phase: number;
  pulseSpeed: number;
  wanderPhase: number;
}

interface SavedFirefliesState {
  width: number;
  height: number;
  flies: [number, number, number, number, number, number, number, number][];
}

const MAX_FLIES = 200;
const TAU = Math.PI * 2;
const POINTER_RADIUS = 170;

const FIREFLY_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport, z = isDark (1 or 0), w = 0
};

struct FlyInstance {
  geom: vec4<f32>,  // xy = pos (CSS px), z = coreRadius, w = glowRadius
  color: vec4<f32>, // rgb = accent, a = pulseAlpha
};

struct FlyOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) offsetPx: vec2<f32>,
  @location(1) coreRadius: f32,
  @location(2) glowRadius: f32,
  @location(3) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> flies: array<FlyInstance>;

@vertex
fn vs_fly(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> FlyOut {
  let f = flies[iid];
  let extent = f.geom.w + 2.0;

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let offset = corners[vid] * extent;
  let worldPos = f.geom.xy + offset;
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: FlyOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.offsetPx = offset;
  out.coreRadius = f.geom.z;
  out.glowRadius = f.geom.w;
  out.color = f.color;
  return out;
}

@fragment
fn fs_fly(in: FlyOut) -> @location(0) vec4<f32> {
  let d = length(in.offsetPx);
  let norm = d / max(1.0, in.glowRadius);
  if (norm >= 1.0) {
    discard;
  }

  // Smooth radial gradient matching a soft bioluminescent halo plus luminous inner core.
  let radial = pow(max(0.0, 1.0 - norm), 2.2);
  let core = exp(-(d * d) / max(0.8, in.coreRadius * in.coreRadius * 1.8));
  let intensity = clamp(radial * 0.72 + core * 0.65, 0.0, 1.0);
  let a = intensity * in.color.a;
  if (a < 0.002) {
    discard;
  }

  let warmCore = mix(in.color.rgb, vec3<f32>(1.0, 0.98, 0.92), core * 0.45 * v.viewInfo.z);
  return vec4<f32>(warmCore * a, a);
}
`;

class FirefliesAnimation extends CanvasKit.WebGPUAnimation<SavedFirefliesState> {
  protected static round(value: number, scale: number): number {
    return Math.round(value * scale) / scale;
  }

  protected static createFly(width: number, height: number): Firefly {
    return {
      x: Math.random() * width,
      y: Math.random() * height,
      vx: (Math.random() - 0.5) * 24,
      vy: (Math.random() - 0.5) * 24,
      radius: 1.5 + Math.random() * 2.5,
      phase: Math.random() * TAU,
      pulseSpeed: 0.48 + Math.random() * 1.08,
      wanderPhase: Math.random() * TAU,
    };
  }

  constructor() {
    super({ maxGpuWidth: 1920, maxGpuHeight: 1200, targetFps: 60 });
    this.flies = [];
    this.viewData = new Float32Array(4);
    this.flyData = new Float32Array(MAX_FLIES * 8);
    this.lastW = 1;
    this.lastH = 1;
    this.lastViewW = 0;
    this.lastViewH = 0;
    this.lastIsDark = -1;
    this.palette = new CanvasKit.ThemePalette();
    this.smoothPointer = new CanvasKit.SmoothPointer();

    this.pipeline = null;
    this.viewBuf = null;
    this.flyBuf = null;
    this.bindGroup = null;
  }

  protected flies: Firefly[];
  protected viewData: Float32Array;
  protected flyData: Float32Array;
  protected lastW: number;
  protected lastH: number;
  protected lastViewW: number;
  protected lastViewH: number;
  protected lastIsDark: number;
  protected palette: CanvasKit.ThemePalette;
  protected smoothPointer: CanvasKit.SmoothPointer;

  protected pipeline: any;
  protected viewBuf: any;
  protected flyBuf: any;
  protected bindGroup: any;

  protected override onGpuInit(): void {
    this.pipeline = this.createRenderPipeline({
      code: FIREFLY_WGSL,
      vertexEntryPoint: 'vs_fly',
      fragmentEntryPoint: 'fs_fly',
      blend: CanvasKit.GPUBlend.premultiplied,
    });
    this.viewBuf = this.createUniformBuffer(this.viewData.byteLength);
    this.flyBuf = this.createStorageBuffer(this.flyData.byteLength);
    this.bindGroup = this.createBindGroup(this.pipeline, [this.viewBuf, this.flyBuf]);
  }

  protected override onGpuRelease(): void {
    this.viewBuf?.destroy();
    this.flyBuf?.destroy();
    this.pipeline = null;
    this.viewBuf = null;
    this.flyBuf = null;
    this.bindGroup = null;
    this.lastViewW = 0;
    this.lastViewH = 0;
    this.lastIsDark = -1;
  }

  public override setup(api: CanvasSetupApi<SavedFirefliesState>): void {
    super.setup(api);
    this.flies.length = 0;
    this.smoothPointer.reset();
    this.lastW = api.width;
    this.lastH = api.height;
    const count = this.clampCount(Number(api.params.count ?? 65));

    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr);
    if (this.restoreSavedFlies(api.savedState, api.width, api.height, count)) {
      return;
    }
    this.adjustFlyCount(api.width, api.height, count);
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    this.adjustFlyCount(api.width, api.height, this.clampCount(Number(api.params.count ?? 65)));
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    this.scaleFlies(api.previousWidth, api.previousHeight, api.width, api.height);
    this.lastW = api.width;
    this.lastH = api.height;
  }

  public override saveState(): SavedFirefliesState {
    return {
      width: this.lastW,
      height: this.lastH,
      flies: this.flies.map((f) => [
        FirefliesAnimation.round(f.x, 10),
        FirefliesAnimation.round(f.y, 10),
        FirefliesAnimation.round(f.vx, 100),
        FirefliesAnimation.round(f.vy, 100),
        FirefliesAnimation.round(f.radius, 100),
        FirefliesAnimation.round(f.phase, 100),
        FirefliesAnimation.round(f.pulseSpeed, 100),
        FirefliesAnimation.round(f.wanderPhase, 100),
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
    const glowScale = Math.max(0.3, Number(params.glowSize ?? 1));
    const mouseEnabled = params.mouseInteraction !== false;
    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;

    this.smoothPointer.update(pointer, width, height, safeDt, mouseEnabled);
    this.advanceFlies(width, height, safeDt, speed, mouseEnabled);

    const isDark = theme.baseMode === 'dark';
    const pal = this.palette.resolve(theme.accent, theme.bgCanvas, isDark);
    const accentRgb = CanvasKit.parseCssColor(theme.accent, pal.accent);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr) && this.gpuDevice) {
      this.renderWebGpu(width, height, isDark, glowScale, accentRgb);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height, glowScale, accentRgb);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.flies.length = 0;
    this.palette.reset();
    this.smoothPointer.reset();
  }

  protected clampCount(raw: number): number {
    return Math.min(MAX_FLIES, Math.max(10, Math.round(raw)));
  }

  protected advanceFlies(
    width: number,
    height: number,
    dt: number,
    speed: number,
    mouseEnabled: boolean,
  ): void {
    const ptrActive = mouseEnabled && this.smoothPointer.active > 0.02;
    const ptrX = this.smoothPointer.x;
    const ptrY = this.smoothPointer.y;
    const ptrWeight = this.smoothPointer.active;

    for (let i = 0; i < this.flies.length; i++) {
      const f = this.flies[i];
      f.phase = (f.phase + f.pulseSpeed * speed * dt) % TAU;
      f.wanderPhase = (f.wanderPhase + 0.55 * dt) % TAU;

      // Gentle organic drift so orbs weave naturally across the viewport.
      f.vx += Math.cos(f.wanderPhase) * 4.5 * dt;
      f.vy += Math.sin(f.wanderPhase * 1.13) * 4.5 * dt;

      if (ptrActive) {
        const dx = ptrX - f.x;
        const dy = ptrY - f.y;
        const dist = Math.hypot(dx, dy);
        if (dist > 8 && dist < POINTER_RADIUS) {
          const pull = (1 - dist / POINTER_RADIUS) * ptrWeight;
          // Gentle orbital swirl around the cursor.
          const inv = 1 / dist;
          f.vx += (dx * inv * 10 - dy * inv * 18) * pull * dt;
          f.vy += (dy * inv * 10 + dx * inv * 18) * pull * dt;
        }
      }

      const maxSpeed = 28;
      const curSpeed = Math.hypot(f.vx, f.vy);
      if (curSpeed > maxSpeed) {
        const scale = maxSpeed / curSpeed;
        f.vx *= scale;
        f.vy *= scale;
      }

      f.x += f.vx * speed * dt;
      f.y += f.vy * speed * dt;

      if (f.x < 0) {
        f.x = 0;
        f.vx = Math.abs(f.vx);
      } else if (f.x > width) {
        f.x = width;
        f.vx = -Math.abs(f.vx);
      }

      if (f.y < 0) {
        f.y = 0;
        f.vy = Math.abs(f.vy);
      } else if (f.y > height) {
        f.y = height;
        f.vy = -Math.abs(f.vy);
      }
    }
  }

  protected renderWebGpu(
    width: number,
    height: number,
    isDark: boolean,
    glowScale: number,
    accentRgb: CanvasRgb,
  ): void {
    const viewW = Math.max(1, width);
    const viewH = Math.max(1, height);
    const darkFlag = isDark ? 1 : 0;
    if (viewW !== this.lastViewW || viewH !== this.lastViewH || darkFlag !== this.lastIsDark) {
      this.lastViewW = viewW;
      this.lastViewH = viewH;
      this.lastIsDark = darkFlag;
      this.viewData[0] = viewW;
      this.viewData[1] = viewH;
      this.viewData[2] = darkFlag;
      this.viewData[3] = 0;
      this.gpuDevice.queue.writeBuffer(this.viewBuf, 0, this.viewData);
    }

    const count = Math.min(MAX_FLIES, this.flies.length);
    for (let i = 0; i < count; i++) {
      const f = this.flies[i];
      const pulse = 0.16 + 0.48 * (0.5 + 0.5 * Math.sin(f.phase));
      const base = i * 8;
      this.flyData[base] = f.x;
      this.flyData[base + 1] = f.y;
      this.flyData[base + 2] = f.radius;
      this.flyData[base + 3] = f.radius * 8 * glowScale;
      this.flyData[base + 4] = accentRgb[0];
      this.flyData[base + 5] = accentRgb[1];
      this.flyData[base + 6] = accentRgb[2];
      this.flyData[base + 7] = isDark ? pulse : pulse * 0.82;
    }

    if (count > 0) {
      this.gpuDevice.queue.writeBuffer(this.flyBuf, 0, this.flyData, 0, count * 8);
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
    glowScale: number,
    accentRgb: CanvasRgb,
  ): void {
    ctx.clearRect(0, 0, width, height);
    const r = Math.round(accentRgb[0] * 255);
    const g = Math.round(accentRgb[1] * 255);
    const b = Math.round(accentRgb[2] * 255);
    for (let i = 0; i < this.flies.length; i++) {
      const f = this.flies[i];
      const alpha = 0.16 + 0.48 * (0.5 + 0.5 * Math.sin(f.phase));
      const glow = f.radius * 8 * glowScale;
      const grd = ctx.createRadialGradient(f.x, f.y, 0, f.x, f.y, glow);
      grd.addColorStop(0, `rgba(${r},${g},${b},${alpha.toFixed(3)})`);
      grd.addColorStop(1, 'rgba(0,0,0,0)');
      ctx.fillStyle = grd;
      ctx.beginPath();
      ctx.arc(f.x, f.y, glow, 0, TAU);
      ctx.fill();
    }
  }

  protected restoreSavedFlies(
    saved: SavedFirefliesState | null,
    width: number,
    height: number,
    count: number,
  ): boolean {
    if (
      !saved
      || typeof saved !== 'object'
      || typeof saved.width !== 'number' || !Number.isFinite(saved.width) || saved.width <= 0
      || typeof saved.height !== 'number' || !Number.isFinite(saved.height) || saved.height <= 0
      || !Array.isArray(saved.flies)
    ) {
      return false;
    }

    for (let i = 0; i < saved.flies.length && this.flies.length < MAX_FLIES; i++) {
      const item = saved.flies[i];
      if (
        Array.isArray(item)
        && item.length >= 8
        && item.slice(0, 8).every((n) => typeof n === 'number' && Number.isFinite(n))
        && item[4] > 0
      ) {
        this.flies.push({
          x: item[0],
          y: item[1],
          vx: item[2],
          vy: item[3],
          radius: item[4],
          phase: item[5],
          pulseSpeed: item[6],
          wanderPhase: item[7],
        });
      }
    }

    if (this.flies.length === 0) return false;
    if (saved.width !== width || saved.height !== height) {
      this.scaleFlies(saved.width, saved.height, width, height);
    }
    this.adjustFlyCount(width, height, count);
    return true;
  }

  protected scaleFlies(prevW: number, prevH: number, width: number, height: number): void {
    const sx = width / Math.max(1, prevW);
    const sy = height / Math.max(1, prevH);
    for (let i = 0; i < this.flies.length; i++) {
      const f = this.flies[i];
      f.x = Math.min(width, Math.max(0, f.x * sx));
      f.y = Math.min(height, Math.max(0, f.y * sy));
    }
  }

  protected adjustFlyCount(width: number, height: number, target: number): void {
    while (this.flies.length < target) {
      this.flies.push(FirefliesAnimation.createFly(width, height));
    }
    if (this.flies.length > target) {
      this.flies.length = target;
    }
  }
}

const animation = new FirefliesAnimation();

export function setup(api: CanvasSetupApi<SavedFirefliesState>): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedFirefliesState {
  return animation.saveState();
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
