// Canvas Animation Script (TypeScript)
// Native WebGPU volumetric supernova clash: per-pixel WGSL domain-warped FBM & ridged
// plasma shockfronts driven by a 96-node deformable wavefront collision physics solver,
// 3D ray-cast planets with rings that shatter under shockwaves, and instanced HDR stars.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  speed: { type: 'number', label: 'Supernova Speed', default: 1, min: 0.1, max: 3, step: 0.1 },
  variability: { type: 'number', label: 'Supernova Variability', default: 0.7, min: 0, max: 1, step: 0.05 },
  starDensity: { type: 'number', label: 'Star Density', default: 1, min: 0.3, max: 2.2, step: 0.1 },
  planetDensity: { type: 'number', label: 'Planet Density', default: 1, min: 0, max: 2.2, step: 0.1 },
};

const TAU = Math.PI * 2;
const NODE_COUNT = 96;
const MAX_STARS = 420;
const MAX_PLANETS = 16;
const MAX_SUPERNOVAE = 6;
const MAX_SPARKS = 440;
const MAX_POINTS = MAX_STARS + MAX_SPARKS;
const UNIFORM_VEC4_COUNT = 7 + MAX_SUPERNOVAE * 5 + MAX_PLANETS * 4;
const UNIFORM_FLOAT_COUNT = UNIFORM_VEC4_COUNT * 4;
const POINT_FLOAT_STRIDE = 8; // 2 vec4s per instanced star/spark

const COS_TABLE = new Float32Array(NODE_COUNT);
const SIN_TABLE = new Float32Array(NODE_COUNT);
for (let i = 0; i < NODE_COUNT; i++) {
  const angle = (i / NODE_COUNT) * TAU;
  COS_TABLE[i] = Math.cos(angle);
  SIN_TABLE[i] = Math.sin(angle);
}

// Pass 1 WGSL: Fullscreen Volumetric Galaxy, Deformable Supernova Shockfronts, Collisions & 3D Planets
const MAIN_SHADER_WGSL = `
const TAU: f32 = 6.28318530718;
const MAX_SN: i32 = 6;
const MAX_PL: i32 = 16;

struct Uniforms {
  resView: vec4<f32>,      // xy = gpu res, zw = css viewport
  timeFlags: vec4<f32>,    // x = time, y = isDark, z = waveScale, w = snCount
  counts: vec4<f32>,       // x = plCount
  colorBg: vec4<f32>,
  colorDeep: vec4<f32>,
  colorAccent: vec4<f32>,
  colorComp: vec4<f32>,
  snPos: array<vec4<f32>, 6>,
  snMeta: array<vec4<f32>, 6>,
  snCore: array<vec4<f32>, 6>,
  snRim: array<vec4<f32>, 6>,
  snNeb: array<vec4<f32>, 6>,
  plPos: array<vec4<f32>, 16>,
  plBody: array<vec4<f32>, 16>,
  plBand: array<vec4<f32>, 16>,
  plAtmo: array<vec4<f32>, 16>,
};

@group(0) @binding(0) var<uniform> u: Uniforms;
@group(0) @binding(1) var<storage, read> waveNodes: array<vec4<f32>>;
@group(0) @binding(2) var noiseSamp: sampler;
@group(0) @binding(3) var noiseTex: texture_2d<f32>;

const NODE_COUNT_I: i32 = 96;
const NODE_COUNT_F: f32 = 96.0;

fn sampleWaveNode(snIdx: i32, ang: f32) -> vec4<f32> {
  let uNorm = fract(ang / TAU);
  let fIdx = uNorm * NODE_COUNT_F;
  let i0 = i32(floor(fIdx)) % NODE_COUNT_I;
  let i1 = (i0 + 1) % NODE_COUNT_I;
  let frac = fract(fIdx);
  let base = snIdx * NODE_COUNT_I;
  let n0 = waveNodes[base + i0];
  let n1 = waveNodes[base + i1];
  let waveR = mix(n0.x, n1.x, frac);
  let comp = mix(n0.y, n1.y, frac);
  let reflAmp = mix(n0.w, n1.w, frac);
  // Keep reflected radius continuous across impact arc edges instead of interpolating toward 0.
  var reflR: f32 = 0.0;
  if (n0.w > 0.02 && n1.w > 0.02) {
    reflR = mix(n0.z, n1.z, frac);
  } else if (n0.w > 0.02) {
    reflR = n0.z;
  } else if (n1.w > 0.02) {
    reflR = n1.z;
  }
  return vec4<f32>(waveR, comp, reflR, reflAmp);
}

fn hash21(pIn: vec2<f32>) -> f32 {
  var p = fract(pIn * vec2<f32>(123.34, 456.21));
  p = p + dot(p, p + 45.32);
  return fract(p.x * p.y);
}

fn rot2(p: vec2<f32>) -> vec2<f32> {
  return vec2<f32>(0.80 * p.x + 0.60 * p.y, -0.60 * p.x + 0.80 * p.y);
}

// Hardware-filtered lookups into the pre-baked seamless 512x512 RGBA smooth noise texture:
// R = period 8, G = period 16, B = period 32, A = period 64.
// Ridges are computed analytically after bilinear filtering so creases stay sub-pixel sharp.
fn fbm2(p: vec2<f32>) -> f32 {
  let s = textureSampleLevel(noiseTex, noiseSamp, p * 0.125, 0.0);
  return s.r * 0.65 + s.g * 0.35;
}

fn fbm(p: vec2<f32>) -> f32 {
  let s = textureSampleLevel(noiseTex, noiseSamp, p * 0.125, 0.0);
  return s.r * 0.54 + s.g * 0.27 + s.b * 0.135 + s.a * 0.055;
}

fn ridgedFbm2(p: vec2<f32>) -> f32 {
  let s = textureSampleLevel(noiseTex, noiseSamp, p * 0.125, 0.0);
  let r0 = 1.0 - abs(s.r * 2.0 - 1.0);
  let r1 = 1.0 - abs(s.g * 2.0 - 1.0);
  return r0 * r0 * 0.64 + r1 * r1 * 0.36;
}

fn ridgedFbm(p: vec2<f32>) -> f32 {
  let s = textureSampleLevel(noiseTex, noiseSamp, p * 0.125, 0.0);
  let r0 = 1.0 - abs(s.r * 2.0 - 1.0);
  let r1 = 1.0 - abs(s.g * 2.0 - 1.0);
  let r2 = 1.0 - abs(s.b * 2.0 - 1.0);
  let r3 = 1.0 - abs(s.a * 2.0 - 1.0);
  return r0 * r0 * 0.50 + r1 * r1 * 0.26 + r2 * r2 * 0.15 + r3 * r3 * 0.09;
}

fn acesToneMap(x: vec3<f32>) -> vec3<f32> {
  let a: f32 = 2.51;
  let b: f32 = 0.03;
  let c: f32 = 2.43;
  let d: f32 = 0.59;
  let e: f32 = 0.14;
  return clamp((x * (a * x + b)) / (x * (c * x + d) + e), vec3<f32>(0.0), vec3<f32>(1.0));
}

@fragment
fn fs_main(@builtin(position) fragCoord: vec4<f32>) -> @location(0) vec4<f32> {
  let res = max(u.resView.xy, vec2<f32>(1.0));
  let viewport = max(u.resView.zw, vec2<f32>(1.0));
  let px = (fragCoord.xy / res) * viewport;
  let minDim = min(viewport.x, viewport.y);
  let spaceUv = (px - 0.5 * viewport) / max(1.0, minDim);

  let time = u.timeFlags.x;
  let isDark = u.timeFlags.y;
  let waveScale = u.timeFlags.z;
  let snCount = i32(u.timeFlags.w);
  let plCount = i32(u.counts.x);

  // 1. Deep-space domain-warped galactic nebula backdrop
  let bgT = time * 0.018;
  let bp = spaceUv * 2.2 + vec2<f32>(bgT * 0.6, -bgT * 0.35);
  let bw = vec2<f32>(
    fbm2(bp * 0.8 + vec2<f32>(0.0, bgT)),
    fbm2(bp * 0.8 + vec2<f32>(4.3, -bgT * 0.7))
  );
  let nebA = fbm(bp + bw * 0.95);
  let nebRidge = ridgedFbm2(bp * 1.15 - bw * 0.75);
  let dustLane = smoothstep(0.32, 0.76, fbm2(bp * 1.7 + vec2<f32>(7.1, 2.3)));

  let baseBg = select(
    mix(u.colorBg.rgb, u.colorDeep.rgb * 0.95, nebA * 0.25),
    mix(u.colorBg.rgb * 0.78, u.colorDeep.rgb * 0.55, nebA * 0.65),
    isDark > 0.5
  );
  let nebTint = mix(u.colorAccent.rgb, u.colorComp.rgb, smoothstep(0.25, 0.78, bw.x));
  let nebMask = pow(clamp(nebA * 0.65 + nebRidge * 0.48 - 0.32, 0.0, 1.0), 1.6) * (1.0 - dustLane * 0.42);
  var col = select(
    mix(baseBg, nebTint, nebMask * 0.16),
    baseBg + nebTint * nebMask * 0.36,
    isDark > 0.5
  );

  // Distant deep-field procedural micro-stars
  let cell = floor(px * 0.22);
  let cf = fract(px * 0.22) - 0.5;
  let hStar = hash21(cell);
  if (hStar > 0.986) {
    let jitter = (vec2<f32>(hash21(cell + 13.7), hash21(cell + 29.3)) - 0.5) * 0.7;
    let sd = length(cf - jitter);
    let tw = 0.65 + 0.35 * sin(time * (1.2 + fract(hStar * 91.3) * 2.5) + hStar * 60.0);
    let starLum = exp(-sd * sd * 36.0) * tw * (0.28 + 0.42 * fract(hStar * 41.7));
    if (isDark > 0.5) {
      col = col + vec3<f32>(0.78, 0.86, 1.0) * starLum;
    } else {
      col = col - vec3<f32>(0.18, 0.22, 0.30) * starLum * 0.4;
    }
  }

  // 2. Per-pixel volumetric supernova shockfronts & wave-on-wave collision turbulence
  var plasmaAccum = vec3<f32>(0.0);
  var lightFromBlasts = vec3<f32>(0.0);

  for (var i: i32 = 0; i < MAX_SN; i = i + 1) {
    if (i >= snCount) { break; }

    let sp = u.snPos[i];
    let snInfo = u.snMeta[i];
    let rel = px - sp.xy;
    let dist = length(rel);
    let maxR = snInfo.x;
    let shellThick = snInfo.y;
    let seed = snInfo.z;
    let precursor = snInfo.w;

    if (precursor >= 0.0) {
      // Compact dying star: smooth brightening -> brief core-collapse pinch right before detonation
      let swell = smoothstep(0.0, 0.78, precursor);
      let pinch = smoothstep(0.78, 1.0, precursor);
      let coreR = mix(2.2 + swell * 4.8, 1.6, pinch);
      let spikeSpan = mix(10.0 + swell * 22.0, 34.0, pinch);
      if (dist < spikeSpan * 2.2) {
        let core = exp(-(dist * dist) / max(2.0, coreR * coreR * 1.4));
        let corona = exp(-dist / max(2.5, coreR * 1.9)) * (0.45 - 0.15 * pinch);
        // Crisp 4-point optical diffraction spikes
        let spH = exp(-abs(rel.y) / 1.15) * exp(-abs(rel.x) / max(4.0, spikeSpan));
        let spV = exp(-abs(rel.x) / 1.15) * exp(-abs(rel.y) / max(4.0, spikeSpan));
        let spikes = (spH + spV) * (0.35 + 0.55 * swell + 0.45 * pinch);
        let fadeIn = smoothstep(0.0, 0.18, precursor);
        let bright = fadeIn * (0.45 + 0.55 * swell + 0.85 * pinch);
        let starCol = mix(u.snRim[i].rgb, vec3<f32>(1.0, 0.99, 0.96), 0.55 + 0.4 * pinch);
        plasmaAccum = plasmaAccum + (starCol * (core * 1.55 + spikes * 0.75) + u.snRim[i].rgb * corona) * bright;
      }
      continue;
    }

    if (dist > maxR * 1.35) { continue; }

    let prog = sp.z;
    let intensity = sp.w;
    if (intensity <= 0.005) { continue; }

    let ang = atan2(rel.y, rel.x);
    let wave = sampleWaveNode(i, ang);

    let waveR = wave.x;
    let comp = wave.y;
    let reflR = wave.z;
    let reflAmp = wave.w;

    if (waveR < 3.0) { continue; }

    let inPlasma = dist <= waveR + shellThick * 1.45;
    if (!inPlasma && prog >= 0.38) { continue; }

    var snColor = vec3<f32>(0.0);
    var shellDensity: f32 = 0.0;
    var clashHighlight: f32 = 0.0;

    if (inPlasma) {
      let scaleCoord = 1.0 / max(18.0, shellThick * 0.95);
      let flowDir = rel / max(1.0, dist);
      let pCoord = rel * scaleCoord - flowDir * (time * 0.14) + vec2<f32>(seed * 3.7, -seed * 2.3);
      let warp = vec2<f32>(
        fbm2(pCoord * 0.9 + vec2<f32>(0.0, time * 0.10)),
        fbm2(pCoord * 0.9 + vec2<f32>(5.2, -time * 0.08))
      );
      let turb = fbm(pCoord + warp * 1.1);
      let filaments = ridgedFbm(pCoord * 1.75 + warp * 1.3);
      let nearFront = abs(dist - waveR) < shellThick * 1.35 || (reflAmp > 0.04 && abs(dist - reflR) < shellThick * 0.7);
      var fineFilaments: f32 = filaments;
      if (nearFront) {
        fineFilaments = ridgedFbm2(pCoord * 4.2 - warp * 0.85 + vec2<f32>(time * 0.06));
      }

      var khCurl: f32 = 0.0;
      if (comp > 0.02) {
        khCurl = (fbm2(pCoord * 2.8 + warp * 1.6 + vec2<f32>(time * 0.24, -time * 0.18)) - 0.5)
          * comp * shellThick * 0.28;
      }
      let warpedR = waveR + (turb - 0.5) * shellThick * 0.72 + (filaments - 0.5) * shellThick * 0.34 + khCurl;
      let delta = dist - warpedR;

      // Tight, crisp leading ionization shock edge + lacy volumetric trailing plasma
      let outerHalo = exp(-max(0.0, delta) / max(3.0, shellThick * 0.28))
        * smoothstep(-shellThick * 0.35, 0.0, delta);

      let dTight = delta / max(2.2, shellThick * 0.11);
      let tightFront = exp(-dTight * dTight);

      let dFront = delta / max(4.0, shellThick * 0.24);
      let frontBand = exp(-dFront * dFront);

      let trailBand = exp(-max(0.0, -delta) / max(8.0, shellThick * 1.05))
        * smoothstep(shellThick * 0.18, -shellThick * 0.06, delta);

      let crispWeb = pow(clamp(filaments * 0.55 + fineFilaments * 0.62, 0.0, 1.0), 2.35);
      let filamentWeb = pow(clamp(filaments * 0.68 + fineFilaments * 0.45, 0.0, 1.0), 1.85);
      shellDensity =
        tightFront * (0.55 + 1.35 * crispWeb)
        + frontBand * (0.28 + 0.85 * filamentWeb)
        + trailBand * (0.16 + 0.75 * filamentWeb * turb);

      let insideMask = smoothstep(shellThick * 0.12, -shellThick * 0.4, delta);
      let cavityR = clamp(dist / max(1.0, waveR), 0.0, 1.0);
      let interiorClouds = insideMask * pow(clamp(filaments * 0.68 + turb * 0.42 - 0.22, 0.0, 1.0), 1.75)
        * (0.18 + 0.82 * pow(cavityR, 0.9));

      // Subtle localized brightening along the deformed collision contact front
      let dClashCore = delta / max(2.2, shellThick * 0.12);
      clashHighlight = exp(-dClashCore * dClashCore) * comp * (0.35 + 0.65 * crispWeb);

      var reflDensity: f32 = 0.0;
      if (reflAmp > 0.04 && reflR > 4.0) {
        let rDelta = dist - (reflR + (turb - 0.5) * shellThick * 0.24);
        let dRefl = rDelta / max(2.6, shellThick * 0.13);
        reflDensity = exp(-dRefl * dRefl) * reflAmp * (0.45 + 0.85 * crispWeb) * insideMask;
      }

      snColor = snColor + u.snNeb[i].rgb * (interiorClouds * 0.62 + outerHalo * 0.22 * turb);
      snColor = snColor + u.snRim[i].rgb * (shellDensity * 0.82 + outerHalo * 0.28);
      snColor = snColor + u.snCore[i].rgb * (tightFront * (0.45 + 1.1 * crispWeb) + reflDensity * 0.72);
      snColor = snColor + mix(u.snCore[i].rgb, vec3<f32>(1.0, 0.98, 0.94), 0.35) * clashHighlight * 0.42;
    }

    if (prog < 0.38) {
      let fT = 1.0 - prog / 0.38;
      let flashR = 14.0 + maxR * 0.22 * fT;
      if (dist < flashR * 3.2) {
        let coreFlash = exp(-dist / max(4.0, flashR * 0.45)) * fT * fT;
        snColor = snColor + mix(u.snCore[i].rgb, vec3<f32>(1.0), 0.65) * coreFlash * 2.1;
      }
    }

    plasmaAccum = plasmaAccum + snColor * intensity;
    lightFromBlasts = lightFromBlasts + u.snCore[i].rgb * (shellDensity + clashHighlight * 0.5) * intensity;
  }

  // 3. True 3D Ray-Cast Planets with rotating FBM surfaces, atmospheres, molten shatter cracks & 3D rings
  var planetLayer = vec3<f32>(0.0);
  var planetAlpha: f32 = 0.0;

  for (var i: i32 = 0; i < MAX_PL; i = i + 1) {
    if (i >= plCount) { break; }

    let pp = u.plPos[i];
    let pr = pp.z;
    if (pr <= 0.5) { continue; }

    let rel = px - pp.xy;
    let d2 = dot(rel, rel);
    let ringScale = u.plBand[i].w;
    let maxBound = pr * select(1.75, ringScale * 1.25, ringScale > 0.5);
    if (d2 > maxBound * maxBound) { continue; }

    let dist = sqrt(d2);
    let damage = pp.w;
    let bodyCol = u.plBody[i].rgb;
    let bandCol = u.plBand[i].rgb;
    let atmoCol = u.plAtmo[i].rgb;
    let heatGlow = u.plAtmo[i].w;
    let ringTilt = u.plBody[i].w;

    // Back half of 3D tilted planetary ring
    if (ringScale > 0.5) {
      let ct = cos(-ringTilt);
      let st = sin(-ringTilt);
      let ruv = vec2<f32>(rel.x * ct - rel.y * st, (rel.x * st + rel.y * ct) / 0.30);
      let rr = length(ruv) / pr;
      if (ruv.y < 0.0 && rr > 1.22 && rr < ringScale) {
        let cDist = (rr - (1.22 + (ringScale - 1.22) * 0.58)) * 18.0;
        let cassini = 1.0 - 0.78 * exp(-cDist * cDist);
        let bandTex = 0.65 + 0.35 * sin(rr * 34.0);
        let edgeFade = smoothstep(1.22, 1.30, rr) * smoothstep(ringScale, ringScale - 0.08, rr);
        let shadow = smoothstep(-0.35, 0.55, ruv.x / pr);
        let rAlpha = edgeFade * cassini * bandTex * 0.62 * (0.28 + 0.72 * shadow);
        let rCol = mix(bandCol, atmoCol, 0.25) * (0.45 + 0.55 * shadow);
        planetLayer = mix(planetLayer, rCol, rAlpha);
        planetAlpha = max(planetAlpha, rAlpha);
      }
    }

    // Soft atmospheric Rayleigh halo
    if (dist > pr * 0.85 && dist < pr * 1.72) {
      let halo = exp(-(dist - pr) / max(1.5, pr * (0.24 + heatGlow * 0.22 + damage * 0.3)));
      let hCol = mix(atmoCol, vec3<f32>(1.0, 0.72, 0.36), clamp(damage * 1.1, 0.0, 1.0));
      plasmaAccum = plasmaAccum + hCol * halo * (0.35 + heatGlow * 0.65 + damage * 0.85);
    }

    // 3D Ray-Sphere planet body
    if (dist < pr) {
      let nd = rel / pr;
      let nz = sqrt(max(0.0, 1.0 - dot(nd, nd)));
      let N = vec3<f32>(nd.x, -nd.y, nz);

      let lon = atan2(N.x, N.z) + time * 0.14 + f32(i) * 1.7;
      let lat = asin(clamp(N.y, -1.0, 1.0));
      let surfUv = vec2<f32>(lon * 1.4, lat * 2.4);
      let swirl = fbm(surfUv * 1.6 + vec2<f32>(f32(i) * 2.3, 0.0));
      let bands = 0.5 + 0.5 * sin(lat * 8.5 + swirl * 3.4);
      let detail = fbm(surfUv * 3.4 + vec2<f32>(swirl * 1.8));
      let albedo = mix(bodyCol, bandCol, clamp(bands * 0.65 + detail * 0.35, 0.0, 1.0));

      let lightDir = normalize(vec3<f32>(-0.62, 0.48, 0.62));
      let diff = max(0.0, dot(N, lightDir));
      let fresnel = pow(1.0 - nz, 2.8);

      var lit = albedo * (0.10 + 0.98 * pow(diff, 0.85));
      lit = lit + atmoCol * fresnel * (0.48 + 0.55 * diff + heatGlow * 0.85);
      lit = lit + (albedo * 0.6 + atmoCol * 0.4) * lightFromBlasts * 0.65;

      if (damage > 0.05) {
        let cracks = pow(ridgedFbm(surfUv * 4.2 + vec2<f32>(f32(i) * 5.1)), 3.2);
        let lavaMask = smoothstep(0.32, 0.78, cracks + damage * 0.45) * damage;
        lit = lit + vec3<f32>(1.5, 0.68, 0.18) * lavaMask * 2.2;
      }

      let aa = smoothstep(pr, pr - 1.15, dist);
      planetLayer = mix(planetLayer, lit, aa);
      planetAlpha = max(planetAlpha, aa);
    }

    // Front half of 3D tilted planetary ring
    if (ringScale > 0.5) {
      let ct = cos(-ringTilt);
      let st = sin(-ringTilt);
      let ruv = vec2<f32>(rel.x * ct - rel.y * st, (rel.x * st + rel.y * ct) / 0.30);
      let rr = length(ruv) / pr;
      if (ruv.y >= 0.0 && rr > 1.22 && rr < ringScale) {
        let cDist = (rr - (1.22 + (ringScale - 1.22) * 0.58)) * 18.0;
        let cassini = 1.0 - 0.78 * exp(-cDist * cDist);
        let bandTex = 0.65 + 0.35 * sin(rr * 34.0);
        let edgeFade = smoothstep(1.22, 1.30, rr) * smoothstep(ringScale, ringScale - 0.08, rr);
        let rAlpha = edgeFade * cassini * bandTex * 0.72;
        let rCol = mix(bandCol, atmoCol, 0.3) * 0.92;
        planetLayer = mix(planetLayer, rCol, rAlpha);
        planetAlpha = max(planetAlpha, rAlpha);
      }
    }
  }

  var finalHdr = mix(col, planetLayer, clamp(planetAlpha, 0.0, 1.0));
  if (isDark > 0.5) {
    finalHdr = acesToneMap(finalHdr + plasmaAccum);
  } else {
    let plasmaLdr = acesToneMap(plasmaAccum * 1.15);
    let pStrength = clamp(max(plasmaLdr.r, max(plasmaLdr.g, plasmaLdr.b)), 0.0, 0.88);
    finalHdr = mix(finalHdr, plasmaLdr * 0.86, pStrength * 0.82);
  }

  return vec4<f32>(finalHdr, 1.0);
}
`;

// Pass 2 WGSL: Instanced Billboard Quads for Diffraction-Spiked Stars & Molten Debris Sparks
const POINT_SHADER_WGSL = `
struct PointUniforms {
  viewport: vec4<f32>, // xy = css viewport
};

struct PointItem {
  posSize: vec4<f32>, // xy = pos (css px), z = radius (css px), w = kind (>0.5 = star, 0 = spark)
  color: vec4<f32>,   // rgb = color
};

@group(0) @binding(0) var<uniform> pu: PointUniforms;
@group(0) @binding(1) var<storage, read> points: array<PointItem>;

struct VsOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) local: vec2<f32>,
  @location(1) color: vec3<f32>,
  @location(2) kind: f32,
};

@vertex
fn vs_point(
  @builtin(vertex_index) vIdx: u32,
  @builtin(instance_index) iIdx: u32,
) -> VsOut {
  var corners = array<vec2<f32>, 6>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>( 1.0, -1.0),
    vec2<f32>(-1.0,  1.0),
    vec2<f32>(-1.0,  1.0),
    vec2<f32>( 1.0, -1.0),
    vec2<f32>( 1.0,  1.0)
  );
  let item = points[iIdx];
  let corner = corners[vIdx];
  let vp = max(pu.viewport.xy, vec2<f32>(1.0));
  let worldPos = item.posSize.xy + corner * item.posSize.z;
  let ndc = vec2<f32>((worldPos.x / vp.x) * 2.0 - 1.0, 1.0 - (worldPos.y / vp.y) * 2.0);

  var out: VsOut;
  out.pos = vec4<f32>(ndc, 0.0, 1.0);
  out.local = corner;
  out.color = item.color.rgb;
  out.kind = item.posSize.w;
  return out;
}

@fragment
fn fs_point(inp: VsOut) -> @location(0) vec4<f32> {
  let p = inp.local;
  let r = length(p);
  if (r > 1.0) { discard; }

  if (inp.kind > 0.5) {
    let core = exp(-r * r * 24.0);
    let halo = exp(-r * 3.8) * 0.45;
    let spikeH = exp(-abs(p.y) * 26.0) * exp(-abs(p.x) * 3.2);
    let spikeV = exp(-abs(p.x) * 26.0) * exp(-abs(p.y) * 3.2);
    let spikes = (spikeH + spikeV) * 0.55 * inp.kind;
    let lum = core + halo + spikes;
    let col = mix(inp.color, vec3<f32>(1.0), core * 0.72);
    return vec4<f32>(col * lum, clamp(lum, 0.0, 1.0));
  } else {
    let core = exp(-r * r * 10.0);
    let glow = exp(-r * 2.8) * 0.55;
    let lum = core + glow;
    let col = mix(inp.color, vec3<f32>(1.0, 0.96, 0.88), core * 0.55);
    return vec4<f32>(col * lum, clamp(lum, 0.0, 1.0));
  }
}
`;

interface GalaxyStar {
  x: number;
  y: number;
  vx: number;
  vy: number;
  radius: number;
  tintIndex: number;
  phase: number;
  twinkleSpeed: number;
  alpha: number;
  consumedTimer: number;
  rebirthProgress: number;
  flare: number;
}

interface GalaxyPlanet {
  x: number;
  y: number;
  vx: number;
  vy: number;
  radius: number;
  bodyRgb: CanvasRgb;
  bandRgb: CanvasRgb;
  atmoRgb: CanvasRgb;
  hasRing: boolean;
  ringTilt: number;
  ringScale: number;
  heatGlow: number;
  integrity: number;
  destroyedTimer: number;
}

interface Supernova {
  x: number;
  y: number;
  age: number;
  precursorDuration: number;
  duration: number;
  maxRadius: number;
  maxNodeR: number;
  energy: number;
  consumedCount: number;
  coreRgb: CanvasRgb;
  rimRgb: CanvasRgb;
  nebulaRgb: CanvasRgb;
  seed: number;
  shellThickness: number;
  r: Float32Array;
  prevR: Float32Array;
  vr: Float32Array;
  pressure: Float32Array;
  compression: Float32Array;
  reflectedR: Float32Array;
  reflectedVr: Float32Array;
  reflectedAmp: Float32Array;
  instability: Float32Array;
}

interface WaveSample {
  r: number;
  vr: number;
  pressure: number;
}

interface PlasmaSpark {
  x: number;
  y: number;
  vx: number;
  vy: number;
  age: number;
  life: number;
  size: number;
  rgb: CanvasRgb;
}

interface SavedSupernovaState {
  simTime: number;
  spawnCooldown: number;
}

const STAR_TINTS_DARK: readonly CanvasRgb[] = [
  [0.73, 0.85, 1.00],
  [0.95, 0.97, 1.00],
  [1.00, 0.91, 0.72],
  [1.00, 0.78, 0.57],
  [0.86, 0.78, 1.00],
];

const STAR_TINTS_LIGHT: readonly CanvasRgb[] = [
  [0.14, 0.31, 0.58],
  [0.17, 0.23, 0.34],
  [0.54, 0.36, 0.09],
  [0.61, 0.28, 0.13],
  [0.36, 0.24, 0.58],
];

const PLANET_PALETTES_DARK: readonly (readonly [CanvasRgb, CanvasRgb, CanvasRgb])[] = [
  [[0.38, 0.54, 0.76], [0.64, 0.78, 0.94], [0.56, 0.82, 1.00]],
  [[0.74, 0.44, 0.32], [0.90, 0.66, 0.48], [1.00, 0.72, 0.48]],
  [[0.58, 0.42, 0.72], [0.80, 0.66, 0.92], [0.78, 0.64, 1.00]],
  [[0.32, 0.62, 0.60], [0.54, 0.82, 0.78], [0.48, 0.92, 0.86]],
  [[0.68, 0.56, 0.38], [0.86, 0.76, 0.58], [0.96, 0.84, 0.62]],
];

const PLANET_PALETTES_LIGHT: readonly (readonly [CanvasRgb, CanvasRgb, CanvasRgb])[] = [
  [[0.22, 0.36, 0.56], [0.38, 0.54, 0.73], [0.30, 0.52, 0.80]],
  [[0.57, 0.33, 0.22], [0.73, 0.50, 0.36], [0.82, 0.46, 0.26]],
  [[0.40, 0.27, 0.54], [0.57, 0.43, 0.72], [0.53, 0.35, 0.77]],
  [[0.18, 0.45, 0.42], [0.34, 0.62, 0.58], [0.20, 0.61, 0.56]],
  [[0.53, 0.41, 0.24], [0.69, 0.56, 0.38], [0.75, 0.54, 0.21]],
];

const SUPERNOVA_HUE_OFFSETS: readonly number[] = [0, 0.08, -0.1, 0.34, 0.52, -0.24];

class SupernovaClashAnimation extends CanvasKit.WebGPUShaderAnimation<SavedSupernovaState> {
  protected static targetStarCount(width: number, height: number, density: number): number {
    const base = Math.min(220, Math.max(75, Math.floor((width * height) / 7800)));
    return Math.min(MAX_STARS, Math.max(20, Math.round(base * density)));
  }

  protected static targetPlanetCount(width: number, height: number, density: number): number {
    if (density <= 0.01) return 0;
    const base = Math.min(9, Math.max(4, Math.floor((width * height) / 165000)));
    return Math.min(MAX_PLANETS, Math.max(1, Math.round(base * density)));
  }

  protected static vary(base: number, spread: number, variability: number): number {
    const factor = 1 + (Math.random() * 2 - 1) * spread * variability;
    return base * Math.max(0.25, factor);
  }

  protected static buildTileableNoise(size: number): Uint8Array {
    const out = new Uint8Array(size * size * 4);
    const samplePeriodic = (u: number, v: number, period: number, seed: number): number => {
      const px = u * period;
      const py = v * period;
      const ix = Math.floor(px);
      const iy = Math.floor(py);
      const fx = px - ix;
      const fy = py - iy;
      const wx = fx * fx * (3 - 2 * fx);
      const wy = fy * fy * (3 - 2 * fy);
      const mask = period - 1;

      const grad = (gx: number, gy: number, dx: number, dy: number): number => {
        let h = ((gx & mask) * 374761393 + (gy & mask) * 668265263 + seed * 1442695041) | 0;
        h = Math.imul(h ^ (h >>> 13), 1274126177);
        const angle = ((h ^ (h >>> 16)) >>> 0) * (TAU / 4294967296);
        return Math.cos(angle) * dx + Math.sin(angle) * dy;
      };

      const a = grad(ix, iy, fx, fy);
      const b = grad(ix + 1, iy, fx - 1, fy);
      const c = grad(ix, iy + 1, fx, fy - 1);
      const d = grad(ix + 1, iy + 1, fx - 1, fy - 1);
      const m0 = a + (b - a) * wx;
      const m1 = c + (d - c) * wx;
      return CanvasKit.clamp01(0.5 + 0.5 * (m0 + (m1 - m0) * wy));
    };

    const inv = 1 / size;
    for (let y = 0; y < size; y++) {
      const v = y * inv;
      for (let x = 0; x < size; x++) {
        const u = x * inv;
        const n8 = samplePeriodic(u, v, 8, 1);
        const n16 = samplePeriodic(u, v, 16, 2);
        const n32 = samplePeriodic(u, v, 32, 3);
        const n64 = samplePeriodic(u, v, 64, 4);

        const idx = (y * size + x) * 4;
        out[idx] = Math.round(n8 * 255);
        out[idx + 1] = Math.round(n16 * 255);
        out[idx + 2] = Math.round(n32 * 255);
        out[idx + 3] = Math.round(n64 * 255);
      }
    }
    return out;
  }

  constructor() {
    super({
      shaderCode: MAIN_SHADER_WGSL,
      fragmentEntryPoint: 'fs_main',
      maxGpuWidth: 2560,
      maxGpuHeight: 1600,
      targetFps: 60,
    });
    this.stars = [];
    this.planets = [];
    this.supernovae = [];
    this.sparks = [];
    this.palette = new CanvasKit.ThemePalette();
    this.spawnCooldown = 1.2;
    this.lastW = 1;
    this.lastH = 1;
    this.lastIsDark = true;

    this.deltaRA = new Float32Array(NODE_COUNT);
    this.deltaVrA = new Float32Array(NODE_COUNT);
    this.heatA = new Float32Array(NODE_COUNT);
    this.deltaRB = new Float32Array(NODE_COUNT);
    this.deltaVrB = new Float32Array(NODE_COUNT);
    this.heatB = new Float32Array(NODE_COUNT);
    this.rCopy = new Float32Array(NODE_COUNT);
    this.vrCopy = new Float32Array(NODE_COUNT);
    this.cCopy = new Float32Array(NODE_COUNT);
    this.waveSample = { r: 0, vr: 0, pressure: 0 };

    this.uniformData = new Float32Array(UNIFORM_FLOAT_COUNT);
    this.waveStorageData = new Float32Array(NODE_COUNT * MAX_SUPERNOVAE * 4);
    this.pointUniformData = new Float32Array(4);
    this.pointStorageData = new Float32Array(MAX_POINTS * POINT_FLOAT_STRIDE);

    this.gpuOwner = null;
    this.uniformBuffer = null;
    this.waveBuffer = null;
    this.noiseTexture = null;
    this.noiseSampler = null;
    this.mainBindGroup = null;
    this.pointPipelineDark = null;
    this.pointPipelineLight = null;
    this.pointUniformBuffer = null;
    this.pointStorageBuffer = null;
    this.pointBindGroupDark = null;
    this.pointBindGroupLight = null;
  }

  protected stars: GalaxyStar[];
  protected planets: GalaxyPlanet[];
  protected supernovae: Supernova[];
  protected sparks: PlasmaSpark[];
  protected palette: CanvasKit.ThemePalette;
  protected spawnCooldown: number;
  protected lastW: number;
  protected lastH: number;
  protected lastIsDark: boolean;

  protected deltaRA: Float32Array;
  protected deltaVrA: Float32Array;
  protected heatA: Float32Array;
  protected deltaRB: Float32Array;
  protected deltaVrB: Float32Array;
  protected heatB: Float32Array;
  protected rCopy: Float32Array;
  protected vrCopy: Float32Array;
  protected cCopy: Float32Array;
  protected waveSample: WaveSample;

  protected uniformData: Float32Array;
  protected waveStorageData: Float32Array;
  protected pointUniformData: Float32Array;
  protected pointStorageData: Float32Array;

  protected gpuOwner: any | null;
  protected uniformBuffer: any | null;
  protected waveBuffer: any | null;
  protected noiseTexture: any | null;
  protected noiseSampler: any | null;
  protected mainBindGroup: any | null;
  protected pointPipelineDark: any | null;
  protected pointPipelineLight: any | null;
  protected pointUniformBuffer: any | null;
  protected pointStorageBuffer: any | null;
  protected pointBindGroupDark: any | null;
  protected pointBindGroupLight: any | null;

  public override setup(api: CanvasSetupApi<SavedSupernovaState>): void {
    super.setup(api);
    this.lastW = Math.max(1, api.width);
    this.lastH = Math.max(1, api.height);
    this.lastIsDark = api.theme.baseMode !== 'light';
    this.stars.length = 0;
    this.planets.length = 0;
    this.supernovae.length = 0;
    this.sparks.length = 0;
    this.palette.reset();

    if (api.savedState && typeof api.savedState.simTime === 'number' && Number.isFinite(api.savedState.simTime)) {
      this.simTime = api.savedState.simTime;
    }
    if (
      api.savedState
      && typeof api.savedState.spawnCooldown === 'number'
      && Number.isFinite(api.savedState.spawnCooldown)
    ) {
      this.spawnCooldown = Math.max(0.2, Math.min(8, api.savedState.spawnCooldown));
    } else {
      this.spawnCooldown = 1.2;
    }

    const starDensity = Number(api.params.starDensity ?? 1);
    const planetDensity = Number(api.params.planetDensity ?? 1);
    const variability = CanvasKit.clamp01(Number(api.params.variability ?? 0.7));

    this.adjustStarCount(this.lastW, this.lastH, starDensity);
    this.adjustPlanetCount(this.lastW, this.lastH, planetDensity, this.lastIsDark);

    const themePalette = this.palette.resolve(api.theme.accent, api.theme.bgCanvas, this.lastIsDark);
    this.seedInitialSupernovae(this.lastW, this.lastH, variability, themePalette, this.lastIsDark);

    if (!api.gpu) {
      throw new Error('WebGPU is required for Supernova Clash but is unavailable in this browser.');
    }
    if (this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr, 1.0)) {
      this.ensureExtraGpuResources();
    }
  }

  public override onParamsChange(api: CanvasParamsChangeApi): void {
    super.onParamsChange(api);
    const isDark = api.theme.baseMode !== 'light';
    this.adjustStarCount(api.width, api.height, Number(api.params.starDensity ?? 1));
    this.adjustPlanetCount(api.width, api.height, Number(api.params.planetDensity ?? 1), isDark);
  }

  public override resize(api: CanvasResizeApi): void {
    super.resize(api);
    const sx = api.width / Math.max(1, api.previousWidth);
    const sy = api.height / Math.max(1, api.previousHeight);

    for (let i = 0; i < this.stars.length; i++) {
      const s = this.stars[i];
      s.x = Math.min(api.width, Math.max(0, s.x * sx));
      s.y = Math.min(api.height, Math.max(0, s.y * sy));
    }
    for (let i = 0; i < this.planets.length; i++) {
      const p = this.planets[i];
      p.x = Math.min(api.width, Math.max(0, p.x * sx));
      p.y = Math.min(api.height, Math.max(0, p.y * sy));
    }
    const minScale = Math.min(sx, sy);
    for (let i = 0; i < this.supernovae.length; i++) {
      const sn = this.supernovae[i];
      sn.x *= sx;
      sn.y *= sy;
      sn.maxRadius *= minScale;
      sn.maxNodeR *= minScale;
      for (let k = 0; k < NODE_COUNT; k++) {
        sn.r[k] *= minScale;
        sn.prevR[k] *= minScale;
        sn.vr[k] *= minScale;
        sn.reflectedR[k] *= minScale;
      }
    }

    this.lastW = Math.max(1, api.width);
    this.lastH = Math.max(1, api.height);
    const isDark = api.theme.baseMode !== 'light';
    this.adjustStarCount(this.lastW, this.lastH, Number(api.params.starDensity ?? 1));
    this.adjustPlanetCount(this.lastW, this.lastH, Number(api.params.planetDensity ?? 1), isDark);
  }

  public override saveState(): SavedSupernovaState {
    return {
      simTime: this.simTime,
      spawnCooldown: this.spawnCooldown,
    };
  }

  public override render(frame: CanvasFrame): void {
    const { canvas, gpu, width, height, dpr, dt, theme, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    if (!this.ensureWebGpu(canvas, gpu, width, height, dpr, 1.0) || !this.gpuDevice || !this.gpuPipeline) {
      return;
    }

    const step = Math.min(0.05, Math.max(0.001, stepDt));
    const speed = Math.max(0.1, Math.min(3, Number(params.speed ?? 1)));
    const variability = CanvasKit.clamp01(Number(params.variability ?? 0.7));
    const starDensity = Number(params.starDensity ?? 1);
    const planetDensity = Number(params.planetDensity ?? 1);
    const isDark = theme.baseMode !== 'light';

    this.simTime += step * speed;
    this.lastW = width;
    this.lastH = height;

    if (isDark !== this.lastIsDark) {
      this.lastIsDark = isDark;
      this.recolorPlanets(isDark);
    }

    this.adjustStarCount(width, height, starDensity);
    this.adjustPlanetCount(width, height, planetDensity, isDark);

    const themePalette = this.palette.resolve(theme.accent, theme.bgCanvas, isDark);
    const simStep = step * speed;

    this.updateStars(width, height, simStep);
    this.updatePlanets(width, height, simStep);
    this.updateSupernovae(width, height, simStep, variability, themePalette, isDark);
    this.updateSparks(simStep);

    this.ensureExtraGpuResources();
    if (!this.mainBindGroup) return;

    const device = this.gpuDevice;
    const waveScale = Math.max(width, height) * 0.75;

    this.packWaveBuffer();
    this.packMainUniforms(width, height, waveScale, themePalette, isDark);
    const pointCount = this.packPointStorage(width, height, isDark);

    device.queue.writeBuffer(this.uniformBuffer, 0, this.uniformData);
    device.queue.writeBuffer(this.waveBuffer, 0, this.waveStorageData);

    if (pointCount > 0 && this.pointUniformBuffer && this.pointStorageBuffer) {
      device.queue.writeBuffer(this.pointUniformBuffer, 0, this.pointUniformData);
      device.queue.writeBuffer(
        this.pointStorageBuffer,
        0,
        this.pointStorageData.subarray(0, pointCount * POINT_FLOAT_STRIDE),
      );
    }

    const encoder = device.createCommandEncoder();
    const pass = this.beginRenderPass(encoder, [themePalette.bg[0], themePalette.bg[1], themePalette.bg[2], 1]);
    if (!pass) return;

    // Pass 1: Fullscreen Volumetric Galaxy + Supernova Shockfronts + 3D Planets
    pass.setPipeline(this.gpuPipeline);
    pass.setBindGroup(0, this.mainBindGroup);
    pass.draw(3, 1, 0, 0);

    // Pass 2: Instanced Billboard Stars & Molten Debris Sparks
    const ptPipeline = isDark ? this.pointPipelineDark : this.pointPipelineLight;
    const ptBindGroup = isDark ? this.pointBindGroupDark : this.pointBindGroupLight;
    if (pointCount > 0 && ptPipeline && ptBindGroup) {
      pass.setPipeline(ptPipeline);
      pass.setBindGroup(0, ptBindGroup);
      pass.draw(6, pointCount, 0, 0);
    }

    pass.end();
    device.queue.submit([encoder.finish()]);
    this.hasRenderedFrame = true;
  }

  protected override releaseWebGpu(): void {
    this.releaseExtraGpuResources();
    super.releaseWebGpu();
  }

  public override cleanup(): void {
    this.releaseExtraGpuResources();
    super.cleanup();
    this.stars.length = 0;
    this.planets.length = 0;
    this.supernovae.length = 0;
    this.sparks.length = 0;
    this.palette.reset();
  }

  protected ensureExtraGpuResources(): void {
    const device = this.gpuDevice;
    if (!device || !this.gpuPipeline) return;

    if (this.gpuOwner !== device) {
      this.releaseExtraGpuResources();
      this.gpuOwner = device;
    }

    if (!this.uniformBuffer) {
      this.uniformBuffer = this.createUniformBuffer(this.uniformData.byteLength);
    }

    if (!this.waveBuffer) {
      this.waveBuffer = this.createStorageBuffer(this.waveStorageData.byteLength);
    }

    if (!this.noiseTexture || !this.noiseSampler) {
      const size = 512;
      const pixels = SupernovaClashAnimation.buildTileableNoise(size);
      this.noiseTexture = device.createTexture({
        size: [size, size, 1],
        format: 'rgba8unorm',
        usage: CanvasKit.GPUUsage.TEX_BINDING | CanvasKit.GPUUsage.TEX_COPY_DST,
      });
      device.queue.writeTexture(
        { texture: this.noiseTexture },
        pixels,
        { bytesPerRow: size * 4 },
        [size, size, 1],
      );
      this.noiseSampler = device.createSampler({
        addressModeU: 'repeat',
        addressModeV: 'repeat',
        magFilter: 'linear',
        minFilter: 'linear',
      });
    }

    if (!this.mainBindGroup) {
      this.mainBindGroup = this.createBindGroup(this.gpuPipeline, [
        this.uniformBuffer,
        this.waveBuffer,
        this.noiseSampler,
        this.noiseTexture.createView(),
      ]);
    }

    if (!this.pointUniformBuffer) {
      this.pointUniformBuffer = this.createUniformBuffer(this.pointUniformData.byteLength);
    }

    if (!this.pointStorageBuffer) {
      this.pointStorageBuffer = this.createStorageBuffer(this.pointStorageData.byteLength);
    }

    if (!this.pointPipelineDark || !this.pointPipelineLight) {
      this.pointPipelineDark = this.createRenderPipeline({
        code: POINT_SHADER_WGSL,
        vertexEntryPoint: 'vs_point',
        fragmentEntryPoint: 'fs_point',
        blend: {
          color: { srcFactor: 'src-alpha', dstFactor: 'one', operation: 'add' },
          alpha: { srcFactor: 'zero', dstFactor: 'one', operation: 'add' },
        },
      });
      this.pointPipelineLight = this.createRenderPipeline({
        code: POINT_SHADER_WGSL,
        vertexEntryPoint: 'vs_point',
        fragmentEntryPoint: 'fs_point',
        blend: {
          color: { srcFactor: 'one', dstFactor: 'one-minus-src-alpha', operation: 'add' },
          alpha: { srcFactor: 'zero', dstFactor: 'one', operation: 'add' },
        },
      });
      this.pointBindGroupDark = this.createBindGroup(this.pointPipelineDark, [
        this.pointUniformBuffer,
        this.pointStorageBuffer,
      ]);
      this.pointBindGroupLight = this.createBindGroup(this.pointPipelineLight, [
        this.pointUniformBuffer,
        this.pointStorageBuffer,
      ]);
    }
  }

  protected releaseExtraGpuResources(): void {
    if (this.uniformBuffer && typeof this.uniformBuffer.destroy === 'function') this.uniformBuffer.destroy();
    if (this.waveBuffer && typeof this.waveBuffer.destroy === 'function') this.waveBuffer.destroy();
    if (this.pointUniformBuffer && typeof this.pointUniformBuffer.destroy === 'function') {
      this.pointUniformBuffer.destroy();
    }
    if (this.pointStorageBuffer && typeof this.pointStorageBuffer.destroy === 'function') {
      this.pointStorageBuffer.destroy();
    }
    if (this.noiseTexture && typeof this.noiseTexture.destroy === 'function') {
      this.noiseTexture.destroy();
    }
    this.gpuOwner = null;
    this.uniformBuffer = null;
    this.waveBuffer = null;
    this.noiseTexture = null;
    this.noiseSampler = null;
    this.mainBindGroup = null;
    this.pointPipelineDark = null;
    this.pointPipelineLight = null;
    this.pointUniformBuffer = null;
    this.pointStorageBuffer = null;
    this.pointBindGroupDark = null;
    this.pointBindGroupLight = null;
  }

  protected packWaveBuffer(): void {
    const data = this.waveStorageData;
    const snCount = Math.min(MAX_SUPERNOVAE, this.supernovae.length);

    for (let i = 0; i < snCount; i++) {
      const sn = this.supernovae[i];
      const rowOffset = i * NODE_COUNT * 4;
      for (let k = 0; k < NODE_COUNT; k++) {
        const idx = rowOffset + k * 4;
        data[idx] = sn.r[k];
        data[idx + 1] = sn.compression[k];
        data[idx + 2] = sn.reflectedR[k];
        data[idx + 3] = sn.reflectedAmp[k];
      }
    }
  }

  protected packMainUniforms(
    width: number,
    height: number,
    waveScale: number,
    themePalette: CanvasThemePalette,
    isDark: boolean,
  ): void {
    const u = this.uniformData;
    const snCount = Math.min(MAX_SUPERNOVAE, this.supernovae.length);

    // Count active planets first
    let plCount = 0;
    for (let i = 0; i < this.planets.length && plCount < MAX_PLANETS; i++) {
      if (this.planets[i].destroyedTimer <= 0) plCount++;
    }

    // Header vec4s (0..6)
    u[0] = this.gpuW;
    u[1] = this.gpuH;
    u[2] = width;
    u[3] = height;

    u[4] = this.simTime;
    u[5] = isDark ? 1.0 : 0.0;
    u[6] = waveScale;
    u[7] = snCount;

    u[8] = plCount;
    u[9] = 0;
    u[10] = 0;
    u[11] = 0;

    u[12] = themePalette.bg[0];
    u[13] = themePalette.bg[1];
    u[14] = themePalette.bg[2];
    u[15] = 0;

    u[16] = themePalette.deep[0];
    u[17] = themePalette.deep[1];
    u[18] = themePalette.deep[2];
    u[19] = 0;

    u[20] = themePalette.accent[0];
    u[21] = themePalette.accent[1];
    u[22] = themePalette.accent[2];
    u[23] = 0;

    u[24] = themePalette.comp[0];
    u[25] = themePalette.comp[1];
    u[26] = themePalette.comp[2];
    u[27] = 0;

    const snPosBase = 28;
    const snMetaBase = snPosBase + MAX_SUPERNOVAE * 4;
    const snCoreBase = snMetaBase + MAX_SUPERNOVAE * 4;
    const snRimBase = snCoreBase + MAX_SUPERNOVAE * 4;
    const snNebBase = snRimBase + MAX_SUPERNOVAE * 4;

    for (let i = 0; i < snCount; i++) {
      const sn = this.supernovae[i];
      const isPrecursor = sn.age < sn.precursorDuration;
      const t = isPrecursor ? 0 : (sn.age - sn.precursorDuration) / sn.duration;
      const fade = Math.pow(Math.max(0, 1 - t), 1.28);
      const fedBoost = 1 + Math.min(0.45, sn.consumedCount * 0.02);
      const intensity = isPrecursor ? 1 : Math.min(1.3, fade * sn.energy * fedBoost * (isDark ? 1.0 : 0.85));
      const o = i * 4;

      u[snPosBase + o] = sn.x;
      u[snPosBase + o + 1] = sn.y;
      u[snPosBase + o + 2] = t;
      u[snPosBase + o + 3] = intensity;

      u[snMetaBase + o] = sn.maxRadius;
      u[snMetaBase + o + 1] = sn.shellThickness;
      u[snMetaBase + o + 2] = sn.seed;
      u[snMetaBase + o + 3] = isPrecursor ? sn.age / Math.max(0.01, sn.precursorDuration) : -1.0;

      u[snCoreBase + o] = sn.coreRgb[0];
      u[snCoreBase + o + 1] = sn.coreRgb[1];
      u[snCoreBase + o + 2] = sn.coreRgb[2];
      u[snCoreBase + o + 3] = 0;

      u[snRimBase + o] = sn.rimRgb[0];
      u[snRimBase + o + 1] = sn.rimRgb[1];
      u[snRimBase + o + 2] = sn.rimRgb[2];
      u[snRimBase + o + 3] = 0;

      u[snNebBase + o] = sn.nebulaRgb[0];
      u[snNebBase + o + 1] = sn.nebulaRgb[1];
      u[snNebBase + o + 2] = sn.nebulaRgb[2];
      u[snNebBase + o + 3] = 0;
    }

    const plPosBase = snNebBase + MAX_SUPERNOVAE * 4;
    const plBodyBase = plPosBase + MAX_PLANETS * 4;
    const plBandBase = plBodyBase + MAX_PLANETS * 4;
    const plAtmoBase = plBandBase + MAX_PLANETS * 4;

    let pIdx = 0;
    for (let i = 0; i < this.planets.length && pIdx < MAX_PLANETS; i++) {
      const p = this.planets[i];
      if (p.destroyedTimer > 0) continue;
      const o = pIdx * 4;

      u[plPosBase + o] = p.x;
      u[plPosBase + o + 1] = p.y;
      u[plPosBase + o + 2] = p.radius;
      u[plPosBase + o + 3] = 1 - p.integrity;

      u[plBodyBase + o] = p.bodyRgb[0];
      u[plBodyBase + o + 1] = p.bodyRgb[1];
      u[plBodyBase + o + 2] = p.bodyRgb[2];
      u[plBodyBase + o + 3] = p.ringTilt;

      u[plBandBase + o] = p.bandRgb[0];
      u[plBandBase + o + 1] = p.bandRgb[1];
      u[plBandBase + o + 2] = p.bandRgb[2];
      u[plBandBase + o + 3] = p.hasRing ? p.ringScale : 0;

      u[plAtmoBase + o] = p.atmoRgb[0];
      u[plAtmoBase + o + 1] = p.atmoRgb[1];
      u[plAtmoBase + o + 2] = p.atmoRgb[2];
      u[plAtmoBase + o + 3] = p.heatGlow;
      pIdx++;
    }
  }

  protected packPointStorage(width: number, height: number, isDark: boolean): number {
    this.pointUniformData[0] = width;
    this.pointUniformData[1] = height;
    this.pointUniformData[2] = 0;
    this.pointUniformData[3] = 0;

    const tints = isDark ? STAR_TINTS_DARK : STAR_TINTS_LIGHT;
    const buf = this.pointStorageData;
    let count = 0;

    for (let i = 0; i < this.stars.length && count < MAX_POINTS; i++) {
      const s = this.stars[i];
      if (s.consumedTimer > 0) continue;
      const twinkle = 0.72 + 0.28 * Math.sin(this.simTime * s.twinkleSpeed + s.phase);
      const vis = s.alpha * twinkle * s.rebirthProgress * (isDark ? 1.0 : 0.8);
      if (vis <= 0.02) continue;

      const rgb = tints[s.tintIndex];
      const radius = (s.radius * (0.65 + 0.35 * s.rebirthProgress) + s.flare * 2.4) * 3.4;
      const o = count * POINT_FLOAT_STRIDE;
      buf[o] = s.x;
      buf[o + 1] = s.y;
      buf[o + 2] = radius;
      buf[o + 3] = s.radius > 1.7 || s.flare > 0.1 ? 1.0 : 0.6;
      buf[o + 4] = rgb[0] * vis;
      buf[o + 5] = rgb[1] * vis;
      buf[o + 6] = rgb[2] * vis;
      buf[o + 7] = 1.0;
      count++;
    }

    for (let i = 0; i < this.sparks.length && count < MAX_POINTS; i++) {
      const sp = this.sparks[i];
      const lifeRatio = 1 - sp.age / sp.life;
      if (lifeRatio <= 0.02) continue;
      const o = count * POINT_FLOAT_STRIDE;
      buf[o] = sp.x;
      buf[o + 1] = sp.y;
      buf[o + 2] = sp.size * (0.55 + 0.65 * lifeRatio) * 2.4;
      buf[o + 3] = 0.0;
      buf[o + 4] = sp.rgb[0] * lifeRatio;
      buf[o + 5] = sp.rgb[1] * lifeRatio;
      buf[o + 6] = sp.rgb[2] * lifeRatio;
      buf[o + 7] = 1.0;
      count++;
    }

    return count;
  }

  protected createStar(width: number, height: number): GalaxyStar {
    const angle = Math.random() * TAU;
    const drift = 2.0 + Math.random() * 8.0;
    return {
      x: Math.random() * width,
      y: Math.random() * height,
      vx: Math.cos(angle) * drift,
      vy: Math.sin(angle) * drift,
      radius: 0.95 + Math.pow(Math.random(), 2.2) * 2.15,
      tintIndex: Math.floor(Math.random() * STAR_TINTS_DARK.length),
      phase: Math.random() * TAU,
      twinkleSpeed: 1.2 + Math.random() * 2.6,
      alpha: 0.48 + Math.random() * 0.5,
      consumedTimer: 0,
      rebirthProgress: 1,
      flare: 0,
    };
  }

  protected createPlanet(width: number, height: number, isDark: boolean): GalaxyPlanet {
    const palettes = isDark ? PLANET_PALETTES_DARK : PLANET_PALETTES_LIGHT;
    const pick = palettes[Math.floor(Math.random() * palettes.length)];
    const angle = Math.random() * TAU;
    const drift = 1.4 + Math.random() * 3.8;
    const radius = 6.5 + Math.pow(Math.random(), 1.35) * 11.5;
    const hasRing = radius > 9.0 && Math.random() < 0.55;
    return {
      x: radius * 2.5 + Math.random() * Math.max(1, width - radius * 5),
      y: radius * 2.5 + Math.random() * Math.max(1, height - radius * 5),
      vx: Math.cos(angle) * drift,
      vy: Math.sin(angle) * drift,
      radius,
      bodyRgb: pick[0],
      bandRgb: pick[1],
      atmoRgb: pick[2],
      hasRing,
      ringTilt: (Math.random() - 0.5) * 0.85,
      ringScale: 1.9 + Math.random() * 0.55,
      heatGlow: 0,
      integrity: 1,
      destroyedTimer: 0,
    };
  }

  protected recolorPlanets(isDark: boolean): void {
    const palettes = isDark ? PLANET_PALETTES_DARK : PLANET_PALETTES_LIGHT;
    for (let i = 0; i < this.planets.length; i++) {
      const pick = palettes[i % palettes.length];
      this.planets[i].bodyRgb = pick[0];
      this.planets[i].bandRgb = pick[1];
      this.planets[i].atmoRgb = pick[2];
    }
  }

  protected adjustStarCount(width: number, height: number, density: number): void {
    const target = SupernovaClashAnimation.targetStarCount(width, height, density);
    while (this.stars.length < target) {
      this.stars.push(this.createStar(width, height));
    }
    if (this.stars.length > target) {
      this.stars.length = target;
    }
  }

  protected adjustPlanetCount(width: number, height: number, density: number, isDark: boolean): void {
    const target = SupernovaClashAnimation.targetPlanetCount(width, height, density);
    while (this.planets.length < target) {
      this.planets.push(this.createPlanet(width, height, isDark));
    }
    if (this.planets.length > target) {
      this.planets.length = target;
    }
  }

  protected seedInitialSupernovae(
    width: number,
    height: number,
    variability: number,
    themePalette: CanvasThemePalette,
    isDark: boolean,
  ): void {
    const minDim = Math.min(width, height);
    const first = this.buildSupernova(width * 0.36, height * 0.48, minDim, variability, themePalette, isDark);
    this.advanceSupernovaToFraction(first, 0.22);
    this.supernovae.push(first);

    const second = this.buildSupernova(width * 0.61, height * 0.52, minDim, variability, themePalette, isDark);
    this.advanceSupernovaToFraction(second, 0.14);
    this.supernovae.push(second);
  }

  protected advanceSupernovaToFraction(sn: Supernova, frac: number): void {
    sn.age = sn.precursorDuration + sn.duration * frac;
    const eased = 1 - Math.pow(1 - frac, 2.05);
    const freeR = sn.maxRadius * eased;
    const freeVr = (sn.maxRadius / sn.duration) * 2.05 * Math.pow(1 - frac, 1.05);
    let maxR = 0;
    for (let k = 0; k < NODE_COUNT; k++) {
      const rk = freeR * sn.instability[k];
      sn.r[k] = rk;
      sn.prevR[k] = rk;
      sn.vr[k] = freeVr * sn.instability[k];
      if (rk > maxR) maxR = rk;
    }
    sn.maxNodeR = maxR;
  }

  protected buildSupernova(
    x: number,
    y: number,
    minDim: number,
    variability: number,
    themePalette: CanvasThemePalette,
    isDark: boolean,
  ): Supernova {
    const [baseH, baseS] = CanvasKit.rgbToHsl(themePalette.accent);
    const offset = SUPERNOVA_HUE_OFFSETS[Math.floor(Math.random() * SUPERNOVA_HUE_OFFSETS.length)];
    const jitter = (Math.random() - 0.5) * 0.18;
    const hue = (baseH + (offset + jitter) * variability + 1) % 1;

    const rimSat = Math.min(0.96, Math.max(0.58, baseS * 0.85 + 0.26));
    const rimLight = isDark ? 0.62 : 0.44;
    const nebHue = (hue + 0.1 * (0.35 + variability * 0.65) + 1) % 1;
    const nebLight = isDark ? 0.44 : 0.36;

    const coreTint = CanvasKit.hslToRgb(hue, rimSat, isDark ? 0.84 : 0.36);
    const coreRgb: CanvasRgb = isDark
      ? CanvasKit.lerpRgb([1.0, 0.98, 0.93], coreTint, 0.38)
      : CanvasKit.lerpRgb([1.0, 0.96, 0.9], coreTint, 0.55);
    const rimRgb = CanvasKit.hslToRgb(hue, rimSat, rimLight);
    const nebulaRgb = CanvasKit.hslToRgb(nebHue, Math.max(0.45, rimSat - 0.08), nebLight);

    const maxRadius = Math.max(95, SupernovaClashAnimation.vary(minDim * 0.36, 0.44, variability));
    const duration = SupernovaClashAnimation.vary(13.5, 0.4, variability);
    const precursorDuration = SupernovaClashAnimation.vary(1.25, 0.42, variability);
    const energy = SupernovaClashAnimation.vary(1.0, 0.48, variability);
    const shellThickness = Math.max(18, maxRadius * SupernovaClashAnimation.vary(0.14, 0.3, variability));

    const r = new Float32Array(NODE_COUNT);
    const prevR = new Float32Array(NODE_COUNT);
    const vr = new Float32Array(NODE_COUNT);
    const pressure = new Float32Array(NODE_COUNT);
    const compression = new Float32Array(NODE_COUNT);
    const reflectedR = new Float32Array(NODE_COUNT);
    const reflectedVr = new Float32Array(NODE_COUNT);
    const reflectedAmp = new Float32Array(NODE_COUNT);
    const instability = new Float32Array(NODE_COUNT);

    const p1 = Math.random() * TAU;
    const p2 = Math.random() * TAU;
    const p3 = Math.random() * TAU;
    const p4 = Math.random() * TAU;
    const amp = 0.045 + 0.095 * variability;
    for (let k = 0; k < NODE_COUNT; k++) {
      const a = (k / NODE_COUNT) * TAU;
      const ripple =
        Math.sin(a * 3 + p1) * 0.36
        + Math.sin(a * 5 + p2) * 0.28
        + Math.sin(a * 8 + p3) * 0.22
        + Math.sin(a * 13 + p4) * 0.14;
      instability[k] = 1 + ripple * amp;
      pressure[k] = energy;
    }

    return {
      x,
      y,
      age: 0,
      precursorDuration,
      duration,
      maxRadius,
      maxNodeR: 0,
      energy,
      consumedCount: 0,
      coreRgb,
      rimRgb,
      nebulaRgb,
      seed: Math.random() * 100,
      shellThickness,
      r,
      prevR,
      vr,
      pressure,
      compression,
      reflectedR,
      reflectedVr,
      reflectedAmp,
      instability,
    };
  }

  protected spawnSupernova(
    width: number,
    height: number,
    variability: number,
    themePalette: CanvasThemePalette,
    isDark: boolean,
  ): void {
    if (this.supernovae.length >= MAX_SUPERNOVAE) return;

    const minDim = Math.min(width, height);
    let x = width * (0.14 + Math.random() * 0.72);
    let y = height * (0.14 + Math.random() * 0.72);

    if (this.supernovae.length > 0 && Math.random() < 0.62) {
      const anchor = this.supernovae[Math.floor(Math.random() * this.supernovae.length)];
      const angle = Math.random() * TAU;
      const dist = anchor.maxRadius * (0.72 + Math.random() * 0.68);
      x = Math.min(width * 0.9, Math.max(width * 0.1, anchor.x + Math.cos(angle) * dist));
      y = Math.min(height * 0.9, Math.max(height * 0.1, anchor.y + Math.sin(angle) * dist));
    } else if (this.stars.length > 0) {
      for (let attempt = 0; attempt < 8; attempt++) {
        const candidate = this.stars[Math.floor(Math.random() * this.stars.length)];
        if (
          candidate.consumedTimer <= 0
          && candidate.rebirthProgress > 0.85
          && candidate.x > width * 0.08
          && candidate.x < width * 0.92
          && candidate.y > height * 0.08
          && candidate.y < height * 0.92
        ) {
          x = candidate.x;
          y = candidate.y;
          candidate.flare = 1;
          break;
        }
      }
    }

    this.supernovae.push(this.buildSupernova(x, y, minDim, variability, themePalette, isDark));
  }

  protected emitSpark(
    x: number,
    y: number,
    vx: number,
    vy: number,
    size: number,
    life: number,
    rgb: CanvasRgb,
  ): void {
    if (this.sparks.length >= MAX_SPARKS) return;
    this.sparks.push({ x, y, vx, vy, age: 0, life, size, rgb });
  }

  protected updateStars(width: number, height: number, simStep: number): void {
    for (let i = 0; i < this.stars.length; i++) {
      const s = this.stars[i];
      if (s.consumedTimer > 0) {
        s.consumedTimer -= simStep;
        if (s.consumedTimer <= 0) {
          s.consumedTimer = 0;
          s.rebirthProgress = 0;
          s.x = Math.random() * width;
          s.y = Math.random() * height;
        }
        continue;
      }

      if (s.rebirthProgress < 1) {
        s.rebirthProgress = Math.min(1, s.rebirthProgress + simStep * 0.45);
      }
      if (s.flare > 0) {
        s.flare = Math.max(0, s.flare - simStep * 2.2);
      }

      s.x += s.vx * simStep;
      s.y += s.vy * simStep;

      if (s.x < -8) s.x = width + 8;
      else if (s.x > width + 8) s.x = -8;
      if (s.y < -8) s.y = height + 8;
      else if (s.y > height + 8) s.y = -8;
    }
  }

  protected updatePlanets(width: number, height: number, simStep: number): void {
    for (let i = 0; i < this.planets.length; i++) {
      const p = this.planets[i];
      if (p.destroyedTimer > 0) {
        p.destroyedTimer -= simStep;
        if (p.destroyedTimer <= 0) {
          p.destroyedTimer = 0;
          p.integrity = 1;
          p.heatGlow = 0;
          const edge = Math.floor(Math.random() * 4);
          const pad = p.radius * 2.5;
          const drift = 1.6 + Math.random() * 3.6;
          if (edge === 0) {
            p.x = -pad;
            p.y = Math.random() * height;
            p.vx = drift;
            p.vy = (Math.random() - 0.5) * drift;
          } else if (edge === 1) {
            p.x = width + pad;
            p.y = Math.random() * height;
            p.vx = -drift;
            p.vy = (Math.random() - 0.5) * drift;
          } else if (edge === 2) {
            p.x = Math.random() * width;
            p.y = -pad;
            p.vx = (Math.random() - 0.5) * drift;
            p.vy = drift;
          } else {
            p.x = Math.random() * width;
            p.y = height + pad;
            p.vx = (Math.random() - 0.5) * drift;
            p.vy = -drift;
          }
        }
        continue;
      }

      p.x += p.vx * simStep;
      p.y += p.vy * simStep;
      p.heatGlow = Math.max(0, p.heatGlow - simStep * 0.55);
      if (p.integrity < 1 && p.heatGlow < 0.05) {
        p.integrity = Math.min(1, p.integrity + simStep * 0.15);
      }

      const pad = p.radius * 3;
      if (p.x < -pad) p.x = width + pad;
      else if (p.x > width + pad) p.x = -pad;
      if (p.y < -pad) p.y = height + pad;
      else if (p.y > height + pad) p.y = -pad;
    }
  }

  protected sampleWave(sn: Supernova, angle: number, out: WaveSample): void {
    let norm = angle % TAU;
    if (norm < 0) norm += TAU;
    const fIdx = (norm / TAU) * NODE_COUNT;
    const i0 = Math.floor(fIdx) % NODE_COUNT;
    const i1 = (i0 + 1) % NODE_COUNT;
    const frac = fIdx - Math.floor(fIdx);
    out.r = sn.r[i0] + (sn.r[i1] - sn.r[i0]) * frac;
    out.vr = sn.vr[i0] + (sn.vr[i1] - sn.vr[i0]) * frac;
    out.pressure = sn.pressure[i0] + (sn.pressure[i1] - sn.pressure[i0]) * frac;
  }

  protected updateSupernovae(
    width: number,
    height: number,
    simStep: number,
    variability: number,
    themePalette: CanvasThemePalette,
    isDark: boolean,
  ): void {
    this.spawnCooldown -= simStep;
    if (this.spawnCooldown <= 0 || this.supernovae.length < 2) {
      this.spawnSupernova(width, height, variability, themePalette, isDark);
      this.spawnCooldown = SupernovaClashAnimation.vary(3.8, 0.52, variability);
    }

    for (let i = this.supernovae.length - 1; i >= 0; i--) {
      const sn = this.supernovae[i];
      const wasPrecursor = sn.age < sn.precursorDuration;
      sn.age += simStep;

      if (sn.age < sn.precursorDuration) {
        sn.maxNodeR = 0;
        continue;
      }

      const blastAge = sn.age - sn.precursorDuration;
      if (blastAge >= sn.duration) {
        this.supernovae.splice(i, 1);
        continue;
      }

      const t = blastAge / sn.duration;
      const baseSpeed = (sn.maxRadius / sn.duration) * 2.05 * Math.pow(1 - t, 1.05);

      if (wasPrecursor) {
        for (let k = 0; k < NODE_COUNT; k++) {
          sn.r[k] = 4;
          sn.prevR[k] = 0;
          sn.vr[k] = baseSpeed * sn.instability[k];
          sn.pressure[k] = sn.energy;
        }
      }

      const relax = Math.min(1, simStep * 2.4);
      const decayComp = Math.exp(-simStep * 2.0);
      let maxR = 0;

      for (let k = 0; k < NODE_COUNT; k++) {
        sn.prevR[k] = sn.r[k];
        const targetVr = baseSpeed * sn.instability[k] * (0.78 + 0.22 * (sn.pressure[k] / Math.max(0.2, sn.energy)));
        const freeWeight = Math.max(0.08, 1 - sn.compression[k] * 0.92);
        sn.vr[k] += (targetVr - sn.vr[k]) * relax * freeWeight;
        sn.r[k] = Math.max(6, sn.r[k] + sn.vr[k] * simStep);
        sn.compression[k] *= decayComp;
        sn.pressure[k] = sn.energy + (sn.pressure[k] - sn.energy) * Math.exp(-simStep * 1.2);

        if (sn.reflectedAmp[k] > 0.01) {
          sn.reflectedR[k] = Math.max(2, sn.reflectedR[k] + sn.reflectedVr[k] * simStep);
          sn.reflectedVr[k] *= Math.exp(-simStep * 0.85);
          sn.reflectedAmp[k] *= Math.exp(-simStep * 1.35);
          if (sn.reflectedR[k] <= 6) {
            sn.reflectedAmp[k] *= 0.6;
          }
        }

        if (sn.r[k] > maxR) maxR = sn.r[k];
      }
      sn.maxNodeR = maxR;
    }

    this.resolveWaveCollisions(simStep);

    for (let i = 0; i < this.supernovae.length; i++) {
      const sn = this.supernovae[i];
      if (sn.maxNodeR <= 4) continue;
      this.coupleWavefront(sn, simStep);
    }

    const sample = this.waveSample;
    for (let i = 0; i < this.supernovae.length; i++) {
      const sn = this.supernovae[i];
      if (sn.maxNodeR <= 8) continue;
      const t = (sn.age - sn.precursorDuration) / sn.duration;
      if (t >= 0.86) continue;

      const boundSq = (sn.maxNodeR + 18) * (sn.maxNodeR + 18);

      for (let sIdx = 0; sIdx < this.stars.length; sIdx++) {
        const star = this.stars[sIdx];
        if (star.consumedTimer > 0 || star.rebirthProgress < 0.4) continue;
        const dx = star.x - sn.x;
        const dy = star.y - sn.y;
        const dSq = dx * dx + dy * dy;
        if (dSq > boundSq) continue;

        const dist = Math.sqrt(dSq) || 1;
        let angle = Math.atan2(dy, dx);
        if (angle < 0) angle += TAU;
        const nodeIdx = Math.floor((angle / TAU) * NODE_COUNT) % NODE_COUNT;
        const prevR = Math.max(0, sn.prevR[nodeIdx] - 8);
        const curR = sn.r[nodeIdx] + 8;

        if (dist >= prevR && dist <= curR && sn.vr[nodeIdx] > -5) {
          star.consumedTimer = 4.0 + Math.random() * 4.5;
          star.rebirthProgress = 0;
          sn.consumedCount = Math.min(40, sn.consumedCount + 1);
          sn.pressure[nodeIdx] = Math.min(sn.energy * 1.9, sn.pressure[nodeIdx] + 0.16);
          sn.vr[nodeIdx] += 8;

          const nx = dx / dist;
          const ny = dy / dist;
          const sparkSpeed = 24 + Math.random() * 54;
          this.emitSpark(
            star.x,
            star.y,
            nx * sparkSpeed + (Math.random() - 0.5) * 22,
            ny * sparkSpeed + (Math.random() - 0.5) * 22,
            1.6 + star.radius * 0.7,
            0.7 + Math.random() * 0.8,
            CanvasKit.lerpRgb(sn.coreRgb, sn.rimRgb, 0.45),
          );
        }
      }

      for (let pIdx = 0; pIdx < this.planets.length; pIdx++) {
        const p = this.planets[pIdx];
        if (p.destroyedTimer > 0) continue;
        const dx = p.x - sn.x;
        const dy = p.y - sn.y;
        const dSq = dx * dx + dy * dy;
        if (dSq > (sn.maxNodeR + p.radius + sn.shellThickness) ** 2) continue;

        const dist = Math.sqrt(dSq) || 1;
        let angle = Math.atan2(dy, dx);
        if (angle < 0) angle += TAU;
        this.sampleWave(sn, angle, sample);
        if (dist <= sample.r + p.radius * 0.85 && dist >= sample.r - sn.shellThickness * 1.25 - p.radius) {
          p.heatGlow = Math.min(1, p.heatGlow + simStep * 5.2 * (1 - t * 0.5));
          const nodeIdx = Math.floor((angle / TAU) * NODE_COUNT) % NODE_COUNT;
          const nx = dx / dist;
          const ny = dy / dist;

          if (sample.vr > 4) {
            const kick = Math.min(12, sample.vr * 0.12) * simStep;
            p.vx = Math.max(-20, Math.min(20, p.vx + nx * kick));
            p.vy = Math.max(-20, Math.min(20, p.vy + ny * kick));
          }
          p.integrity -= simStep * (2.0 + sample.pressure * 1.5) * (1.15 - t * 0.6);

          if (p.integrity <= 0) {
            this.shatterPlanet(p, sn, nx, ny, nodeIdx);
          }
        }
      }
    }
  }

  protected shatterPlanet(
    p: GalaxyPlanet,
    sn: Supernova,
    nx: number,
    ny: number,
    nodeIdx: number,
  ): void {
    p.destroyedTimer = 8.0 + Math.random() * 6.5;
    p.integrity = 1;
    p.heatGlow = 0;
    sn.consumedCount = Math.min(40, sn.consumedCount + 3);

    const prev = (nodeIdx - 1 + NODE_COUNT) % NODE_COUNT;
    const next = (nodeIdx + 1) % NODE_COUNT;
    sn.pressure[nodeIdx] = Math.min(sn.energy * 2.1, sn.pressure[nodeIdx] + 0.34);
    sn.pressure[prev] = Math.min(sn.energy * 2.0, sn.pressure[prev] + 0.2);
    sn.pressure[next] = Math.min(sn.energy * 2.0, sn.pressure[next] + 0.2);
    sn.compression[nodeIdx] = Math.min(1, sn.compression[nodeIdx] + 0.6);

    const debrisCount = Math.min(24, Math.max(14, Math.round(p.radius * 1.8)));
    for (let d = 0; d < debrisCount; d++) {
      const spreadAngle = Math.random() * TAU;
      const blastBias = 18 + Math.random() * 44;
      const radialBurst = 12 + Math.random() * 38;
      const vx = nx * blastBias + Math.cos(spreadAngle) * radialBurst;
      const vy = ny * blastBias + Math.sin(spreadAngle) * radialBurst;
      const pick = d % 3;
      const rgb = pick === 0
        ? CanvasKit.lerpRgb(p.bandRgb, [1.0, 0.85, 0.55], 0.5)
        : pick === 1
          ? CanvasKit.lerpRgb(p.bodyRgb, [1.0, 0.52, 0.18], 0.45)
          : CanvasKit.lerpRgb(p.atmoRgb, sn.coreRgb, 0.5);
      this.emitSpark(
        p.x + Math.cos(spreadAngle) * p.radius * 0.4,
        p.y + Math.sin(spreadAngle) * p.radius * 0.4,
        vx,
        vy,
        1.8 + Math.random() * Math.min(3.5, p.radius * 0.26),
        1.1 + Math.random() * 1.5,
        rgb,
      );
    }

    this.emitSpark(p.x, p.y, nx * 6, ny * 6, p.radius * 1.4, 0.42, [1.0, 0.96, 0.86]);
  }

  protected resolveWaveCollisions(simStep: number): void {
    const count = this.supernovae.length;
    if (count < 2) return;

    const { deltaRA, deltaVrA, heatA, deltaRB, deltaVrB, heatB } = this;

    for (let i = 0; i < count; i++) {
      const a = this.supernovae[i];
      if (a.maxNodeR <= 10) continue;

      for (let j = i + 1; j < count; j++) {
        const b = this.supernovae[j];
        if (b.maxNodeR <= 10) continue;

        const centerDist = Math.hypot(b.x - a.x, b.y - a.y);
        if (centerDist <= 1 || centerDist > a.maxNodeR + b.maxNodeR + 18) continue;

        deltaRA.fill(0);
        deltaVrA.fill(0);
        heatA.fill(0);
        deltaRB.fill(0);
        deltaVrB.fill(0);
        heatB.fill(0);

        this.computeWaveImpact(a, b, simStep, deltaRA, deltaVrA, heatA);
        this.computeWaveImpact(b, a, simStep, deltaRB, deltaVrB, heatB);

        this.applyWaveImpact(a, deltaRA, deltaVrA, heatA);
        this.applyWaveImpact(b, deltaRB, deltaVrB, heatB);
      }
    }
  }

  protected computeWaveImpact(
    src: Supernova,
    other: Supernova,
    simStep: number,
    outDeltaR: Float32Array,
    outDeltaVr: Float32Array,
    outHeat: Float32Array,
  ): void {
    const sample = this.waveSample;
    const srcT = (src.age - src.precursorDuration) / src.duration;
    const otherT = (other.age - other.precursorDuration) / other.duration;
    const srcLife = Math.max(0.15, 1 - srcT);
    const otherLife = Math.max(0.15, 1 - otherT);

    for (let k = 0; k < NODE_COUNT; k++) {
      const cosK = COS_TABLE[k];
      const sinK = SIN_TABLE[k];
      const rk = src.r[k];
      const px = src.x + cosK * rk;
      const py = src.y + sinK * rk;

      const dx = px - other.x;
      const dy = py - other.y;
      const dOther = Math.hypot(dx, dy);
      if (dOther <= 1) continue;

      const angleOther = Math.atan2(dy, dx);
      this.sampleWave(other, angleOther, sample);

      const penetration = sample.r - dOther;
      if (penetration <= -12) continue;

      // Shockwave force lives in the shell band at the edge, NOT throughout the hollow interior cavity.
      // A supernova igniting inside another supernova's remnant expands freely with only light ambient drag.
      const shellBand = Math.max(24, other.shellThickness * 1.15);
      if (penetration > shellBand) {
        outDeltaVr[k] = -Math.max(0, src.vr[k]) * Math.min(0.08, simStep * 0.4);
        continue;
      }

      const nx = dx / dOther;
      const ny = dy / dOther;
      const align = nx * cosK + ny * sinK;
      if (align >= 0.35) continue;

      // Smoothly taper collision forces at the grazing edges of the contact zone to prevent sharp radial kinks.
      const alignWeight = CanvasKit.clamp01((0.35 - align) / 0.55);
      const headOn = Math.max(0.18, -align);
      const ramSrc = src.pressure[k] * srcLife * (Math.max(14, src.vr[k]) + 24);
      const ramOther = sample.pressure * otherLife * (Math.max(14, sample.vr) + 24);
      const yieldRatio = ramOther / Math.max(0.001, ramSrc + ramOther);

      if (penetration > 0) {
        // Taper force smoothly inside the shell band so collision happens cleanly at the edge
        const edgeWeight = (1 - Math.max(0, (penetration - shellBand * 0.5) / (shellBand * 0.5))) * alignWeight;
        const rawPush = penetration * (0.45 + 0.45 * yieldRatio) * Math.min(1, 0.4 + headOn * 0.7) * edgeWeight;
        const pushBack = Math.min(other.shellThickness * 0.55, rawPush);
        outDeltaR[k] = -Math.min(Math.max(0, rk - 12), pushBack);

        const closing = Math.max(0, src.vr[k] * headOn + sample.vr * headOn);
        const pressureDiff = (ramOther - ramSrc) / Math.max(0.001, ramSrc + ramOther);
        const recoilVr = pressureDiff > 0.08
          ? -Math.min(48, pressureDiff * 60 + closing * 0.18)
          : -closing * 0.12 * yieldRatio;

        outDeltaVr[k] = (recoilVr - src.vr[k]) * Math.min(1, 0.45 + simStep * 7) * edgeWeight;

        const impact = CanvasKit.clamp01((closing / 75) * 0.65 + (penetration / 18) * 0.5) * edgeWeight;
        outHeat[k] = impact;

        if (src.reflectedAmp[k] < 0.18 && impact > 0.22 && rk > 26) {
          src.reflectedR[k] = rk * 0.93;
          src.reflectedVr[k] = -(28 + closing * 0.38);
          src.reflectedAmp[k] = Math.min(1, 0.5 + impact * 0.5);
        }

        if (Math.random() < simStep * (1.2 + impact * 3.0) && srcT < 0.85 && otherT < 0.85) {
          const tx = -ny;
          const ty = nx;
          const dir = (cosK * tx + sinK * ty) >= 0 ? 1 : -1;
          const jetSpeed = 30 + Math.random() * 58 * (0.5 + impact);
          const clashRgb = CanvasKit.lerpRgb(src.coreRgb, other.rimRgb, 0.5);
          this.emitSpark(
            px,
            py,
            tx * dir * jetSpeed + (Math.random() - 0.5) * 20,
            ty * dir * jetSpeed + (Math.random() - 0.5) * 20,
            1.6 + Math.random() * 1.8,
            0.55 + Math.random() * 0.7,
            clashRgb,
          );
        }
      } else {
        const cushion = (12 + penetration) / 12;
        outDeltaVr[k] = -Math.max(0, src.vr[k]) * cushion * 0.22 * yieldRatio * headOn;
        outHeat[k] = cushion * 0.28;
      }
    }
  }

  protected applyWaveImpact(
    sn: Supernova,
    deltaR: Float32Array,
    deltaVr: Float32Array,
    heat: Float32Array,
  ): void {
    let maxR = 0;
    for (let k = 0; k < NODE_COUNT; k++) {
      if (deltaR[k] !== 0) {
        sn.r[k] = Math.max(8, sn.r[k] + deltaR[k]);
      }
      if (deltaVr[k] !== 0) {
        sn.vr[k] = Math.max(-75, sn.vr[k] + deltaVr[k]);
      }
      if (heat[k] > 0) {
        sn.compression[k] = Math.min(1, sn.compression[k] + heat[k] * 0.44);
        const prev = (k - 1 + NODE_COUNT) % NODE_COUNT;
        const next = (k + 1) % NODE_COUNT;
        const sideBoost = heat[k] * 0.055;
        sn.pressure[prev] = Math.min(sn.energy * 1.9, sn.pressure[prev] + sideBoost);
        sn.pressure[next] = Math.min(sn.energy * 1.9, sn.pressure[next] + sideBoost);
      }
      if (sn.r[k] > maxR) maxR = sn.r[k];
    }
    sn.maxNodeR = maxR;
  }

  protected coupleWavefront(sn: Supernova, simStep: number): void {
    const { rCopy, vrCopy, cCopy } = this;
    const tension = Math.min(0.42, simStep * 11);
    const visc = Math.min(0.38, simStep * 9);
    const heatDiff = Math.min(0.32, simStep * 8);

    for (let pass = 0; pass < 2; pass++) {
      rCopy.set(sn.r);
      vrCopy.set(sn.vr);
      cCopy.set(sn.compression);
      let maxR = 0;

      for (let k = 0; k < NODE_COUNT; k++) {
        const prev = (k - 1 + NODE_COUNT) % NODE_COUNT;
        const next = (k + 1) % NODE_COUNT;
        const avgR = 0.5 * (rCopy[prev] + rCopy[next]);
        const avgVr = 0.5 * (vrCopy[prev] + vrCopy[next]);
        const avgC = 0.5 * (cCopy[prev] + cCopy[next]);

        const lapR = avgR - rCopy[k];
        sn.vr[k] = vrCopy[k] + (avgVr - vrCopy[k]) * visc + lapR * Math.min(6, simStep * 24);
        sn.r[k] = Math.max(8, rCopy[k] + lapR * tension);
        sn.compression[k] = cCopy[k] + (avgC - cCopy[k]) * heatDiff;
        if (sn.r[k] > maxR) maxR = sn.r[k];
      }
      sn.maxNodeR = maxR;
    }
  }

  protected updateSparks(simStep: number): void {
    for (let i = this.sparks.length - 1; i >= 0; i--) {
      const sp = this.sparks[i];
      sp.age += simStep;
      if (sp.age >= sp.life) {
        this.sparks.splice(i, 1);
        continue;
      }
      sp.x += sp.vx * simStep;
      sp.y += sp.vy * simStep;
      const drag = Math.exp(-simStep * 1.45);
      sp.vx *= drag;
      sp.vy *= drag;
    }
  }
}

const animation = new SupernovaClashAnimation();

export function setup(api: CanvasSetupApi<SavedSupernovaState>): void {
  animation.setup(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function saveState(): SavedSupernovaState {
  return animation.saveState();
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
