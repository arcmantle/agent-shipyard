// Quartermaster Canvas Animation Script (TypeScript)
// Interactive floating particle constellation with spatial-grid neighbor search
// and alpha-bucketed batched Canvas 2D rendering.

export const parameters: QuartermasterCanvasParameters = {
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
const LINK_BUCKETS = 5;
const POINTER_BUCKETS = 4;
const POINTER_RADIUS = 180;
const POINTER_RADIUS_SQ = POINTER_RADIUS * POINTER_RADIUS;
const TAU = Math.PI * 2;

const DARK_LINK_STYLES: readonly string[] = [
  'rgba(148,163,184,0.03)',
  'rgba(148,163,184,0.08)',
  'rgba(148,163,184,0.13)',
  'rgba(148,163,184,0.18)',
  'rgba(148,163,184,0.23)',
];

const LIGHT_LINK_STYLES: readonly string[] = [
  'rgba(100,116,139,0.024)',
  'rgba(100,116,139,0.064)',
  'rgba(100,116,139,0.104)',
  'rgba(100,116,139,0.144)',
  'rgba(100,116,139,0.184)',
];

const POINTER_BUCKET_ALPHAS: readonly number[] = [0.09, 0.22, 0.36, 0.50];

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

class ConstellationMeshAnimation extends CanvasKit.CanvasAnimation<SavedMeshState> {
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
    super(0);
    this.stars = [];
    this.grid = new SpatialGrid();
    this.linkBuckets = Array.from({ length: LINK_BUCKETS }, () => []);
    this.pointerBuckets = Array.from({ length: POINTER_BUCKETS }, () => []);
    this.lastW = 1;
    this.lastH = 1;
  }

  protected stars: Star[];
  protected grid: SpatialGrid;
  protected linkBuckets: number[][];
  protected pointerBuckets: number[][];
  protected lastW: number;
  protected lastH: number;

  public override setup(api: QuartermasterCanvasSetupApi<SavedMeshState>): void {
    super.setup(api);
    this.stars.length = 0;
    this.lastW = api.width;
    this.lastH = api.height;
    const density = Number(api.params.density ?? 1);

    if (this.restoreSavedStars(api.savedState, api.width, api.height, density)) {
      return;
    }
    this.adjustStarCount(api.width, api.height, density);
  }

  public override onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
    super.onParamsChange(api);
    this.adjustStarCount(api.width, api.height, Number(api.params.density ?? 1));
  }

  public override resize(api: QuartermasterCanvasResizeApi): void {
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

  public override render(frame: QuartermasterCanvasFrame): void {
    const { ctx, width, height, dt, theme, pointer, params } = frame;
    this.lastW = width;
    this.lastH = height;
    ctx.clearRect(0, 0, width, height);

    const speed = Number(params.speed ?? 1);
    const maxDist = Number(params.linkDistance ?? 145);
    const maxDistSq = maxDist * maxDist;
    const mouseEnabled = params.mouseInteraction !== false;
    const accent = theme.accent || '#d6ad4f';
    const isDark = theme.baseMode === 'dark';

    this.advanceStars(width, height, dt * speed);
    this.grid.rebuild(this.stars, width, height, maxDist);
    this.collectLinks(maxDist, maxDistSq, mouseEnabled && pointer.active, pointer.x, pointer.y);

    // 1. Batched constellation links (5 draw calls instead of hundreds)
    const linkStyles = isDark ? DARK_LINK_STYLES : LIGHT_LINK_STYLES;
    ctx.lineWidth = 1;
    for (let b = 0; b < LINK_BUCKETS; b++) {
      const bucket = this.linkBuckets[b];
      if (bucket.length === 0) continue;
      ctx.strokeStyle = linkStyles[b];
      ctx.beginPath();
      for (let k = 0; k < bucket.length; k += 2) {
        const sA = this.stars[bucket[k]];
        const sB = this.stars[bucket[k + 1]];
        ctx.moveTo(sA.x, sA.y);
        ctx.lineTo(sB.x, sB.y);
      }
      ctx.stroke();
    }

    // 2. Batched pointer tethers
    if (mouseEnabled && pointer.active) {
      ctx.strokeStyle = accent;
      for (let b = 0; b < POINTER_BUCKETS; b++) {
        const bucket = this.pointerBuckets[b];
        if (bucket.length === 0) continue;
        ctx.globalAlpha = POINTER_BUCKET_ALPHAS[b];
        ctx.beginPath();
        for (let k = 0; k < bucket.length; k++) {
          const s = this.stars[bucket[k]];
          ctx.moveTo(s.x, s.y);
          ctx.lineTo(pointer.x, pointer.y);
        }
        ctx.stroke();
      }
      ctx.globalAlpha = 1;
    }

    // 3. Single batched draw call for all star dots
    ctx.fillStyle = isDark ? 'rgba(241,245,249,0.55)' : 'rgba(15,23,42,0.35)';
    ctx.beginPath();
    for (let i = 0; i < this.stars.length; i++) {
      const s = this.stars[i];
      ctx.moveTo(s.x + s.size, s.y);
      ctx.arc(s.x, s.y, s.size, 0, TAU);
    }
    ctx.fill();
  }

  public override cleanup(): void {
    super.cleanup();
    this.stars.length = 0;
    for (let b = 0; b < LINK_BUCKETS; b++) this.linkBuckets[b].length = 0;
    for (let b = 0; b < POINTER_BUCKETS; b++) this.pointerBuckets[b].length = 0;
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

  protected collectLinks(
    maxDist: number,
    maxDistSq: number,
    pointerActive: boolean,
    ptrX: number,
    ptrY: number,
  ): void {
    for (let b = 0; b < LINK_BUCKETS; b++) this.linkBuckets[b].length = 0;
    for (let b = 0; b < POINTER_BUCKETS; b++) this.pointerBuckets[b].length = 0;

    const { cols, rows, heads, next, cellSize } = this.grid;
    const invCell = 1 / cellSize;
    const invMaxDist = 1 / maxDist;
    const invPtrDist = 1 / POINTER_RADIUS;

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
            if (j > i) {
              const b = this.stars[j];
              const dx = a.x - b.x;
              const dy = a.y - b.y;
              const dSq = dx * dx + dy * dy;
              if (dSq < maxDistSq) {
                const ratio = 1 - Math.sqrt(dSq) * invMaxDist;
                const bucketIdx = Math.min(LINK_BUCKETS - 1, (ratio * LINK_BUCKETS) | 0);
                this.linkBuckets[bucketIdx].push(i, j);
              }
            }
            j = next[j];
          }
        }
      }

      if (pointerActive) {
        const pdx = a.x - ptrX;
        const pdy = a.y - ptrY;
        const pdSq = pdx * pdx + pdy * pdy;
        if (pdSq < POINTER_RADIUS_SQ) {
          const ratio = 1 - Math.sqrt(pdSq) * invPtrDist;
          const bucketIdx = Math.min(POINTER_BUCKETS - 1, (ratio * POINTER_BUCKETS) | 0);
          this.pointerBuckets[bucketIdx].push(i);
        }
      }
    }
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

export function setup(api: QuartermasterCanvasSetupApi<SavedMeshState>): void {
  animation.setup(api);
}

export function onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: QuartermasterCanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedMeshState {
  return animation.saveState();
}

export function render(frame: QuartermasterCanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
