// Canvas Animation Script (TypeScript)
// Classic cascading Matrix katakana and binary character rain rendered in native WebGPU
// using a procedural OffscreenCanvas glyph atlas texture and instanced cell quads.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  speed: { type: 'number', label: 'Fall Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  fontSize: { type: 'number', label: 'Glyph Size', default: 16, min: 10, max: 28, step: 2 },
  trailDecay: { type: 'number', label: 'Trail Decay', default: 0.05, min: 0.02, max: 0.14, step: 0.01 },
  density: { type: 'number', label: 'Stream Density', default: 1, min: 0.4, max: 1.6, step: 0.1 },
};

const CHARS = 'アイウエオカキクケコサシスセソタチツテトナニヌネノ01';
const GLYPH_COUNT = CHARS.length;
const ATLAS_CELL_PX = 40;
const MAX_CELLS = 16384;

const MATRIX_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport, z = glyphCount, w = 0
};

struct CellInstance {
  geom: vec4<f32>,  // x = cellX, y = cellY, z = cellSize, w = glyphIndex
  color: vec4<f32>, // rgb = tinted color, a = opacity
};

struct CellOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) uv: vec2<f32>,
  @location(1) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> cells: array<CellInstance>;
@group(0) @binding(2) var glyphSampler: sampler;
@group(0) @binding(3) var glyphAtlas: texture_2d<f32>;

@vertex
fn vs_cell(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> CellOut {
  let cell = cells[iid];
  let size = cell.geom.z;
  let glyphIdx = cell.geom.w;
  let invGlyphCount = 1.0 / max(1.0, v.viewInfo.z);

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(0.0, 0.0),
    vec2<f32>(1.0, 0.0),
    vec2<f32>(0.0, 1.0),
    vec2<f32>(0.0, 1.0),
    vec2<f32>(1.0, 0.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid];
  let worldPos = cell.geom.xy + c * size;
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: CellOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.uv = vec2<f32>((glyphIdx + c.x) * invGlyphCount, c.y);
  out.color = cell.color;
  return out;
}

@fragment
fn fs_cell(in: CellOut) -> @location(0) vec4<f32> {
  let sampleAlpha = textureSample(glyphAtlas, glyphSampler, in.uv).a;
  let a = sampleAlpha * in.color.a;
  if (a < 0.004) {
    discard;
  }
  return vec4<f32>(in.color.rgb * a, a);
}
`;

class MatrixRainAnimation extends CanvasKit.WebGPUAnimation {
  constructor() {
    super({ maxGpuWidth: 1920, maxGpuHeight: 1200, targetFps: 60 });
    this.cols = 0;
    this.rows = 0;
    this.cellSize = 16;
    this.drops = new Float32Array(0);
    this.colSpeeds = new Float32Array(0);
    this.colActive = new Uint8Array(0);
    this.opacity = new Float32Array(0);
    this.glyphs = new Uint8Array(0);
    this.stepAccum = 0;

    this.viewData = new Float32Array(4);
    this.cellData = new Float32Array(MAX_CELLS * 8);
    this.cellCount = 0;
    this.lastViewW = 0;
    this.lastViewH = 0;
    this.palette = new CanvasKit.ThemePalette();

    this.pipeline = null;
    this.viewBuf = null;
    this.cellBuf = null;
    this.atlasTexture = null;
    this.atlasSampler = null;
    this.bindGroup = null;
  }

  protected cols: number;
  protected rows: number;
  protected cellSize: number;
  protected drops: Float32Array;
  protected colSpeeds: Float32Array;
  protected colActive: Uint8Array;
  protected opacity: Float32Array;
  protected glyphs: Uint8Array;
  protected stepAccum: number;

  protected viewData: Float32Array;
  protected cellData: Float32Array;
  protected cellCount: number;
  protected lastViewW: number;
  protected lastViewH: number;
  protected palette: CanvasKit.ThemePalette;

  protected pipeline: any;
  protected viewBuf: any;
  protected cellBuf: any;
  protected atlasTexture: any;
  protected atlasSampler: any;
  protected bindGroup: any;

  protected override onGpuInit(): void {
    this.pipeline = this.createRenderPipeline({
      code: MATRIX_WGSL,
      vertexEntryPoint: 'vs_cell',
      fragmentEntryPoint: 'fs_cell',
      blend: CanvasKit.GPUBlend.premultiplied,
    });
    this.viewBuf = this.createUniformBuffer(this.viewData.byteLength);
    this.cellBuf = this.createStorageBuffer(this.cellData.byteLength);
    this.atlasSampler = this.gpuDevice.createSampler({
      magFilter: 'linear',
      minFilter: 'linear',
      addressModeU: 'clamp-to-edge',
      addressModeV: 'clamp-to-edge',
    });
    this.atlasTexture = this.buildGlyphAtlasTexture();
    this.bindGroup = this.createBindGroup(this.pipeline, [
      this.viewBuf,
      this.cellBuf,
      this.atlasSampler,
      this.atlasTexture.createView(),
    ]);
  }

  protected override onGpuRelease(): void {
    this.viewBuf?.destroy();
    this.cellBuf?.destroy();
    this.atlasTexture?.destroy();
    this.pipeline = null;
    this.viewBuf = null;
    this.cellBuf = null;
    this.atlasTexture = null;
    this.atlasSampler = null;
    this.bindGroup = null;
    this.lastViewW = 0;
    this.lastViewH = 0;
  }

  public override setup(api: CanvasSetupApi): void {
    super.setup(api);
    this.stepAccum = 0;
    const fontSize = Math.max(10, Math.round(Number(api.params.fontSize ?? 16)));
    const density = Math.max(0.2, Number(api.params.density ?? 1));
    this.rebuildGrid(api.width, api.height, fontSize, density);
    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr);
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    const fontSize = Math.max(10, Math.round(Number(api.params.fontSize ?? 16)));
    const density = Math.max(0.2, Number(api.params.density ?? 1));
    if (fontSize !== this.cellSize) {
      this.rebuildGrid(api.width, api.height, fontSize, density);
    } else {
      this.updateActiveColumns(density);
    }
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    const fontSize = Math.max(10, Math.round(Number(api.params.fontSize ?? 16)));
    const density = Math.max(0.2, Number(api.params.density ?? 1));
    this.rebuildGrid(api.width, api.height, fontSize, density);
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, ctx, gpu, width, height, dpr, dt, theme, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    const fontSize = Math.max(10, Math.round(Number(params.fontSize ?? 16)));
    const density = Math.max(0.2, Number(params.density ?? 1));
    const speed = Math.max(0.1, Number(params.speed ?? 1));
    const decay = Math.max(0.01, Number(params.trailDecay ?? 0.05));

    if (fontSize !== this.cellSize || this.cols === 0 || this.rows === 0) {
      this.rebuildGrid(width, height, fontSize, density);
    }

    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;
    this.advanceMatrix(safeDt, speed, decay);

    const isDark = theme.baseMode === 'dark';
    const pal = this.palette.resolve(theme.accent, theme.bgCanvas, isDark);
    const baseRgb = CanvasKit.parseCssColor(
      theme.tokens['--success'],
      isDark ? [0.43, 0.91, 0.66] : pal.accent,
    );
    const headRgb: CanvasRgb = isDark
      ? CanvasKit.lerpRgb(baseRgb, [0.95, 1.0, 0.97], 0.68)
      : CanvasKit.lerpRgb(baseRgb, [0.05, 0.14, 0.10], 0.35);

    this.packCells(baseRgb, headRgb);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr) && this.gpuDevice) {
      this.renderWebGpu(width, height);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height, baseRgb, headRgb);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.cols = 0;
    this.rows = 0;
    this.cellCount = 0;
    this.palette.reset();
  }

  protected buildGlyphAtlasTexture(): any {
    const atlasW = GLYPH_COUNT * ATLAS_CELL_PX;
    const atlasH = ATLAS_CELL_PX;
    let pixels: Uint8Array;

    if (typeof OffscreenCanvas === 'function') {
      const off = new OffscreenCanvas(atlasW, atlasH);
      const offCtx = off.getContext('2d');
      if (offCtx) {
        offCtx.clearRect(0, 0, atlasW, atlasH);
        offCtx.fillStyle = '#ffffff';
        offCtx.font = `600 ${Math.round(ATLAS_CELL_PX * 0.78)}px monospace`;
        offCtx.textAlign = 'center';
        offCtx.textBaseline = 'middle';
        for (let i = 0; i < GLYPH_COUNT; i++) {
          offCtx.fillText(CHARS[i], i * ATLAS_CELL_PX + ATLAS_CELL_PX * 0.5, ATLAS_CELL_PX * 0.54);
        }
        const img = offCtx.getImageData(0, 0, atlasW, atlasH);
        pixels = new Uint8Array(img.data.buffer, img.data.byteOffset, img.data.byteLength);
      } else {
        pixels = this.buildFallbackAtlasPixels(atlasW, atlasH);
      }
    } else {
      pixels = this.buildFallbackAtlasPixels(atlasW, atlasH);
    }

    const texture = this.gpuDevice.createTexture({
      size: [atlasW, atlasH, 1],
      format: 'rgba8unorm',
      usage: CanvasKit.GPUUsage.TEX_BINDING | CanvasKit.GPUUsage.TEX_COPY_DST,
    });
    this.gpuDevice.queue.writeTexture(
      { texture },
      pixels,
      { bytesPerRow: atlasW * 4, rowsPerImage: atlasH },
      [atlasW, atlasH, 1],
    );
    return texture;
  }

  protected buildFallbackAtlasPixels(atlasW: number, atlasH: number): Uint8Array {
    const data = new Uint8Array(atlasW * atlasH * 4);
    for (let i = 0; i < GLYPH_COUNT; i++) {
      const baseX = i * ATLAS_CELL_PX;
      for (let y = 6; y < ATLAS_CELL_PX - 6; y++) {
        for (let x = 8; x < ATLAS_CELL_PX - 8; x++) {
          const idx = (y * atlasW + baseX + x) * 4;
          data[idx] = 255;
          data[idx + 1] = 255;
          data[idx + 2] = 255;
          data[idx + 3] = 220;
        }
      }
    }
    return data;
  }

  protected rebuildGrid(width: number, height: number, fontSize: number, density: number): void {
    this.cellSize = fontSize;
    this.cols = Math.max(1, Math.ceil(width / fontSize));
    this.rows = Math.max(1, Math.ceil(height / fontSize));
    const total = this.cols * this.rows;

    this.drops = new Float32Array(this.cols);
    this.colSpeeds = new Float32Array(this.cols);
    this.colActive = new Uint8Array(this.cols);
    this.opacity = new Float32Array(total);
    this.glyphs = new Uint8Array(total);

    for (let c = 0; c < this.cols; c++) {
      this.drops[c] = -Math.random() * this.rows;
      this.colSpeeds[c] = 0.65 + Math.random() * 0.7;
    }
    for (let i = 0; i < total; i++) {
      this.glyphs[i] = Math.floor(Math.random() * GLYPH_COUNT);
    }
    this.updateActiveColumns(density);

    // Pre-warm trails so the first frame already shows cascading streams.
    for (let step = 0; step < 26; step++) {
      this.stepMatrixTick(0.05);
    }
  }

  protected updateActiveColumns(density: number): void {
    const threshold = Math.min(1, Math.max(0.2, density * 0.72));
    for (let c = 0; c < this.cols; c++) {
      // Deterministic hash per column so density changes smoothly add/remove streams.
      const h = ((c * 2654435761) >>> 0) / 4294967295;
      this.colActive[c] = h <= threshold ? 1 : 0;
    }
  }

  protected advanceMatrix(dt: number, speed: number, decay: number): void {
    const stepInterval = 1 / (22 * speed);
    this.stepAccum += dt;
    let steps = 0;
    while (this.stepAccum >= stepInterval && steps < 4) {
      this.stepAccum -= stepInterval;
      this.stepMatrixTick(decay);
      steps++;
    }
  }

  protected stepMatrixTick(decay: number): void {
    const cols = this.cols;
    const rows = this.rows;

    for (let c = 0; c < cols; c++) {
      const colOffset = c * rows;
      for (let r = 0; r < rows; r++) {
        const idx = colOffset + r;
        const op = this.opacity[idx];
        if (op > 0.01) {
          this.opacity[idx] = Math.max(0, op - decay);
          if (Math.random() < 0.08) {
            this.glyphs[idx] = Math.floor(Math.random() * GLYPH_COUNT);
          }
        }
      }

      if (!this.colActive[c]) continue;

      const prevHead = Math.floor(this.drops[c]);
      this.drops[c] += this.colSpeeds[c];
      const head = Math.floor(this.drops[c]);

      if (head >= 0 && head < rows && head !== prevHead) {
        const idx = colOffset + head;
        this.opacity[idx] = 1;
        this.glyphs[idx] = Math.floor(Math.random() * GLYPH_COUNT);
      }

      if (head >= rows && Math.random() > 0.96) {
        this.drops[c] = -Math.random() * 8;
        this.colSpeeds[c] = 0.65 + Math.random() * 0.7;
      }
    }
  }

  protected packCells(baseRgb: CanvasRgb, headRgb: CanvasRgb): void {
    const cols = this.cols;
    const rows = this.rows;
    const size = this.cellSize;
    const out = this.cellData;
    let count = 0;

    for (let c = 0; c < cols; c++) {
      const colOffset = c * rows;
      const x = c * size;
      for (let r = 0; r < rows; r++) {
        const idx = colOffset + r;
        const op = this.opacity[idx];
        if (op <= 0.015) continue;
        if (count >= MAX_CELLS) break;

        const isHead = op > 0.92;
        const rgb = isHead ? headRgb : baseRgb;
        const base = count * 8;
        out[base] = x;
        out[base + 1] = r * size;
        out[base + 2] = size;
        out[base + 3] = this.glyphs[idx];
        out[base + 4] = rgb[0];
        out[base + 5] = rgb[1];
        out[base + 6] = rgb[2];
        out[base + 7] = op;
        count++;
      }
      if (count >= MAX_CELLS) break;
    }

    this.cellCount = count;
  }

  protected renderWebGpu(width: number, height: number): void {
    const viewW = Math.max(1, width);
    const viewH = Math.max(1, height);
    if (viewW !== this.lastViewW || viewH !== this.lastViewH) {
      this.lastViewW = viewW;
      this.lastViewH = viewH;
      this.viewData[0] = viewW;
      this.viewData[1] = viewH;
      this.viewData[2] = GLYPH_COUNT;
      this.viewData[3] = 0;
      this.gpuDevice.queue.writeBuffer(this.viewBuf, 0, this.viewData);
    }

    if (this.cellCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.cellBuf, 0, this.cellData, 0, this.cellCount * 8);
    }

    const encoder = this.gpuDevice.createCommandEncoder();
    const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
    if (!pass) return;

    if (this.cellCount > 0) {
      pass.setPipeline(this.pipeline);
      pass.setBindGroup(0, this.bindGroup);
      pass.draw(6, this.cellCount);
    }

    pass.end();
    this.gpuDevice.queue.submit([encoder.finish()]);
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
    baseRgb: CanvasRgb,
    headRgb: CanvasRgb,
  ): void {
    ctx.clearRect(0, 0, width, height);
    ctx.font = `${this.cellSize}px monospace`;
    ctx.textBaseline = 'top';
    const br = Math.round(baseRgb[0] * 255);
    const bg = Math.round(baseRgb[1] * 255);
    const bb = Math.round(baseRgb[2] * 255);
    const hr = Math.round(headRgb[0] * 255);
    const hg = Math.round(headRgb[1] * 255);
    const hb = Math.round(headRgb[2] * 255);

    for (let i = 0; i < this.cellCount; i++) {
      const base = i * 8;
      const op = this.cellData[base + 7];
      const glyphIdx = this.cellData[base + 3] | 0;
      ctx.fillStyle = op > 0.92
        ? `rgba(${hr},${hg},${hb},${op.toFixed(3)})`
        : `rgba(${br},${bg},${bb},${op.toFixed(3)})`;
      ctx.fillText(CHARS[glyphIdx] ?? '0', this.cellData[base], this.cellData[base + 1]);
    }
  }
}

const animation = new MatrixRainAnimation();

export function setup(api: CanvasSetupApi): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
