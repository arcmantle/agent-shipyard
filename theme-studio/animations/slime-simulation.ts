// Canvas Animation Script (TypeScript)
// Native WebGPU compute-shader Physarum slime mold simulation inspired by Sebastian Lague's
// Slime Simulation: a compact colony starts in one area, sprouts thin branching veins that
// smell a diffusing food scent through their left/forward/right sensors, connects to each
// relocating food source, prunes old paths, and migrates on.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  speed: { type: 'number', label: 'Simulation Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  agentCount: { type: 'number', label: 'Agent Count', default: 200000, min: 10000, max: 600000, step: 10000 },
  resolutionScale: { type: 'number', label: 'Resolution Scale', default: 0.85, min: 0.35, max: 1, step: 0.05 },
  showAgents: { type: 'boolean', label: 'Show Live Agents', default: true },
  agentBrightness: { type: 'number', label: 'Agent Brightness', default: 1, min: 0.2, max: 2, step: 0.1 },
};

const MAX_SIM_WIDTH = 2560;
const MAX_SIM_HEIGHT = 1600;
const MIN_AGENT_COUNT = 10000;
const DEFAULT_AGENT_COUNT = 200000;
const MAX_AGENT_COUNT = 600000;
const MIN_RESOLUTION_SCALE = 0.35;
const DEFAULT_RESOLUTION_SCALE = 0.85;
const MAX_RESOLUTION_SCALE = 1.0;
const PREWARM_STEPS = 24;
const RESTORE_PREWARM_STEPS = 14;
const FOOD_BASE_HOLD_SECONDS = 14.0;
const FOOD_SECONDS_PER_DIST = 32.0;
const SIM_TIME_SCALE = 0.72;
const SAVED_AGENT_SAMPLES = 6144;
const STATE_READBACK_INTERVAL_MS = 4000;
const AGENT_WORKGROUP_SIZE = 256;
const TILE_WORKGROUP_SIZE = 8;

interface SavedSlimeState {
  simW: number;
  simH: number;
  dpr: number;
  samplesB64: string;
}

const SIM_UNIFORM_STRUCT = `
struct SimParams {
  sizeOffset: vec4<f32>, // x = simW, y = simH, z = posOffsetX, w = posOffsetY
  timing: vec4<f32>,     // x = dt, y = time, z = effectiveDpr, w = depositAmount
  food: vec4<f32>,       // x = foodX, y = foodY, z = foodEnergy, w = agentCount
  rates: vec4<f32>,      // x = diffuseRate, y = decayRate, z = oldW, w = oldH
};
`;

// Compute Pass 1: Sense trails, steer toward food, advance in-place, and atomically deposit pheromone.
const UPDATE_AGENTS_WGSL = `${SIM_UNIFORM_STRUCT}
@group(0) @binding(0) var<uniform> p: SimParams;
@group(0) @binding(1) var<storage, read_write> agents: array<vec4<f32>>;
@group(0) @binding(2) var<storage, read> trailIn: array<f32>;
@group(0) @binding(3) var<storage, read_write> depositBuf: array<atomic<u32>>;

const PI: f32 = 3.14159265359;
const TAU: f32 = 6.28318530718;

fn hashU32(s: u32) -> u32 {
  var state = s;
  state = state ^ 2747636419u;
  state = state * 2654435769u;
  state = state ^ (state >> 16u);
  state = state * 2654435769u;
  state = state ^ (state >> 16u);
  state = state * 2654435769u;
  return state;
}

fn scaleToRange01(state: u32) -> f32 {
  return f32(state) / 4294967295.0;
}

fn modPos(x: f32, y: f32) -> f32 {
  return x - y * floor(x / y);
}

fn sense(
  pos: vec2<f32>,
  angle: f32,
  angleOffset: f32,
  sensorOffsetDst: f32,
  simW: i32,
  simH: i32,
) -> f32 {
  let sensorAngle = angle + angleOffset;
  let sensorDir = vec2<f32>(cos(sensorAngle), sin(sensorAngle));
  let sensorCenter = pos + sensorDir * sensorOffsetDst;
  let cx = i32(round(sensorCenter.x));
  let cy = i32(round(sensorCenter.y));

  var sum: f32 = 0.0;
  for (var dy: i32 = -1; dy <= 1; dy = dy + 1) {
    let sy = clamp(cy + dy, 0, simH - 1);
    let rowBase = sy * simW;
    for (var dx: i32 = -1; dx <= 1; dx = dx + 1) {
      let sx = clamp(cx + dx, 0, simW - 1);
      sum = sum + trailIn[u32(rowBase + sx)];
    }
  }
  return sum;
}

@compute @workgroup_size(${AGENT_WORKGROUP_SIZE})
fn cs_update_agents(@builtin(global_invocation_id) gid: vec3<u32>) {
  let idx = gid.x;
  if (idx >= u32(p.food.w)) {
    return;
  }

  let simSize = p.sizeOffset.xy;
  let simW = i32(simSize.x);
  let simH = i32(simSize.y);
  let maxCoord = simSize - vec2<f32>(1.0);

  let ag = agents[idx];
  let pos = clamp(ag.xy + p.sizeOffset.zw, vec2<f32>(0.0), maxCoord);
  var angle = ag.z;

  let dt = p.timing.x;
  let time = p.timing.y;
  let resScale = max(0.35, p.timing.z);

  // Sebastian Lague C.asset physics: negative turnSpeed (-3) + wide 112-degree sensors
  // make a single-point colony fracture into an intricate branching emerald-green web.
  let moveSpeed = 36.0 * resScale;
  let turnSpeed = -3.0 * TAU;
  let sensorAngleRad = 112.0 * (PI / 180.0);
  let sensorOffsetDst = 24.0 * resScale;

  let seed = u32(max(0.0, pos.y) * simSize.x + max(0.0, pos.x))
    + hashU32(idx + u32(modPos(time, 100.0) * 100000.0));
  var rnd = hashU32(seed);

  let weightForward = sense(pos, angle, 0.0, sensorOffsetDst, simW, simH);
  let weightLeft = sense(pos, angle, sensorAngleRad, sensorOffsetDst, simW, simH);
  let weightRight = sense(pos, angle, -sensorAngleRad, sensorOffsetDst, simW, simH);

  let randomSteerStrength = scaleToRange01(rnd);

  if (weightForward > weightLeft && weightForward > weightRight) {
    // Continue straight along the strongest trail.
  } else if (weightForward < weightLeft && weightForward < weightRight) {
    angle = angle + (randomSteerStrength - 0.5) * 2.0 * turnSpeed * dt;
  } else if (weightRight > weightLeft) {
    angle = angle - randomSteerStrength * turnSpeed * dt;
  } else if (weightLeft > weightRight) {
    angle = angle + randomSteerStrength * turnSpeed * dt;
  }

  // Gentle chemotactic steering toward the relocating food source pulls the branching
  // emerald web smoothly across the canvas without collapsing its lacy structure.
  let foodWorld = p.food.xy * simSize;
  let foodStrength = p.food.z;
  let toFood = foodWorld - pos;
  let foodDist = length(toFood);
  let rimRadius = 56.0 * resScale;
  if (foodStrength > 0.02 && foodDist > rimRadius) {
    let towardAngle = atan2(toFood.y, toFood.x);
    let diff = modPos(towardAngle - angle + PI * 3.0, TAU) - PI;
    angle = angle + clamp(diff, -1.0, 1.0) * 0.75 * foodStrength * dt;
  } else if (foodStrength > 0.02 && foodDist <= rimRadius && foodDist > 1.0) {
    let awayAngle = atan2(toFood.y, toFood.x) + PI;
    let push = (1.0 - foodDist / rimRadius) * 0.9 * foodStrength;
    let diff = modPos(awayAngle - angle + PI * 3.0, TAU) - PI;
    angle = angle + clamp(diff, -1.0, 1.0) * push * dt;
  }

  let dir = vec2<f32>(cos(angle), sin(angle));
  var newPos = pos + dir * moveSpeed * dt;

  if (newPos.x < 0.0 || newPos.x >= simSize.x || newPos.y < 0.0 || newPos.y >= simSize.y) {
    rnd = hashU32(rnd);
    angle = scaleToRange01(rnd) * TAU;
    newPos = clamp(newPos, vec2<f32>(0.0), maxCoord);
  }

  let wrappedAngle = modPos(angle + TAU, TAU);
  agents[idx] = vec4<f32>(newPos.x, newPos.y, wrappedAngle, 0.0);

  // Fixed-point 2048x atomic deposit prevents u32 overflow even when all agents spawn at one point.
  let px = clamp(i32(newPos.x), 0, simW - 1);
  let py = clamp(i32(newPos.y), 0, simH - 1);
  let depFixed = u32(max(1.0, round(p.timing.w * 2048.0)));
  atomicAdd(&depositBuf[u32(py * simW + px)], depFixed);
}
`;

// Compute Pass 2: Fold atomic fixed-point deposits into the active f32 trail buffer and clear deposits.
const APPLY_DEPOSIT_WGSL = `${SIM_UNIFORM_STRUCT}
@group(0) @binding(0) var<uniform> p: SimParams;
@group(0) @binding(1) var<storage, read_write> trail: array<f32>;
@group(0) @binding(2) var<storage, read_write> depositBuf: array<atomic<u32>>;

@compute @workgroup_size(${TILE_WORKGROUP_SIZE}, ${TILE_WORKGROUP_SIZE})
fn cs_apply_deposit(@builtin(global_invocation_id) gid: vec3<u32>) {
  let simW = u32(p.sizeOffset.x);
  let simH = u32(p.sizeOffset.y);
  if (gid.x >= simW || gid.y >= simH) {
    return;
  }
  let idx = gid.y * simW + gid.x;
  let dep = f32(atomicExchange(&depositBuf[idx], 0u)) * (1.0 / 2048.0);
  trail[idx] = min(1.0, trail[idx] + dep);
}
`;

// Compute Pass 3: Tight 3x3 tent-kernel diffusion + steady decay in full 32-bit float precision.
const DIFFUSE_DECAY_WGSL = `${SIM_UNIFORM_STRUCT}
@group(0) @binding(0) var<uniform> p: SimParams;
@group(0) @binding(1) var<storage, read> trailIn: array<f32>;
@group(0) @binding(2) var<storage, read_write> trailOut: array<f32>;

@compute @workgroup_size(${TILE_WORKGROUP_SIZE}, ${TILE_WORKGROUP_SIZE})
fn cs_diffuse_decay(@builtin(global_invocation_id) gid: vec3<u32>) {
  let simW = i32(p.sizeOffset.x);
  let simH = i32(p.sizeOffset.y);
  let x = i32(gid.x);
  let y = i32(gid.y);
  if (x >= simW || y >= simH) {
    return;
  }

  let xm = max(0, x - 1);
  let xp = min(simW - 1, x + 1);
  let ym = max(0, y - 1);
  let yp = min(simH - 1, y + 1);

  let rowM = ym * simW;
  let rowC = y * simW;
  let rowP = yp * simW;

  let center = trailIn[u32(rowC + x)];
  let cardinal = trailIn[u32(rowC + xm)]
    + trailIn[u32(rowC + xp)]
    + trailIn[u32(rowM + x)]
    + trailIn[u32(rowP + x)];
  let diag = trailIn[u32(rowM + xm)]
    + trailIn[u32(rowM + xp)]
    + trailIn[u32(rowP + xm)]
    + trailIn[u32(rowP + xp)];

  let blurred = center * 0.25 + cardinal * 0.125 + diag * 0.0625;
  let dt = p.timing.x;
  let diffuseWeight = clamp(p.rates.x * dt, 0.0, 1.0);
  let mixedTrail = mix(center, blurred, diffuseWeight);
  trailOut[u32(rowC + x)] = max(0.0, mixedTrail - p.rates.y * dt);
}
`;

// Compute Pass (Resize): Center-anchored 1:1 pixel blit preserves slime geometry without stretching.
const BLIT_TRAIL_WGSL = `${SIM_UNIFORM_STRUCT}
@group(0) @binding(0) var<uniform> p: SimParams;
@group(0) @binding(1) var<storage, read> oldTrail: array<f32>;
@group(0) @binding(2) var<storage, read_write> newTrail: array<f32>;

@compute @workgroup_size(${TILE_WORKGROUP_SIZE}, ${TILE_WORKGROUP_SIZE})
fn cs_blit_trail(@builtin(global_invocation_id) gid: vec3<u32>) {
  let newW = i32(p.sizeOffset.x);
  let newH = i32(p.sizeOffset.y);
  let x = i32(gid.x);
  let y = i32(gid.y);
  if (x >= newW || y >= newH) {
    return;
  }

  let oldW = i32(p.rates.z);
  let oldH = i32(p.rates.w);
  let ox = x - i32(round(0.5 * (p.sizeOffset.x - p.rates.z)));
  let oy = y - i32(round(0.5 * (p.sizeOffset.y - p.rates.w)));

  var val: f32 = 0.0;
  if (ox >= 0 && ox < oldW && oy >= 0 && oy < oldH) {
    val = oldTrail[u32(oy * oldW + ox)];
  }
  newTrail[u32(y * newW + x)] = val;
}
`;

const DISPLAY_UNIFORM_STRUCT = `
struct DisplayParams {
  resInfo: vec4<f32>,    // x = simW, y = simH, z = effectiveDpr, w = isDark
  foodInfo: vec4<f32>,   // x = foodX, y = foodY, z = foodEnergy, w = time
  slimeDeep: vec4<f32>,  // rgb = deep
  slimeMid: vec4<f32>,   // rgb = mid
  slimeCore: vec4<f32>,  // rgb = core
  agentStyle: vec4<f32>, // rgb = agentColor, w = agentAlpha
  posOffset: vec4<f32>,  // xy = pendingPosOffset
};
`;

// Render Pass 1: HDR exponential tonemapped trail map + microscopic organic nutrient flake.
const DISPLAY_WGSL = `${DISPLAY_UNIFORM_STRUCT}
@group(0) @binding(0) var<uniform> d: DisplayParams;
@group(0) @binding(1) var<storage, read> trailMap: array<f32>;

@vertex
fn vs_display(@builtin(vertex_index) idx: u32) -> @builtin(position) vec4<f32> {
  var pos = array<vec2<f32>, 3>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(3.0, -1.0),
    vec2<f32>(-1.0, 3.0),
  );
  return vec4<f32>(pos[idx], 0.0, 1.0);
}

fn hash21(pIn: vec2<f32>) -> f32 {
  var p = fract(pIn * vec2<f32>(127.1, 311.7));
  p = p + dot(p, p + vec2<f32>(34.53));
  return fract(p.x * p.y);
}

fn vnoise(p: vec2<f32>) -> f32 {
  let i = floor(p);
  let f = fract(p);
  let u = f * f * (3.0 - 2.0 * f);
  let a = hash21(i);
  let b = hash21(i + vec2<f32>(1.0, 0.0));
  let c = hash21(i + vec2<f32>(0.0, 1.0));
  let e = hash21(i + vec2<f32>(1.0, 1.0));
  return mix(mix(a, b, u.x), mix(c, e, u.x), u.y);
}

fn fbm2(pIn: vec2<f32>) -> f32 {
  var p = pIn;
  var v: f32 = 0.0;
  var amp: f32 = 0.55;
  for (var i: i32 = 0; i < 3; i = i + 1) {
    v = v + amp * vnoise(p);
    let rx = 0.8 * p.x + 0.6 * p.y;
    let ry = -0.6 * p.x + 0.8 * p.y;
    p = vec2<f32>(rx, ry) * 2.08 + vec2<f32>(4.3, 1.9);
    amp = amp * 0.5;
  }
  return v;
}

fn sampleTrailBilinear(uv: vec2<f32>, simW: i32, simH: i32) -> f32 {
  let fx = uv.x * f32(simW) - 0.5;
  let fy = uv.y * f32(simH) - 0.5;
  let x0 = clamp(i32(floor(fx)), 0, simW - 1);
  let y0 = clamp(i32(floor(fy)), 0, simH - 1);
  let x1 = min(simW - 1, x0 + 1);
  let y1 = min(simH - 1, y0 + 1);
  let tx = clamp(fx - floor(fx), 0.0, 1.0);
  let ty = clamp(fy - floor(fy), 0.0, 1.0);

  let row0 = y0 * simW;
  let row1 = y1 * simW;
  let v00 = trailMap[u32(row0 + x0)];
  let v10 = trailMap[u32(row0 + x1)];
  let v01 = trailMap[u32(row1 + x0)];
  let v11 = trailMap[u32(row1 + x1)];
  return mix(mix(v00, v10, tx), mix(v01, v11, tx), ty);
}

@fragment
fn fs_display(@builtin(position) fragCoord: vec4<f32>) -> @location(0) vec4<f32> {
  let simSize = d.resInfo.xy;
  let simW = i32(simSize.x);
  let simH = i32(simSize.y);
  let uv = fragCoord.xy / simSize;

  let trail = clamp(sampleTrailBilinear(uv, simW, simH), 0.0, 1.0);

  // Exponential HDR tonemap preserves fine internal contrast across dense and thin veins.
  let shaped = max(0.0, trail - 0.03) / 0.97;
  let intensity = 1.0 - exp(-pow(shaped, 1.15) * 3.4);

  // Microscopic organic nutrient flake (oat-grain / spore cluster) with fibrous internal
  // texture, asymmetric micro-crumbs, dark-field rim sheen, and feeding erosion.
  var foodMask: f32 = 0.0;
  var foodTex: f32 = 0.0;
  var foodRim: f32 = 0.0;
  var scentWisp: f32 = 0.0;
  var foodTint: f32 = 0.0;

  let foodEnergy = d.foodInfo.z;
  let time = d.foodInfo.w;
  if (foodEnergy > 0.01) {
    let foodPos = d.foodInfo.xy;
    let dPx = (uv - foodPos) * simSize;
    let unitPx = max(0.35, d.resInfo.z);
    let maxBound = 46.0 * unitPx;
    let dist2 = dot(dPx, dPx);

    if (dist2 < maxBound * maxBound) {
      let seed = fract(sin(dot(foodPos, vec2<f32>(91.7, 217.3))) * 43758.5453) * 6.2831853;
      let cs = cos(seed);
      let sn = sin(seed);
      let scaledPx = dPx / unitPx;
      let lp = vec2<f32>(cs * scaledPx.x + sn * scaledPx.y, -sn * scaledPx.x + cs * scaledPx.y);

      let energy = clamp(foodEnergy, 0.0, 1.0);
      let aa = 0.85 / unitPx;

      let grainCoord = vec2<f32>(lp.x * 0.82, lp.y * 1.14);
      let grainDist = length(grainCoord);
      let ang = atan2(grainCoord.y, grainCoord.x);
      let lobes = 0.19 * sin(ang * 3.0 + seed)
        + 0.13 * cos(ang * 5.0 - seed * 1.7)
        + 0.07 * sin(ang * 7.0 + seed * 2.3);
      let edgeNoise = fbm2(lp * 0.24 + vec2<f32>(seed * 2.1, -seed * 1.3));
      let fineNoise = fbm2(lp * 0.62 - vec2<f32>(seed, seed * 1.9));

      let baseRadius = (7.2 + 4.4 * energy) * (1.0 + lobes);
      let erosion = (1.0 - energy) * 3.6 * (0.4 + edgeNoise);
      let mainSdf = grainDist - (baseRadius + (edgeNoise - 0.5) * 3.4 - erosion);

      let mainFill = 1.0 - smoothstep(-aa * 1.4, aa * 1.6, mainSdf);
      let mainRim = (1.0 - smoothstep(0.0, 2.2, abs(mainSdf))) * smoothstep(0.2, 0.85, energy);

      var crumbFill: f32 = 0.0;
      var crumbRim: f32 = 0.0;
      for (var i: i32 = 0; i < 5; i = i + 1) {
        let fi = f32(i);
        let ca = seed * 1.3 + fi * 2.399963 + 0.35 * sin(fi * 3.1 + seed);
        let cr = (9.5 + hash21(vec2<f32>(fi + 1.7, seed)) * 9.5) * (0.75 + 0.3 * energy);
        let cPos = vec2<f32>(cos(ca), sin(ca)) * cr;
        let cd = lp - cPos;
        let cAng = atan2(cd.y, cd.x);
        let cRadius = (1.15 + hash21(vec2<f32>(seed, fi + 4.2)) * 1.75) * (0.45 + 0.55 * energy);
        let cWarp = 1.0 + 0.28 * sin(cAng * 3.0 + fi * 2.1 + seed);
        let cSdf = length(cd) - cRadius * cWarp;
        crumbFill = max(crumbFill, 1.0 - smoothstep(-aa, aa * 1.3, cSdf));
        crumbRim = max(crumbRim, 1.0 - smoothstep(0.0, 1.3, abs(cSdf)));
      }

      foodMask = max(mainFill, crumbFill * 0.88) * smoothstep(0.02, 0.16, energy);
      foodRim = max(mainRim, crumbRim * 0.72) * smoothstep(0.02, 0.18, energy);

      let fiber = fbm2(vec2<f32>(lp.x * 0.38, lp.y * 0.85) + vec2<f32>(edgeNoise * 1.6, fineNoise * 1.2));
      let centerDepth = clamp(1.0 - grainDist / max(1.0, baseRadius), 0.0, 1.0);
      foodTex = clamp(fiber * 0.65 + fineNoise * 0.35 + centerDepth * 0.22, 0.0, 1.0);

      let rawDist = length(lp);
      let wispNoise = fbm2(lp * 0.11 - vec2<f32>(time * 0.16, -time * 0.11) + vec2<f32>(seed));
      let radialFade = exp(-(rawDist * rawDist) / (26.0 * 26.0)) * smoothstep(4.0, 11.0, rawDist);
      let ripple = 0.5 + 0.5 * sin(rawDist * 0.42 - time * 1.6 + wispNoise * 4.5);
      scentWisp = radialFade * smoothstep(0.45, 0.92, wispNoise * 0.7 + ripple * 0.45) * 0.22 * energy;

      foodTint = exp(-(rawDist * rawDist) / (22.0 * 22.0)) * 0.32 * energy;
    }
  }

  let combinedAlpha = max(intensity, max(foodMask, scentWisp));
  if (combinedAlpha < 0.008) {
    return vec4<f32>(0.0);
  }

  var col = vec3<f32>(0.0);
  var alpha: f32 = 0.0;
  if (d.resInfo.w > 0.5) {
    let grainShadow = vec3<f32>(0.48, 0.32, 0.08);
    let grainBody = vec3<f32>(0.92, 0.74, 0.32);
    let grainHighlight = vec3<f32>(1.0, 0.94, 0.68);
    let wispGold = vec3<f32>(0.76, 0.92, 0.36);

    let mid = smoothstep(0.03, 0.62, intensity);
    let core = smoothstep(0.72, 1.0, intensity);
    var slimeCol = mix(d.slimeDeep.rgb, d.slimeMid.rgb, mid);
    slimeCol = mix(slimeCol, d.slimeCore.rgb, core * 0.42);
    slimeCol = mix(slimeCol, grainBody, foodTint * 0.6);
    let slimeAlpha = clamp(intensity * 0.78, 0.0, 0.78);

    var grainCol = mix(grainShadow, grainBody, smoothstep(0.22, 0.78, foodTex));
    grainCol = mix(
      grainCol,
      grainHighlight,
      clamp(foodRim * 0.75 + smoothstep(0.72, 0.98, foodTex) * 0.45, 0.0, 1.0),
    );
    let foodAlpha = clamp(foodMask * 0.94 + scentWisp * 0.65, 0.0, 0.95);
    let foodFinalCol = mix(wispGold, grainCol, clamp(foodMask / max(0.001, foodAlpha), 0.0, 1.0));

    alpha = clamp(slimeAlpha + foodAlpha * (1.0 - slimeAlpha * 0.65), 0.0, 0.96);
    col = mix(slimeCol, foodFinalCol, clamp(foodAlpha / max(0.001, alpha), 0.0, 1.0));
  } else {
    let grainShadow = vec3<f32>(0.46, 0.28, 0.04);
    let grainBody = vec3<f32>(0.80, 0.54, 0.12);
    let grainRim = vec3<f32>(0.38, 0.22, 0.02);

    let core = smoothstep(0.5, 1.0, intensity);
    let slimeCol = mix(d.slimeMid.rgb, d.slimeDeep.rgb, core * 0.65);
    let slimeAlpha = clamp(intensity * 0.52, 0.0, 0.52);

    var grainCol = mix(grainShadow, grainBody, smoothstep(0.2, 0.8, foodTex));
    grainCol = mix(grainCol, grainRim, clamp(foodRim * 0.55, 0.0, 1.0));
    let foodAlpha = clamp(foodMask * 0.86 + scentWisp * 0.35, 0.0, 0.88);

    alpha = clamp(slimeAlpha + foodAlpha * (1.0 - slimeAlpha * 0.65), 0.0, 0.88);
    col = mix(slimeCol, grainCol, clamp(foodAlpha / max(0.001, alpha), 0.0, 1.0));
  }

  col = clamp(col, vec3<f32>(0.0), vec3<f32>(1.0));
  return vec4<f32>(col * alpha, alpha);
}
`;

// Render Pass 2 (same pass): Crisp 1-physical-pixel live agent shimmer overlaid onto trails.
const AGENT_DRAW_WGSL = `${DISPLAY_UNIFORM_STRUCT}
@group(0) @binding(0) var<uniform> d: DisplayParams;
@group(0) @binding(1) var<storage, read> agents: array<vec4<f32>>;

@vertex
fn vs_agents(@builtin(vertex_index) vid: u32) -> @builtin(position) vec4<f32> {
  let simSize = d.resInfo.xy;
  let ag = agents[vid];
  let pos = clamp(ag.xy + d.posOffset.xy, vec2<f32>(0.0), simSize - vec2<f32>(1.0));
  let ndcX = ((pos.x + 0.5) / simSize.x) * 2.0 - 1.0;
  let ndcY = 1.0 - ((pos.y + 0.5) / simSize.y) * 2.0;
  return vec4<f32>(ndcX, ndcY, 0.0, 1.0);
}

@fragment
fn fs_agents() -> @location(0) vec4<f32> {
  let a = d.agentStyle.w;
  return vec4<f32>(d.agentStyle.rgb * a, a);
}
`;

interface FoodSlotState {
  slot: number;
  elapsed: number;
  duration: number;
  travel: number;
}

class FoodScheduler {
  public static positionForSlot(slot: number): [number, number] {
    const tx = 0.16 + ((((slot * 0.61803398875 + 0.27) % 1) + 1) % 1) * 0.68;
    const ty = 0.18 + ((((slot * 0.38196601125 + 0.61) % 1) + 1) % 1) * 0.64;
    return [tx, ty];
  }

  public static timingForSlot(slot: number, aspect: number): [number, number] {
    const [prevX, prevY] = FoodScheduler.positionForSlot(slot - 1);
    const [nextX, nextY] = FoodScheduler.positionForSlot(slot);
    const dist = Math.hypot((nextX - prevX) * aspect, nextY - prevY);
    const travelSeconds = dist * FOOD_SECONDS_PER_DIST;
    return [FOOD_BASE_HOLD_SECONDS + travelSeconds, travelSeconds];
  }

  constructor() {
    this.slot = 1;
    this.start = 0;
    this.duration = 0;
    this.travel = 0;
    this.aspect = 0;
  }

  protected slot: number;
  protected start: number;
  protected duration: number;
  protected travel: number;
  protected aspect: number;

  public resolveSlot(time: number, aspect: number): FoodSlotState {
    const safeTime = Math.max(0, time);
    const safeAspect = Math.max(0.4, Math.min(4.0, aspect));

    if (
      this.duration <= 0
      || Math.abs(safeAspect - this.aspect) > 0.02
      || safeTime < this.start
    ) {
      this.aspect = safeAspect;
      this.slot = 1;
      this.start = 0;
      const [dur, travel] = FoodScheduler.timingForSlot(1, safeAspect);
      this.duration = dur;
      this.travel = travel;
    }

    while (safeTime >= this.start + this.duration) {
      this.start += this.duration;
      this.slot++;
      const [dur, travel] = FoodScheduler.timingForSlot(this.slot, safeAspect);
      this.duration = dur;
      this.travel = travel;
    }

    return {
      slot: this.slot,
      elapsed: safeTime - this.start,
      duration: this.duration,
      travel: this.travel,
    };
  }

  public current(time: number, aspect: number): [number, number, number] {
    const { slot, elapsed, duration, travel } = this.resolveSlot(time, aspect);
    const [tx, ty] = FoodScheduler.positionForSlot(slot);
    const bloomIn = Math.min(1, elapsed / 1.4);
    const fadeOut = Math.min(1, (duration - elapsed) / 2.2);
    const feedDuration = Math.max(1, duration - travel);
    const feedProgress = Math.max(0, Math.min(1, (elapsed - travel) / feedDuration));
    const consume = 1 - feedProgress * 0.55;
    const energy = Math.max(0, bloomIn * fadeOut * consume);
    return [tx, ty, energy];
  }

  public reset(): void {
    this.slot = 1;
    this.start = 0;
    this.duration = 0;
    this.travel = 0;
    this.aspect = 0;
  }
}

class AgentStateCodec {
  protected static readonly B64_CHARS = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';

  public static isValid(raw: unknown): raw is SavedSlimeState {
    if (!raw || typeof raw !== 'object') return false;
    const s = raw as Partial<SavedSlimeState>;
    return typeof s.simW === 'number' && Number.isFinite(s.simW) && s.simW >= 128 && s.simW <= 8192
      && typeof s.simH === 'number' && Number.isFinite(s.simH) && s.simH >= 128 && s.simH <= 8192
      && typeof s.dpr === 'number' && Number.isFinite(s.dpr) && s.dpr >= 0.5 && s.dpr <= 4
      && typeof s.samplesB64 === 'string' && s.samplesB64.length >= 16;
  }

  public static buildInitial(
    w: number,
    h: number,
    time: number,
    food: FoodScheduler,
    agentCount: number,
  ): Float32Array {
    const rand = CanvasKit.createRng(314159265);
    const data = new Float32Array(agentCount * 4);
    const aspect = w / Math.max(1, h);
    const originSlot = food.resolveSlot(time, aspect).slot - 1;
    const [ox, oy] = FoodScheduler.positionForSlot(originSlot);
    const cx = ox * w;
    const cy = oy * h;

    for (let i = 0; i < agentCount; i++) {
      const base = i * 4;
      data[base] = cx;
      data[base + 1] = cy;
      data[base + 2] = rand() * Math.PI * 2;
      data[base + 3] = 0;
    }
    return data;
  }

  public static buildFromSaved(
    saved: SavedSlimeState,
    w: number,
    h: number,
    agentCount: number,
  ): Float32Array | null {
    const bytes = AgentStateCodec.decodeBase64(saved.samplesB64);
    if (!bytes || bytes.length < 4) return null;
    const sampleCount = Math.floor(bytes.length / 4);
    if (sampleCount <= 0) return null;

    const maxSavedX = Math.max(1, saved.simW - 1);
    const maxSavedY = Math.max(1, saved.simH - 1);
    const offsetX = 0.5 * (w - saved.simW);
    const offsetY = 0.5 * (h - saved.simH);
    const tau = Math.PI * 2;
    const data = new Float32Array(agentCount * 4);
    const rand = CanvasKit.createRng(987654321);

    for (let i = 0; i < agentCount; i++) {
      const sIdx = (i % sampleCount) * 4;
      const b0 = bytes[sIdx];
      const b1 = bytes[sIdx + 1];
      const b2 = bytes[sIdx + 2];
      const b3 = bytes[sIdx + 3];
      const qx = (b0 << 4) | (b1 >>> 4);
      const qy = ((b1 & 15) << 8) | b2;
      const rawX = (qx / 4095) * maxSavedX + offsetX;
      const rawY = (qy / 4095) * maxSavedY + offsetY;
      const rawAngle = (b3 / 255) * tau;

      const isReplica = i >= sampleCount;
      const jx = isReplica ? (rand() - 0.5) * 3.0 : 0;
      const jy = isReplica ? (rand() - 0.5) * 3.0 : 0;
      const ja = isReplica ? (rand() - 0.5) * 0.14 : 0;

      const base = i * 4;
      data[base] = Math.min(w - 1, Math.max(0, rawX + jx));
      data[base + 1] = Math.min(h - 1, Math.max(0, rawY + jy));
      data[base + 2] = ((rawAngle + ja) % tau + tau) % tau;
      data[base + 3] = 0;
    }
    return data;
  }

  public static pack(
    samples: Float32Array,
    sampleCount: number,
    simW: number,
    simH: number,
    dpr: number,
    offsetX: number,
    offsetY: number,
    packBytes: Uint8Array,
  ): SavedSlimeState {
    const count = Math.min(sampleCount, SAVED_AGENT_SAMPLES);
    const invMaxX = 4095 / Math.max(1, simW - 1);
    const invMaxY = 4095 / Math.max(1, simH - 1);
    const invTau = 255 / (Math.PI * 2);

    for (let i = 0; i < count; i++) {
      const src = i * 4;
      const x = (Number.isFinite(samples[src]) ? samples[src] : 0) + offsetX;
      const y = (Number.isFinite(samples[src + 1]) ? samples[src + 1] : 0) + offsetY;
      const a = samples[src + 2];
      const qx = Math.min(4095, Math.max(0, Math.round(x * invMaxX)));
      const qy = Math.min(4095, Math.max(0, Math.round(y * invMaxY)));
      const qa = Math.round(
        (((Number.isFinite(a) ? a : 0) % (Math.PI * 2)) + Math.PI * 2) % (Math.PI * 2) * invTau,
      ) & 255;
      const dst = i * 4;
      packBytes[dst] = qx >>> 4;
      packBytes[dst + 1] = ((qx & 15) << 4) | (qy >>> 8);
      packBytes[dst + 2] = qy & 255;
      packBytes[dst + 3] = qa;
    }

    const activeBytes = count === SAVED_AGENT_SAMPLES ? packBytes : packBytes.subarray(0, count * 4);
    return {
      simW,
      simH,
      dpr,
      samplesB64: AgentStateCodec.encodeBase64(activeBytes),
    };
  }

  protected static encodeBase64(bytes: Uint8Array): string {
    const chars = AgentStateCodec.B64_CHARS;
    let out = '';
    const len = bytes.length;
    for (let i = 0; i < len; i += 3) {
      const b0 = bytes[i];
      const b1 = i + 1 < len ? bytes[i + 1] : 0;
      const b2 = i + 2 < len ? bytes[i + 2] : 0;
      const n = (b0 << 16) | (b1 << 8) | b2;
      out += chars[(n >>> 18) & 63]
        + chars[(n >>> 12) & 63]
        + (i + 1 < len ? chars[(n >>> 6) & 63] : '=')
        + (i + 2 < len ? chars[n & 63] : '=');
    }
    return out;
  }

  protected static decodeBase64(b64: string): Uint8Array | null {
    if (typeof b64 !== 'string' || b64.length === 0 || b64.length % 4 !== 0) return null;
    const chars = AgentStateCodec.B64_CHARS;
    const cleanLen = b64.endsWith('==') ? b64.length - 2 : b64.endsWith('=') ? b64.length - 1 : b64.length;
    const outLen = Math.floor((cleanLen * 3) / 4);
    const out = new Uint8Array(outLen);
    let ptr = 0;
    for (let i = 0; i < b64.length; i += 4) {
      const c0 = chars.indexOf(b64[i]);
      const c1 = chars.indexOf(b64[i + 1]);
      const c2 = b64[i + 2] === '=' ? 0 : chars.indexOf(b64[i + 2]);
      const c3 = b64[i + 3] === '=' ? 0 : chars.indexOf(b64[i + 3]);
      if (c0 < 0 || c1 < 0 || c2 < 0 || c3 < 0) return null;
      const n = (c0 << 18) | (c1 << 12) | (c2 << 6) | c3;
      if (ptr < outLen) out[ptr++] = (n >>> 16) & 255;
      if (ptr < outLen) out[ptr++] = (n >>> 8) & 255;
      if (ptr < outLen) out[ptr++] = n & 255;
    }
    return out;
  }
}

interface SlimeColorSet {
  deep: CanvasRgb;
  mid: CanvasRgb;
  core: CanvasRgb;
  agent: CanvasRgb;
}

class SlimePalette {
  constructor() {
    this.cacheKey = '';
    this.colors = {
      deep: [0.0, 0.24, 0.10],
      mid: [0.0, 0.92, 0.30],
      core: [0.58, 1.0, 0.74],
      agent: [0.32, 1.0, 0.58],
    };
  }

  protected cacheKey: string;
  protected colors: SlimeColorSet;

  public resolve(accentStr: string | undefined, isDark: boolean): SlimeColorSet {
    const key = `${isDark ? 'd' : 'l'}|${accentStr ?? ''}`;
    if (key === this.cacheKey) return this.colors;

    const fallback: CanvasRgb = isDark ? [0.0, 0.92, 0.30] : [0.02, 0.58, 0.26];
    const accent = CanvasKit.parseCssColor(accentStr, fallback);
    const [h, s] = CanvasKit.rgbToHsl(accent);
    const chromatic = s > 0.08;

    if (isDark) {
      const vividSat = chromatic ? CanvasKit.clamp01(Math.max(s, 0.76)) : s;
      this.colors = {
        deep: CanvasKit.hslToRgb(h, CanvasKit.clamp01(vividSat * 0.95), 0.13),
        mid: CanvasKit.hslToRgb(h, vividSat, 0.48),
        core: CanvasKit.hslToRgb(h, CanvasKit.clamp01(vividSat * 0.85), 0.79),
        agent: CanvasKit.hslToRgb(h, CanvasKit.clamp01(Math.max(vividSat, chromatic ? 0.82 : s)), 0.66),
      };
    } else {
      const vividSat = chromatic ? CanvasKit.clamp01(Math.max(s, 0.68)) : s;
      const deep = CanvasKit.hslToRgb(h, CanvasKit.clamp01(vividSat * 0.95), 0.18);
      this.colors = {
        deep,
        mid: CanvasKit.hslToRgb(h, vividSat, 0.34),
        core: deep,
        agent: CanvasKit.hslToRgb(h, CanvasKit.clamp01(vividSat * 0.95), 0.24),
      };
    }

    this.cacheKey = key;
    return this.colors;
  }

  public reset(): void {
    this.cacheKey = '';
  }
}

class SlimeWebGpuEngine extends CanvasKit.WebGPUAnimation<SavedSlimeState> {
  public static clampAgentCount(raw: unknown): number {
    const num = Number(raw);
    if (!Number.isFinite(num)) return DEFAULT_AGENT_COUNT;
    return Math.min(MAX_AGENT_COUNT, Math.max(MIN_AGENT_COUNT, Math.round(num)));
  }

  public static clampResolutionScale(raw: unknown): number {
    const num = Number(raw);
    if (!Number.isFinite(num)) return DEFAULT_RESOLUTION_SCALE;
    return Math.min(MAX_RESOLUTION_SCALE, Math.max(MIN_RESOLUTION_SCALE, num));
  }

  constructor() {
    super({ maxGpuWidth: MAX_SIM_WIDTH, maxGpuHeight: MAX_SIM_HEIGHT, minGpuSize: 128, targetFps: 60 });
    this.food = new FoodScheduler();
    this.palette = new SlimePalette();
    this.simUniformData = new Float32Array(16);
    this.displayUniformData = new Float32Array(28);
    this.samplePackBytes = new Uint8Array(SAVED_AGENT_SAMPLES * 4);

    this.updatePipeline = null;
    this.applyDepositPipeline = null;
    this.diffusePipeline = null;
    this.blitPipeline = null;
    this.displayPipeline = null;
    this.agentDrawPipeline = null;

    this.simUniformBuf = null;
    this.displayUniformBuf = null;
    this.agentBuf = null;
    this.trailBufs = null;
    this.depositBuf = null;
    this.readbackBuf = null;

    this.updateBGs = null;
    this.applyDepositBGs = null;
    this.diffuseBGs = null;
    this.displayBGs = null;
    this.agentDrawBG = null;

    this.ping = 0;
    this.agentCount = DEFAULT_AGENT_COUNT;
    this.resolutionScale = DEFAULT_RESOLUTION_SCALE;
    this.currentDpr = 1;
    this.effectiveDpr = DEFAULT_RESOLUTION_SCALE;
    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
    this.pendingSavedState = null;
    this.cachedSavedState = null;
    this.readbackInFlight = false;
    this.lastReadbackAt = -Infinity;
    this.disposed = false;
  }

  protected food: FoodScheduler;
  protected palette: SlimePalette;
  protected simUniformData: Float32Array;
  protected displayUniformData: Float32Array;
  protected samplePackBytes: Uint8Array;

  protected updatePipeline: any;
  protected applyDepositPipeline: any;
  protected diffusePipeline: any;
  protected blitPipeline: any;
  protected displayPipeline: any;
  protected agentDrawPipeline: any;

  protected simUniformBuf: any;
  protected displayUniformBuf: any;
  protected agentBuf: any;
  protected trailBufs: [any, any] | null;
  protected depositBuf: any;
  protected readbackBuf: any;

  protected updateBGs: [any, any] | null;
  protected applyDepositBGs: [any, any] | null;
  protected diffuseBGs: [any, any] | null;
  protected displayBGs: [any, any] | null;
  protected agentDrawBG: any;

  protected ping: number;
  protected agentCount: number;
  protected resolutionScale: number;
  protected currentDpr: number;
  protected effectiveDpr: number;
  protected pendingPosOffsetX: number;
  protected pendingPosOffsetY: number;
  protected pendingSavedState: SavedSlimeState | null;
  protected cachedSavedState: SavedSlimeState | null;
  protected readbackInFlight: boolean;
  protected lastReadbackAt: number;
  protected disposed: boolean;

  protected override onGpuInit(w: number, h: number): void {
    this.updatePipeline = this.createComputePipeline(UPDATE_AGENTS_WGSL, 'cs_update_agents');
    this.applyDepositPipeline = this.createComputePipeline(APPLY_DEPOSIT_WGSL, 'cs_apply_deposit');
    this.diffusePipeline = this.createComputePipeline(DIFFUSE_DECAY_WGSL, 'cs_diffuse_decay');
    this.blitPipeline = this.createComputePipeline(BLIT_TRAIL_WGSL, 'cs_blit_trail');
    this.displayPipeline = this.createRenderPipeline({
      code: DISPLAY_WGSL,
      vertexEntryPoint: 'vs_display',
      fragmentEntryPoint: 'fs_display',
    });
    this.agentDrawPipeline = this.createRenderPipeline({
      code: AGENT_DRAW_WGSL,
      vertexEntryPoint: 'vs_agents',
      fragmentEntryPoint: 'fs_agents',
      topology: 'point-list',
      blend: CanvasKit.GPUBlend.premultiplied,
    });

    this.simUniformBuf = this.createUniformBuffer(this.simUniformData.byteLength);
    this.displayUniformBuf = this.createUniformBuffer(this.displayUniformData.byteLength);
    this.readbackBuf = this.gpuDevice.createBuffer({
      size: SAVED_AGENT_SAMPLES * 16,
      usage: CanvasKit.GPUUsage.MAP_READ | CanvasKit.GPUUsage.COPY_DST,
    });

    this.createTrailBuffers(w, h);

    const restored = this.pendingSavedState
      ? AgentStateCodec.buildFromSaved(this.pendingSavedState, w, h, this.agentCount)
      : null;
    const didRestore = restored !== null;
    const initialAgents = restored
      ?? AgentStateCodec.buildInitial(w, h, this.simTime, this.food, this.agentCount);
    this.pendingSavedState = null;

    this.createAgentBuffer(initialAgents);
    this.rebuildBindGroups();

    const warmSteps = didRestore ? RESTORE_PREWARM_STEPS : PREWARM_STEPS;
    const warmDt = 0.025;
    for (let s = 0; s < warmSteps; s++) {
      const enc = this.gpuDevice.createCommandEncoder();
      this.encodeSimulationStep(enc, warmDt, this.simTime + s * warmDt);
      this.gpuDevice.queue.submit([enc.finish()]);
    }
  }

  protected override onGpuResize(oldW: number, oldH: number, newW: number, newH: number): void {
    if (!this.gpuDevice || !this.trailBufs) return;

    const oldTrail = this.trailBufs[this.ping];
    const oldTrailOther = this.trailBufs[1 - this.ping];
    const oldDeposit = this.depositBuf;

    this.createTrailBuffers(newW, newH);
    const newTrail = this.trailBufs[0];

    this.simUniformData[0] = newW;
    this.simUniformData[1] = newH;
    this.simUniformData[14] = oldW;
    this.simUniformData[15] = oldH;
    this.gpuDevice.queue.writeBuffer(this.simUniformBuf, 0, this.simUniformData);

    const blitBG = this.createBindGroup(this.blitPipeline, [this.simUniformBuf, oldTrail, newTrail]);
    const enc = this.gpuDevice.createCommandEncoder();
    const pass = enc.beginComputePass();
    pass.setPipeline(this.blitPipeline);
    pass.setBindGroup(0, blitBG);
    pass.dispatchWorkgroups(
      Math.ceil(newW / TILE_WORKGROUP_SIZE),
      Math.ceil(newH / TILE_WORKGROUP_SIZE),
    );
    pass.end();
    this.gpuDevice.queue.submit([enc.finish()]);

    oldTrail.destroy();
    oldTrailOther.destroy();
    oldDeposit?.destroy();

    this.pendingPosOffsetX += 0.5 * (newW - oldW);
    this.pendingPosOffsetY += 0.5 * (newH - oldH);
    this.rebuildBindGroups();
  }

  protected override onGpuRelease(): void {
    this.simUniformBuf?.destroy();
    this.displayUniformBuf?.destroy();
    this.agentBuf?.destroy();
    this.trailBufs?.[0]?.destroy();
    this.trailBufs?.[1]?.destroy();
    this.depositBuf?.destroy();
    this.readbackBuf?.destroy();

    this.updatePipeline = null;
    this.applyDepositPipeline = null;
    this.diffusePipeline = null;
    this.blitPipeline = null;
    this.displayPipeline = null;
    this.agentDrawPipeline = null;
    this.simUniformBuf = null;
    this.displayUniformBuf = null;
    this.agentBuf = null;
    this.trailBufs = null;
    this.depositBuf = null;
    this.readbackBuf = null;
    this.updateBGs = null;
    this.applyDepositBGs = null;
    this.diffuseBGs = null;
    this.displayBGs = null;
    this.agentDrawBG = null;
    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
    this.readbackInFlight = false;
  }

  public override setup(api: CanvasSetupApi<SavedSlimeState>): void {
    super.setup(api);
    this.disposed = false;
    this.simTime = api.time;
    this.agentCount = SlimeWebGpuEngine.clampAgentCount(api.params.agentCount);
    this.resolutionScale = SlimeWebGpuEngine.clampResolutionScale(api.params.resolutionScale);
    this.currentDpr = Math.min(2, Math.max(1, api.dpr || 1));
    this.effectiveDpr = this.currentDpr * this.resolutionScale;
    this.pendingSavedState = AgentStateCodec.isValid(api.savedState) ? api.savedState : null;
    this.cachedSavedState = this.pendingSavedState;
    this.lastReadbackAt = -Infinity;
    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr, this.resolutionScale);
  }

  public override resize(_api: CanvasResizeApi): void {
    // Physical swapchain + trail resize is debounced inside ensureWebGpu().
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    this.setAgentCount(api.params.agentCount);
    this.resolutionScale = SlimeWebGpuEngine.clampResolutionScale(api.params.resolutionScale);
  }

  public override saveState(): SavedSlimeState | undefined {
    return this.cachedSavedState ?? undefined;
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, ctx, gpu, width, height, dpr, dt, theme, params } = frame;
    const consumedDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (consumedDt === null) return;

    const speed = Number(params.speed ?? 1);
    const showAgents = params.showAgents !== false;
    const agentBrightness = Number(params.agentBrightness ?? 1);
    const isDark = theme.baseMode === 'dark';
    const accent = theme.accent || '';

    this.setAgentCount(params.agentCount);
    this.resolutionScale = SlimeWebGpuEngine.clampResolutionScale(params.resolutionScale);
    this.currentDpr = Math.min(2, Math.max(1, dpr || 1));
    this.effectiveDpr = this.currentDpr * this.resolutionScale;

    const safeDt = consumedDt > 0 ? Math.min(0.05, consumedDt) : 0;
    const stepDt = safeDt * SIM_TIME_SCALE * speed;
    if (safeDt > 0) {
      this.simTime += safeDt * speed;
    }

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr, this.resolutionScale) && this.gpuDevice) {
      const colors = this.palette.resolve(accent, isDark);
      const shouldReadback = this.shouldScheduleReadback();

      const encoder = this.gpuDevice.createCommandEncoder();
      if (stepDt > 0) {
        this.encodeSimulationStep(encoder, stepDt, this.simTime);
      }
      this.encodeDisplayPass(encoder, isDark, colors, showAgents, agentBrightness);

      let readbackInfo: {
        sampleCount: number;
        simW: number;
        simH: number;
        dpr: number;
        offsetX: number;
        offsetY: number;
      } | null = null;
      if (shouldReadback && this.agentBuf && this.readbackBuf) {
        const sampleCount = Math.min(SAVED_AGENT_SAMPLES, this.agentCount);
        encoder.copyBufferToBuffer(this.agentBuf, 0, this.readbackBuf, 0, sampleCount * 16);
        readbackInfo = {
          sampleCount,
          simW: this.gpuW,
          simH: this.gpuH,
          dpr: this.currentDpr,
          offsetX: this.pendingPosOffsetX,
          offsetY: this.pendingPosOffsetY,
        };
      }

      this.gpuDevice.queue.submit([encoder.finish()]);

      if (readbackInfo) {
        this.startAsyncReadback(readbackInfo);
      }
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      ctx.clearRect(0, 0, width, height);
      this.renderFallback2D(ctx, width, height, this.simTime, isDark, accent);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    this.disposed = true;
    super.cleanup();
    this.agentCount = DEFAULT_AGENT_COUNT;
    this.resolutionScale = DEFAULT_RESOLUTION_SCALE;
    this.pendingSavedState = null;
    this.cachedSavedState = null;
    this.lastReadbackAt = -Infinity;
    this.food.reset();
    this.palette.reset();
  }

  protected setAgentCount(raw: unknown): void {
    const nextCount = SlimeWebGpuEngine.clampAgentCount(raw);
    if (nextCount === this.agentCount) return;

    this.agentCount = nextCount;
    if (!this.gpuDevice || !this.trailBufs || this.gpuW < 128 || this.gpuH < 128) {
      return;
    }

    const restored = this.cachedSavedState
      ? AgentStateCodec.buildFromSaved(this.cachedSavedState, this.gpuW, this.gpuH, nextCount)
      : null;
    const data = restored
      ?? AgentStateCodec.buildInitial(this.gpuW, this.gpuH, this.simTime, this.food, nextCount);

    this.createAgentBuffer(data);
    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
    this.rebuildBindGroups();
  }

  protected createTrailBuffers(w: number, h: number): void {
    const byteSize = w * h * 4;
    this.trailBufs = [
      this.createStorageBuffer(byteSize),
      this.createStorageBuffer(byteSize),
    ];
    this.depositBuf = this.createStorageBuffer(byteSize);
    this.ping = 0;
  }

  protected createAgentBuffer(data: Float32Array): void {
    this.agentBuf?.destroy();
    this.agentBuf = this.createStorageBuffer(data, CanvasKit.GPUUsage.COPY_SRC);
  }

  protected rebuildBindGroups(): void {
    if (!this.gpuDevice || !this.trailBufs || !this.depositBuf || !this.agentBuf) return;
    const [t0, t1] = this.trailBufs;

    this.updateBGs = [
      this.createBindGroup(this.updatePipeline, [this.simUniformBuf, this.agentBuf, t0, this.depositBuf]),
      this.createBindGroup(this.updatePipeline, [this.simUniformBuf, this.agentBuf, t1, this.depositBuf]),
    ];
    this.applyDepositBGs = [
      this.createBindGroup(this.applyDepositPipeline, [this.simUniformBuf, t0, this.depositBuf]),
      this.createBindGroup(this.applyDepositPipeline, [this.simUniformBuf, t1, this.depositBuf]),
    ];
    this.diffuseBGs = [
      this.createBindGroup(this.diffusePipeline, [this.simUniformBuf, t0, t1]),
      this.createBindGroup(this.diffusePipeline, [this.simUniformBuf, t1, t0]),
    ];
    this.displayBGs = [
      this.createBindGroup(this.displayPipeline, [this.displayUniformBuf, t0]),
      this.createBindGroup(this.displayPipeline, [this.displayUniformBuf, t1]),
    ];
    this.agentDrawBG = this.createBindGroup(this.agentDrawPipeline, [this.displayUniformBuf, this.agentBuf]);
  }

  protected encodeSimulationStep(encoder: any, dt: number, time: number): void {
    if (!this.updateBGs || !this.applyDepositBGs || !this.diffuseBGs) return;

    const [foodX, foodY, foodEnergy] = this.food.current(time, this.gpuW / Math.max(1, this.gpuH));
    const dprDensityScale = this.effectiveDpr > 1.5 ? 2.45 : Math.max(0.6, this.effectiveDpr * 1.15);
    const depositAmount = Math.min(0.48, 2.2 * dprDensityScale * dt);

    const u = this.simUniformData;
    u[0] = this.gpuW;
    u[1] = this.gpuH;
    u[2] = this.pendingPosOffsetX;
    u[3] = this.pendingPosOffsetY;
    u[4] = dt;
    u[5] = time;
    u[6] = this.effectiveDpr;
    u[7] = depositAmount;
    u[8] = foodX;
    u[9] = foodY;
    u[10] = foodEnergy;
    u[11] = this.agentCount;
    u[12] = 1.85; // diffuseRate
    u[13] = 0.42; // decayRate
    u[14] = this.gpuW;
    u[15] = this.gpuH;
    this.gpuDevice.queue.writeBuffer(this.simUniformBuf, 0, u);

    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;

    const wgX = Math.ceil(this.gpuW / TILE_WORKGROUP_SIZE);
    const wgY = Math.ceil(this.gpuH / TILE_WORKGROUP_SIZE);

    const p1 = encoder.beginComputePass();
    p1.setPipeline(this.updatePipeline);
    p1.setBindGroup(0, this.updateBGs[this.ping]);
    p1.dispatchWorkgroups(Math.ceil(this.agentCount / AGENT_WORKGROUP_SIZE));
    p1.end();

    const p2 = encoder.beginComputePass();
    p2.setPipeline(this.applyDepositPipeline);
    p2.setBindGroup(0, this.applyDepositBGs[this.ping]);
    p2.dispatchWorkgroups(wgX, wgY);
    p2.end();

    const p3 = encoder.beginComputePass();
    p3.setPipeline(this.diffusePipeline);
    p3.setBindGroup(0, this.diffuseBGs[this.ping]);
    p3.dispatchWorkgroups(wgX, wgY);
    p3.end();

    this.ping = 1 - this.ping;
  }

  protected encodeDisplayPass(
    encoder: any,
    isDark: boolean,
    colors: SlimeColorSet,
    showAgents: boolean,
    agentBrightness: number,
  ): void {
    if (!this.displayBGs) return;

    const [foodX, foodY, foodEnergy] = this.food.current(
      this.simTime,
      this.gpuW / Math.max(1, this.gpuH),
    );
    const agentAlpha = Math.min(1, (isDark ? 0.34 : 0.22) * agentBrightness);

    const d = this.displayUniformData;
    d[0] = this.gpuW;
    d[1] = this.gpuH;
    d[2] = this.effectiveDpr;
    d[3] = isDark ? 1.0 : 0.0;
    d[4] = foodX;
    d[5] = foodY;
    d[6] = foodEnergy;
    d[7] = this.simTime;
    d[8] = colors.deep[0];
    d[9] = colors.deep[1];
    d[10] = colors.deep[2];
    d[11] = 0;
    d[12] = colors.mid[0];
    d[13] = colors.mid[1];
    d[14] = colors.mid[2];
    d[15] = 0;
    d[16] = colors.core[0];
    d[17] = colors.core[1];
    d[18] = colors.core[2];
    d[19] = 0;
    d[20] = colors.agent[0];
    d[21] = colors.agent[1];
    d[22] = colors.agent[2];
    d[23] = agentAlpha;
    d[24] = this.pendingPosOffsetX;
    d[25] = this.pendingPosOffsetY;
    d[26] = 0;
    d[27] = 0;
    this.gpuDevice.queue.writeBuffer(this.displayUniformBuf, 0, d);

    const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
    if (!pass) return;
    pass.setPipeline(this.displayPipeline);
    pass.setBindGroup(0, this.displayBGs[this.ping]);
    pass.draw(3);

    if (showAgents && this.agentDrawPipeline && this.agentDrawBG) {
      pass.setPipeline(this.agentDrawPipeline);
      pass.setBindGroup(0, this.agentDrawBG);
      pass.draw(this.agentCount);
    }

    pass.end();
  }

  protected shouldScheduleReadback(): boolean {
    if (this.readbackInFlight || !this.readbackBuf || !this.agentBuf) return false;
    if (this.gpuW < 128 || this.gpuH < 128) return false;
    const now = performance.now();
    return !this.cachedSavedState || (now - this.lastReadbackAt) >= STATE_READBACK_INTERVAL_MS;
  }

  protected startAsyncReadback(info: {
    sampleCount: number;
    simW: number;
    simH: number;
    dpr: number;
    offsetX: number;
    offsetY: number;
  }): void {
    const buf = this.readbackBuf;
    if (!buf) return;
    this.readbackInFlight = true;
    buf.mapAsync(CanvasKit.GPUUsage.MAP_READ, 0, info.sampleCount * 16).then(
      () => {
        try {
          if (this.disposed || this.readbackBuf !== buf) {
            try {
              buf.unmap();
            } catch {
              // Ignore unmap on destroyed buffer.
            }
            return;
          }
          const mapped = new Float32Array(buf.getMappedRange(0, info.sampleCount * 16));
          this.cachedSavedState = AgentStateCodec.pack(
            mapped,
            info.sampleCount,
            info.simW,
            info.simH,
            info.dpr,
            info.offsetX,
            info.offsetY,
            this.samplePackBytes,
          );
          this.lastReadbackAt = performance.now();
          buf.unmap();
        } catch {
          // Ignore readback errors during device loss or teardown.
        } finally {
          this.readbackInFlight = false;
        }
      },
      () => {
        this.readbackInFlight = false;
      },
    );
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
    time: number,
    isDark: boolean,
    accent: string,
  ): void {
    ctx.save();
    ctx.strokeStyle = accent || (isDark ? '#00ff50' : '#058c42');
    ctx.lineCap = 'round';
    const [fx, fy] = this.food.current(time, width / Math.max(1, height));
    const tx = fx * width;
    const ty = fy * height;
    for (let i = 0; i < 8; i++) {
      const a = (i / 8) * Math.PI * 2 + time * 0.1;
      ctx.globalAlpha = isDark ? 0.28 : 0.18;
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      ctx.moveTo(width * 0.5, height * 0.5);
      ctx.quadraticCurveTo(
        width * 0.5 + Math.cos(a) * width * 0.22,
        height * 0.5 + Math.sin(a) * height * 0.22,
        tx,
        ty,
      );
      ctx.stroke();
    }
    ctx.restore();
  }
}

const engine = new SlimeWebGpuEngine();

export function setup(api: CanvasSetupApi<SavedSlimeState>): void {
  engine.setup(api);
}

export function resize(api: CanvasResizeApi): void {
  engine.resize(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  engine.onParamsChange(api);
}

export function saveState(): SavedSlimeState | undefined {
  return engine.saveState();
}

export function render(frame: CanvasFrame): void {
  engine.render(frame);
}

export function cleanup(): void {
  engine.cleanup();
}
