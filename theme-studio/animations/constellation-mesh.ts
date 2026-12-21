// Canvas Animation Script (TypeScript)
// Interactive floating particle constellation rendered in native WebGPU with
// spatial-grid neighbor search, instanced anti-aliased line quads, and instanced star discs.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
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

const MAX_STARS = 160;
const MAX_LINES = 4096;
const POINTER_RADIUS = 180;
const POINTER_RADIUS_SQ = POINTER_RADIUS * POINTER_RADIUS;
const TAU = Math.PI * 2;

const LINE_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport, z = lineWidthPx, w = 0
};

struct LineInstance {
  pts: vec4<f32>,   // xy = p0, zw = p1 (CSS px)
  color: vec4<f32>, // rgb, a
};

struct LineOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) local: vec2<f32>, // x = along, y = perp distance in CSS px
  @location(1) halfW: f32,
  @location(2) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> lines: array<LineInstance>;

@vertex
fn vs_line(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> LineOut {
  let seg = lines[iid];
  let p0 = seg.pts.xy;
  let p1 = seg.pts.zw;
  let delta = p1 - p0;
  let len = max(length(delta), 0.001);
  let dir = delta / len;
  let perp = vec2<f32>(-dir.y, dir.x);

  let halfW = v.viewInfo.z * 0.5;
  let pad = halfW + 1.0;

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(0.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(0.0, 1.0),
    vec2<f32>(0.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid];
  let worldPos = mix(p0, p1, c.x) + perp * (c.y * pad);
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: LineOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.local = vec2<f32>(c.x, c.y * pad);
  out.halfW = halfW;
  out.color = seg.color;
  return out;
}

@fragment
fn fs_line(in: LineOut) -> @location(0) vec4<f32> {
  let aa = 1.0 - smoothstep(max(0.0, in.halfW - 0.35), in.halfW + 0.85, abs(in.local.y));
  let a = in.color.a * aa;
  if (a < 0.002) {
    discard;
  }
  return vec4<f32>(in.color.rgb * a, a);
}
`;

const STAR_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport
};

struct StarInstance {
  geom: vec4<f32>,  // xy = pos (CSS px), z = radius (CSS px), w = unused
  color: vec4<f32>, // rgb, a
};

struct StarOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) offsetPx: vec2<f32>,
  @location(1) radius: f32,
  @location(2) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> stars: array<StarInstance>;

@vertex
fn vs_star(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> StarOut {
  let s = stars[iid];
  let r = s.geom.z;
  let extent = r * 2.2 + 1.5;

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid] * extent;
  let worldPos = s.geom.xy + c;
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: StarOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.offsetPx = c;
  out.radius = r;
  out.color = s.color;
  return out;
}

@fragment
fn fs_star(in: StarOut) -> @location(0) vec4<f32> {
  let d = length(in.offsetPx);
  let core = 1.0 - smoothstep(max(0.0, in.radius - 0.55), in.radius + 0.65, d);
  let halo = exp(-(d * d) / max(0.5, in.radius * in.radius * 2.4)) * 0.22;
  let a = clamp((core + halo) * in.color.a, 0.0, 1.0);
  if (a < 0.002) {
    discard;
  }
  return vec4<f32>(in.color.rgb * a, a);
}
`;

class SpatialGrid {
  constructor() {
    this.cols = 1;
    this.rows = 1;
    this.cellSize = 145;
    this.heads = new Int32Array(64);
    this.next = new Int32Array(MAX_STARS);
  }

  public cols: number;
  public rows: number;
  public cellSize: number;
  public heads: Int32Array;
  public next: Int32Array;

  public rebuild(stars: readonly Star[], width: number, height: number, cellSize: number): void {
    this.cellSize = Math.max(16, cellSize);
    this.cols = Math.max(1, Math.ceil(width / this.cellSize));
    this.rows = Math.max(1, Math.ceil(height / this.cellSize));
    const totalCells = this.cols * this.rows;
    if (this.heads.length < totalCells) {
      this.heads = new Int32Array(totalCells);
    }
    this.heads.fill(-1, 0, totalCells);

    if (this.next.length < stars.length) {
      this.next = new Int32Array(stars.length);
    }

    const invCell = 1 / this.cellSize;
    for (let i = 0; i < stars.length; i++) {
      const s = stars[i];
      const cx = Math.min(this.cols - 1, Math.max(0, (s.x * invCell) | 0));
      const cy = Math.min(this.rows - 1, Math.max(0, (s.y * invCell) | 0));
      const cell = cy * this.cols + cx;
      this.next[i] = this.heads[cell];
      this.heads[cell] = i;
    }
  }
}

class ConstellationMeshAnimation extends CanvasKit.WebGPUAnimation<SavedMeshState> {
  protected static round(value: number, scale: number): number {
    return Math.round(value * scale) / scale;
  }

  protected static targetStarCount(width: number, height: number, density: number): number {
    const base = Math.min(95, Math.max(40, Math.floor((width * height) / 18000)));
    return Math.min(MAX_STARS, Math.max(16, Math.round(base * density)));
  }

  protected static createStar(width: number, height: number): Star {
    return {
      x: Math.random() * width,
      y: Math.random() * height,
      vx: (Math.random() - 0.5) * 22,
      vy: (Math.random() - 0.5) * 22,
      size: 1.2 + Math.random() * 1.8,
    };
  }

  constructor() {
    super({ maxGpuWidth: 1920, maxGpuHeight: 1200, targetFps: 60 });
    this.stars = [];
    this.grid = new SpatialGrid();
    this.viewData = new Float32Array(4);
    this.lineData = new Float32Array(MAX_LINES * 8);
    this.starData = new Float32Array(MAX_STARS * 8);
    this.lineCount = 0;
    this.lastW = 1;
    this.lastH = 1;
    this.lastViewW = 0;
    this.lastViewH = 0;

    this.linePipeline = null;
    this.starPipeline = null;
    this.viewBuf = null;
    this.lineBuf = null;
    this.starBuf = null;
    this.lineBG = null;
    this.starBG = null;
  }

  protected stars: Star[];
  protected grid: SpatialGrid;
  protected viewData: Float32Array;
  protected lineData: Float32Array;
  protected starData: Float32Array;
  protected lineCount: number;
  protected lastW: number;
  protected lastH: number;
  protected lastViewW: number;
  protected lastViewH: number;

  protected linePipeline: any;
  protected starPipeline: any;
  protected viewBuf: any;
  protected lineBuf: any;
  protected starBuf: any;
  protected lineBG: any;
  protected starBG: any;

  protected override onGpuInit(): void {
    const blend = CanvasKit.GPUBlend.premultiplied;
    this.linePipeline = this.createRenderPipeline({
      code: LINE_WGSL,
      vertexEntryPoint: 'vs_line',
      fragmentEntryPoint: 'fs_line',
      blend,
    });
    this.starPipeline = this.createRenderPipeline({
      code: STAR_WGSL,
      vertexEntryPoint: 'vs_star',
      fragmentEntryPoint: 'fs_star',
      blend,
    });
    this.viewBuf = this.createUniformBuffer(this.viewData.byteLength);
    this.lineBuf = this.createStorageBuffer(this.lineData.byteLength);
    this.starBuf = this.createStorageBuffer(this.starData.byteLength);
    this.lineBG = this.createBindGroup(this.linePipeline, [this.viewBuf, this.lineBuf]);
    this.starBG = this.createBindGroup(this.starPipeline, [this.viewBuf, this.starBuf]);
  }

  protected override onGpuRelease(): void {
    this.viewBuf?.destroy();
    this.lineBuf?.destroy();
    this.starBuf?.destroy();
    this.linePipeline = null;
    this.starPipeline = null;
    this.viewBuf = null;
    this.lineBuf = null;
    this.starBuf = null;
    this.lineBG = null;
    this.starBG = null;
    this.lastViewW = 0;
    this.lastViewH = 0;
  }

  public override setup(api: CanvasSetupApi<SavedMeshState>): void {
    super.setup(api);
    this.stars.length = 0;
    this.lastW = api.width;
    this.lastH = api.height;
    const density = Number(api.params.density ?? 1);

    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr);
    if (this.restoreSavedStars(api.savedState, api.width, api.height, density)) {
      return;
    }
    this.adjustStarCount(api.width, api.height, density);
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    this.adjustStarCount(api.width, api.height, Number(api.params.density ?? 1));
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    this.scaleStars(api.previousWidth, api.previousHeight, api.width, api.height);
    this.adjustStarCount(api.width, api.height, Number(api.params.density ?? 1));
    this.lastW = api.width;
    this.lastH = api.height;
  }

  public override saveState(): SavedMeshState {
    return {
      width: this.lastW,
      height: this.lastH,
      stars: this.stars.map((s) => [
        ConstellationMeshAnimation.round(s.x, 10),
        ConstellationMeshAnimation.round(s.y, 10),
        ConstellationMeshAnimation.round(s.vx, 100),
        ConstellationMeshAnimation.round(s.vy, 100),
        ConstellationMeshAnimation.round(s.size, 100),
      ]),
    };
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, ctx, gpu, width, height, dpr, dt, theme, pointer, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    this.lastW = width;
    this.lastH = height;

    const speed = Number(params.speed ?? 1);
    const maxDist = Number(params.linkDistance ?? 145);
    const maxDistSq = maxDist * maxDist;
    const mouseEnabled = params.mouseInteraction !== false;
    const accentStr = theme.accent || '#d6ad4f';
    const isDark = theme.baseMode === 'dark';

    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;
    this.advanceStars(width, height, safeDt * speed);
    this.grid.rebuild(this.stars, width, height, maxDist);

    const accentRgb = CanvasKit.parseCssColor(accentStr, [0.84, 0.68, 0.31]);
    const linkRgb: CanvasRgb = isDark ? [0.58, 0.64, 0.72] : [0.39, 0.45, 0.55];
    const starRgb: CanvasRgb = isDark ? [0.95, 0.96, 0.98] : [0.06, 0.09, 0.16];
    const starAlpha = isDark ? 0.58 : 0.38;

    this.packLines(
      maxDist,
      maxDistSq,
      isDark ? 0.25 : 0.20,
      linkRgb,
      mouseEnabled && pointer.active,
      pointer.x,
      pointer.y,
      accentRgb,
    );

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr) && this.gpuDevice) {
      this.renderWebGpu(width, height, starRgb, starAlpha);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height, isDark, accentStr);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.stars.length = 0;
    this.lineCount = 0;
  }

  protected renderWebGpu(
    width: number,
    height: number,
    starRgb: CanvasRgb,
    starAlpha: number,
  ): void {
    const viewW = Math.max(1, width);
    const viewH = Math.max(1, height);
    if (viewW !== this.lastViewW || viewH !== this.lastViewH) {
      this.lastViewW = viewW;
      this.lastViewH = viewH;
      this.viewData[0] = viewW;
      this.viewData[1] = viewH;
      this.viewData[2] = 1.0;
      this.viewData[3] = 0;
      this.gpuDevice.queue.writeBuffer(this.viewBuf, 0, this.viewData);
    }

    if (this.lineCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.lineBuf, 0, this.lineData, 0, this.lineCount * 8);
    }

    const starCount = this.stars.length;
    for (let i = 0; i < starCount; i++) {
      const s = this.stars[i];
      const base = i * 8;
      this.starData[base] = s.x;
      this.starData[base + 1] = s.y;
      this.starData[base + 2] = s.size;
      this.starData[base + 3] = 0;
      this.starData[base + 4] = starRgb[0];
      this.starData[base + 5] = starRgb[1];
      this.starData[base + 6] = starRgb[2];
      this.starData[base + 7] = starAlpha;
    }
    if (starCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.starBuf, 0, this.starData, 0, starCount * 8);
    }

    const encoder = this.gpuDevice.createCommandEncoder();
    const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
    if (!pass) return;

    if (this.lineCount > 0) {
      pass.setPipeline(this.linePipeline);
      pass.setBindGroup(0, this.lineBG);
      pass.draw(6, this.lineCount);
    }
    if (starCount > 0) {
      pass.setPipeline(this.starPipeline);
      pass.setBindGroup(0, this.starBG);
      pass.draw(6, starCount);
    }

    pass.end();
    this.gpuDevice.queue.submit([encoder.finish()]);
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
    isDark: boolean,
    accent: string,
  ): void {
    ctx.clearRect(0, 0, width, height);
    ctx.lineWidth = 1;
    ctx.strokeStyle = isDark ? 'rgba(148,163,184,0.16)' : 'rgba(100,116,139,0.14)';
    ctx.beginPath();
    for (let i = 0; i < this.lineCount; i++) {
      const base = i * 8;
      ctx.moveTo(this.lineData[base], this.lineData[base + 1]);
      ctx.lineTo(this.lineData[base + 2], this.lineData[base + 3]);
    }
    ctx.stroke();

    ctx.fillStyle = isDark ? 'rgba(241,245,249,0.55)' : 'rgba(15,23,42,0.35)';
    ctx.beginPath();
    for (let i = 0; i < this.stars.length; i++) {
      const s = this.stars[i];
      ctx.moveTo(s.x + s.size, s.y);
      ctx.arc(s.x, s.y, s.size, 0, TAU);
    }
    ctx.fill();
    void accent;
  }

  protected advanceStars(width: number, height: number, step: number): void {
    for (let i = 0; i < this.stars.length; i++) {
      const s = this.stars[i];
      s.x += s.vx * step;
      s.y += s.vy * step;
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
  }

  protected packLines(
    maxDist: number,
    maxDistSq: number,
    maxLinkAlpha: number,
    linkRgb: CanvasRgb,
    pointerActive: boolean,
    ptrX: number,
    ptrY: number,
    accentRgb: CanvasRgb,
  ): void {
    const { cols, rows, heads, next, cellSize } = this.grid;
    const invCell = 1 / cellSize;
    const invMaxDist = 1 / maxDist;
    const invPtrDist = 1 / POINTER_RADIUS;
    const out = this.lineData;
    let count = 0;

    for (let i = 0; i < this.stars.length; i++) {
      const a = this.stars[i];
      const cx = Math.min(cols - 1, Math.max(0, (a.x * invCell) | 0));
      const cy = Math.min(rows - 1, Math.max(0, (a.y * invCell) | 0));

      const minNx = cx > 0 ? cx - 1 : 0;
      const maxNx = cx + 1 < cols ? cx + 1 : cols - 1;
      const minNy = cy > 0 ? cy - 1 : 0;
      const maxNy = cy + 1 < rows ? cy + 1 : rows - 1;

      for (let ny = minNy; ny <= maxNy; ny++) {
        const rowOffset = ny * cols;
        for (let nx = minNx; nx <= maxNx; nx++) {
          let j = heads[rowOffset + nx];
          while (j !== -1) {
            if (j > i && count < MAX_LINES) {
              const b = this.stars[j];
              const dx = a.x - b.x;
              const dy = a.y - b.y;
              const dSq = dx * dx + dy * dy;
              if (dSq < maxDistSq) {
                const ratio = 1 - Math.sqrt(dSq) * invMaxDist;
                const base = count * 8;
                out[base] = a.x;
                out[base + 1] = a.y;
                out[base + 2] = b.x;
                out[base + 3] = b.y;
                out[base + 4] = linkRgb[0];
                out[base + 5] = linkRgb[1];
                out[base + 6] = linkRgb[2];
                out[base + 7] = ratio * maxLinkAlpha;
                count++;
              }
            }
            j = next[j];
          }
        }
      }

      if (pointerActive && count < MAX_LINES) {
        const pdx = a.x - ptrX;
        const pdy = a.y - ptrY;
        const pdSq = pdx * pdx + pdy * pdy;
        if (pdSq < POINTER_RADIUS_SQ) {
          const ratio = 1 - Math.sqrt(pdSq) * invPtrDist;
          const base = count * 8;
          out[base] = a.x;
          out[base + 1] = a.y;
          out[base + 2] = ptrX;
          out[base + 3] = ptrY;
          out[base + 4] = accentRgb[0];
          out[base + 5] = accentRgb[1];
          out[base + 6] = accentRgb[2];
          out[base + 7] = ratio * 0.56;
          count++;
        }
      }
    }

    this.lineCount = count;
  }

  protected restoreSavedStars(
    saved: SavedMeshState | null,
    width: number,
    height: number,
    density: number,
  ): boolean {
    if (
      !saved
      || typeof saved !== 'object'
      || typeof saved.width !== 'number' || !Number.isFinite(saved.width) || saved.width <= 0
      || typeof saved.height !== 'number' || !Number.isFinite(saved.height) || saved.height <= 0
      || !Array.isArray(saved.stars)
    ) {
      return false;
    }

    for (let i = 0; i < saved.stars.length && this.stars.length < MAX_STARS; i++) {
      const item = saved.stars[i];
      if (
        Array.isArray(item)
        && item.length >= 5
        && item.slice(0, 5).every((n) => typeof n === 'number' && Number.isFinite(n))
        && item[4] > 0
      ) {
        this.stars.push({
          x: item[0],
          y: item[1],
          vx: item[2],
          vy: item[3],
          size: item[4],
        });
      }
    }

    if (this.stars.length === 0) return false;
    if (saved.width !== width || saved.height !== height) {
      this.scaleStars(saved.width, saved.height, width, height);
    }
    this.adjustStarCount(width, height, density);
    return true;
  }

  protected scaleStars(prevW: number, prevH: number, width: number, height: number): void {
    const sx = width / Math.max(1, prevW);
    const sy = height / Math.max(1, prevH);
    for (let i = 0; i < this.stars.length; i++) {
      const s = this.stars[i];
      s.x = Math.min(width, Math.max(0, s.x * sx));
      s.y = Math.min(height, Math.max(0, s.y * sy));
    }
  }

  protected adjustStarCount(width: number, height: number, density: number): void {
    const target = ConstellationMeshAnimation.targetStarCount(width, height, density);
    while (this.stars.length < target) {
      this.stars.push(ConstellationMeshAnimation.createStar(width, height));
    }
    if (this.stars.length > target) {
      this.stars.length = target;
    }
  }
}

const animation = new ConstellationMeshAnimation();

export function setup(api: CanvasSetupApi<SavedMeshState>): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedMeshState {
  return animation.saveState();
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
