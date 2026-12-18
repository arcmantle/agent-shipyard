// Quartermaster Canvas Animation Script (TypeScript)
// GPU-accelerated emerald-green Physarum slime mold simulation in WebGL2 inspired by
// Sebastian Lague's Slime Simulation: a compact colony starts in one area, sprouts
// thin branching veins that smell a diffusing food scent through their left/forward/right
// sensors, connects to each relocating food source, prunes old paths, and migrates on.

export const contextType: QuartermasterCanvasContextType = 'webgl2';

export const parameters: QuartermasterCanvasParameters = {
  speed: { type: 'number', label: 'Simulation Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  agentCount: { type: 'number', label: 'Agent Count', default: 120000, min: 10000, max: 300000, step: 10000 },
  resolutionScale: { type: 'number', label: 'Resolution Scale', default: 0.75, min: 0.35, max: 1, step: 0.05 },
  showAgents: { type: 'boolean', label: 'Show Live Agents', default: true },
  agentBrightness: { type: 'number', label: 'Agent Brightness', default: 1, min: 0.2, max: 2, step: 0.1 },
};

const MAX_SIM_WIDTH = 2560;
const MAX_SIM_HEIGHT = 1600;
const MIN_AGENT_COUNT = 10000;
const DEFAULT_AGENT_COUNT = 120000;
const MAX_AGENT_COUNT = 300000;
const MIN_RESOLUTION_SCALE = 0.35;
const DEFAULT_RESOLUTION_SCALE = 0.75;
const MAX_RESOLUTION_SCALE = 1.0;
const PREWARM_STEPS = 24;
const RESTORE_PREWARM_STEPS = 14;
const FOOD_BASE_HOLD_SECONDS = 14.0;
const FOOD_SECONDS_PER_DIST = 32.0;
const SIM_TIME_SCALE = 0.72;
const TARGET_FRAME_INTERVAL = 1 / 30;
const SAVED_AGENT_SAMPLES = 6144;
const STATE_READBACK_INTERVAL_MS = 4000;

interface SavedSlimeState {
  simW: number;
  simH: number;
  dpr: number;
  samplesB64: string;
}

// Pass 1: Agent sense (pheromone trail + food scent gradient), steer, and advance via Transform Feedback.
const UPDATE_VS = `#version 300 es
precision highp float;

layout(location = 0) in vec2 aPos;
layout(location = 1) in float aAngle;

uniform sampler2D uTrailMap;
uniform vec2 uSimSize;
uniform vec2 uPosOffset;
uniform float uDpr;
uniform float uDt;
uniform float uTime;
uniform vec2 uFoodPos;
uniform float uFoodStrength;

out vec2 vPos;
out float vAngle;

const float PI = 3.14159265359;
const float TAU = 6.28318530718;

// Hash function from Sebastian Lague's SlimeSim.compute (Schechter / Bridson)
uint hash(uint state) {
  state ^= 2747636419u;
  state *= 2654435769u;
  state ^= state >> 16u;
  state *= 2654435769u;
  state ^= state >> 16u;
  state *= 2654435769u;
  return state;
}

float scaleToRange01(uint state) {
  return float(state) / 4294967295.0;
}

// 4 bilinear taps cover the 3x3 neighborhood (12 fetches/agent instead of 27).
float sense(vec2 pos, float angle, float angleOffset, float sensorOffsetDst) {
  float sensorAngle = angle + angleOffset;
  vec2 sensorDir = vec2(cos(sensorAngle), sin(sensorAngle));
  vec2 sensorCenter = pos + sensorDir * sensorOffsetDst;
  vec2 maxCoord = uSimSize - vec2(1.0);

  vec2 uv00 = (clamp(sensorCenter + vec2(-0.5, -0.5), vec2(0.0), maxCoord) + 0.5) / uSimSize;
  vec2 uv10 = (clamp(sensorCenter + vec2(0.5, -0.5), vec2(0.0), maxCoord) + 0.5) / uSimSize;
  vec2 uv01 = (clamp(sensorCenter + vec2(-0.5, 0.5), vec2(0.0), maxCoord) + 0.5) / uSimSize;
  vec2 uv11 = (clamp(sensorCenter + vec2(0.5, 0.5), vec2(0.0), maxCoord) + 0.5) / uSimSize;

  return texture(uTrailMap, uv00).r
    + texture(uTrailMap, uv10).r
    + texture(uTrailMap, uv01).r
    + texture(uTrailMap, uv11).r;
}

void main() {
  vec2 pos = clamp(aPos + uPosOffset, vec2(0.0), uSimSize - vec2(1.0));
  float angle = aAngle;

  // Keep physical branch scale constant in CSS pixels regardless of window aspect/size.
  float resScale = max(0.35, uDpr);

  // Sebastian Lague C.asset physics: negative turnSpeed (-3) + wide 112-degree sensors
  // make a single-point colony fracture into an intricate branching emerald-green web.
  float moveSpeed = 36.0 * resScale;
  float turnSpeed = -3.0 * TAU;
  float sensorAngleRad = 112.0 * (PI / 180.0);
  float sensorOffsetDst = 24.0 * resScale;

  uint seed = uint(max(0.0, pos.y) * uSimSize.x + max(0.0, pos.x))
    + hash(uint(gl_VertexID) + uint(mod(uTime, 100.0) * 100000.0));
  uint rnd = hash(seed);

  float weightForward = sense(pos, angle, 0.0, sensorOffsetDst);
  float weightLeft = sense(pos, angle, sensorAngleRad, sensorOffsetDst);
  float weightRight = sense(pos, angle, -sensorAngleRad, sensorOffsetDst);

  float randomSteerStrength = scaleToRange01(rnd);

  if (weightForward > weightLeft && weightForward > weightRight) {
    // Continue straight along the strongest trail.
  } else if (weightForward < weightLeft && weightForward < weightRight) {
    angle += (randomSteerStrength - 0.5) * 2.0 * turnSpeed * uDt;
  } else if (weightRight > weightLeft) {
    angle -= randomSteerStrength * turnSpeed * uDt;
  } else if (weightLeft > weightRight) {
    angle += randomSteerStrength * turnSpeed * uDt;
  }

  // Gentle chemotactic steering toward the relocating food source pulls the branching
  // emerald web smoothly across the canvas without collapsing its lacy structure.
  vec2 foodWorld = uFoodPos * uSimSize;
  vec2 toFood = foodWorld - pos;
  float foodDist = length(toFood);
  float rimRadius = 56.0 * resScale;
  if (uFoodStrength > 0.02 && foodDist > rimRadius) {
    float towardAngle = atan(toFood.y, toFood.x);
    float diff = mod(towardAngle - angle + PI * 3.0, TAU) - PI;
    angle += clamp(diff, -1.0, 1.0) * 0.75 * uFoodStrength * uDt;
  } else if (uFoodStrength > 0.02 && foodDist <= rimRadius && foodDist > 1.0) {
    // Soft outward release right inside the food rim prevents a solid clump.
    float awayAngle = atan(toFood.y, toFood.x) + PI;
    float push = (1.0 - foodDist / rimRadius) * 0.9 * uFoodStrength;
    float diff = mod(awayAngle - angle + PI * 3.0, TAU) - PI;
    angle += clamp(diff, -1.0, 1.0) * push * uDt;
  }

  vec2 dir = vec2(cos(angle), sin(angle));
  vec2 newPos = pos + dir * moveSpeed * uDt;

  // Clamp to boundaries and pick a fresh random direction on collision (Sebastian Lague rule).
  if (newPos.x < 0.0 || newPos.x >= uSimSize.x || newPos.y < 0.0 || newPos.y >= uSimSize.y) {
    rnd = hash(rnd);
    angle = scaleToRange01(rnd) * TAU;
    newPos = clamp(newPos, vec2(0.0), uSimSize - vec2(1.0));
  }

  vPos = newPos;
  vAngle = mod(angle + TAU, TAU);
  gl_Position = vec4(0.0, 0.0, 0.0, 1.0);
}
`;

const DUMMY_FS = `#version 300 es
precision highp float;
out vec4 outColor;
void main() {
  outColor = vec4(0.0);
}
`;

// Pass 2: Deposit agent pheromone trails into the trail FBO using additive blending.
const DEPOSIT_VS = `#version 300 es
precision highp float;

layout(location = 0) in vec2 aPos;

uniform vec2 uSimSize;
uniform vec2 uPosOffset;

void main() {
  vec2 pos = clamp(aPos + uPosOffset, vec2(0.0), uSimSize - vec2(1.0));
  vec2 ndc = ((pos + 0.5) / uSimSize) * 2.0 - 1.0;
  gl_Position = vec4(ndc, 0.0, 1.0);
  gl_PointSize = 1.0;
}
`;

const DEPOSIT_FS = `#version 300 es
precision highp float;

uniform float uDepositAmount;

out vec4 outColor;

void main() {
  outColor = vec4(uDepositAmount, 0.0, 0.0, 1.0);
}
`;

// Fullscreen quad vertex shader shared by diffuse, blit, and display passes.
const QUAD_VS = `#version 300 es
layout(location = 0) in vec2 aQuadPos;
out vec2 vUv;
void main() {
  vUv = aQuadPos * 0.5 + 0.5;
  gl_Position = vec4(aQuadPos, 0.0, 1.0);
}
`;

// Pass 3: Tight 3x3 diffusion + steady decay so abandoned branches behind the colony prune away.
const DIFFUSE_FS = `#version 300 es
precision highp float;

in vec2 vUv;

uniform sampler2D uTrailMap;
uniform vec2 uSimSize;
uniform float uDt;
uniform float uDiffuseRate;
uniform float uDecayRate;
uniform float uDitherDecay;
uniform float uTime;

out vec4 outColor;

float hash21(vec2 p) {
  p = fract(p * vec2(123.34, 456.21));
  p += dot(p, p + 45.32);
  return fract(p.x * p.y);
}

void main() {
  vec2 halfTexel = 0.5 / uSimSize;
  float original = min(1.0, texture(uTrailMap, vUv).r);

  // 4 bilinear taps approximate the 3x3 diffusion kernel in half the texture reads.
  float sum = min(1.0, texture(uTrailMap, vUv + vec2(-halfTexel.x, -halfTexel.y)).r)
    + min(1.0, texture(uTrailMap, vUv + vec2(halfTexel.x, -halfTexel.y)).r)
    + min(1.0, texture(uTrailMap, vUv + vec2(-halfTexel.x, halfTexel.y)).r)
    + min(1.0, texture(uTrailMap, vUv + vec2(halfTexel.x, halfTexel.y)).r);

  float blurred = sum * 0.25;
  float diffuseWeight = clamp(uDiffuseRate * uDt, 0.0, 1.0);
  float mixedTrail = mix(original, blurred, diffuseWeight);

  float decayStep = uDecayRate * uDt;
  if (uDitherDecay > 0.5) {
    float jitter = (hash21(gl_FragCoord.xy + fract(uTime * 17.3) * 100.0) - 0.5) / 255.0;
    mixedTrail = max(0.0, mixedTrail - decayStep + jitter);
  } else {
    mixedTrail = max(0.0, mixedTrail - decayStep);
  }

  outColor = vec4(mixedTrail, 0.0, 0.0, 1.0);
}
`;

// Center-anchored 1:1 pixel blit preserves exact slime geometry without stretching on resize.
const BLIT_FS = `#version 300 es
precision highp float;
uniform sampler2D uSource;
uniform vec2 uOldSize;
uniform vec2 uNewSize;
out vec4 outColor;
void main() {
  vec2 oldPx = gl_FragCoord.xy - 0.5 * (uNewSize - uOldSize);
  if (oldPx.x < 0.0 || oldPx.x >= uOldSize.x || oldPx.y < 0.0 || oldPx.y >= uOldSize.y) {
    outColor = vec4(0.0);
  } else {
    outColor = texture(uSource, oldPx / uOldSize);
  }
}
`;

// Pass 4: Color-grade the trail map with HDR exponential tonemapping (no flat clipping)
// plus a microscopic organic nutrient flake that erodes naturally as the slime feeds.
const DISPLAY_FS = `#version 300 es
precision highp float;

in vec2 vUv;

uniform sampler2D uTrailMap;
uniform vec2 uSimSize;
uniform float uDpr;
uniform float uIsDark;
uniform vec2 uFoodPos;
uniform float uFoodEnergy;
uniform float uTime;
uniform vec3 uSlimeDeep;
uniform vec3 uSlimeMid;
uniform vec3 uSlimeCore;

out vec4 outColor;

float hash21(vec2 p) {
  p = fract(p * vec2(127.1, 311.7));
  p += dot(p, p + 34.53);
  return fract(p.x * p.y);
}

float vnoise(vec2 p) {
  vec2 i = floor(p);
  vec2 f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  float a = hash21(i);
  float b = hash21(i + vec2(1.0, 0.0));
  float c = hash21(i + vec2(0.0, 1.0));
  float d = hash21(i + vec2(1.0, 1.0));
  return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float fbm2(vec2 p) {
  float v = 0.0;
  float amp = 0.55;
  mat2 rot = mat2(0.8, -0.6, 0.6, 0.8);
  for (int i = 0; i < 3; i++) {
    v += amp * vnoise(p);
    p = rot * p * 2.08 + vec2(4.3, 1.9);
    amp *= 0.5;
  }
  return v;
}

void main() {
  float trail = clamp(texture(uTrailMap, vUv).r, 0.0, 1.0);

  // Exponential HDR tonemap preserves fine internal contrast across dense and thin veins.
  float shaped = max(0.0, trail - 0.03) / 0.97;
  float intensity = 1.0 - exp(-pow(shaped, 1.15) * 3.4);

  // Microscopic organic nutrient flake (oat-grain / spore cluster) with fibrous internal
  // texture, asymmetric micro-crumbs, dark-field rim sheen, and feeding erosion.
  float foodMask = 0.0;
  float foodTex = 0.0;
  float foodRim = 0.0;
  float scentWisp = 0.0;
  float foodTint = 0.0;

  if (uFoodEnergy > 0.01) {
    vec2 dPx = (vUv - uFoodPos) * uSimSize;
    float unitPx = max(0.35, uDpr);
    float maxBound = 46.0 * unitPx;
    float dist2 = dot(dPx, dPx);

    if (dist2 < maxBound * maxBound) {
      // Unique deterministic orientation & shape seed per food location.
      float seed = fract(sin(dot(uFoodPos, vec2(91.7, 217.3))) * 43758.5453) * 6.2831853;
      float cs = cos(seed);
      float sn = sin(seed);
      vec2 lp = mat2(cs, -sn, sn, cs) * (dPx / unitPx);

      float energy = clamp(uFoodEnergy, 0.0, 1.0);
      float aa = 0.85 / unitPx;

      // Slight organic elongation + smooth harmonic & FBM contour distortion.
      vec2 grainCoord = vec2(lp.x * 0.82, lp.y * 1.14);
      float grainDist = length(grainCoord);
      float ang = atan(grainCoord.y, grainCoord.x);
      float lobes = 0.19 * sin(ang * 3.0 + seed)
        + 0.13 * cos(ang * 5.0 - seed * 1.7)
        + 0.07 * sin(ang * 7.0 + seed * 2.3);
      float edgeNoise = fbm2(lp * 0.24 + vec2(seed * 2.1, -seed * 1.3));
      float fineNoise = fbm2(lp * 0.62 - vec2(seed, seed * 1.9));

      // Outer boundary erodes inward along noisy pockets as the slime consumes it.
      float baseRadius = (7.2 + 4.4 * energy) * (1.0 + lobes);
      float erosion = (1.0 - energy) * 3.6 * (0.4 + edgeNoise);
      float mainSdf = grainDist - (baseRadius + (edgeNoise - 0.5) * 3.4 - erosion);

      float mainFill = 1.0 - smoothstep(-aa * 1.4, aa * 1.6, mainSdf);
      float mainRim = (1.0 - smoothstep(0.0, 2.2, abs(mainSdf))) * smoothstep(0.2, 0.85, energy);

      // Irregular broken nutrient crumbs scattered asymmetrically near the flake.
      float crumbFill = 0.0;
      float crumbRim = 0.0;
      for (int i = 0; i < 5; i++) {
        float fi = float(i);
        float ca = seed * 1.3 + fi * 2.399963 + 0.35 * sin(fi * 3.1 + seed);
        float cr = (9.5 + hash21(vec2(fi + 1.7, seed)) * 9.5) * (0.75 + 0.3 * energy);
        vec2 cPos = vec2(cos(ca), sin(ca)) * cr;
        vec2 cd = lp - cPos;
        float cAng = atan(cd.y, cd.x);
        float cRadius = (1.15 + hash21(vec2(seed, fi + 4.2)) * 1.75) * (0.45 + 0.55 * energy);
        float cWarp = 1.0 + 0.28 * sin(cAng * 3.0 + fi * 2.1 + seed);
        float cSdf = length(cd) - cRadius * cWarp;
        crumbFill = max(crumbFill, 1.0 - smoothstep(-aa, aa * 1.3, cSdf));
        crumbRim = max(crumbRim, 1.0 - smoothstep(0.0, 1.3, abs(cSdf)));
      }

      foodMask = max(mainFill, crumbFill * 0.88) * smoothstep(0.02, 0.16, energy);
      foodRim = max(mainRim, crumbRim * 0.72) * smoothstep(0.02, 0.18, energy);

      // Fibrous cellular interior shading (crevices + luminous starch pockets).
      float fiber = fbm2(vec2(lp.x * 0.38, lp.y * 0.85) + vec2(edgeNoise * 1.6, fineNoise * 1.2));
      float centerDepth = clamp(1.0 - grainDist / max(1.0, baseRadius), 0.0, 1.0);
      foodTex = clamp(fiber * 0.65 + fineNoise * 0.35 + centerDepth * 0.22, 0.0, 1.0);

      // Subtle noise-warped diffusing chemical scent wisps around the flake (non-circular).
      float rawDist = length(lp);
      float wispNoise = fbm2(lp * 0.11 - vec2(uTime * 0.16, -uTime * 0.11) + seed);
      float radialFade = exp(-(rawDist * rawDist) / (26.0 * 26.0)) * smoothstep(4.0, 11.0, rawDist);
      float ripple = 0.5 + 0.5 * sin(rawDist * 0.42 - uTime * 1.6 + wispNoise * 4.5);
      scentWisp = radialFade * smoothstep(0.45, 0.92, wispNoise * 0.7 + ripple * 0.45) * 0.22 * energy;

      // Warm nutrient absorption tint on nearby slime tendrils.
      foodTint = exp(-(rawDist * rawDist) / (22.0 * 22.0)) * 0.32 * energy;
    }
  }

  float combinedAlpha = max(intensity, max(foodMask, scentWisp));
  if (combinedAlpha < 0.008) {
    outColor = vec4(0.0);
    return;
  }

  vec3 col = vec3(0.0);
  float alpha = 0.0;
  if (uIsDark > 0.5) {
    // Dark-field organic oat-flake palette: warm umber crevices -> golden starch -> pale chartreuse rim.
    vec3 grainShadow = vec3(0.48, 0.32, 0.08);
    vec3 grainBody = vec3(0.92, 0.74, 0.32);
    vec3 grainHighlight = vec3(1.0, 0.94, 0.68);
    vec3 wispGold = vec3(0.76, 0.92, 0.36);

    float mid = smoothstep(0.03, 0.62, intensity);
    float core = smoothstep(0.72, 1.0, intensity);
    vec3 slimeCol = mix(uSlimeDeep, uSlimeMid, mid);
    slimeCol = mix(slimeCol, uSlimeCore, core * 0.42);
    slimeCol = mix(slimeCol, grainBody, foodTint * 0.6);
    float slimeAlpha = clamp(intensity * 0.78, 0.0, 0.78);

    vec3 grainCol = mix(grainShadow, grainBody, smoothstep(0.22, 0.78, foodTex));
    grainCol = mix(grainCol, grainHighlight, clamp(foodRim * 0.75 + smoothstep(0.72, 0.98, foodTex) * 0.45, 0.0, 1.0));
    float foodAlpha = clamp(foodMask * 0.94 + scentWisp * 0.65, 0.0, 0.95);
    vec3 foodFinalCol = mix(wispGold, grainCol, clamp(foodMask / max(0.001, foodAlpha), 0.0, 1.0));

    alpha = clamp(slimeAlpha + foodAlpha * (1.0 - slimeAlpha * 0.65), 0.0, 0.96);
    col = mix(slimeCol, foodFinalCol, clamp(foodAlpha / max(0.001, alpha), 0.0, 1.0));
  } else {
    vec3 grainShadow = vec3(0.46, 0.28, 0.04);
    vec3 grainBody = vec3(0.80, 0.54, 0.12);
    vec3 grainRim = vec3(0.38, 0.22, 0.02);

    float core = smoothstep(0.5, 1.0, intensity);
    vec3 slimeCol = mix(uSlimeMid, uSlimeDeep, core * 0.65);
    float slimeAlpha = clamp(intensity * 0.52, 0.0, 0.52);

    vec3 grainCol = mix(grainShadow, grainBody, smoothstep(0.2, 0.8, foodTex));
    grainCol = mix(grainCol, grainRim, clamp(foodRim * 0.55, 0.0, 1.0));
    float foodAlpha = clamp(foodMask * 0.86 + scentWisp * 0.35, 0.0, 0.88);

    alpha = clamp(slimeAlpha + foodAlpha * (1.0 - slimeAlpha * 0.65), 0.0, 0.88);
    col = mix(slimeCol, grainCol, clamp(foodAlpha / max(0.001, alpha), 0.0, 1.0));
  }

  col = clamp(col, 0.0, 1.0);
  outColor = vec4(col * alpha, alpha);
}
`;

// Pass 5: Crisp 1-physical-pixel live agent shimmer (inspired by Sebastian Lague's DrawAgentMap)
// overlays microscopic razor-sharp detail onto the subtle glowing trails.
const AGENT_DRAW_FS = `#version 300 es
precision highp float;

uniform vec3 uAgentColor;
uniform float uAgentAlpha;

out vec4 outColor;

void main() {
  float a = uAgentAlpha;
  outColor = vec4(uAgentColor * a, a);
}
`;

interface TrailTarget {
  tex: WebGLTexture;
  fbo: WebGLFramebuffer;
}

interface FoodSlotState {
  slot: number;
  elapsed: number;
  duration: number;
  travel: number;
}

type ShaderProgram = CanvasKit.ShaderProgram;
type FullscreenQuad = CanvasKit.FullscreenQuad;

type TrailFormat = 'r16f' | 'rgba16f' | 'r8' | 'rgba8';

class TrailPingPong {
  public static create(
    gl: WebGL2RenderingContext,
    width: number,
    height: number,
  ): TrailPingPong | null {
    gl.getExtension('EXT_float_blend');
    gl.getExtension('OES_texture_half_float_linear');
    const hasFloatRender = Boolean(
      gl.getExtension('EXT_color_buffer_half_float')
      || gl.getExtension('EXT_color_buffer_float'),
    );

    const candidates: readonly TrailFormat[] = hasFloatRender
      ? ['r16f', 'rgba16f', 'r8', 'rgba8']
      : ['r8', 'rgba8'];

    for (const format of candidates) {
      const targetA = TrailPingPong.createTarget(gl, width, height, format);
      const targetB = targetA ? TrailPingPong.createTarget(gl, width, height, format) : null;
      if (targetA && targetB) {
        return new TrailPingPong(gl, [targetA, targetB], format, width, height);
      }
      TrailPingPong.deleteTarget(gl, targetA);
      TrailPingPong.deleteTarget(gl, targetB);
    }

    return null;
  }

  protected static createTarget(
    gl: WebGL2RenderingContext,
    width: number,
    height: number,
    format: TrailFormat,
  ): TrailTarget | null {
    const tex = gl.createTexture();
    const fbo = gl.createFramebuffer();
    if (!tex || !fbo) {
      if (tex) gl.deleteTexture(tex);
      if (fbo) gl.deleteFramebuffer(fbo);
      return null;
    }

    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);

    if (format === 'r16f') {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.R16F, width, height, 0, gl.RED, gl.HALF_FLOAT, null);
    } else if (format === 'rgba16f') {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA16F, width, height, 0, gl.RGBA, gl.HALF_FLOAT, null);
    } else if (format === 'r8') {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, width, height, 0, gl.RED, gl.UNSIGNED_BYTE, null);
    } else {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, width, height, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
    }

    gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
    const status = gl.checkFramebufferStatus(gl.FRAMEBUFFER);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    gl.bindTexture(gl.TEXTURE_2D, null);

    if (status !== gl.FRAMEBUFFER_COMPLETE) {
      gl.deleteFramebuffer(fbo);
      gl.deleteTexture(tex);
      return null;
    }

    gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
    gl.viewport(0, 0, width, height);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);

    return { tex, fbo };
  }

  protected static deleteTarget(gl: WebGL2RenderingContext, target: TrailTarget | null): void {
    if (!target || gl.isContextLost()) return;
    gl.deleteFramebuffer(target.fbo);
    gl.deleteTexture(target.tex);
  }

  constructor(
    gl: WebGL2RenderingContext,
    targets: [TrailTarget, TrailTarget],
    format: TrailFormat,
    width: number,
    height: number,
  ) {
    this.gl = gl;
    this.targets = targets;
    this.format = format;
    this.useHalfFloat = format === 'r16f' || format === 'rgba16f';
    this.width = width;
    this.height = height;
    this.ping = 0;
  }

  public readonly format: TrailFormat;
  public readonly useHalfFloat: boolean;
  public width: number;
  public height: number;
  protected gl: WebGL2RenderingContext;
  protected targets: [TrailTarget, TrailTarget];
  protected ping: number;

  public get currentTex(): WebGLTexture {
    return this.targets[this.ping].tex;
  }

  public get currentFbo(): WebGLFramebuffer {
    return this.targets[this.ping].fbo;
  }

  public get nextFbo(): WebGLFramebuffer {
    return this.targets[1 - this.ping].fbo;
  }

  public swap(): void {
    this.ping = 1 - this.ping;
  }

  public resize(
    newW: number,
    newH: number,
    blitProgram: ShaderProgram,
    quad: FullscreenQuad,
  ): boolean {
    const nextA = TrailPingPong.createTarget(this.gl, newW, newH, this.format);
    const nextB = nextA ? TrailPingPong.createTarget(this.gl, newW, newH, this.format) : null;
    if (!nextA || !nextB) {
      TrailPingPong.deleteTarget(this.gl, nextA);
      TrailPingPong.deleteTarget(this.gl, nextB);
      return false;
    }

    this.gl.bindFramebuffer(this.gl.FRAMEBUFFER, nextA.fbo);
    this.gl.viewport(0, 0, newW, newH);
    blitProgram.use();
    this.gl.activeTexture(this.gl.TEXTURE0);
    this.gl.bindTexture(this.gl.TEXTURE_2D, this.currentTex);
    blitProgram.set1i('uSource', 0);
    blitProgram.set2f('uOldSize', this.width, this.height);
    blitProgram.set2f('uNewSize', newW, newH);
    quad.draw();
    this.gl.bindTexture(this.gl.TEXTURE_2D, null);
    this.gl.bindFramebuffer(this.gl.FRAMEBUFFER, null);

    TrailPingPong.deleteTarget(this.gl, this.targets[0]);
    TrailPingPong.deleteTarget(this.gl, this.targets[1]);

    this.targets = [nextA, nextB];
    this.width = newW;
    this.height = newH;
    this.ping = 0;
    return true;
  }

  public dispose(): void {
    TrailPingPong.deleteTarget(this.gl, this.targets[0]);
    TrailPingPong.deleteTarget(this.gl, this.targets[1]);
  }
}

class AgentPingPong {
  public static create(
    gl: WebGL2RenderingContext,
    initialData: Float32Array,
  ): AgentPingPong | null {
    const tf = gl.createTransformFeedback();
    const buf0 = gl.createBuffer();
    const buf1 = gl.createBuffer();
    if (!tf || !buf0 || !buf1) {
      if (tf) gl.deleteTransformFeedback(tf);
      if (buf0) gl.deleteBuffer(buf0);
      if (buf1) gl.deleteBuffer(buf1);
      return null;
    }

    gl.bindBuffer(gl.ARRAY_BUFFER, buf0);
    gl.bufferData(gl.ARRAY_BUFFER, initialData, gl.DYNAMIC_COPY);
    gl.bindBuffer(gl.ARRAY_BUFFER, buf1);
    gl.bufferData(gl.ARRAY_BUFFER, initialData.byteLength, gl.DYNAMIC_COPY);
    gl.bindBuffer(gl.ARRAY_BUFFER, null);

    const vao0 = AgentPingPong.createVao(gl, buf0);
    const vao1 = AgentPingPong.createVao(gl, buf1);
    if (!vao0 || !vao1) {
      if (vao0) gl.deleteVertexArray(vao0);
      if (vao1) gl.deleteVertexArray(vao1);
      gl.deleteBuffer(buf0);
      gl.deleteBuffer(buf1);
      gl.deleteTransformFeedback(tf);
      return null;
    }

    return new AgentPingPong(gl, [buf0, buf1], [vao0, vao1], tf, Math.floor(initialData.length / 3));
  }

  protected static createVao(
    gl: WebGL2RenderingContext,
    buf: WebGLBuffer,
  ): WebGLVertexArrayObject | null {
    const vao = gl.createVertexArray();
    if (!vao) return null;
    gl.bindVertexArray(vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, buf);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 12, 0);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 1, gl.FLOAT, false, 12, 8);
    gl.bindVertexArray(null);
    gl.bindBuffer(gl.ARRAY_BUFFER, null);
    return vao;
  }

  constructor(
    gl: WebGL2RenderingContext,
    buffers: [WebGLBuffer, WebGLBuffer],
    vaos: [WebGLVertexArrayObject, WebGLVertexArrayObject],
    transformFeedback: WebGLTransformFeedback,
    count: number,
  ) {
    this.gl = gl;
    this.buffers = buffers;
    this.vaos = vaos;
    this.transformFeedback = transformFeedback;
    this.count = count;
    this.ping = 0;
  }

  public readonly transformFeedback: WebGLTransformFeedback;
  public readonly count: number;
  protected gl: WebGL2RenderingContext;
  protected buffers: [WebGLBuffer, WebGLBuffer];
  protected vaos: [WebGLVertexArrayObject, WebGLVertexArrayObject];
  protected ping: number;

  public get currentVao(): WebGLVertexArrayObject {
    return this.vaos[this.ping];
  }

  public get currentBuffer(): WebGLBuffer {
    return this.buffers[this.ping];
  }

  public get nextVao(): WebGLVertexArrayObject {
    return this.vaos[1 - this.ping];
  }

  public get nextBuffer(): WebGLBuffer {
    return this.buffers[1 - this.ping];
  }

  public swap(): void {
    this.ping = 1 - this.ping;
  }

  public readSample(out: Float32Array): number {
    const floatsToRead = Math.min(out.length, this.count * 3);
    this.gl.bindBuffer(this.gl.ARRAY_BUFFER, this.currentBuffer);
    this.gl.getBufferSubData(this.gl.ARRAY_BUFFER, 0, out, 0, floatsToRead);
    this.gl.bindBuffer(this.gl.ARRAY_BUFFER, null);
    return Math.floor(floatsToRead / 3);
  }

  public dispose(): void {
    if (this.gl.isContextLost()) return;
    for (let i = 0; i < 2; i++) {
      this.gl.deleteBuffer(this.buffers[i]);
      this.gl.deleteVertexArray(this.vaos[i]);
    }
    this.gl.deleteTransformFeedback(this.transformFeedback);
  }
}

class FoodScheduler {
  public static positionForSlot(slot: number): [number, number] {
    const tx = 0.16 + ((((slot * 0.61803398875 + 0.27) % 1) + 1) % 1) * 0.68;
    const ty = 0.18 + ((((slot * 0.38196601125 + 0.61) % 1) + 1) % 1) * 0.64;
    return [tx, ty];
  }

  // Compute travel + feeding duration for a food slot based on aspect-corrected distance from the prior slot.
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

  // Returns [u, v, energy] for the active food source; farther jumps last longer so the slime catches up.
  public current(time: number, aspect: number): [number, number, number] {
    const { slot, elapsed, duration, travel } = this.resolveSlot(time, aspect);
    const [tx, ty] = FoodScheduler.positionForSlot(slot);
    const bloomIn = Math.min(1, elapsed / 1.4);
    const fadeOut = Math.min(1, (duration - elapsed) / 2.2);
    // Keep food at full size while the colony travels to it, then deplete smoothly while feeding.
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

  // Sebastian Lague C.asset SpawnMode.Point: start from a single living point so the
  // colony blooms outward into thin branching emerald webs and crawls toward each food source.
  public static buildInitial(
    w: number,
    h: number,
    time: number,
    food: FoodScheduler,
    agentCount: number,
  ): Float32Array {
    const rand = CanvasKit.createRng(314159265);
    const data = new Float32Array(agentCount * 3);
    const aspect = w / Math.max(1, h);
    const originSlot = food.resolveSlot(time, aspect).slot - 1;
    const [ox, oy] = FoodScheduler.positionForSlot(originSlot);
    const cx = ox * w;
    const cy = oy * h;

    for (let i = 0; i < agentCount; i++) {
      const base = i * 3;
      data[base] = cx;
      data[base + 1] = cy;
      data[base + 2] = rand() * Math.PI * 2;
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
    const data = new Float32Array(agentCount * 3);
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

      // Exact placement for original samples; subtle micro-jitter for replicas.
      const isReplica = i >= sampleCount;
      const jx = isReplica ? (rand() - 0.5) * 3.0 : 0;
      const jy = isReplica ? (rand() - 0.5) * 3.0 : 0;
      const ja = isReplica ? (rand() - 0.5) * 0.14 : 0;

      const base = i * 3;
      data[base] = Math.min(w - 1, Math.max(0, rawX + jx));
      data[base + 1] = Math.min(h - 1, Math.max(0, rawY + jy));
      data[base + 2] = ((rawAngle + ja) % tau + tau) % tau;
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
      const src = i * 3;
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

interface PendingReadbackMeta {
  sampleCount: number;
  simW: number;
  simH: number;
  dpr: number;
  offsetX: number;
  offsetY: number;
}

class AsyncAgentReadback {
  public static create(gl: WebGL2RenderingContext): AsyncAgentReadback | null {
    const stagingBuffer = gl.createBuffer();
    if (!stagingBuffer) return null;
    gl.bindBuffer(gl.COPY_WRITE_BUFFER, stagingBuffer);
    gl.bufferData(gl.COPY_WRITE_BUFFER, SAVED_AGENT_SAMPLES * 3 * 4, gl.STREAM_READ);
    gl.bindBuffer(gl.COPY_WRITE_BUFFER, null);
    return new AsyncAgentReadback(gl, stagingBuffer);
  }

  constructor(gl: WebGL2RenderingContext, stagingBuffer: WebGLBuffer) {
    this.gl = gl;
    this.stagingBuffer = stagingBuffer;
    this.sync = null;
    this.pendingMeta = null;
  }

  protected gl: WebGL2RenderingContext;
  protected stagingBuffer: WebGLBuffer;
  protected sync: WebGLSync | null;
  protected pendingMeta: PendingReadbackMeta | null;

  public get isPending(): boolean {
    return this.sync !== null;
  }

  public begin(
    sourceBuffer: WebGLBuffer,
    agentCount: number,
    simW: number,
    simH: number,
    dpr: number,
    offsetX: number,
    offsetY: number,
  ): void {
    if (this.sync || this.gl.isContextLost()) return;
    const sampleCount = Math.min(SAVED_AGENT_SAMPLES, agentCount);
    if (sampleCount <= 0) return;

    const byteLength = sampleCount * 3 * 4;
    this.gl.bindBuffer(this.gl.COPY_READ_BUFFER, sourceBuffer);
    this.gl.bindBuffer(this.gl.COPY_WRITE_BUFFER, this.stagingBuffer);
    this.gl.copyBufferSubData(this.gl.COPY_READ_BUFFER, this.gl.COPY_WRITE_BUFFER, 0, 0, byteLength);
    this.gl.bindBuffer(this.gl.COPY_READ_BUFFER, null);
    this.gl.bindBuffer(this.gl.COPY_WRITE_BUFFER, null);

    const fence = this.gl.fenceSync(this.gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
    if (!fence) return;

    this.sync = fence;
    this.pendingMeta = { sampleCount, simW, simH, dpr, offsetX, offsetY };
  }

  public poll(out: Float32Array, packBytes: Uint8Array): SavedSlimeState | null {
    if (!this.sync || !this.pendingMeta || this.gl.isContextLost()) return null;

    const status = this.gl.clientWaitSync(this.sync, 0, 0);
    if (status === this.gl.TIMEOUT_EXPIRED) {
      return null;
    }

    const meta = this.pendingMeta;
    this.gl.deleteSync(this.sync);
    this.sync = null;
    this.pendingMeta = null;

    if (status === this.gl.WAIT_FAILED) {
      return null;
    }

    try {
      this.gl.bindBuffer(this.gl.COPY_WRITE_BUFFER, this.stagingBuffer);
      this.gl.getBufferSubData(this.gl.COPY_WRITE_BUFFER, 0, out, 0, meta.sampleCount * 3);
      this.gl.bindBuffer(this.gl.COPY_WRITE_BUFFER, null);

      return AgentStateCodec.pack(
        out,
        meta.sampleCount,
        meta.simW,
        meta.simH,
        meta.dpr,
        meta.offsetX,
        meta.offsetY,
        packBytes,
      );
    } catch {
      try {
        this.gl.bindBuffer(this.gl.COPY_WRITE_BUFFER, null);
      } catch {
        // Ignore bind cleanup errors on lost context.
      }
      return null;
    }
  }

  public dispose(): void {
    if (this.gl.isContextLost()) {
      this.sync = null;
      this.pendingMeta = null;
      return;
    }
    if (this.sync) {
      this.gl.deleteSync(this.sync);
      this.sync = null;
    }
    this.pendingMeta = null;
    this.gl.deleteBuffer(this.stagingBuffer);
  }
}

class SlimeEngine {
  public static computeSimSize(
    width: number,
    height: number,
    dpr: number,
    resolutionScale: number,
  ): [number, number] {
    const safeDpr = Math.min(2, Math.max(1, dpr || 1));
    const safeScale = SlimeEngine.clampResolutionScale(resolutionScale);
    const physW = Math.max(1, width * safeDpr * safeScale);
    const physH = Math.max(1, height * safeDpr * safeScale);
    const scaleCap = Math.min(1, MAX_SIM_WIDTH / physW, MAX_SIM_HEIGHT / physH);
    return [
      Math.max(128, Math.round(physW * scaleCap)),
      Math.max(128, Math.round(physH * scaleCap)),
    ];
  }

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
    this.food = new FoodScheduler();
    this.palette = new SlimePalette();
    this.sampleReadbackBuf = new Float32Array(SAVED_AGENT_SAMPLES * 3);
    this.samplePackBytes = new Uint8Array(SAVED_AGENT_SAMPLES * 4);
    this.glCanvas = null;
    this.gl = null;
    this.ownsGlContext = false;
    this.updateProg = null;
    this.depositProg = null;
    this.diffuseProg = null;
    this.blitProg = null;
    this.displayProg = null;
    this.agentDrawProg = null;
    this.quad = null;
    this.agents = null;
    this.trails = null;
    this.readback = null;
    this.agentCount = DEFAULT_AGENT_COUNT;
    this.resolutionScale = DEFAULT_RESOLUTION_SCALE;
    this.simW = 0;
    this.simH = 0;
    this.currentDpr = 1;
    this.effectiveDpr = DEFAULT_RESOLUTION_SCALE;
    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
    this.failedResizeKey = '';
    this.glFailed = false;
    this.glRetries = 0;
    this.glRetryAfter = 0;
    this.stableFrames = 0;
    this.frameAccum = 0;
    this.hasRenderedFrame = false;
    this.lastModeKey = '';
    this.simTime = 0;
    this.pendingSavedState = null;
    this.cachedSavedState = null;
    this.lastReadbackAt = -Infinity;
  }

  protected food: FoodScheduler;
  protected palette: SlimePalette;
  protected sampleReadbackBuf: Float32Array;
  protected samplePackBytes: Uint8Array;
  protected glCanvas: OffscreenCanvas | HTMLCanvasElement | null;
  protected gl: WebGL2RenderingContext | null;
  protected ownsGlContext: boolean;
  protected updateProg: ShaderProgram | null;
  protected depositProg: ShaderProgram | null;
  protected diffuseProg: ShaderProgram | null;
  protected blitProg: ShaderProgram | null;
  protected displayProg: ShaderProgram | null;
  protected agentDrawProg: ShaderProgram | null;
  protected quad: FullscreenQuad | null;
  protected agents: AgentPingPong | null;
  protected trails: TrailPingPong | null;
  protected readback: AsyncAgentReadback | null;
  protected agentCount: number;
  protected resolutionScale: number;
  protected simW: number;
  protected simH: number;
  protected currentDpr: number;
  protected effectiveDpr: number;
  protected pendingPosOffsetX: number;
  protected pendingPosOffsetY: number;
  protected failedResizeKey: string;
  protected glFailed: boolean;
  protected glRetries: number;
  protected glRetryAfter: number;
  protected stableFrames: number;
  protected frameAccum: number;
  protected hasRenderedFrame: boolean;
  protected lastModeKey: string;
  protected simTime: number;
  protected pendingSavedState: SavedSlimeState | null;
  protected cachedSavedState: SavedSlimeState | null;
  protected lastReadbackAt: number;

  public setup(api: QuartermasterCanvasSetupApi<SavedSlimeState>): void {
    this.simTime = api.time;
    this.agentCount = SlimeEngine.clampAgentCount(api.params.agentCount);
    this.resolutionScale = SlimeEngine.clampResolutionScale(api.params.resolutionScale);
    this.pendingSavedState = AgentStateCodec.isValid(api.savedState) ? api.savedState : null;
    this.cachedSavedState = this.pendingSavedState;
    this.lastReadbackAt = -Infinity;
    this.frameAccum = 0;
    this.hasRenderedFrame = false;
    this.lastModeKey = '';
    this.ensureWebGl(api.canvas, api.gl ?? null, api.width, api.height, api.dpr, api.time);
  }

  public resize(api: QuartermasterCanvasResizeApi): void {
    this.hasRenderedFrame = false;
    this.ensureWebGl(api.canvas, api.gl ?? null, api.width, api.height, api.dpr, api.time);
  }

  public onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
    this.setAgentCount(api.params.agentCount);
    const nextScale = SlimeEngine.clampResolutionScale(api.params.resolutionScale);
    if (nextScale !== this.resolutionScale) {
      this.resolutionScale = nextScale;
      this.hasRenderedFrame = false;
      this.ensureWebGl(api.canvas, api.gl ?? null, api.width, api.height, api.dpr, api.time);
    }
  }

  public saveState(): SavedSlimeState | undefined {
    this.pollAsyncReadback();
    return this.cachedSavedState ?? undefined;
  }

  public render(frame: QuartermasterCanvasFrame): void {
    const { canvas, ctx, gl: hostGl, width, height, dpr, dt, theme, params } = frame;
    const speed = Number(params.speed ?? 1);
    const showAgents = params.showAgents !== false;
    const agentBrightness = Number(params.agentBrightness ?? 1);
    const isDark = theme.baseMode === 'dark';
    const accent = theme.accent || '';
    this.setAgentCount(params.agentCount);
    this.resolutionScale = SlimeEngine.clampResolutionScale(params.resolutionScale);

    const modeKey = `${isDark ? 'd' : 'l'}|${accent}|${this.agentCount}|${this.resolutionScale}|${width}x${height}@${dpr}`;
    const forceDraw = !this.hasRenderedFrame || dt <= 0 || modeKey !== this.lastModeKey;

    let stepDt = 0;
    if (dt > 0) {
      this.frameAccum += dt;
      if (!forceDraw && this.frameAccum < TARGET_FRAME_INTERVAL - 0.002) {
        // Skip GPU work on intermediate ticks (e.g. 120Hz -> 30Hz); display keeps last frame.
        return;
      }
      const consumed = Math.min(0.05, this.frameAccum);
      this.simTime += consumed * speed;
      stepDt = consumed * SIM_TIME_SCALE * speed;
      this.frameAccum = Math.max(0, Math.min(this.frameAccum - TARGET_FRAME_INTERVAL, TARGET_FRAME_INTERVAL * 0.5));
    }

    this.lastModeKey = modeKey;

    if (this.ensureWebGl(canvas, hostGl ?? null, width, height, dpr, this.simTime) && this.glCanvas) {
      this.pollAsyncReadback();

      if (stepDt > 0) {
        this.stepSimulation(stepDt, this.simTime);
      }

      const colors = this.palette.resolve(accent, isDark);
      this.drawFrame(isDark, colors, showAgents, agentBrightness);
      this.maybeScheduleAsyncReadback();

      // Only blit to 2D when running on a legacy 2D worker host instead of direct WebGL2.
      if (this.ownsGlContext && ctx) {
        ctx.clearRect(0, 0, width, height);
        const safeDpr = Math.min(2, Math.max(1, dpr || 1));
        const isExactPixelMatch = this.simW === Math.floor(width * safeDpr)
          && this.simH === Math.floor(height * safeDpr);
        ctx.imageSmoothingEnabled = !isExactPixelMatch;
        ctx.drawImage(this.glCanvas, 0, 0, width, height);
      }

      this.hasRenderedFrame = true;
      if (this.glRetries > 0) {
        this.stableFrames++;
        if (this.stableFrames >= 120) {
          this.glRetries = 0;
          this.stableFrames = 0;
        }
      }
      return;
    }

    if (ctx) {
      ctx.clearRect(0, 0, width, height);
      this.renderFallback2D(ctx, width, height, this.simTime, isDark, accent);
    }
    this.hasRenderedFrame = true;
  }

  public cleanup(): void {
    this.simTime = 0;
    this.releaseWebGl(true);
    this.agentCount = DEFAULT_AGENT_COUNT;
    this.resolutionScale = DEFAULT_RESOLUTION_SCALE;
    this.glFailed = false;
    this.glRetries = 0;
    this.glRetryAfter = 0;
    this.frameAccum = 0;
    this.hasRenderedFrame = false;
    this.lastModeKey = '';
    this.pendingSavedState = null;
    this.cachedSavedState = null;
    this.lastReadbackAt = -Infinity;
    this.food.reset();
    this.palette.reset();
  }

  protected setAgentCount(raw: unknown): void {
    const nextCount = SlimeEngine.clampAgentCount(raw);
    if (nextCount === this.agentCount) return;

    this.agentCount = nextCount;
    this.hasRenderedFrame = false;

    if (!this.gl || !this.agents || this.gl.isContextLost() || this.simW < 128 || this.simH < 128) {
      return;
    }

    const snapshot = this.captureAgentStateSync();
    const resizedAgents = snapshot
      ? AgentStateCodec.buildFromSaved(snapshot, this.simW, this.simH, nextCount)
      : null;
    const data = resizedAgents
      ?? AgentStateCodec.buildInitial(this.simW, this.simH, this.simTime, this.food, nextCount);
    const replacement = AgentPingPong.create(this.gl, data);
    if (!replacement) return;

    this.agents.dispose();
    this.agents = replacement;
    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
  }

  protected ensureWebGl(
    hostCanvas: OffscreenCanvas | HTMLCanvasElement,
    hostGl: WebGL2RenderingContext | null,
    width: number,
    height: number,
    dpr: number,
    time: number,
  ): boolean {
    if (this.glFailed) return false;
    if (!hostGl && typeof OffscreenCanvas !== 'function') return false;

    this.currentDpr = Math.min(2, Math.max(1, dpr || 1));
    this.effectiveDpr = this.currentDpr * this.resolutionScale;
    const [targetW, targetH] = SlimeEngine.computeSimSize(width, height, this.currentDpr, this.resolutionScale);

    if (this.gl && this.glCanvas && this.trails && this.blitProg && this.quad && this.displayProg) {
      if (this.gl.isContextLost()) {
        this.releaseWebGl(false);
        this.glRetries++;
        if (this.glRetries > 4) {
          this.glFailed = true;
        } else {
          this.glRetryAfter = performance.now() + 500 * this.glRetries;
        }
        return false;
      }

      if (targetW !== this.simW || targetH !== this.simH) {
        const resizeKey = `${targetW}x${targetH}`;
        if (resizeKey !== this.failedResizeKey) {
          if (this.trails.resize(targetW, targetH, this.blitProg, this.quad)) {
            this.pendingPosOffsetX += 0.5 * (targetW - this.simW);
            this.pendingPosOffsetY += 0.5 * (targetH - this.simH);
            this.simW = targetW;
            this.simH = targetH;
            this.glCanvas.width = targetW;
            this.glCanvas.height = targetH;
            this.failedResizeKey = '';
          } else {
            this.failedResizeKey = resizeKey;
          }
        }
      }
      return true;
    }

    if (this.glRetryAfter > 0 && performance.now() < this.glRetryAfter) return false;

    let context: WebGL2RenderingContext | null = null;
    let ownsContext = false;
    try {
      this.simW = targetW;
      this.simH = targetH;
      if (hostGl && !hostGl.isContextLost()) {
        this.glCanvas = hostCanvas;
        this.glCanvas.width = this.simW;
        this.glCanvas.height = this.simH;
        context = hostGl;
        ownsContext = false;
      } else {
        this.glCanvas = new OffscreenCanvas(this.simW, this.simH);
        const attrs: WebGLContextAttributes = {
          alpha: true,
          antialias: false,
          depth: false,
          stencil: false,
          premultipliedAlpha: true,
          preserveDrawingBuffer: false,
          powerPreference: 'default',
        };
        context = this.glCanvas.getContext('webgl2', attrs) as WebGL2RenderingContext | null;
        ownsContext = true;
      }
      this.ownsGlContext = ownsContext;
      if (!context || context.isContextLost()) {
        this.glFailed = true;
        this.glCanvas = null;
        return false;
      }

      this.gl = context;
      this.trails = TrailPingPong.create(context, this.simW, this.simH);
      this.updateProg = CanvasKit.ShaderProgram.create(context, UPDATE_VS, DUMMY_FS, ['vPos', 'vAngle']);
      this.depositProg = CanvasKit.ShaderProgram.create(context, DEPOSIT_VS, DEPOSIT_FS);
      this.diffuseProg = CanvasKit.ShaderProgram.create(context, QUAD_VS, DIFFUSE_FS);
      this.blitProg = CanvasKit.ShaderProgram.create(context, QUAD_VS, BLIT_FS);
      this.displayProg = CanvasKit.ShaderProgram.create(context, QUAD_VS, DISPLAY_FS);
      this.agentDrawProg = CanvasKit.ShaderProgram.create(context, DEPOSIT_VS, AGENT_DRAW_FS);
      this.quad = CanvasKit.FullscreenQuad.create(context);

      const restoredAgents = this.pendingSavedState
        ? AgentStateCodec.buildFromSaved(this.pendingSavedState, this.simW, this.simH, this.agentCount)
        : null;
      const didRestore = restoredAgents !== null;
      const initialAgents = restoredAgents
        ?? AgentStateCodec.buildInitial(this.simW, this.simH, time, this.food, this.agentCount);
      this.pendingSavedState = null;

      this.agents = AgentPingPong.create(context, initialAgents);
      this.readback = AsyncAgentReadback.create(context);

      if (
        !this.trails || !this.quad || !this.agents
        || !this.updateProg || !this.depositProg || !this.diffuseProg
        || !this.blitProg || !this.displayProg || !this.agentDrawProg
      ) {
        this.releaseWebGl(true);
        this.glFailed = true;
        return false;
      }

      // Pre-warm briefly: on reload restore, rebuild trails along the restored veins immediately;
      // on fresh start, sprout initial emerging tendrils from the starting point.
      const warmSteps = didRestore ? RESTORE_PREWARM_STEPS : PREWARM_STEPS;
      const warmDt = 0.025;
      for (let s = 0; s < warmSteps; s++) {
        this.stepSimulation(warmDt, time + s * warmDt);
      }

      this.glRetryAfter = 0;
      this.stableFrames = 0;
      this.hasRenderedFrame = false;
      return true;
    } catch {
      if (ownsContext) {
        context?.getExtension('WEBGL_lose_context')?.loseContext();
      }
      this.releaseWebGl(false);
      this.glFailed = true;
      return false;
    }
  }

  protected stepSimulation(dt: number, time: number): void {
    const gl = this.gl;
    const agents = this.agents;
    const trails = this.trails;
    const updateProg = this.updateProg;
    const depositProg = this.depositProg;
    const diffuseProg = this.diffuseProg;
    const quad = this.quad;
    if (!gl || !agents || !trails || !updateProg || !depositProg || !diffuseProg || !quad) {
      return;
    }

    const [foodX, foodY, foodEnergy] = this.food.current(time, this.simW / Math.max(1, this.simH));

    // Pass 1: Update agents via Transform Feedback.
    updateProg.use();
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, trails.currentTex);
    updateProg.set1i('uTrailMap', 0);
    updateProg.set2f('uSimSize', this.simW, this.simH);
    updateProg.set2f('uPosOffset', this.pendingPosOffsetX, this.pendingPosOffsetY);
    updateProg.set1f('uDpr', this.effectiveDpr);
    updateProg.set1f('uDt', dt);
    updateProg.set1f('uTime', time);
    updateProg.set2f('uFoodPos', foodX, foodY);
    updateProg.set1f('uFoodStrength', foodEnergy);

    gl.bindVertexArray(agents.currentVao);
    gl.bindTransformFeedback(gl.TRANSFORM_FEEDBACK, agents.transformFeedback);
    gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, agents.nextBuffer);
    gl.enable(gl.RASTERIZER_DISCARD);
    gl.beginTransformFeedback(gl.POINTS);
    gl.drawArrays(gl.POINTS, 0, agents.count);
    gl.endTransformFeedback();
    gl.disable(gl.RASTERIZER_DISCARD);
    gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, null);
    gl.bindTransformFeedback(gl.TRANSFORM_FEEDBACK, null);
    gl.bindVertexArray(null);
    gl.bindTexture(gl.TEXTURE_2D, null);

    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
    agents.swap();

    // Pass 2: Deposit updated agents onto current trail map with additive blending.
    gl.bindFramebuffer(gl.FRAMEBUFFER, trails.currentFbo);
    gl.viewport(0, 0, this.simW, this.simH);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE);
    depositProg.use();
    // Keep deposit intensity scaled to effective DPR so trails stay bright and connected at any scale.
    const dprDensityScale = this.effectiveDpr > 1.5 ? 2.45 : Math.max(0.6, this.effectiveDpr * 1.15);
    depositProg.set2f('uSimSize', this.simW, this.simH);
    depositProg.set2f('uPosOffset', 0, 0);
    depositProg.set1f('uDepositAmount', Math.min(0.48, 2.2 * dprDensityScale * dt));
    gl.bindVertexArray(agents.currentVao);
    gl.drawArrays(gl.POINTS, 0, agents.count);
    gl.bindVertexArray(null);
    gl.disable(gl.BLEND);

    // Pass 3: Tight physical-pixel diffusion (still ~1 CSS px at dpr=2) keeps Retina veins crisp and bright.
    gl.bindFramebuffer(gl.FRAMEBUFFER, trails.nextFbo);
    gl.viewport(0, 0, this.simW, this.simH);
    diffuseProg.use();
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, trails.currentTex);
    diffuseProg.set1i('uTrailMap', 0);
    diffuseProg.set2f('uSimSize', this.simW, this.simH);
    diffuseProg.set1f('uDt', dt);
    diffuseProg.set1f('uDiffuseRate', 1.85);
    diffuseProg.set1f('uDecayRate', 0.42);
    diffuseProg.set1f('uDitherDecay', trails.useHalfFloat ? 0.0 : 1.0);
    diffuseProg.set1f('uTime', time);

    quad.draw();
    gl.bindTexture(gl.TEXTURE_2D, null);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);

    trails.swap();
  }

  protected drawFrame(
    isDark: boolean,
    colors: SlimeColorSet,
    showAgents: boolean,
    agentBrightness: number,
  ): void {
    const gl = this.gl;
    const trails = this.trails;
    const displayProg = this.displayProg;
    const quad = this.quad;
    if (!gl || !trails || !displayProg || !quad) return;

    const [foodX, foodY, foodEnergy] = this.food.current(this.simTime, this.simW / Math.max(1, this.simH));
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    gl.viewport(0, 0, this.simW, this.simH);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);
    displayProg.use();
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, trails.currentTex);
    displayProg.set1i('uTrailMap', 0);
    displayProg.set2f('uSimSize', this.simW, this.simH);
    displayProg.set1f('uDpr', this.effectiveDpr);
    displayProg.set1f('uIsDark', isDark ? 1.0 : 0.0);
    displayProg.set2f('uFoodPos', foodX, foodY);
    displayProg.set1f('uFoodEnergy', foodEnergy);
    displayProg.set1f('uTime', this.simTime);
    displayProg.set3f('uSlimeDeep', colors.deep[0], colors.deep[1], colors.deep[2]);
    displayProg.set3f('uSlimeMid', colors.mid[0], colors.mid[1], colors.mid[2]);
    displayProg.set3f('uSlimeCore', colors.core[0], colors.core[1], colors.core[2]);

    quad.draw();
    gl.bindTexture(gl.TEXTURE_2D, null);

    // Pass 5: Crisp 1-physical-pixel live agent points give Retina-sharp microscopic detail.
    if (showAgents && this.agentDrawProg && this.agents) {
      gl.enable(gl.BLEND);
      gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
      this.agentDrawProg.use();
      this.agentDrawProg.set2f('uSimSize', this.simW, this.simH);
      this.agentDrawProg.set2f('uPosOffset', this.pendingPosOffsetX, this.pendingPosOffsetY);
      this.agentDrawProg.set3f('uAgentColor', colors.agent[0], colors.agent[1], colors.agent[2]);
      this.agentDrawProg.set1f('uAgentAlpha', Math.min(1, (isDark ? 0.34 : 0.22) * agentBrightness));
      gl.bindVertexArray(this.agents.currentVao);
      gl.drawArrays(gl.POINTS, 0, this.agents.count);
      gl.bindVertexArray(null);
      gl.disable(gl.BLEND);
    }
  }

  protected maybeScheduleAsyncReadback(): void {
    if (!this.gl || !this.agents || !this.readback || this.readback.isPending) return;
    if (this.gl.isContextLost() || this.simW < 128 || this.simH < 128) return;
    const now = performance.now();
    if (this.cachedSavedState && (now - this.lastReadbackAt) < STATE_READBACK_INTERVAL_MS) return;

    this.readback.begin(
      this.agents.currentBuffer,
      this.agents.count,
      this.simW,
      this.simH,
      this.currentDpr,
      this.pendingPosOffsetX,
      this.pendingPosOffsetY,
    );
  }

  protected pollAsyncReadback(): void {
    if (!this.readback || !this.readback.isPending) return;
    const snapshot = this.readback.poll(this.sampleReadbackBuf, this.samplePackBytes);
    if (snapshot) {
      this.cachedSavedState = snapshot;
      this.lastReadbackAt = performance.now();
    }
  }

  protected captureAgentStateSync(): SavedSlimeState | null {
    if (!this.gl || !this.agents || this.gl.isContextLost() || this.simW < 128 || this.simH < 128) {
      return this.cachedSavedState;
    }

    try {
      const sampleCount = this.agents.readSample(this.sampleReadbackBuf);
      this.cachedSavedState = AgentStateCodec.pack(
        this.sampleReadbackBuf,
        sampleCount,
        this.simW,
        this.simH,
        this.currentDpr,
        this.pendingPosOffsetX,
        this.pendingPosOffsetY,
        this.samplePackBytes,
      );
      this.lastReadbackAt = performance.now();
      return this.cachedSavedState;
    } catch {
      try {
        this.gl.bindBuffer(this.gl.ARRAY_BUFFER, null);
      } catch {
        // Ignore bind cleanup errors on lost context.
      }
      return this.cachedSavedState;
    }
  }

  protected releaseWebGl(loseContext: boolean): void {
    this.updateProg?.dispose();
    this.depositProg?.dispose();
    this.diffuseProg?.dispose();
    this.blitProg?.dispose();
    this.displayProg?.dispose();
    this.agentDrawProg?.dispose();
    this.quad?.dispose();
    this.agents?.dispose();
    this.trails?.dispose();
    this.readback?.dispose();

    if (loseContext && this.ownsGlContext && this.gl && !this.gl.isContextLost()) {
      this.gl.getExtension('WEBGL_lose_context')?.loseContext();
    }

    this.gl = null;
    this.glCanvas = null;
    this.ownsGlContext = false;
    this.updateProg = null;
    this.depositProg = null;
    this.diffuseProg = null;
    this.blitProg = null;
    this.displayProg = null;
    this.agentDrawProg = null;
    this.quad = null;
    this.agents = null;
    this.trails = null;
    this.readback = null;
    this.simW = 0;
    this.simH = 0;
    this.pendingPosOffsetX = 0;
    this.pendingPosOffsetY = 0;
    this.failedResizeKey = '';
    this.stableFrames = 0;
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

const engine = new SlimeEngine();

export function setup(api: QuartermasterCanvasSetupApi<SavedSlimeState>): void {
  engine.setup(api);
}

export function resize(api: QuartermasterCanvasResizeApi): void {
  engine.resize(api);
}

export function onParamsChange(api: QuartermasterCanvasParamsChangeApi): void {
  engine.onParamsChange(api);
}

export function saveState(): SavedSlimeState | undefined {
  return engine.saveState();
}

export function render(frame: QuartermasterCanvasFrame): void {
  engine.render(frame);
}

export function cleanup(): void {
  engine.cleanup();
}
