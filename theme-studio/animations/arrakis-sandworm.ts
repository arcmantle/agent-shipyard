// Canvas Animation Script (TypeScript)
// Top-down view of Arrakis rendered in native WebGPU:
// 1) Compute ping-pong sand displacement heightfield with sand-avalanche diffusion and wind erosion
// 2) Fullscreen low-sun desert dune + subsurface wormsign + ringed armored breach shader
// 3) Instanced wind-blown sand and spice spray particles

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  mouseInteraction: { type: 'boolean', label: 'Thumper (Mouse)', default: true },
  wormCount: { type: 'number', label: 'Worm Count', default: 2, min: 1, max: 4, step: 1 },
  speed: { type: 'number', label: 'Worm Speed', default: 1, min: 0.3, max: 2.5, step: 0.1 },
  wormSize: { type: 'number', label: 'Worm Size', default: 1, min: 0.6, max: 1.6, step: 0.1 },
  breachFrequency: { type: 'number', label: 'Breach Frequency', default: 1, min: 0, max: 2, step: 0.1 },
  trailPersistence: { type: 'number', label: 'Trail Persistence', default: 1, min: 0.3, max: 2.5, step: 0.1 },
  windDust: { type: 'number', label: 'Wind & Dust', default: 1, min: 0, max: 2, step: 0.1 },
  resolutionScale: { type: 'number', label: 'Resolution Scale', default: 0.85, min: 0.4, max: 1, step: 0.05 },
};

interface SavedWormState {
  headX: number;
  headY: number;
  angle: number;
  phase: number;
  breachTimer: number;
}

interface SavedArrakisState {
  width: number;
  height: number;
  worms?: SavedWormState[];
  headX?: number;
  headY?: number;
  angle?: number;
  phase?: number;
  breachTimer?: number;
}

interface WormNode {
  x: number;
  y: number;
  dirX: number;
  dirY: number;
  radius: number;
  arcLen: number;
  exposure: number;
}

interface WormState {
  id: number;
  nodes: WormNode[];
  pathX: Float32Array;
  pathY: Float32Array;
  pathCount: number;
  headAngle: number;
  crawlPhase: number;
  wanderA: number;
  wanderB: number;
  wanderRateA: number;
  wanderRateB: number;
  breachTimer: number;
  breachWave: number;
  sizeFactor: number;
  speedFactor: number;
  orbitRadius: number;
  orbitSign: number;
}

const SIM_W = 512;
const SIM_H = 320;
const MAX_WORMS = 4;
const WORM_SEGMENTS = 26;
const WORM_SEG_LEN = 14;
const PATH_STEP = 3.5;
const MAX_PATH_POINTS = 260;
const MAX_PARTICLES = 1800;
const TAU = Math.PI * 2;

// Pass 1: WebGPU compute shader — sand-avalanche diffusion, wind erosion, and continuous multi-worm stamping.
const SAND_SIM_WGSL = `
struct SimUniforms {
  gridInfo: vec4<f32>,    // x = simW, y = simH, z = cssW, w = cssH
  stepInfo: vec4<f32>,    // x = dt, y = time, z = decayHeight, w = decayMask
  wormInfo: vec4<f32>,    // x = wormCount, y = wormSize, z = diffuseRate, w = windDust
};

struct WormDesc {
  bounds: vec4<f32>,      // x = minX, y = minY, z = maxX, w = maxY (css px)
  info: vec4<f32>,        // x = segOffset, y = segCount, z = sizeScale, w = maxExposure
};

@group(0) @binding(0) var<uniform> sim: SimUniforms;
@group(0) @binding(1) var<storage, read> fieldIn: array<vec2<f32>>;
@group(0) @binding(2) var<storage, read_write> fieldOut: array<vec2<f32>>;
@group(0) @binding(3) var<storage, read> wormDesc: array<WormDesc>;
@group(0) @binding(4) var<storage, read> wormSegs: array<vec4<f32>>; // xy = cssPos, z = radius, w = exposure

fn hash21(pIn: vec2<f32>) -> f32 {
  let xi = bitcast<u32>(i32(floor(pIn.x)));
  let yi = bitcast<u32>(i32(floor(pIn.y)));
  var h = xi * 374761393u + yi * 668265263u + 1442695041u;
  h = (h ^ (h >> 13u)) * 1274126177u;
  h = h ^ (h >> 16u);
  return f32(h & 0x00ffffffu) * (1.0 / 16777216.0);
}

fn readCell(x: i32, y: i32, w: i32, h: i32) -> vec2<f32> {
  let cx = clamp(x, 0, w - 1);
  let cy = clamp(y, 0, h - 1);
  return fieldIn[u32(cy * w + cx)];
}

fn sampleFieldInBilinear(gx: f32, gy: f32, w: i32, h: i32) -> vec2<f32> {
  let x0 = i32(floor(gx));
  let y0 = i32(floor(gy));
  let fx = fract(gx);
  let fy = fract(gy);
  let v00 = readCell(x0, y0, w, h);
  let v10 = readCell(x0 + 1, y0, w, h);
  let v01 = readCell(x0, y0 + 1, w, h);
  let v11 = readCell(x0 + 1, y0 + 1, w, h);
  return mix(mix(v00, v10, fx), mix(v01, v11, fx), fy);
}

fn reposeFlux(dh: f32, talus: f32) -> f32 {
  let excess = max(0.0, abs(dh) - talus);
  return sign(dh) * excess;
}

@compute @workgroup_size(8, 8)
fn cs_sand(@builtin(global_invocation_id) gid: vec3<u32>) {
  let w = i32(sim.gridInfo.x);
  let h = i32(sim.gridInfo.y);
  let ix = i32(gid.x);
  let iy = i32(gid.y);
  if (ix >= w || iy >= h) {
    return;
  }

  let idx = u32(iy * w + ix);
  let dt = sim.stepInfo.x;
  let windDust = sim.wormInfo.w;

  // Gentle downwind advection along the prevailing dune wind (0.86, 0.51) so tracks heal downwind.
  let windCells = clamp(dt * (0.9 + 1.8 * windDust), 0.0, 0.38);
  let advected = sampleFieldInBilinear(
    f32(ix) - 0.86 * windCells,
    f32(iy) - 0.51 * windCells,
    w,
    h,
  );

  // Slope-aware angle-of-repose relaxation: steep walls slump strongly while gentle crests stay crisp.
  let nL = readCell(ix - 1, iy, w, h);
  let nR = readCell(ix + 1, iy, w, h);
  let nU = readCell(ix, iy - 1, w, h);
  let nD = readCell(ix, iy + 1, w, h);
  let nUL = readCell(ix - 1, iy - 1, w, h);
  let nUR = readCell(ix + 1, iy - 1, w, h);
  let nDL = readCell(ix - 1, iy + 1, w, h);
  let nDR = readCell(ix + 1, iy + 1, w, h);

  let talusCard: f32 = 0.012;
  let talusDiag: f32 = 0.017;
  let cH = advected.x;

  let fluxCard =
    reposeFlux(nL.x - cH, talusCard)
    + reposeFlux(nR.x - cH, talusCard)
    + reposeFlux(nU.x - cH, talusCard)
    + reposeFlux(nD.x - cH, talusCard);
  let fluxDiag =
    reposeFlux(nUL.x - cH, talusDiag)
    + reposeFlux(nUR.x - cH, talusDiag)
    + reposeFlux(nDL.x - cH, talusDiag)
    + reposeFlux(nDR.x - cH, talusDiag);

  let avalancheStep = clamp(sim.wormInfo.z * dt * 0.42, 0.0, 0.22);
  let gentleAvgH = (cH * 4.0 + (nL.x + nR.x + nU.x + nD.x)) * 0.125;
  let gentleBlend = clamp(dt * 0.45, 0.0, 0.08);

  var nextH = mix(cH, gentleAvgH, gentleBlend) + (fluxCard + fluxDiag * 0.5) * avalancheStep;

  // Smooth diffusion for disturbed-sand mask so wind ripples reform organically from the edges.
  let avgMask = (
    advected.y * 4.0
    + (nL.y + nR.y + nU.y + nD.y) * 2.0
    + (nUL.y + nUR.y + nDL.y + nDR.y)
  ) * (1.0 / 16.0);
  var nextMask = mix(advected.y, avgMask, clamp(dt * 2.2, 0.0, 0.35));

  // Wind gradually heals carved tracks back to zero displacement.
  var val = vec2<f32>(nextH * sim.stepInfo.z, nextMask * sim.stepInfo.w);

  // Stamp each active worm with O(1) per-worm bounding-box culling.
  let pCss = vec2<f32>(
    (f32(ix) + 0.5) / sim.gridInfo.x * sim.gridInfo.z,
    (f32(iy) + 0.5) / sim.gridInfo.y * sim.gridInfo.w,
  );

  let wormCount = i32(sim.wormInfo.x);
  var grainJitter: f32 = 0.0;
  var hasJitter = false;

  for (var wi: i32 = 0; wi < wormCount; wi = wi + 1) {
    let desc = wormDesc[wi];
    if (
      pCss.x < desc.bounds.x || pCss.x > desc.bounds.z
      || pCss.y < desc.bounds.y || pCss.y > desc.bounds.w
    ) {
      continue;
    }

    if (!hasJitter) {
      grainJitter = (hash21(pCss * 0.25 + vec2<f32>(sim.stepInfo.y * 2.0, 1.3)) - 0.5) * 0.14;
      hasJitter = true;
    }

    let segOff = i32(desc.info.x);
    let segCount = i32(desc.info.y);
    var minHeadD: f32 = 10.0;
    var minBodyD: f32 = 10.0;
    var bodyExp: f32 = 0.0;

    for (var i: i32 = 0; i < segCount - 1; i = i + 1) {
      let a = wormSegs[segOff + i];
      let b = wormSegs[segOff + i + 1];
      let ab = b.xy - a.xy;
      let abLenSq = max(0.001, dot(ab, ab));
      let proj = clamp(dot(pCss - a.xy, ab) / abLenSq, 0.0, 1.0);
      let closest = a.xy + ab * proj;
      let rad = max(4.0, mix(a.z, b.z, proj));
      let normD = length(pCss - closest) / rad;

      if (i < 4) {
        if (normD < minHeadD) {
          minHeadD = normD;
        }
      }
      if (i >= 2) {
        if (normD < minBodyD) {
          minBodyD = normD;
          bodyExp = mix(a.w, b.w, proj);
        }
      }
    }

    // Smooth subsurface bow wave around the advancing head.
    if (minHeadD < 2.8) {
      let hd = minHeadD + grainJitter * 0.35;
      let headBulge = exp(-hd * hd * 0.72) * 0.33;
      let rate = clamp(dt * 9.5, 0.0, 0.65);
      val.x = mix(val.x, max(val.x, headBulge), rate);
      val.y = max(val.y, exp(-hd * hd * 1.05) * 0.82);
    }

    // Mass-balanced carved furrow with displaced side berms behind the shoulders.
    if (minBodyD < 2.8) {
      let bd = minBodyD + grainJitter * 0.42;
      let trough = -exp(-bd * bd * 1.85) * (0.25 + 0.07 * bodyExp);
      let bermD = bd - 1.28;
      let berm = exp(-bermD * bermD * 2.55) * (0.18 + 0.055 * bodyExp);
      let goalH = trough + berm;
      let stampMask = exp(-bd * bd * 0.44);
      let rate = clamp(dt * 8.5 * stampMask, 0.0, 0.55);
      val.x = mix(val.x, goalH, rate);
      val.y = max(val.y, (1.0 - smoothstep(0.45, 2.25, bd)) * 0.92);
    }
  }

  // Soft hyperbolic saturation guarantees zero flat-top plateau edges.
  val.x = 0.62 * tanh(val.x / 0.62);
  val.y = clamp(val.y, 0.0, 1.0);
  fieldOut[idx] = val;
}
`;

// Pass 2: Fullscreen desert heightfield + O(1) bilinear sand trail lookup + ringed armored breaches.
const ARRAKIS_RENDER_WGSL = `
struct RenderUniforms {
  resTime: vec4<f32>,     // xy = gpu px resolution, z = time, w = isDark
  viewCss: vec4<f32>,     // xy = css viewport, z = wormSize, w = windDust
  ptrInfo: vec4<f32>,     // xy = pointer css px, z = ptrActive, w = thumperPhase
  simInfo: vec4<f32>,     // x = simW, y = simH, z = wormCount, w = 0
  accentCol: vec4<f32>,   // rgb = theme accent, w = 0
};

struct WormDesc {
  bounds: vec4<f32>,      // x = minX, y = minY, z = maxX, w = maxY (css px)
  info: vec4<f32>,        // x = segOffset, y = segCount, z = sizeScale, w = maxExposure
};

@group(0) @binding(0) var<uniform> u: RenderUniforms;
@group(0) @binding(1) var<storage, read> field: array<vec2<f32>>;
@group(0) @binding(2) var<storage, read> wormDesc: array<WormDesc>;
@group(0) @binding(3) var<storage, read> wormSegs: array<vec4<f32>>; // xy = pos, z = radius, w = exposure
@group(0) @binding(4) var<storage, read> wormMeta: array<vec4<f32>>; // x = arcLen, y = dirX, z = dirY, w = wormId

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> @builtin(position) vec4<f32> {
  var pos = array<vec2<f32>, 3>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(3.0, -1.0),
    vec2<f32>(-1.0, 3.0),
  );
  return vec4<f32>(pos[vid], 0.0, 1.0);
}

fn hash21(pIn: vec2<f32>) -> f32 {
  let xi = bitcast<u32>(i32(floor(pIn.x)));
  let yi = bitcast<u32>(i32(floor(pIn.y)));
  var h = xi * 374761393u + yi * 668265263u + 1442695041u;
  h = (h ^ (h >> 13u)) * 1274126177u;
  h = h ^ (h >> 16u);
  return f32(h & 0x00ffffffu) * (1.0 / 16777216.0);
}

fn vnoise(p: vec2<f32>) -> f32 {
  let i = floor(p);
  let f = fract(p);
  let w = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  let a = hash21(i);
  let b = hash21(i + vec2<f32>(1.0, 0.0));
  let c = hash21(i + vec2<f32>(0.0, 1.0));
  let d = hash21(i + vec2<f32>(1.0, 1.0));
  return mix(mix(a, b, w.x), mix(c, d, w.x), w.y);
}

fn rot2(p: vec2<f32>) -> vec2<f32> {
  return vec2<f32>(0.80 * p.x + 0.60 * p.y, -0.60 * p.x + 0.80 * p.y);
}

fn fbm3(pIn: vec2<f32>) -> f32 {
  var p = pIn;
  var v: f32 = 0.0;
  var a: f32 = 0.52;
  for (var i: i32 = 0; i < 3; i = i + 1) {
    v = v + a * vnoise(p);
    p = rot2(p) * 2.02 + vec2<f32>(3.1, 7.4);
    a = a * 0.5;
  }
  return v;
}

fn fbm2(pIn: vec2<f32>) -> f32 {
  let v0 = vnoise(pIn);
  let p1 = rot2(pIn) * 2.03 + vec2<f32>(3.1, 7.4);
  return v0 * 0.66 + vnoise(p1) * 0.34;
}

// Smooth bilinear lookup into the GPU sand displacement heightfield (O(1) per pixel).
fn sampleField(pCss: vec2<f32>) -> vec2<f32> {
  let sw = u.simInfo.x;
  let sh = u.simInfo.y;
  let uv = clamp(pCss / max(u.viewCss.xy, vec2<f32>(1.0)), vec2<f32>(0.0), vec2<f32>(1.0));
  let gx = uv.x * sw - 0.5;
  let gy = uv.y * sh - 0.5;
  let x0 = i32(floor(gx));
  let y0 = i32(floor(gy));
  let fx = fract(gx);
  let fy = fract(gy);

  let iw = i32(sw);
  let ih = i32(sh);
  let cx0 = clamp(x0, 0, iw - 1);
  let cx1 = clamp(x0 + 1, 0, iw - 1);
  let cy0 = clamp(y0, 0, ih - 1);
  let cy1 = clamp(y0 + 1, 0, ih - 1);

  let v00 = field[u32(cy0 * iw + cx0)];
  let v10 = field[u32(cy0 * iw + cx1)];
  let v01 = field[u32(cy1 * iw + cx0)];
  let v11 = field[u32(cy1 * iw + cx1)];

  return mix(mix(v00, v10, fx), mix(v01, v11, fx), fy);
}

// Multi-scale wind-sculpted asymmetric barchan/transverse dunes (zero ultrawide periodicity).
fn duneMacro(pCss: vec2<f32>) -> vec3<f32> {
  let q = vec2<f32>(pCss.x * 0.86 + pCss.y * 0.51, -pCss.x * 0.51 + pCss.y * 0.86) * 0.0032;
  let warp = vec2<f32>(
    fbm2(q * 0.62 + vec2<f32>(1.4, 2.7)),
    fbm2(q * 0.62 + vec2<f32>(6.2, 4.9)),
  ) - 0.5;

  let qw = q + warp * 1.18;
  // Primary transverse/barchan ridge with crescentic slip-face curvature.
  let crescent = sin(qw.y * 1.12 + warp.x * 2.15) * 0.85 + cos(qw.y * 0.53 - warp.y * 1.7) * 0.45;
  let phase1 = qw.x * 3.35 + crescent;
  let skew1 = sin(phase1 + 0.40 * sin(phase1));
  let crest1 = 1.0 - sqrt(skew1 * skew1 + 0.075);
  let ridge1 = mix(skew1 * 0.5 + 0.5, crest1, 0.38);

  // Secondary cross-angled broad desert swell breaks any wave repetition across wide screens.
  let q2 = vec2<f32>(qw.x * 0.88 - qw.y * 0.47, qw.x * 0.47 + qw.y * 0.88);
  let phase2 = q2.x * 1.78 + sin(q2.y * 0.84 + warp.y * 1.9) * 0.72;
  let skew2 = sin(phase2 + 0.28 * sin(phase2));
  let ridge2 = skew2 * 0.5 + 0.5;

  let basin = fbm2(q * 0.36 + vec2<f32>(11.3, 4.1));
  let blendW = smoothstep(0.22, 0.78, basin);
  let macroH = mix(ridge1, ridge2, 0.24 + 0.26 * blendW) * 0.82 + basin * 0.18;
  return vec3<f32>(macroH, qw.x, qw.y);
}

// Combined dune height with fine wind ripples suppressed inside freshly churned worm furrows.
fn duneHeight(pCss: vec2<f32>, t: f32, disturbedMask: f32) -> f32 {
  let m = duneMacro(pCss);
  let rippleCalm = 1.0 - smoothstep(0.06, 0.58, disturbedMask);
  if (rippleCalm <= 0.001) {
    return m.x;
  }
  let ripCoord = m.y * 54.0 + sin(m.z * 3.8 + m.y * 2.1) * 2.1 - t * 0.14;
  let ripWave = sin(ripCoord) + 0.22 * sin(ripCoord * 2.0 - 0.6);
  let ripples = ripWave * 0.014 * (0.45 + 0.55 * m.x) * rippleCalm;
  return m.x + ripples;
}

// Oren-Nayar matte diffuse BRDF for dry granular desert sand (top-down view V = (0, 0, 1)).
fn orenNayarSand(normal: vec3<f32>, sunDir: vec3<f32>, roughness: f32) -> f32 {
  let ndl = max(0.0, dot(normal, sunDir));
  if (ndl <= 0.0) {
    return 0.0;
  }
  let ndv = clamp(normal.z, 0.02, 1.0);
  let s2 = roughness * roughness;
  let A = 1.0 - 0.5 * s2 / (s2 + 0.33);
  let B = 0.45 * s2 / (s2 + 0.09);

  // Horizontal azimuth alignment between view and light projected onto the tangent plane.
  let vProj = vec2<f32>(-normal.x * normal.z, -normal.y * normal.z);
  let lProj = sunDir.xy - normal.xy * ndl;
  let denom = max(0.0001, length(vProj) * length(lProj));
  let cosPhiDiff = max(0.0, dot(vProj, lProj) / denom);

  let cosAlpha = min(ndv, ndl);
  let cosBeta = max(ndv, ndl);
  let sinAlpha = sqrt(max(0.0, 1.0 - cosAlpha * cosAlpha));
  let tanBeta = sqrt(max(0.0, 1.0 - cosBeta * cosBeta)) / max(0.05, cosBeta);

  return ndl * (A + B * cosPhiDiff * sinAlpha * tanBeta);
}

// Subtle, compact Fremen thumper seismic sand pulse around the pointer.
fn thumperDelta(pCss: vec2<f32>) -> vec2<f32> {
  let ptrActive = u.ptrInfo.z;
  if (ptrActive < 0.02) {
    return vec2<f32>(0.0, 0.0);
  }
  let d = length(pCss - u.ptrInfo.xy);
  if (d > 115.0) {
    return vec2<f32>(0.0, 0.0);
  }
  let phase = u.ptrInfo.w;
  let r1 = phase * 95.0;
  let d1 = (d - r1) / 11.0;
  let env1 = (1.0 - phase) * (1.0 - phase) * exp(-d1 * d1);
  let fade = 1.0 - smoothstep(45.0, 108.0, d);
  let ripple = env1 * sin((d - r1) * 0.32) * 0.018 * ptrActive * fade;
  let glow = env1 * 0.06 * ptrActive * fade;
  return vec2<f32>(ripple, glow);
}

struct BreachSample {
  breachHeight: f32,
  castShadow: f32,
  latNorm: f32,
  arcLen: f32,
  sizeScale: f32,
  wormId: f32,
  dir: vec2<f32>,
};

// Evaluates ringed armored backs and cast ambient shadow onto adjacent sand.
fn sampleWormBreach(pCss: vec2<f32>, sunXY: vec2<f32>) -> BreachSample {
  var out: BreachSample;
  out.breachHeight = -1.0;
  out.castShadow = 0.0;
  out.latNorm = 0.0;
  out.arcLen = 0.0;
  out.sizeScale = 1.0;
  out.wormId = 0.0;
  out.dir = vec2<f32>(1.0, 0.0);

  let wormCount = i32(u.simInfo.z);
  var bestHeight: f32 = -1.0;
  var maxShadow: f32 = 0.0;

  for (var wi: i32 = 0; wi < wormCount; wi = wi + 1) {
    let desc = wormDesc[wi];
    if (desc.info.w < 0.22) {
      continue;
    }
    if (
      pCss.x < desc.bounds.x || pCss.x > desc.bounds.z
      || pCss.y < desc.bounds.y || pCss.y > desc.bounds.w
    ) {
      continue;
    }

    let segOff = i32(desc.info.x);
    let count = i32(desc.info.y);
    var bestNormD: f32 = 10.0;
    var bestLat: f32 = 0.0;
    var bestArc: f32 = 0.0;
    var bestExp: f32 = 0.0;
    var bestDir = vec2<f32>(1.0, 0.0);

    for (var i: i32 = 0; i < count - 1; i = i + 1) {
      let a = wormSegs[segOff + i];
      let b = wormSegs[segOff + i + 1];
      if (max(a.w, b.w) < 0.22) {
        continue;
      }
      let ma = wormMeta[segOff + i];
      let mb = wormMeta[segOff + i + 1];
      let ab = b.xy - a.xy;
      let abLenSq = max(0.001, dot(ab, ab));
      let proj = clamp(dot(pCss - a.xy, ab) / abLenSq, 0.0, 1.0);
      let closest = a.xy + ab * proj;
      let rad = max(3.0, mix(a.z, b.z, proj));
      let delta = pCss - closest;
      let normD = length(delta) / rad;
      let segExp = mix(a.w, b.w, proj);

      // Subtle directional cast shadow and collar occlusion on adjacent sand.
      if (normD < 2.2 && segExp > 0.24) {
        let emergeS = smoothstep(0.24, 0.92, segExp);
        let downSun = dot(delta, -sunXY) / rad;
        let dirMask = smoothstep(-0.35, 0.85, downSun);
        let radialFalloff = exp(-max(0.0, normD - 0.88) * 1.95);
        let collarAo = exp(-max(0.0, normD - 0.92) * 4.5) * 0.42;
        let sh = emergeS * max(radialFalloff * dirMask * 0.95, collarAo);
        if (sh > maxShadow) {
          maxShadow = sh;
        }
      }

      if (normD < bestNormD) {
        bestNormD = normD;
        let dir = normalize(mix(ma.yz, mb.yz, proj) + vec2<f32>(0.0001, 0.0));
        let perp = vec2<f32>(-dir.y, dir.x);
        bestLat = dot(delta, perp) / rad;
        bestArc = mix(ma.x, mb.x, proj);
        bestExp = segExp;
        bestDir = dir;
      }
    }

    if (bestNormD < 1.0 && bestExp > 0.22) {
      let cyl = sqrt(max(0.0, 1.0 - bestNormD * bestNormD));
      let emerge = smoothstep(0.22, 0.95, bestExp);
      let h = cyl * emerge * 1.15 - (1.0 - emerge) * 0.45;
      if (h > bestHeight) {
        bestHeight = h;
        out.breachHeight = h;
        out.latNorm = clamp(bestLat, -1.0, 1.0);
        out.arcLen = bestArc;
        out.sizeScale = desc.info.z;
        out.wormId = f32(wi);
        out.dir = bestDir;
      }
    }
  }

  out.castShadow = clamp(maxShadow, 0.0, 1.0);
  return out;
}

@fragment
fn fs_main(@builtin(position) fragCoord: vec4<f32>) -> @location(0) vec4<f32> {
  let res = max(u.resTime.xy, vec2<f32>(1.0));
  let uv = fragCoord.xy / res;
  let pCss = uv * u.viewCss.xy;
  let t = u.resTime.z;
  let isDark = u.resTime.w > 0.5;
  let windDust = u.viewCss.w;

  // O(1) heightfield & finite-difference normal evaluation.
  let eps: f32 = 2.6;
  let fC = sampleField(pCss);
  let thC = thumperDelta(pCss);
  let hCenter = duneHeight(pCss, t, fC.y) + fC.x + thC.x;

  let pX = pCss + vec2<f32>(eps, 0.0);
  let pY = pCss + vec2<f32>(0.0, eps);
  let fX = sampleField(pX);
  let fY = sampleField(pY);
  let hX = duneHeight(pX, t, fX.y) + fX.x + thumperDelta(pX).x;
  let hY = duneHeight(pY, t, fY.y) + fY.x + thumperDelta(pY).x;

  let grad = vec2<f32>(hX - hCenter, hY - hCenter) / eps;
  let normal = normalize(vec3<f32>(-grad.x * 19.5, -grad.y * 19.5, 1.0));

  let sunDir = normalize(vec3<f32>(-0.62, -0.48, 0.58));
  let viewDir = vec3<f32>(0.0, 0.0, 1.0);
  let halfVec = normalize(sunDir + viewDir);

  // Soft heightfield ambient occlusion inside carved troughs and concave dune bases.
  let fNX = sampleField(pCss - vec2<f32>(eps * 1.4, 0.0));
  let fNY = sampleField(pCss - vec2<f32>(0.0, eps * 1.4));
  let fieldConcavity = (fX.x + fY.x + fNX.x + fNY.x) * 0.25 - fC.x;
  let ao = clamp(1.0 - max(0.0, fieldConcavity) * 2.8 - max(0.0, -fC.x) * 0.62, 0.58, 1.0);

  // 2-tap directional shadow darkening along steep slip-faces and carved trenches.
  let sunStep = normalize(sunDir.xy);
  let s1Pos = pCss + sunStep * 7.5;
  let s2Pos = pCss + sunStep * 17.0;
  let hMacroC = duneMacro(pCss).x + fC.x;
  let occl1 = (duneMacro(s1Pos).x + sampleField(s1Pos).x) - (hMacroC + 0.055);
  let occl2 = (duneMacro(s2Pos).x + sampleField(s2Pos).x) - (hMacroC + 0.125);
  let shadowRaw = clamp(max(occl1, occl2 * 0.85) * 4.2, 0.0, 1.0);
  let dirShadow = 1.0 - shadowRaw * select(0.24, 0.34, isDark);

  // Matte dry-sand Oren-Nayar diffuse + soft sky/horizon bounce in shadowed troughs.
  let onDiff = orenNayarSand(normal, sunDir, 0.86);
  let wrappedDiff = clamp((dot(normal, sunDir) + 0.22) / 1.22, 0.0, 1.0);
  let sandLit = mix(onDiff, wrappedDiff * 0.85, 0.22) * dirShadow;
  let skyBounce = (0.45 + 0.55 * normal.z) * (1.0 - clamp(onDiff, 0.0, 1.0)) * ao;
  let rim = pow(clamp(1.0 - normal.z, 0.0, 1.0), 2.0);

  // View- and sun-aligned micro-facet sand glints (rotated domain, zero grid tiling or flicker).
  let grainP = rot2(pCss * 1.18) + vec2<f32>(vnoise(pCss * 0.09) * 3.7, vnoise(pCss * 0.09 + vec2<f32>(5.2, 2.9)) * 3.7);
  let grainCell = floor(grainP);
  let gh1 = hash21(grainCell);
  let gh2 = hash21(grainCell + vec2<f32>(19.7, 37.3));
  let gh3 = hash21(grainCell + vec2<f32>(43.1, 11.9));
  let grain = (gh1 - 0.5) * 0.028;

  let shimmer = sin(t * 1.1 + gh3 * 6.2831853) * 0.09;
  let microTilt = vec2<f32>((gh1 - 0.5) * 0.78 + shimmer, (gh2 - 0.5) * 0.78 - shimmer);
  let microNormal = normalize(normal + vec3<f32>(microTilt.x, microTilt.y, 0.0));
  let glintAlign = pow(max(0.0, dot(microNormal, halfVec)), 36.0);
  let spiceSpark = glintAlign * smoothstep(0.16, 0.72, onDiff) * dirShadow * smoothstep(0.68, 0.99, gh3);

  let accent = u.accentCol.rgb;
  var shadowCol = vec3<f32>(0.068, 0.054, 0.046);
  var bounceCol = vec3<f32>(0.115, 0.092, 0.078);
  var midCol = vec3<f32>(0.245, 0.178, 0.115);
  var crestCol = mix(vec3<f32>(0.58, 0.43, 0.25), accent, 0.26);
  var disturbedTint = vec3<f32>(0.205, 0.148, 0.096);

  if (!isDark) {
    shadowCol = vec3<f32>(0.62, 0.51, 0.40);
    bounceCol = vec3<f32>(0.73, 0.65, 0.55);
    midCol = vec3<f32>(0.84, 0.74, 0.59);
    crestCol = mix(vec3<f32>(0.96, 0.90, 0.78), accent, 0.12);
    disturbedTint = vec3<f32>(0.77, 0.66, 0.52);
  }

  let lit = smoothstep(0.03, 0.92, sandLit);
  var col = mix(shadowCol, midCol, smoothstep(0.0, 0.56, lit));
  col = mix(col, crestCol, smoothstep(0.46, 1.0, lit) * (0.62 + 0.38 * clamp(hCenter, 0.0, 1.0)));
  col = mix(col, bounceCol, skyBounce * select(0.16, 0.22, isDark));
  col = col * (0.72 + 0.28 * ao);

  col = mix(col, disturbedTint, fC.y * 0.14);
  col = col + vec3<f32>(grain);

  let spiceCol = mix(vec3<f32>(0.96, 0.66, 0.28), vec3<f32>(0.56, 0.70, 0.98), 0.28);
  col = col + spiceCol * spiceSpark * (0.45 + fC.y * 1.15);

  if (thC.y > 0.002) {
    col = col + crestCol * thC.y * select(0.08, 0.10, isDark);
  }

  // Ringed armored chitin segments when any sandworm breaches above the sand.
  let br = sampleWormBreach(pCss, sunStep);

  // Subtle ambient + directional shadow cast by the arched back onto adjacent sand.
  if (br.castShadow > 0.005) {
    col = col * (1.0 - br.castShadow * select(0.24, 0.38, isDark));
  }

  if (br.breachHeight > 0.0) {
    let ringPitch = 11.5 * br.sizeScale;
    let ringPos = br.arcLen / max(4.0, ringPitch);
    let ringIndex = floor(ringPos);
    let ringFrac = fract(ringPos);

    // Per-plate wear, roughness, and subtle organic variation.
    let plateWear = hash21(vec2<f32>(ringIndex * 1.37 + br.wormId * 31.0, br.wormId * 7.1 + 3.4));
    let plateRough = mix(10.0, 26.0, hash21(vec2<f32>(ringIndex * 2.13, br.wormId * 11.3 + 5.7)));
    let plateTint = mix(0.84, 1.14, plateWear);

    let seam = smoothstep(0.0, 0.14, ringFrac) * (1.0 - smoothstep(0.83, 1.0, ringFrac));
    let plateBevel = smoothstep(0.08, 0.30, ringFrac) - smoothstep(0.74, 0.95, ringFrac) * 0.45;
    let ribs = sin(br.latNorm * 22.0 + ringIndex * 1.7) * (0.045 + 0.03 * plateWear);

    let perp = vec2<f32>(-br.dir.y, br.dir.x);
    let cylZ = sqrt(max(0.04, 1.0 - br.latNorm * br.latNorm));
    let ringSlope = (ringFrac - 0.48) * 0.55;
    let wNorm = normalize(vec3<f32>(
      perp.x * br.latNorm * 0.95 + br.dir.x * ringSlope,
      perp.y * br.latNorm * 0.95 + br.dir.y * ringSlope,
      cylZ,
    ));

    let wNdl = orenNayarSand(wNorm, sunDir, 0.62);
    let wSpec = pow(max(0.0, dot(wNorm, halfVec)), plateRough) * (0.65 + 0.55 * plateWear);

    var armorDark = vec3<f32>(0.085, 0.070, 0.058);
    var armorLight = vec3<f32>(0.40, 0.31, 0.22);
    var armorRim = mix(vec3<f32>(0.72, 0.56, 0.36), accent, 0.20);
    if (!isDark) {
      armorDark = vec3<f32>(0.24, 0.19, 0.15);
      armorLight = vec3<f32>(0.55, 0.45, 0.34);
      armorRim = vec3<f32>(0.83, 0.72, 0.57);
    }

    var armorCol = mix(armorDark, armorLight * plateTint, (0.16 + 0.84 * wNdl) * (0.34 + 0.66 * seam));
    armorCol = armorCol + armorRim * (plateBevel * wNdl * 0.28 + wSpec * 0.24 + ribs * seam);
    // Fine desert sand settled in the chitin ring seams and lower flanks.
    let seamDust = (1.0 - seam) * (0.22 + 0.28 * abs(br.latNorm));
    armorCol = mix(armorCol, midCol, clamp(seamDust, 0.0, 0.45));

    // Natural granulated sand-curtain spill where chitin plates emerge and re-enter.
    let spillNoise = fbm2(pCss * 0.14 + br.dir * 2.4) * 0.16 + (gh1 - 0.5) * 0.05;
    let flankSpill = smoothstep(0.58, 0.98, abs(br.latNorm)) * 0.16;
    let emergeMask = smoothstep(0.02, 0.26, br.breachHeight - spillNoise - flankSpill);
    let curtainLip = smoothstep(0.0, 0.18, br.breachHeight) * (1.0 - smoothstep(0.16, 0.42, br.breachHeight - spillNoise));
    let curtainCol = mix(midCol, crestCol, clamp(0.35 + 0.55 * wNdl, 0.0, 1.0));

    col = mix(col, armorCol, emergeMask);
    col = mix(col, curtainCol, clamp(curtainLip * (0.48 + 0.4 * spillNoise * 4.0), 0.0, 0.62));
  }

  // Drifting desert wind & dust haze.
  if (windDust > 0.01) {
    let dustP = vec2<f32>(pCss.x * 0.0022 - t * 0.09, pCss.y * 0.0034 - t * 0.045);
    let dust = fbm3(dustP) * fbm3(dustP * 1.9 + vec2<f32>(4.2, 1.8));
    let hazeAmt = clamp(dust * 0.32 * windDust, 0.0, 0.42);
    let hazeCol = select(vec3<f32>(0.93, 0.86, 0.74), vec3<f32>(0.36, 0.27, 0.18), isDark);
    col = mix(col, hazeCol, hazeAmt);
  }

  let vig = 1.0 - dot((uv - 0.5) * 1.25, (uv - 0.5) * 1.25) * 0.26;
  col = clamp(col * vig + crestCol * rim * 0.025, vec3<f32>(0.0), vec3<f32>(1.0));
  return vec4<f32>(col, 1.0);
}
`;

// Pass 3: Instanced wind-blown sand & spice spray particles rendered in the same pass.
const PARTICLE_WGSL = `
struct ParticleView {
  viewInfo: vec4<f32>, // xy = css viewport, zw = normalized wind direction
};

struct ParticleInstance {
  geom: vec4<f32>,  // xy = pos (css px), z = radius (css px), w = softness
  color: vec4<f32>, // rgb, a
};

struct ParticleOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) localPx: vec2<f32>,
  @location(1) radius: f32,
  @location(2) softness: f32,
  @location(3) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> pv: ParticleView;
@group(0) @binding(1) var<storage, read> particles: array<ParticleInstance>;

@vertex
fn vs_particle(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> ParticleOut {
  let pt = particles[iid];
  let r = pt.geom.z;
  let soft = max(0.28, pt.geom.w);
  let stretchX = 1.65;
  let extentX = r * stretchX + soft * 1.8 + 0.8;
  let extentY = r + soft * 1.8 + 0.8;

  var corners = array<vec2<f32>, 6>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid];
  let local = vec2<f32>(c.x * extentX, c.y * extentY);
  let wDir = pv.viewInfo.zw;
  let wPerp = vec2<f32>(-wDir.y, wDir.x);
  let offset = wDir * local.x + wPerp * local.y;

  let worldPos = pt.geom.xy + offset;
  let view = pv.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: ParticleOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.localPx = vec2<f32>(local.x / stretchX, local.y);
  out.radius = r;
  out.softness = soft;
  out.color = pt.color;
  return out;
}

@fragment
fn fs_particle(in: ParticleOut) -> @location(0) vec4<f32> {
  let d = length(in.localPx);
  let disc = 1.0 - smoothstep(in.radius * 0.25, in.radius + in.softness, d);
  let a = disc * in.color.a;
  if (a < 0.004) {
    discard;
  }
  return vec4<f32>(in.color.rgb * a, a);
}
`;

class ArrakisSandwormAnimation extends CanvasKit.WebGPUAnimation<SavedArrakisState> {
  protected static clamp(value: number, min: number, max: number): number {
    return Math.min(max, Math.max(min, value));
  }

  protected static wrapAngle(angle: number): number {
    let a = angle % TAU;
    if (a > Math.PI) a -= TAU;
    if (a < -Math.PI) a += TAU;
    return a;
  }

  constructor() {
    super({ maxGpuWidth: 1920, maxGpuHeight: 1200, targetFps: 60 });
    this.worms = [];
    this.activeWormCount = 2;
    this.thumperPhase = 0;
    this.lastW = 1;
    this.lastH = 1;
    this.resScale = 0.85;
    this.pingPong = 0;

    // Flat typed arrays for wind-blown sand & spice particles.
    this.pX = new Float32Array(MAX_PARTICLES);
    this.pY = new Float32Array(MAX_PARTICLES);
    this.pVx = new Float32Array(MAX_PARTICLES);
    this.pVy = new Float32Array(MAX_PARTICLES);
    this.pAge = new Float32Array(MAX_PARTICLES);
    this.pLife = new Float32Array(MAX_PARTICLES);
    this.pSize = new Float32Array(MAX_PARTICLES);
    this.pKind = new Float32Array(MAX_PARTICLES); // 0 = sand dust, 1 = spice mote
    this.pCursor = 0;

    this.simUniformData = new Float32Array(12);
    this.renderUniformData = new Float32Array(20);
    this.particleViewData = new Float32Array(4);
    this.wormDescData = new Float32Array(MAX_WORMS * 8);
    this.wormSegData = new Float32Array(MAX_WORMS * WORM_SEGMENTS * 4);
    this.wormMetaData = new Float32Array(MAX_WORMS * WORM_SEGMENTS * 4);
    this.particleGpuData = new Float32Array(MAX_PARTICLES * 8);

    this.palette = new CanvasKit.ThemePalette();
    this.smoothPointer = new CanvasKit.SmoothPointer();

    this.simPipeline = null;
    this.renderPipeline = null;
    this.particlePipeline = null;

    this.simUniformBuf = null;
    this.renderUniformBuf = null;
    this.particleViewBuf = null;
    this.fieldA = null;
    this.fieldB = null;
    this.wormDescBuf = null;
    this.wormSegBuf = null;
    this.wormMetaBuf = null;
    this.particleBuf = null;

    this.simBindAB = null;
    this.simBindBA = null;
    this.renderBindA = null;
    this.renderBindB = null;
    this.particleBind = null;
  }

  protected worms: WormState[];
  protected activeWormCount: number;
  protected thumperPhase: number;
  protected lastW: number;
  protected lastH: number;
  protected resScale: number;
  protected pingPong: number;

  protected pX: Float32Array;
  protected pY: Float32Array;
  protected pVx: Float32Array;
  protected pVy: Float32Array;
  protected pAge: Float32Array;
  protected pLife: Float32Array;
  protected pSize: Float32Array;
  protected pKind: Float32Array;
  protected pCursor: number;

  protected simUniformData: Float32Array;
  protected renderUniformData: Float32Array;
  protected particleViewData: Float32Array;
  protected wormDescData: Float32Array;
  protected wormSegData: Float32Array;
  protected wormMetaData: Float32Array;
  protected particleGpuData: Float32Array;

  protected palette: CanvasKit.ThemePalette;
  protected smoothPointer: CanvasKit.SmoothPointer;

  protected simPipeline: any;
  protected renderPipeline: any;
  protected particlePipeline: any;

  protected simUniformBuf: any;
  protected renderUniformBuf: any;
  protected particleViewBuf: any;
  protected fieldA: any;
  protected fieldB: any;
  protected wormDescBuf: any;
  protected wormSegBuf: any;
  protected wormMetaBuf: any;
  protected particleBuf: any;

  protected simBindAB: any;
  protected simBindBA: any;
  protected renderBindA: any;
  protected renderBindB: any;
  protected particleBind: any;

  protected override onGpuInit(): void {
    this.simPipeline = this.createComputePipeline(SAND_SIM_WGSL, 'cs_sand');
    this.renderPipeline = this.createRenderPipeline({
      code: ARRAKIS_RENDER_WGSL,
      vertexEntryPoint: 'vs_main',
      fragmentEntryPoint: 'fs_main',
    });
    this.particlePipeline = this.createRenderPipeline({
      code: PARTICLE_WGSL,
      vertexEntryPoint: 'vs_particle',
      fragmentEntryPoint: 'fs_particle',
      blend: CanvasKit.GPUBlend.premultiplied,
    });

    const fieldBytes = SIM_W * SIM_H * 2 * 4;
    this.simUniformBuf = this.createUniformBuffer(this.simUniformData.byteLength);
    this.renderUniformBuf = this.createUniformBuffer(this.renderUniformData.byteLength);
    this.particleViewBuf = this.createUniformBuffer(this.particleViewData.byteLength);
    this.fieldA = this.createStorageBuffer(fieldBytes);
    this.fieldB = this.createStorageBuffer(fieldBytes);
    this.wormDescBuf = this.createStorageBuffer(this.wormDescData.byteLength);
    this.wormSegBuf = this.createStorageBuffer(this.wormSegData.byteLength);
    this.wormMetaBuf = this.createStorageBuffer(this.wormMetaData.byteLength);
    this.particleBuf = this.createStorageBuffer(this.particleGpuData.byteLength);

    this.simBindAB = this.createBindGroup(this.simPipeline, [
      this.simUniformBuf,
      this.fieldA,
      this.fieldB,
      this.wormDescBuf,
      this.wormSegBuf,
    ]);
    this.simBindBA = this.createBindGroup(this.simPipeline, [
      this.simUniformBuf,
      this.fieldB,
      this.fieldA,
      this.wormDescBuf,
      this.wormSegBuf,
    ]);
    this.renderBindA = this.createBindGroup(this.renderPipeline, [
      this.renderUniformBuf,
      this.fieldA,
      this.wormDescBuf,
      this.wormSegBuf,
      this.wormMetaBuf,
    ]);
    this.renderBindB = this.createBindGroup(this.renderPipeline, [
      this.renderUniformBuf,
      this.fieldB,
      this.wormDescBuf,
      this.wormSegBuf,
      this.wormMetaBuf,
    ]);
    this.particleBind = this.createBindGroup(this.particlePipeline, [
      this.particleViewBuf,
      this.particleBuf,
    ]);
    this.pingPong = 0;
  }

  protected override onGpuRelease(): void {
    this.simUniformBuf?.destroy();
    this.renderUniformBuf?.destroy();
    this.particleViewBuf?.destroy();
    this.fieldA?.destroy();
    this.fieldB?.destroy();
    this.wormDescBuf?.destroy();
    this.wormSegBuf?.destroy();
    this.wormMetaBuf?.destroy();
    this.particleBuf?.destroy();

    this.simPipeline = null;
    this.renderPipeline = null;
    this.particlePipeline = null;
    this.simUniformBuf = null;
    this.renderUniformBuf = null;
    this.particleViewBuf = null;
    this.fieldA = null;
    this.fieldB = null;
    this.wormDescBuf = null;
    this.wormSegBuf = null;
    this.wormMetaBuf = null;
    this.particleBuf = null;
    this.simBindAB = null;
    this.simBindBA = null;
    this.renderBindA = null;
    this.renderBindB = null;
    this.particleBind = null;
  }

  public override setup(api: CanvasSetupApi<SavedArrakisState>): void {
    super.setup(api);
    this.smoothPointer.reset();
    this.lastW = api.width;
    this.lastH = api.height;
    this.resScale = ArrakisSandwormAnimation.clamp(Number(api.params.resolutionScale ?? 0.85), 0.4, 1);
    const wormSize = ArrakisSandwormAnimation.clamp(Number(api.params.wormSize ?? 1), 0.6, 1.6);
    this.activeWormCount = Math.round(ArrakisSandwormAnimation.clamp(Number(api.params.wormCount ?? 2), 1, MAX_WORMS));

    this.pLife.fill(0);
    this.pAge.fill(1);
    this.pCursor = 0;

    this.initWorms(api.width, api.height, wormSize, this.activeWormCount, api.savedState);
    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr, this.resScale);
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    const sx = api.width / Math.max(1, api.previousWidth);
    const sy = api.height / Math.max(1, api.previousHeight);
    for (let wi = 0; wi < this.worms.length; wi++) {
      const w = this.worms[wi];
      for (let i = 0; i < w.nodes.length; i++) {
        w.nodes[i].x = ArrakisSandwormAnimation.clamp(w.nodes[i].x * sx, 0, api.width);
        w.nodes[i].y = ArrakisSandwormAnimation.clamp(w.nodes[i].y * sy, 0, api.height);
      }
      for (let i = 0; i < w.pathCount; i++) {
        w.pathX[i] = ArrakisSandwormAnimation.clamp(w.pathX[i] * sx, 0, api.width);
        w.pathY[i] = ArrakisSandwormAnimation.clamp(w.pathY[i] * sy, 0, api.height);
      }
    }
    for (let i = 0; i < MAX_PARTICLES; i++) {
      if (this.pLife[i] > 0) {
        this.pX[i] *= sx;
        this.pY[i] *= sy;
      }
    }
    this.lastW = api.width;
    this.lastH = api.height;
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    this.resScale = ArrakisSandwormAnimation.clamp(Number(api.params.resolutionScale ?? 0.85), 0.4, 1);
    const targetCount = Math.round(ArrakisSandwormAnimation.clamp(Number(api.params.wormCount ?? 2), 1, MAX_WORMS));
    const wormSize = ArrakisSandwormAnimation.clamp(Number(api.params.wormSize ?? 1), 0.6, 1.6);
    this.syncWormCount(targetCount, this.lastW, this.lastH, wormSize);
  }

  public override saveState(): SavedArrakisState {
    const savedWorms: SavedWormState[] = [];
    const count = Math.min(this.activeWormCount, this.worms.length);
    for (let i = 0; i < count; i++) {
      const w = this.worms[i];
      const head = w.nodes[0];
      savedWorms.push({
        headX: head ? Math.round(head.x * 10) / 10 : this.lastW * 0.4,
        headY: head ? Math.round(head.y * 10) / 10 : this.lastH * 0.5,
        angle: Math.round(w.headAngle * 1000) / 1000,
        phase: Math.round(w.crawlPhase * 1000) / 1000,
        breachTimer: Math.round(w.breachTimer * 100) / 100,
      });
    }
    const primary = savedWorms[0];
    return {
      width: this.lastW,
      height: this.lastH,
      worms: savedWorms,
      headX: primary ? primary.headX : this.lastW * 0.4,
      headY: primary ? primary.headY : this.lastH * 0.5,
      angle: primary ? primary.angle : 0,
      phase: primary ? primary.phase : 0,
      breachTimer: primary ? primary.breachTimer : 2.2,
    };
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, ctx, gpu, width, height, dpr, dt, theme, pointer, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    this.lastW = width;
    this.lastH = height;

    const mouseEnabled = params.mouseInteraction !== false;
    const targetWormCount = Math.round(ArrakisSandwormAnimation.clamp(Number(params.wormCount ?? 2), 1, MAX_WORMS));
    const speed = ArrakisSandwormAnimation.clamp(Number(params.speed ?? 1), 0.3, 2.5);
    const wormSize = ArrakisSandwormAnimation.clamp(Number(params.wormSize ?? 1), 0.6, 1.6);
    const breachFreq = ArrakisSandwormAnimation.clamp(Number(params.breachFrequency ?? 1), 0, 2);
    const trailPersist = ArrakisSandwormAnimation.clamp(Number(params.trailPersistence ?? 1), 0.3, 2.5);
    const windDust = ArrakisSandwormAnimation.clamp(Number(params.windDust ?? 1), 0, 2);
    this.resScale = ArrakisSandwormAnimation.clamp(Number(params.resolutionScale ?? 0.85), 0.4, 1);

    if (targetWormCount !== this.activeWormCount || this.worms.length < targetWormCount) {
      this.syncWormCount(targetWormCount, width, height, wormSize);
    }

    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;
    this.simTime += safeDt;

    this.smoothPointer.update(pointer, width, height, safeDt, mouseEnabled, 10, 5);
    if (this.smoothPointer.active > 0.02) {
      this.thumperPhase = (this.thumperPhase + safeDt * 0.55) % 1;
    }

    if (safeDt > 0) {
      this.advanceWorms(width, height, safeDt, speed, wormSize, breachFreq);
      this.advanceParticles(width, height, safeDt, windDust);
    }

    const isDark = theme.baseMode === 'dark';
    const pal = this.palette.resolve(theme.accent, theme.bgCanvas, isDark);
    const accentRgb = CanvasKit.parseCssColor(theme.accent, pal.accent);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr, this.resScale) && this.gpuDevice) {
      this.renderWebGpu(width, height, safeDt, isDark, wormSize, trailPersist, windDust, accentRgb);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height, isDark);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.worms.length = 0;
    this.pLife.fill(0);
    this.palette.reset();
    this.smoothPointer.reset();
  }

  protected createWormState(
    index: number,
    width: number,
    height: number,
    wormSize: number,
    savedWorm: SavedWormState | null,
    savedW: number,
    savedH: number,
  ): WormState {
    // Staggered spawn layout, size, speed, wander frequencies, and breach schedules.
    const spawnXFracs = [0.28, 0.72, 0.64, 0.32];
    const spawnYFracs = [0.58, 0.38, 0.74, 0.26];
    const spawnAngles = [-0.28, 2.74, -2.35, 0.62];
    const sizeFactors = [1.06, 0.88, 0.96, 0.78];
    const speedFactors = [0.96, 1.09, 0.91, 1.15];
    const wanderRatesA = [0.41, 0.53, 0.36, 0.47];
    const wanderRatesB = [0.76, 0.63, 0.89, 0.71];
    const breachOffsets = [2.2, 5.4, 8.1, 3.9];
    const orbitRadii = [92, 138, 184, 226];
    const orbitSigns = [1, -1, 1, -1];

    const slot = index % MAX_WORMS;
    let startX = width * spawnXFracs[slot];
    let startY = height * spawnYFracs[slot];
    let angle = spawnAngles[slot];
    let phase = slot * 1.65;
    let breachTimer = breachOffsets[slot];

    if (
      savedWorm
      && savedW > 0
      && savedH > 0
      && typeof savedWorm.headX === 'number' && Number.isFinite(savedWorm.headX)
      && typeof savedWorm.headY === 'number' && Number.isFinite(savedWorm.headY)
      && typeof savedWorm.angle === 'number' && Number.isFinite(savedWorm.angle)
    ) {
      startX = ArrakisSandwormAnimation.clamp(savedWorm.headX * (width / savedW), 0, width);
      startY = ArrakisSandwormAnimation.clamp(savedWorm.headY * (height / savedH), 0, height);
      angle = savedWorm.angle;
      phase = typeof savedWorm.phase === 'number' && Number.isFinite(savedWorm.phase) ? savedWorm.phase : phase;
      breachTimer = typeof savedWorm.breachTimer === 'number' && Number.isFinite(savedWorm.breachTimer)
        ? savedWorm.breachTimer
        : breachTimer;
    }

    const sizeFactor = sizeFactors[slot];
    const effectiveSize = wormSize * sizeFactor;
    const dirX = Math.cos(angle);
    const dirY = Math.sin(angle);
    const segStep = WORM_SEG_LEN * effectiveSize;

    const pathX = new Float32Array(MAX_PATH_POINTS);
    const pathY = new Float32Array(MAX_PATH_POINTS);
    const totalLen = (WORM_SEGMENTS + 2) * segStep;
    const pathCount = Math.min(MAX_PATH_POINTS, Math.max(8, Math.ceil(totalLen / PATH_STEP) + 1));
    for (let k = 0; k < pathCount; k++) {
      const back = (pathCount - 1 - k) * PATH_STEP;
      pathX[k] = startX - dirX * back;
      pathY[k] = startY - dirY * back;
    }

    const nodes: WormNode[] = [];
    for (let i = 0; i < WORM_SEGMENTS; i++) {
      const t = i / (WORM_SEGMENTS - 1);
      nodes.push({
        x: startX - dirX * i * segStep,
        y: startY - dirY * i * segStep,
        dirX,
        dirY,
        radius: this.segmentRadius(t, effectiveSize),
        arcLen: i * segStep,
        exposure: 0,
      });
    }

    return {
      id: index,
      nodes,
      pathX,
      pathY,
      pathCount,
      headAngle: angle,
      crawlPhase: phase,
      wanderA: 0.9 + slot * 1.9,
      wanderB: 2.4 + slot * 1.35,
      wanderRateA: wanderRatesA[slot],
      wanderRateB: wanderRatesB[slot],
      breachTimer,
      breachWave: -1,
      sizeFactor,
      speedFactor: speedFactors[slot],
      orbitRadius: orbitRadii[slot],
      orbitSign: orbitSigns[slot],
    };
  }

  protected initWorms(
    width: number,
    height: number,
    wormSize: number,
    wormCount: number,
    saved: SavedArrakisState | null,
  ): void {
    this.worms.length = 0;
    const savedW = saved && typeof saved.width === 'number' && saved.width > 0 ? saved.width : 0;
    const savedH = saved && typeof saved.height === 'number' && saved.height > 0 ? saved.height : 0;

    let savedList: SavedWormState[] = [];
    if (saved && Array.isArray(saved.worms) && saved.worms.length > 0) {
      savedList = saved.worms;
    } else if (
      saved
      && typeof saved.headX === 'number'
      && typeof saved.headY === 'number'
      && typeof saved.angle === 'number'
    ) {
      savedList = [{
        headX: saved.headX,
        headY: saved.headY,
        angle: saved.angle,
        phase: typeof saved.phase === 'number' ? saved.phase : 0,
        breachTimer: typeof saved.breachTimer === 'number' ? saved.breachTimer : 2.2,
      }];
    }

    for (let i = 0; i < wormCount; i++) {
      const sw = i < savedList.length ? savedList[i] : null;
      this.worms.push(this.createWormState(i, width, height, wormSize, sw, savedW, savedH));
    }
    this.activeWormCount = wormCount;
  }

  protected syncWormCount(
    targetCount: number,
    width: number,
    height: number,
    wormSize: number,
  ): void {
    const clamped = Math.round(ArrakisSandwormAnimation.clamp(targetCount, 1, MAX_WORMS));
    this.activeWormCount = clamped;
    while (this.worms.length < clamped) {
      const idx = this.worms.length;
      this.worms.push(this.createWormState(idx, width, height, wormSize, null, 0, 0));
    }
    if (this.worms.length > clamped) {
      this.worms.length = clamped;
    }
  }

  protected segmentRadius(t: number, effectiveSize: number): number {
    const headRound = Math.pow(Math.min(1, t / 0.14 + 0.38), 0.55);
    const tailTaper = Math.pow(1 - t * 0.72, 0.8);
    return 22 * effectiveSize * headRound * tailTaper;
  }

  protected advanceWorms(
    width: number,
    height: number,
    dt: number,
    speed: number,
    wormSize: number,
    breachFreq: number,
  ): void {
    const count = Math.min(this.activeWormCount, this.worms.length);
    const ptrActive = this.smoothPointer.active;
    const ptrX = this.smoothPointer.x * width;
    const ptrY = this.smoothPointer.y * height;
    const senseRadius = Math.max(360, Math.min(width, height) * 0.58);
    const margin = Math.min(width, height) * 0.14;

    for (let wi = 0; wi < count; wi++) {
      const w = this.worms[wi];
      if (w.nodes.length === 0) continue;

      const effectiveSpeed = speed * w.speedFactor;
      const effectiveSize = wormSize * w.sizeFactor;
      w.crawlPhase = (w.crawlPhase + dt * 2.4 * effectiveSpeed) % TAU;
      w.wanderA = (w.wanderA + dt * w.wanderRateA * effectiveSpeed) % TAU;
      w.wanderB = (w.wanderB + dt * w.wanderRateB * effectiveSpeed) % TAU;

      const head = w.nodes[0];
      // Gentle organic S-curve steering at the head; body follows the carved tunnel exactly.
      let turnRate = Math.sin(w.wanderA) * 0.46
        + Math.cos(w.wanderB) * 0.27
        + Math.sin(w.crawlPhase * 0.72) * 0.22;

      // Gentle worm-to-worm avoidance steering so worms curve past each other naturally.
      for (let oi = 0; oi < count; oi++) {
        if (oi === wi) continue;
        const other = this.worms[oi];
        if (other.nodes.length === 0) continue;
        const otherHead = other.nodes[0];
        const dxH = head.x - otherHead.x;
        const dyH = head.y - otherHead.y;
        const distH = Math.hypot(dxH, dyH);
        const avoidDist = 175 * wormSize;
        if (distH > 1 && distH < avoidDist) {
          const awayAngle = Math.atan2(dyH, dxH);
          const diff = ArrakisSandwormAnimation.wrapAngle(awayAngle - w.headAngle);
          const strength = (1 - distH / avoidDist);
          turnRate += diff * strength * 1.15;
        }

        // Mild avoidance of other worm's mid-body to reduce direct stacking.
        const midNode = other.nodes[Math.min(8, other.nodes.length - 1)];
        const dxM = head.x - midNode.x;
        const dyM = head.y - midNode.y;
        const distM = Math.hypot(dxM, dyM);
        const bodyAvoid = 105 * wormSize;
        if (distM > 1 && distM < bodyAvoid) {
          const awayAngle = Math.atan2(dyM, dxM);
          const diff = ArrakisSandwormAnimation.wrapAngle(awayAngle - w.headAngle);
          turnRate += diff * (1 - distM / bodyAvoid) * 0.55;
        }
      }

      // Staggered thumper attraction and orbit radius per worm.
      let thumperBoost = 1;
      let nearThumper = false;
      if (ptrActive > 0.08) {
        const dx = ptrX - head.x;
        const dy = ptrY - head.y;
        const dist = Math.hypot(dx, dy);
        if (dist < senseRadius) {
          const proximity = 1 - dist / senseRadius;
          const orbitDist = w.orbitRadius * (0.75 + 0.25 * wormSize);
          if (dist > orbitDist) {
            const toPtr = Math.atan2(dy, dx);
            const diff = ArrakisSandwormAnimation.wrapAngle(toPtr - w.headAngle);
            turnRate += diff * (0.42 + 0.42 * proximity) * ptrActive;
            thumperBoost = 1 + 0.11 * proximity * ptrActive;
          } else {
            const tangentAngle = Math.atan2(dy, dx) + w.orbitSign * (Math.PI * 0.52);
            const diff = ArrakisSandwormAnimation.wrapAngle(tangentAngle - w.headAngle);
            turnRate += diff * 0.95 * ptrActive;
            nearThumper = true;
          }
        }
      }

      if (head.x < margin || head.x > width - margin || head.y < margin || head.y > height - margin) {
        const toCenter = Math.atan2(height * 0.5 - head.y, width * 0.5 - head.x);
        const diff = ArrakisSandwormAnimation.wrapAngle(toCenter - w.headAngle);
        turnRate += diff * 1.65;
      }

      // Cap turn rate so each massive sandworm curves in broad, weighty arcs.
      turnRate = ArrakisSandwormAnimation.clamp(turnRate, -1.15, 1.15);
      w.headAngle = ArrakisSandwormAnimation.wrapAngle(w.headAngle + turnRate * dt);

      const crawlSpeed = (80 + 15 * Math.sin(w.crawlPhase)) * effectiveSpeed * thumperBoost;
      head.dirX = Math.cos(w.headAngle);
      head.dirY = Math.sin(w.headAngle);
      head.x = ArrakisSandwormAnimation.clamp(head.x + head.dirX * crawlSpeed * dt, 8, Math.max(8, width - 8));
      head.y = ArrakisSandwormAnimation.clamp(head.y + head.dirY * crawlSpeed * dt, 8, Math.max(8, height - 8));
      head.radius = this.segmentRadius(0, effectiveSize);
      head.arcLen = 0;

      // Record exact head path history so body segments tunnel along the identical curve.
      this.recordHeadPath(w, head.x, head.y);

      if (breachFreq > 0.02) {
        if (w.breachWave < 0) {
          w.breachTimer -= dt * breachFreq * (nearThumper ? 1.7 : 1);
          if (w.breachTimer <= 0) {
            w.breachWave = 0;
            w.breachTimer = (6.8 + Math.random() * 5.6 + wi * 0.6) / Math.max(0.25, breachFreq);
          }
        } else {
          w.breachWave += dt * 0.42 * effectiveSpeed;
          if (w.breachWave > 1.45) {
            w.breachWave = -1;
          }
        }
      } else {
        w.breachWave = -1;
      }

      const segStep = WORM_SEG_LEN * effectiveSize;
      this.sampleWormAlongPath(w, segStep, effectiveSize);

      for (let i = 0; i < w.nodes.length; i++) {
        const t = i / (w.nodes.length - 1);
        let exp = 0.08 + 0.06 * Math.sin(w.crawlPhase - i * 0.25);
        if (w.breachWave >= 0) {
          const waveDelta = t - w.breachWave;
          const arch = Math.exp(-(waveDelta * waveDelta) / 0.045);
          const bodyArch = Math.sin(Math.min(1, t * 1.08 + 0.08) * Math.PI);
          exp = Math.max(exp, arch * (0.35 + 0.72 * bodyArch));
        }
        w.nodes[i].exposure = ArrakisSandwormAnimation.clamp(exp, 0, 1);
      }
    }
  }

  protected recordHeadPath(w: WormState, hx: number, hy: number): void {
    const len = w.pathCount;
    if (len === 0) {
      w.pathX[0] = hx;
      w.pathY[0] = hy;
      w.pathCount = 1;
      return;
    }
    if (len === 1) {
      const d = Math.hypot(hx - w.pathX[0], hy - w.pathY[0]);
      if (d > 0.01) {
        w.pathX[1] = hx;
        w.pathY[1] = hy;
        w.pathCount = 2;
      }
      return;
    }
    // Keep the last entry pinned to the live head; commit a new breadcrumb every PATH_STEP px.
    const anchorX = w.pathX[len - 2];
    const anchorY = w.pathY[len - 2];
    const dist = Math.hypot(hx - anchorX, hy - anchorY);
    if (dist >= PATH_STEP) {
      w.pathX[len - 1] = hx;
      w.pathY[len - 1] = hy;
      if (len >= MAX_PATH_POINTS) {
        w.pathX.copyWithin(0, 1, MAX_PATH_POINTS);
        w.pathY.copyWithin(0, 1, MAX_PATH_POINTS);
        w.pathX[MAX_PATH_POINTS - 1] = hx;
        w.pathY[MAX_PATH_POINTS - 1] = hy;
      } else {
        w.pathX[len] = hx;
        w.pathY[len] = hy;
        w.pathCount = len + 1;
      }
    } else {
      w.pathX[len - 1] = hx;
      w.pathY[len - 1] = hy;
    }
  }

  protected sampleWormAlongPath(w: WormState, segStep: number, effectiveSize: number): void {
    const pathLen = w.pathCount;
    if (pathLen < 2 || w.nodes.length < 2) return;

    // Walk backward from the live head along the recorded polyline, placing each segment
    // at exact arc-length i * segStep so zero sideways sliding occurs.
    let pIdx = pathLen - 1;
    let pDist = 0;

    for (let i = 1; i < w.nodes.length; i++) {
      const targetArc = i * segStep;
      const seg = w.nodes[i];
      seg.radius = this.segmentRadius(i / (w.nodes.length - 1), effectiveSize);
      seg.arcLen = targetArc;

      while (pIdx > 0) {
        const curX = w.pathX[pIdx];
        const curY = w.pathY[pIdx];
        const dx = curX - w.pathX[pIdx - 1];
        const dy = curY - w.pathY[pIdx - 1];
        const segLen = Math.hypot(dx, dy);
        if (pDist + segLen >= targetArc && segLen > 0.0001) {
          const remain = targetArc - pDist;
          const frac = remain / segLen;
          seg.x = curX - dx * frac;
          seg.y = curY - dy * frac;
          seg.dirX = dx / segLen;
          seg.dirY = dy / segLen;
          break;
        }
        pDist += segLen;
        pIdx--;
      }

      if (pIdx <= 0) {
        seg.x = w.pathX[0];
        seg.y = w.pathY[0];
      }
    }
  }

  protected spawnParticle(
    x: number,
    y: number,
    vx: number,
    vy: number,
    life: number,
    size: number,
    kind: number,
  ): void {
    const idx = this.pCursor;
    this.pCursor = (this.pCursor + 1) % MAX_PARTICLES;
    this.pX[idx] = x;
    this.pY[idx] = y;
    this.pVx[idx] = vx;
    this.pVy[idx] = vy;
    this.pAge[idx] = 0;
    this.pLife[idx] = life;
    this.pSize[idx] = size;
    this.pKind[idx] = kind;
  }

  protected advanceParticles(width: number, height: number, dt: number, windDust: number): void {
    // Wind direction matches dune orientation (gently down-right).
    const windVx = 42 * (0.55 + 0.55 * windDust);
    const windVy = 24 * (0.55 + 0.55 * windDust);

    const count = Math.min(this.activeWormCount, this.worms.length);
    const perWormScale = 1 / Math.sqrt(Math.max(1, count));

    // Emit crisp, short-lived sand & spice grains from each active worm's bow wave and breaches.
    for (let wi = 0; wi < count; wi++) {
      const w = this.worms[wi];
      const head = w.nodes[0];
      if (!head) continue;

      const bowProb = 0.72 * perWormScale;
      const bowCount = Math.random() < bowProb ? (Math.random() < 0.4 ? 2 : 1) : 0;
      for (let k = 0; k < bowCount; k++) {
        const side = Math.random() < 0.5 ? -1 : 1;
        const perpX = -head.dirY * side;
        const perpY = head.dirX * side;
        const spread = (0.55 + Math.random() * 0.65) * head.radius;
        const px = head.x + perpX * spread + (Math.random() - 0.5) * 8;
        const py = head.y + perpY * spread + (Math.random() - 0.5) * 8;
        const eject = 12 + Math.random() * 18;
        const isSpice = Math.random() < 0.14 ? 1 : 0;
        this.spawnParticle(
          px,
          py,
          perpX * eject + windVx * (0.3 + Math.random() * 0.35),
          perpY * eject + windVy * (0.3 + Math.random() * 0.35),
          0.35 + Math.random() * 0.4,
          isSpice ? 0.65 + Math.random() * 0.45 : 0.55 + Math.random() * 0.65,
          isSpice,
        );
      }

      for (let i = 1; i < w.nodes.length; i += 2) {
        const seg = w.nodes[i];
        if (seg.exposure < 0.32) continue;
        if (Math.random() > seg.exposure * 0.42 * perWormScale) continue;
        const side = Math.random() < 0.5 ? -1 : 1;
        const perpX = -seg.dirY * side;
        const perpY = seg.dirX * side;
        const px = seg.x + perpX * seg.radius * (0.85 + Math.random() * 0.35);
        const py = seg.y + perpY * seg.radius * (0.85 + Math.random() * 0.35);
        const eject = 18 + Math.random() * 28;
        const isSpice = Math.random() < 0.22 ? 1 : 0;
        this.spawnParticle(
          px,
          py,
          perpX * eject + windVx * 0.5,
          perpY * eject + windVy * 0.5,
          0.45 + Math.random() * 0.45,
          isSpice ? 0.75 + Math.random() * 0.5 : 0.65 + Math.random() * 0.7,
          isSpice,
        );
      }
    }

    // Subtle ambient wind-blown sand grains across the viewport.
    if (windDust > 0.05) {
      const ambientCount = Math.max(1, Math.round(1.5 * windDust));
      for (let k = 0; k < ambientCount; k++) {
        const isSpice = Math.random() < 0.1 ? 1 : 0;
        this.spawnParticle(
          Math.random() * width,
          Math.random() * height,
          windVx * (0.7 + Math.random() * 0.6),
          windVy * (0.7 + Math.random() * 0.6),
          0.9 + Math.random() * 1.1,
          isSpice ? 0.6 + Math.random() * 0.4 : 0.5 + Math.random() * 0.55,
          isSpice,
        );
      }
    }

    const drag = Math.exp(-2.1 * dt);
    for (let i = 0; i < MAX_PARTICLES; i++) {
      const life = this.pLife[i];
      if (life <= 0) continue;
      const age = this.pAge[i] + dt;
      if (age >= life) {
        this.pLife[i] = 0;
        continue;
      }
      this.pAge[i] = age;
      // Gentle settling deceleration as grains fall back toward the dune surface.
      const settle = 1 - 0.48 * (age / life);
      this.pVx[i] = this.pVx[i] * drag + windVx * settle * (1 - drag);
      this.pVy[i] = this.pVy[i] * drag + windVy * settle * (1 - drag);
      this.pX[i] += this.pVx[i] * dt * settle;
      this.pY[i] += this.pVy[i] * dt * settle;
    }
  }

  protected renderWebGpu(
    width: number,
    height: number,
    dt: number,
    isDark: boolean,
    wormSize: number,
    trailPersist: number,
    windDust: number,
    accentRgb: CanvasRgb,
  ): void {
    const viewW = Math.max(1, width);
    const viewH = Math.max(1, height);

    // Pack all active worms into fixed-size GPU storage buffers with per-worm AABBs.
    const wormCount = Math.min(this.activeWormCount, this.worms.length, MAX_WORMS);
    let totalSegs = 0;

    for (let wi = 0; wi < wormCount; wi++) {
      const w = this.worms[wi];
      const segOffset = wi * WORM_SEGMENTS;
      const segCount = Math.min(WORM_SEGMENTS, w.nodes.length);
      let wMinX = 1e9;
      let wMinY = 1e9;
      let wMaxX = -1e9;
      let wMaxY = -1e9;
      let maxExposure = 0;

      for (let i = 0; i < segCount; i++) {
        const s = w.nodes[i];
        const pad = s.radius * 3.1;
        if (s.x - pad < wMinX) wMinX = s.x - pad;
        if (s.y - pad < wMinY) wMinY = s.y - pad;
        if (s.x + pad > wMaxX) wMaxX = s.x + pad;
        if (s.y + pad > wMaxY) wMaxY = s.y + pad;
        if (s.exposure > maxExposure) maxExposure = s.exposure;

        const base = (segOffset + i) * 4;
        this.wormSegData[base] = s.x;
        this.wormSegData[base + 1] = s.y;
        this.wormSegData[base + 2] = s.radius;
        this.wormSegData[base + 3] = s.exposure;

        this.wormMetaData[base] = s.arcLen;
        this.wormMetaData[base + 1] = s.dirX;
        this.wormMetaData[base + 2] = s.dirY;
        this.wormMetaData[base + 3] = wi;
      }

      const dBase = wi * 8;
      this.wormDescData[dBase] = wMinX;
      this.wormDescData[dBase + 1] = wMinY;
      this.wormDescData[dBase + 2] = wMaxX;
      this.wormDescData[dBase + 3] = wMaxY;
      this.wormDescData[dBase + 4] = segOffset;
      this.wormDescData[dBase + 5] = segCount;
      this.wormDescData[dBase + 6] = wormSize * w.sizeFactor;
      this.wormDescData[dBase + 7] = maxExposure;

      totalSegs = segOffset + segCount;
    }

    if (wormCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.wormDescBuf, 0, this.wormDescData, 0, wormCount * 8);
      this.gpuDevice.queue.writeBuffer(this.wormSegBuf, 0, this.wormSegData, 0, totalSegs * 4);
      this.gpuDevice.queue.writeBuffer(this.wormMetaBuf, 0, this.wormMetaData, 0, totalSegs * 4);
    }

    // Update compute uniforms (sand-avalanche diffusion + wind erosion).
    const stepDt = dt > 0 ? dt : 0.016;
    const decayHeight = Math.exp(-stepDt / (13.0 * trailPersist));
    const decayMask = Math.exp(-stepDt / (10.0 * trailPersist));
    const su = this.simUniformData;
    su[0] = SIM_W;
    su[1] = SIM_H;
    su[2] = viewW;
    su[3] = viewH;
    su[4] = stepDt;
    su[5] = this.simTime;
    su[6] = decayHeight;
    su[7] = decayMask;
    su[8] = wormCount;
    su[9] = wormSize;
    su[10] = 3.6; // avalanche diffusion rate
    su[11] = windDust;
    this.gpuDevice.queue.writeBuffer(this.simUniformBuf, 0, this.simUniformData);

    // Update fullscreen render uniforms.
    const ru = this.renderUniformData;
    ru[0] = this.gpuW;
    ru[1] = this.gpuH;
    ru[2] = this.simTime;
    ru[3] = isDark ? 1 : 0;
    ru[4] = viewW;
    ru[5] = viewH;
    ru[6] = wormSize;
    ru[7] = windDust;
    ru[8] = this.smoothPointer.x * viewW;
    ru[9] = this.smoothPointer.y * viewH;
    ru[10] = this.smoothPointer.active;
    ru[11] = this.thumperPhase;
    ru[12] = SIM_W;
    ru[13] = SIM_H;
    ru[14] = wormCount;
    ru[15] = 0;
    ru[16] = accentRgb[0];
    ru[17] = accentRgb[1];
    ru[18] = accentRgb[2];
    ru[19] = 0;
    this.gpuDevice.queue.writeBuffer(this.renderUniformBuf, 0, this.renderUniformData);

    // Pack active sand & spice particles (wind-aligned crisp grains).
    this.particleViewData[0] = viewW;
    this.particleViewData[1] = viewH;
    this.particleViewData[2] = 0.8682;
    this.particleViewData[3] = 0.4961;
    this.gpuDevice.queue.writeBuffer(this.particleViewBuf, 0, this.particleViewData);

    let activeParticles = 0;
    const sandR = isDark ? 0.64 : 0.94;
    const sandG = isDark ? 0.49 : 0.87;
    const sandB = isDark ? 0.30 : 0.74;
    const spiceR = isDark ? 0.96 : 0.85;
    const spiceG = isDark ? 0.68 : 0.52;
    const spiceB = isDark ? 0.34 : 0.24;

    for (let i = 0; i < MAX_PARTICLES; i++) {
      const life = this.pLife[i];
      if (life <= 0) continue;
      const t = this.pAge[i] / life;
      const fade = Math.sin(Math.min(1, t) * Math.PI);
      const isSpice = this.pKind[i] > 0.5;
      const base = activeParticles * 8;
      this.particleGpuData[base] = this.pX[i];
      this.particleGpuData[base + 1] = this.pY[i];
      this.particleGpuData[base + 2] = this.pSize[i];
      this.particleGpuData[base + 3] = isSpice ? 0.32 : 0.36;
      this.particleGpuData[base + 4] = isSpice ? spiceR : sandR;
      this.particleGpuData[base + 5] = isSpice ? spiceG : sandG;
      this.particleGpuData[base + 6] = isSpice ? spiceB : sandB;
      this.particleGpuData[base + 7] = fade * (isSpice ? 0.40 : (isDark ? 0.21 : 0.24));
      activeParticles++;
    }

    if (activeParticles > 0) {
      this.gpuDevice.queue.writeBuffer(this.particleBuf, 0, this.particleGpuData, 0, activeParticles * 8);
    }

    const encoder = this.gpuDevice.createCommandEncoder();

    // 1) Compute pass: update sand heightfield (ping-pong A -> B or B -> A).
    const cPass = encoder.beginComputePass();
    cPass.setPipeline(this.simPipeline);
    cPass.setBindGroup(0, this.pingPong === 0 ? this.simBindAB : this.simBindBA);
    cPass.dispatchWorkgroups(Math.ceil(SIM_W / 8), Math.ceil(SIM_H / 8));
    cPass.end();
    this.pingPong = 1 - this.pingPong;

    // 2) Render pass: desert heightfield + ringed breaches + instanced wind-blown sand particles.
    const rPass = this.beginRenderPass(encoder, [0, 0, 0, 1]);
    if (!rPass) return;

    rPass.setPipeline(this.renderPipeline);
    rPass.setBindGroup(0, this.pingPong === 0 ? this.renderBindA : this.renderBindB);
    rPass.draw(3, 1);

    if (activeParticles > 0) {
      rPass.setPipeline(this.particlePipeline);
      rPass.setBindGroup(0, this.particleBind);
      rPass.draw(6, activeParticles);
    }

    rPass.end();
    this.gpuDevice.queue.submit([encoder.finish()]);
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
    isDark: boolean,
  ): void {
    ctx.fillStyle = isDark ? '#1a130d' : '#dfc8a3';
    ctx.fillRect(0, 0, width, height);

    const count = Math.min(this.activeWormCount, this.worms.length);
    for (let wi = 0; wi < count; wi++) {
      const nodes = this.worms[wi].nodes;
      for (let i = nodes.length - 1; i >= 0; i--) {
        const s = nodes[i];
        ctx.fillStyle = s.exposure > 0.35
          ? (isDark ? '#5a4633' : '#7b644b')
          : (isDark ? 'rgba(128, 94, 56, 0.35)' : 'rgba(195, 165, 122, 0.45)');
        ctx.beginPath();
        ctx.arc(s.x, s.y, s.radius, 0, TAU);
        ctx.fill();
      }
    }
  }
}

const animation = new ArrakisSandwormAnimation();

export function setup(api: CanvasSetupApi<SavedArrakisState>): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedArrakisState {
  return animation.saveState();
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
