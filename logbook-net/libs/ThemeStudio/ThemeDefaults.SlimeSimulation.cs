namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string SlimeSimulationSlug = "slime-simulation";

	public const string SlimeSimulationSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// GPU-accelerated emerald-green Physarum slime mold simulation in WebGL2 inspired by
		// Sebastian Lague's Slime Simulation: a compact colony starts in one area, sprouts
		// thin branching veins that smell a diffusing food scent through their left/forward/right
		// sensors, connects to each relocating food source, prunes old paths, and migrates on.

		export const parameters: QuartermasterCanvasParameters = {
		  speed: { type: 'number', label: 'Simulation Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
		  showAgents: { type: 'boolean', label: 'Show Live Agents', default: true },
		  agentBrightness: { type: 'number', label: 'Agent Brightness', default: 1, min: 0.2, max: 2, step: 0.1 },
		};

		const MAX_SIM_WIDTH = 2560;
		const MAX_SIM_HEIGHT = 1600;
		const AGENT_COUNT = 120000;
		const PREWARM_STEPS = 24;
		const RESTORE_PREWARM_STEPS = 14;
		const FOOD_BASE_HOLD_SECONDS = 14.0;
		const FOOD_SECONDS_PER_DIST = 32.0;
		const SIM_TIME_SCALE = 0.72;
		const TARGET_FRAME_INTERVAL = 1 / 30;
		const SAVED_AGENT_SAMPLES = 6144;
		const STATE_READBACK_INTERVAL_MS = 2000;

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

		float sense(vec2 pos, float angle, float angleOffset, float sensorOffsetDst) {
		  float sensorAngle = angle + angleOffset;
		  vec2 sensorDir = vec2(cos(sensorAngle), sin(sensorAngle));
		  vec2 sensorCenter = pos + sensorDir * sensorOffsetDst;

		  float sum = 0.0;
		  for (int ox = -1; ox <= 1; ox++) {
		    for (int oy = -1; oy <= 1; oy++) {
		      vec2 samplePos = clamp(sensorCenter + vec2(float(ox), float(oy)), vec2(0.0), uSimSize - vec2(1.0));
		      vec2 uv = (samplePos + 0.5) / uSimSize;
		      sum += texture(uTrailMap, uv).r;
		    }
		  }

		  return sum;
		}

		void main() {
		  vec2 pos = clamp(aPos + uPosOffset, vec2(0.0), uSimSize - vec2(1.0));
		  float angle = aAngle;

		  // Keep physical branch scale constant in CSS pixels regardless of window aspect/size.
		  float resScale = max(1.0, uDpr);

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
		  vec2 texel = 1.0 / uSimSize;
		  float original = min(1.0, texture(uTrailMap, vUv).r);

		  float sum = 0.0;
		  for (int ox = -1; ox <= 1; ox++) {
		    for (int oy = -1; oy <= 1; oy++) {
		      vec2 sampleUv = clamp(vUv + vec2(float(ox), float(oy)) * texel, vec2(0.0), vec2(1.0));
		      sum += min(1.0, texture(uTrailMap, sampleUv).r);
		    }
		  }

		  float blurred = sum / 9.0;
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
		    float unitPx = max(1.0, uDpr);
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
		    vec3 deepEmerald = vec3(0.0, 0.24, 0.10);
		    vec3 neonEmerald = vec3(0.0, 0.92, 0.30);
		    vec3 mintCore = vec3(0.58, 1.0, 0.74);

		    // Dark-field organic oat-flake palette: warm umber crevices -> golden starch -> pale chartreuse rim.
		    vec3 grainShadow = vec3(0.48, 0.32, 0.08);
		    vec3 grainBody = vec3(0.92, 0.74, 0.32);
		    vec3 grainHighlight = vec3(1.0, 0.94, 0.68);
		    vec3 wispGold = vec3(0.76, 0.92, 0.36);

		    float mid = smoothstep(0.03, 0.62, intensity);
		    float core = smoothstep(0.72, 1.0, intensity);
		    vec3 slimeCol = mix(deepEmerald, neonEmerald, mid);
		    slimeCol = mix(slimeCol, mintCore, core * 0.42);
		    slimeCol = mix(slimeCol, grainBody, foodTint * 0.6);
		    float slimeAlpha = clamp(intensity * 0.78, 0.0, 0.78);

		    vec3 grainCol = mix(grainShadow, grainBody, smoothstep(0.22, 0.78, foodTex));
		    grainCol = mix(grainCol, grainHighlight, clamp(foodRim * 0.75 + smoothstep(0.72, 0.98, foodTex) * 0.45, 0.0, 1.0));
		    float foodAlpha = clamp(foodMask * 0.94 + scentWisp * 0.65, 0.0, 0.95);
		    vec3 foodFinalCol = mix(wispGold, grainCol, clamp(foodMask / max(0.001, foodAlpha), 0.0, 1.0));

		    alpha = clamp(slimeAlpha + foodAlpha * (1.0 - slimeAlpha * 0.65), 0.0, 0.96);
		    col = mix(slimeCol, foodFinalCol, clamp(foodAlpha / max(0.001, alpha), 0.0, 1.0));
		  } else {
		    vec3 softJade = vec3(0.02, 0.58, 0.26);
		    vec3 deepJade = vec3(0.0, 0.30, 0.13);
		    vec3 grainShadow = vec3(0.46, 0.28, 0.04);
		    vec3 grainBody = vec3(0.80, 0.54, 0.12);
		    vec3 grainRim = vec3(0.38, 0.22, 0.02);

		    float core = smoothstep(0.5, 1.0, intensity);
		    vec3 slimeCol = mix(softJade, deepJade, core * 0.65);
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

		uniform float uIsDark;
		uniform float uAgentAlpha;

		out vec4 outColor;

		void main() {
		  vec3 col = uIsDark > 0.5
		    ? vec3(0.32, 1.0, 0.58)
		    : vec3(0.0, 0.42, 0.18);
		  float a = uAgentAlpha;
		  outColor = vec4(col * a, a);
		}
		`;

		interface UpdateUniforms {
		  trailMap: WebGLUniformLocation | null;
		  simSize: WebGLUniformLocation | null;
		  posOffset: WebGLUniformLocation | null;
		  dpr: WebGLUniformLocation | null;
		  dt: WebGLUniformLocation | null;
		  time: WebGLUniformLocation | null;
		  foodPos: WebGLUniformLocation | null;
		  foodStrength: WebGLUniformLocation | null;
		}

		interface DepositUniforms {
		  simSize: WebGLUniformLocation | null;
		  posOffset: WebGLUniformLocation | null;
		  depositAmount: WebGLUniformLocation | null;
		}

		interface DiffuseUniforms {
		  trailMap: WebGLUniformLocation | null;
		  simSize: WebGLUniformLocation | null;
		  dt: WebGLUniformLocation | null;
		  diffuseRate: WebGLUniformLocation | null;
		  decayRate: WebGLUniformLocation | null;
		  ditherDecay: WebGLUniformLocation | null;
		  time: WebGLUniformLocation | null;
		}

		interface BlitUniforms {
		  source: WebGLUniformLocation | null;
		  oldSize: WebGLUniformLocation | null;
		  newSize: WebGLUniformLocation | null;
		}

		interface DisplayUniforms {
		  trailMap: WebGLUniformLocation | null;
		  simSize: WebGLUniformLocation | null;
		  dpr: WebGLUniformLocation | null;
		  isDark: WebGLUniformLocation | null;
		  foodPos: WebGLUniformLocation | null;
		  foodEnergy: WebGLUniformLocation | null;
		  time: WebGLUniformLocation | null;
		}

		interface AgentDrawUniforms {
		  simSize: WebGLUniformLocation | null;
		  posOffset: WebGLUniformLocation | null;
		  isDark: WebGLUniformLocation | null;
		  agentAlpha: WebGLUniformLocation | null;
		}

		let glCanvas: OffscreenCanvas | null = null;
		let gl: WebGL2RenderingContext | null = null;
		let updateProgram: WebGLProgram | null = null;
		let depositProgram: WebGLProgram | null = null;
		let diffuseProgram: WebGLProgram | null = null;
		let blitProgram: WebGLProgram | null = null;
		let displayProgram: WebGLProgram | null = null;
		let agentDrawProgram: WebGLProgram | null = null;

		let updateLocs: UpdateUniforms | null = null;
		let depositLocs: DepositUniforms | null = null;
		let diffuseLocs: DiffuseUniforms | null = null;
		let blitLocs: BlitUniforms | null = null;
		let displayLocs: DisplayUniforms | null = null;
		let agentDrawLocs: AgentDrawUniforms | null = null;

		let quadBuf: WebGLBuffer | null = null;
		let quadVao: WebGLVertexArrayObject | null = null;
		let agentBuffers: [WebGLBuffer | null, WebGLBuffer | null] = [null, null];
		let agentVaos: [WebGLVertexArrayObject | null, WebGLVertexArrayObject | null] = [null, null];
		let transformFeedback: WebGLTransformFeedback | null = null;
		let trailTex: [WebGLTexture | null, WebGLTexture | null] = [null, null];
		let trailFbo: [WebGLFramebuffer | null, WebGLFramebuffer | null] = [null, null];

		let agentPing = 0;
		let trailPing = 0;
		let useHalfFloat = false;
		let simW = 0;
		let simH = 0;
		let currentDpr = 1;
		let pendingPosOffsetX = 0;
		let pendingPosOffsetY = 0;
		let failedResizeKey = '';
		let glFailed = false;
		let glRetries = 0;
		let glRetryAfter = 0;
		let stableFrames = 0;
		let frameAccum = 0;
		let hasRenderedFrame = false;
		let lastModeKey = '';

		let rngState = 314159265;
		let cachedFoodSlot = 1;
		let cachedFoodStart = 0;
		let cachedFoodDuration = 0;
		let cachedFoodTravel = 0;
		let cachedFoodAspect = 0;

		let pendingSavedState: SavedSlimeState | null = null;
		let cachedSavedState: SavedSlimeState | null = null;
		let lastReadbackAt = -Infinity;
		const sampleReadbackBuf = new Float32Array(SAVED_AGENT_SAMPLES * 3);
		const samplePackBytes = new Uint8Array(SAVED_AGENT_SAMPLES * 4);

		const B64_CHARS = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';

		function encodeBytesBase64(bytes: Uint8Array): string {
		  let out = '';
		  const len = bytes.length;
		  for (let i = 0; i < len; i += 3) {
		    const b0 = bytes[i];
		    const b1 = i + 1 < len ? bytes[i + 1] : 0;
		    const b2 = i + 2 < len ? bytes[i + 2] : 0;
		    const n = (b0 << 16) | (b1 << 8) | b2;
		    out += B64_CHARS[(n >>> 18) & 63]
		      + B64_CHARS[(n >>> 12) & 63]
		      + (i + 1 < len ? B64_CHARS[(n >>> 6) & 63] : '=')
		      + (i + 2 < len ? B64_CHARS[n & 63] : '=');
		  }
		  return out;
		}

		function decodeBytesBase64(b64: string): Uint8Array | null {
		  if (typeof b64 !== 'string' || b64.length === 0 || b64.length % 4 !== 0) return null;
		  const cleanLen = b64.endsWith('==') ? b64.length - 2 : b64.endsWith('=') ? b64.length - 1 : b64.length;
		  const outLen = Math.floor((cleanLen * 3) / 4);
		  const out = new Uint8Array(outLen);
		  let ptr = 0;
		  for (let i = 0; i < b64.length; i += 4) {
		    const c0 = B64_CHARS.indexOf(b64[i]);
		    const c1 = B64_CHARS.indexOf(b64[i + 1]);
		    const c2 = b64[i + 2] === '=' ? 0 : B64_CHARS.indexOf(b64[i + 2]);
		    const c3 = b64[i + 3] === '=' ? 0 : B64_CHARS.indexOf(b64[i + 3]);
		    if (c0 < 0 || c1 < 0 || c2 < 0 || c3 < 0) return null;
		    const n = (c0 << 18) | (c1 << 12) | (c2 << 6) | c3;
		    if (ptr < outLen) out[ptr++] = (n >>> 16) & 255;
		    if (ptr < outLen) out[ptr++] = (n >>> 8) & 255;
		    if (ptr < outLen) out[ptr++] = n & 255;
		  }
		  return out;
		}

		function isValidSavedState(raw: unknown): raw is SavedSlimeState {
		  if (!raw || typeof raw !== 'object') return false;
		  const s = raw as Partial<SavedSlimeState>;
		  return typeof s.simW === 'number' && Number.isFinite(s.simW) && s.simW >= 128 && s.simW <= 8192
		    && typeof s.simH === 'number' && Number.isFinite(s.simH) && s.simH >= 128 && s.simH <= 8192
		    && typeof s.dpr === 'number' && Number.isFinite(s.dpr) && s.dpr >= 0.5 && s.dpr <= 4
		    && typeof s.samplesB64 === 'string' && s.samplesB64.length >= 16;
		}

		function buildAgentsFromSavedState(saved: SavedSlimeState, w: number, h: number): Float32Array | null {
		  const bytes = decodeBytesBase64(saved.samplesB64);
		  if (!bytes || bytes.length < 4) return null;
		  const sampleCount = Math.floor(bytes.length / 4);
		  if (sampleCount <= 0) return null;

		  const maxSavedX = Math.max(1, saved.simW - 1);
		  const maxSavedY = Math.max(1, saved.simH - 1);
		  const offsetX = 0.5 * (w - saved.simW);
		  const offsetY = 0.5 * (h - saved.simH);
		  const tau = Math.PI * 2;
		  const data = new Float32Array(AGENT_COUNT * 3);
		  rngState = 987654321;

		  for (let i = 0; i < AGENT_COUNT; i++) {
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

		function captureAgentStateSnapshot(): SavedSlimeState | null {
		  const buf = agentBuffers[agentPing];
		  if (!gl || !buf || gl.isContextLost() || simW < 128 || simH < 128) {
		    return cachedSavedState;
		  }

		  try {
		    gl.bindBuffer(gl.ARRAY_BUFFER, buf);
		    gl.getBufferSubData(gl.ARRAY_BUFFER, 0, sampleReadbackBuf, 0, SAVED_AGENT_SAMPLES * 3);
		    gl.bindBuffer(gl.ARRAY_BUFFER, null);

		    const invMaxX = 4095 / Math.max(1, simW - 1);
		    const invMaxY = 4095 / Math.max(1, simH - 1);
		    const invTau = 255 / (Math.PI * 2);

		    for (let i = 0; i < SAVED_AGENT_SAMPLES; i++) {
		      const src = i * 3;
		      const x = (Number.isFinite(sampleReadbackBuf[src]) ? sampleReadbackBuf[src] : 0) + pendingPosOffsetX;
		      const y = (Number.isFinite(sampleReadbackBuf[src + 1]) ? sampleReadbackBuf[src + 1] : 0) + pendingPosOffsetY;
		      const a = sampleReadbackBuf[src + 2];
		      const qx = Math.min(4095, Math.max(0, Math.round(x * invMaxX)));
		      const qy = Math.min(4095, Math.max(0, Math.round(y * invMaxY)));
		      const qa = Math.round((((Number.isFinite(a) ? a : 0) % (Math.PI * 2)) + Math.PI * 2) % (Math.PI * 2) * invTau) & 255;
		      const dst = i * 4;
		      samplePackBytes[dst] = qx >>> 4;
		      samplePackBytes[dst + 1] = ((qx & 15) << 4) | (qy >>> 8);
		      samplePackBytes[dst + 2] = qy & 255;
		      samplePackBytes[dst + 3] = qa;
		    }

		    cachedSavedState = {
		      simW,
		      simH,
		      dpr: currentDpr,
		      samplesB64: encodeBytesBase64(samplePackBytes),
		    };
		    lastReadbackAt = performance.now();
		    return cachedSavedState;
		  } catch {
		    try {
		      gl.bindBuffer(gl.ARRAY_BUFFER, null);
		    } catch {
		      // Ignore bind cleanup errors on lost context.
		    }
		    return cachedSavedState;
		  }
		}

		function rand(): number {
		  rngState = (rngState + 0x6d2b79f5) >>> 0;
		  let t = Math.imul(rngState ^ (rngState >>> 15), 1 | rngState);
		  t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
		  return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
		}

		function foodPositionForSlot(slot: number): [number, number] {
		  const tx = 0.16 + ((((slot * 0.61803398875 + 0.27) % 1) + 1) % 1) * 0.68;
		  const ty = 0.18 + ((((slot * 0.38196601125 + 0.61) % 1) + 1) % 1) * 0.64;
		  return [tx, ty];
		}

		// Compute travel + feeding duration for a food slot based on aspect-corrected distance from the prior slot.
		function foodTimingForSlot(slot: number, aspect: number): [number, number] {
		  const [prevX, prevY] = foodPositionForSlot(slot - 1);
		  const [nextX, nextY] = foodPositionForSlot(slot);
		  const dist = Math.hypot((nextX - prevX) * aspect, nextY - prevY);
		  const travelSeconds = dist * FOOD_SECONDS_PER_DIST;
		  return [FOOD_BASE_HOLD_SECONDS + travelSeconds, travelSeconds];
		}

		function resolveFoodSlot(time: number, aspect: number): {
		  slot: number;
		  elapsed: number;
		  duration: number;
		  travel: number;
		} {
		  const safeTime = Math.max(0, time);
		  const safeAspect = Math.max(0.4, Math.min(4.0, aspect));

		  if (
		    cachedFoodDuration <= 0
		    || Math.abs(safeAspect - cachedFoodAspect) > 0.02
		    || safeTime < cachedFoodStart
		  ) {
		    cachedFoodAspect = safeAspect;
		    cachedFoodSlot = 1;
		    cachedFoodStart = 0;
		    const [dur, travel] = foodTimingForSlot(1, safeAspect);
		    cachedFoodDuration = dur;
		    cachedFoodTravel = travel;
		  }

		  while (safeTime >= cachedFoodStart + cachedFoodDuration) {
		    cachedFoodStart += cachedFoodDuration;
		    cachedFoodSlot++;
		    const [dur, travel] = foodTimingForSlot(cachedFoodSlot, safeAspect);
		    cachedFoodDuration = dur;
		    cachedFoodTravel = travel;
		  }

		  return {
		    slot: cachedFoodSlot,
		    elapsed: safeTime - cachedFoodStart,
		    duration: cachedFoodDuration,
		    travel: cachedFoodTravel,
		  };
		}

		// Returns [u, v, energy] for the active food source; farther jumps last longer so the slime catches up.
		function currentFood(time: number, aspect: number): [number, number, number] {
		  const { slot, elapsed, duration, travel } = resolveFoodSlot(time, aspect);
		  const [tx, ty] = foodPositionForSlot(slot);
		  const bloomIn = Math.min(1, elapsed / 1.4);
		  const fadeOut = Math.min(1, (duration - elapsed) / 2.2);
		  // Keep food at full size while the colony travels to it, then deplete smoothly while feeding.
		  const feedDuration = Math.max(1, duration - travel);
		  const feedProgress = Math.max(0, Math.min(1, (elapsed - travel) / feedDuration));
		  const consume = 1 - feedProgress * 0.55;
		  const energy = Math.max(0, bloomIn * fadeOut * consume);
		  return [tx, ty, energy];
		}

		function compileShader(
		  ctxGl: WebGL2RenderingContext,
		  type: number,
		  source: string,
		): WebGLShader | null {
		  const shader = ctxGl.createShader(type);
		  if (!shader) return null;
		  ctxGl.shaderSource(shader, source);
		  ctxGl.compileShader(shader);
		  if (!ctxGl.getShaderParameter(shader, ctxGl.COMPILE_STATUS)) {
		    ctxGl.deleteShader(shader);
		    return null;
		  }
		  return shader;
		}

		function linkProgram(
		  ctxGl: WebGL2RenderingContext,
		  vsSrc: string,
		  fsSrc: string,
		  tfVaryings?: readonly string[],
		): WebGLProgram | null {
		  const vs = compileShader(ctxGl, ctxGl.VERTEX_SHADER, vsSrc);
		  const fs = compileShader(ctxGl, ctxGl.FRAGMENT_SHADER, fsSrc);
		  if (!vs || !fs) {
		    if (vs) ctxGl.deleteShader(vs);
		    if (fs) ctxGl.deleteShader(fs);
		    return null;
		  }
		  const program = ctxGl.createProgram();
		  if (!program) {
		    ctxGl.deleteShader(vs);
		    ctxGl.deleteShader(fs);
		    return null;
		  }
		  ctxGl.attachShader(program, vs);
		  ctxGl.attachShader(program, fs);
		  if (tfVaryings && tfVaryings.length > 0) {
		    ctxGl.transformFeedbackVaryings(program, tfVaryings, ctxGl.INTERLEAVED_ATTRIBS);
		  }
		  ctxGl.linkProgram(program);
		  ctxGl.deleteShader(vs);
		  ctxGl.deleteShader(fs);
		  if (!ctxGl.getProgramParameter(program, ctxGl.LINK_STATUS)) {
		    ctxGl.deleteProgram(program);
		    return null;
		  }
		  return program;
		}

		function createTrailTarget(
		  ctxGl: WebGL2RenderingContext,
		  w: number,
		  h: number,
		  halfFloat: boolean,
		): { tex: WebGLTexture; fbo: WebGLFramebuffer; } | null {
		  const tex = ctxGl.createTexture();
		  const fbo = ctxGl.createFramebuffer();
		  if (!tex || !fbo) {
		    if (tex) ctxGl.deleteTexture(tex);
		    if (fbo) ctxGl.deleteFramebuffer(fbo);
		    return null;
		  }

		  ctxGl.bindTexture(ctxGl.TEXTURE_2D, tex);
		  ctxGl.texParameteri(ctxGl.TEXTURE_2D, ctxGl.TEXTURE_MIN_FILTER, ctxGl.NEAREST);
		  ctxGl.texParameteri(ctxGl.TEXTURE_2D, ctxGl.TEXTURE_MAG_FILTER, ctxGl.NEAREST);
		  ctxGl.texParameteri(ctxGl.TEXTURE_2D, ctxGl.TEXTURE_WRAP_S, ctxGl.CLAMP_TO_EDGE);
		  ctxGl.texParameteri(ctxGl.TEXTURE_2D, ctxGl.TEXTURE_WRAP_T, ctxGl.CLAMP_TO_EDGE);

		  if (halfFloat) {
		    ctxGl.texImage2D(ctxGl.TEXTURE_2D, 0, ctxGl.RGBA16F, w, h, 0, ctxGl.RGBA, ctxGl.HALF_FLOAT, null);
		  } else {
		    ctxGl.texImage2D(ctxGl.TEXTURE_2D, 0, ctxGl.RGBA8, w, h, 0, ctxGl.RGBA, ctxGl.UNSIGNED_BYTE, null);
		  }

		  ctxGl.bindFramebuffer(ctxGl.FRAMEBUFFER, fbo);
		  ctxGl.framebufferTexture2D(ctxGl.FRAMEBUFFER, ctxGl.COLOR_ATTACHMENT0, ctxGl.TEXTURE_2D, tex, 0);
		  const status = ctxGl.checkFramebufferStatus(ctxGl.FRAMEBUFFER);
		  ctxGl.bindFramebuffer(ctxGl.FRAMEBUFFER, null);
		  ctxGl.bindTexture(ctxGl.TEXTURE_2D, null);

		  if (status !== ctxGl.FRAMEBUFFER_COMPLETE) {
		    ctxGl.deleteFramebuffer(fbo);
		    ctxGl.deleteTexture(tex);
		    return null;
		  }

		  ctxGl.bindFramebuffer(ctxGl.FRAMEBUFFER, fbo);
		  ctxGl.viewport(0, 0, w, h);
		  ctxGl.clearColor(0, 0, 0, 0);
		  ctxGl.clear(ctxGl.COLOR_BUFFER_BIT);
		  ctxGl.bindFramebuffer(ctxGl.FRAMEBUFFER, null);

		  return { tex, fbo };
		}

		// Sebastian Lague C.asset SpawnMode.Point: start from a single living point so the
		// colony blooms outward into thin branching emerald webs and crawls toward each food source.
		function buildInitialAgents(w: number, h: number, time: number): Float32Array {
		  rngState = 314159265;
		  const data = new Float32Array(AGENT_COUNT * 3);
		  const aspect = w / Math.max(1, h);
		  const originSlot = resolveFoodSlot(time, aspect).slot - 1;
		  const [ox, oy] = foodPositionForSlot(originSlot);
		  const cx = ox * w;
		  const cy = oy * h;

		  for (let i = 0; i < AGENT_COUNT; i++) {
		    const base = i * 3;
		    data[base] = cx;
		    data[base + 1] = cy;
		    data[base + 2] = rand() * Math.PI * 2;
		  }
		  return data;
		}

		function setupAgentVao(ctxGl: WebGL2RenderingContext, buf: WebGLBuffer): WebGLVertexArrayObject | null {
		  const vao = ctxGl.createVertexArray();
		  if (!vao) return null;
		  ctxGl.bindVertexArray(vao);
		  ctxGl.bindBuffer(ctxGl.ARRAY_BUFFER, buf);
		  ctxGl.enableVertexAttribArray(0);
		  ctxGl.vertexAttribPointer(0, 2, ctxGl.FLOAT, false, 12, 0);
		  ctxGl.enableVertexAttribArray(1);
		  ctxGl.vertexAttribPointer(1, 1, ctxGl.FLOAT, false, 12, 8);
		  ctxGl.bindVertexArray(null);
		  ctxGl.bindBuffer(ctxGl.ARRAY_BUFFER, null);
		  return vao;
		}

		function releaseWebGl(loseContext: boolean): void {
		  const currentGl = gl;
		  if (currentGl && !currentGl.isContextLost()) {
		    if (updateProgram) currentGl.deleteProgram(updateProgram);
		    if (depositProgram) currentGl.deleteProgram(depositProgram);
		    if (diffuseProgram) currentGl.deleteProgram(diffuseProgram);
		    if (blitProgram) currentGl.deleteProgram(blitProgram);
		    if (displayProgram) currentGl.deleteProgram(displayProgram);
		    if (agentDrawProgram) currentGl.deleteProgram(agentDrawProgram);
		    if (quadBuf) currentGl.deleteBuffer(quadBuf);
		    if (quadVao) currentGl.deleteVertexArray(quadVao);
		    for (let i = 0; i < 2; i++) {
		      if (agentBuffers[i]) currentGl.deleteBuffer(agentBuffers[i]);
		      if (agentVaos[i]) currentGl.deleteVertexArray(agentVaos[i]);
		      if (trailTex[i]) currentGl.deleteTexture(trailTex[i]);
		      if (trailFbo[i]) currentGl.deleteFramebuffer(trailFbo[i]);
		    }
		    if (transformFeedback) currentGl.deleteTransformFeedback(transformFeedback);
		    if (loseContext) {
		      currentGl.getExtension('WEBGL_lose_context')?.loseContext();
		    }
		  }

		  gl = null;
		  glCanvas = null;
		  updateProgram = null;
		  depositProgram = null;
		  diffuseProgram = null;
		  blitProgram = null;
		  displayProgram = null;
		  agentDrawProgram = null;
		  updateLocs = null;
		  depositLocs = null;
		  diffuseLocs = null;
		  blitLocs = null;
		  displayLocs = null;
		  agentDrawLocs = null;
		  quadBuf = null;
		  quadVao = null;
		  agentBuffers = [null, null];
		  agentVaos = [null, null];
		  transformFeedback = null;
		  trailTex = [null, null];
		  trailFbo = [null, null];
		  agentPing = 0;
		  trailPing = 0;
		  simW = 0;
		  simH = 0;
		  pendingPosOffsetX = 0;
		  pendingPosOffsetY = 0;
		  failedResizeKey = '';
		  stableFrames = 0;
		}

		function stepSimulation(dt: number, time: number): void {
		  if (
		    !gl
		    || !updateProgram || !depositProgram || !diffuseProgram
		    || !updateLocs || !depositLocs || !diffuseLocs
		    || !quadVao || !transformFeedback
		  ) {
		    return;
		  }

		  const srcAgentVao = agentVaos[agentPing];
		  const dstAgentBuf = agentBuffers[1 - agentPing];
		  const dstAgentVao = agentVaos[1 - agentPing];
		  const srcTrailTex = trailTex[trailPing];
		  const srcTrailFbo = trailFbo[trailPing];
		  const dstTrailFbo = trailFbo[1 - trailPing];
		  if (!srcAgentVao || !dstAgentBuf || !dstAgentVao || !srcTrailTex || !srcTrailFbo || !dstTrailFbo) {
		    return;
		  }

		  const [foodX, foodY, foodEnergy] = currentFood(time, simW / Math.max(1, simH));

		  // Pass 1: Update agents via Transform Feedback.
		  gl.useProgram(updateProgram);
		  gl.activeTexture(gl.TEXTURE0);
		  gl.bindTexture(gl.TEXTURE_2D, srcTrailTex);
		  gl.uniform1i(updateLocs.trailMap, 0);
		  gl.uniform2f(updateLocs.simSize, simW, simH);
		  gl.uniform2f(updateLocs.posOffset, pendingPosOffsetX, pendingPosOffsetY);
		  gl.uniform1f(updateLocs.dpr, currentDpr);
		  gl.uniform1f(updateLocs.dt, dt);
		  gl.uniform1f(updateLocs.time, time);
		  gl.uniform2f(updateLocs.foodPos, foodX, foodY);
		  gl.uniform1f(updateLocs.foodStrength, foodEnergy);

		  gl.bindVertexArray(srcAgentVao);
		  gl.bindTransformFeedback(gl.TRANSFORM_FEEDBACK, transformFeedback);
		  gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, dstAgentBuf);
		  gl.enable(gl.RASTERIZER_DISCARD);
		  gl.beginTransformFeedback(gl.POINTS);
		  gl.drawArrays(gl.POINTS, 0, AGENT_COUNT);
		  gl.endTransformFeedback();
		  gl.disable(gl.RASTERIZER_DISCARD);
		  gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, null);
		  gl.bindTransformFeedback(gl.TRANSFORM_FEEDBACK, null);
		  gl.bindVertexArray(null);
		  gl.bindTexture(gl.TEXTURE_2D, null);

		  pendingPosOffsetX = 0;
		  pendingPosOffsetY = 0;
		  agentPing = 1 - agentPing;

		  // Pass 2: Deposit updated agents onto current trail map with additive blending.
		  gl.bindFramebuffer(gl.FRAMEBUFFER, srcTrailFbo);
		  gl.viewport(0, 0, simW, simH);
		  gl.enable(gl.BLEND);
		  gl.blendFunc(gl.ONE, gl.ONE);
		  gl.useProgram(depositProgram);
		  // Keep deposit intensity scaled to physical DPR so Retina 1px trails stay bright and connected.
		  const dprDensityScale = currentDpr > 1.5 ? 2.45 : 1.15;
		  gl.uniform2f(depositLocs.simSize, simW, simH);
		  gl.uniform2f(depositLocs.posOffset, 0, 0);
		  gl.uniform1f(depositLocs.depositAmount, Math.min(0.48, 2.2 * dprDensityScale * dt));
		  gl.bindVertexArray(dstAgentVao);
		  gl.drawArrays(gl.POINTS, 0, AGENT_COUNT);
		  gl.bindVertexArray(null);
		  gl.disable(gl.BLEND);

		  // Pass 3: Tight physical-pixel diffusion (still ~1 CSS px at dpr=2) keeps Retina veins crisp and bright.
		  gl.bindFramebuffer(gl.FRAMEBUFFER, dstTrailFbo);
		  gl.viewport(0, 0, simW, simH);
		  gl.useProgram(diffuseProgram);
		  gl.activeTexture(gl.TEXTURE0);
		  gl.bindTexture(gl.TEXTURE_2D, srcTrailTex);
		  gl.uniform1i(diffuseLocs.trailMap, 0);
		  gl.uniform2f(diffuseLocs.simSize, simW, simH);
		  gl.uniform1f(diffuseLocs.dt, dt);
		  gl.uniform1f(diffuseLocs.diffuseRate, 1.85);
		  gl.uniform1f(diffuseLocs.decayRate, 0.42);
		  gl.uniform1f(diffuseLocs.ditherDecay, useHalfFloat ? 0.0 : 1.0);
		  gl.uniform1f(diffuseLocs.time, time);

		  gl.bindVertexArray(quadVao);
		  gl.drawArrays(gl.TRIANGLES, 0, 6);
		  gl.bindVertexArray(null);
		  gl.bindTexture(gl.TEXTURE_2D, null);
		  gl.bindFramebuffer(gl.FRAMEBUFFER, null);

		  trailPing = 1 - trailPing;
		}

		function resizeTrailTargets(oldW: number, oldH: number, newW: number, newH: number): boolean {
		  if (!gl || !blitProgram || !blitLocs || !quadVao) return false;
		  const prevTex = trailTex[trailPing];
		  const nextA = createTrailTarget(gl, newW, newH, useHalfFloat);
		  const nextB = createTrailTarget(gl, newW, newH, useHalfFloat);
		  if (!nextA || !nextB) {
		    if (nextA) {
		      gl.deleteFramebuffer(nextA.fbo);
		      gl.deleteTexture(nextA.tex);
		    }
		    if (nextB) {
		      gl.deleteFramebuffer(nextB.fbo);
		      gl.deleteTexture(nextB.tex);
		    }
		    return false;
		  }

		  if (prevTex) {
		    gl.bindFramebuffer(gl.FRAMEBUFFER, nextA.fbo);
		    gl.viewport(0, 0, newW, newH);
		    gl.useProgram(blitProgram);
		    gl.activeTexture(gl.TEXTURE0);
		    gl.bindTexture(gl.TEXTURE_2D, prevTex);
		    gl.uniform1i(blitLocs.source, 0);
		    gl.uniform2f(blitLocs.oldSize, oldW, oldH);
		    gl.uniform2f(blitLocs.newSize, newW, newH);
		    gl.bindVertexArray(quadVao);
		    gl.drawArrays(gl.TRIANGLES, 0, 6);
		    gl.bindVertexArray(null);
		    gl.bindTexture(gl.TEXTURE_2D, null);
		    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
		  }

		  for (let i = 0; i < 2; i++) {
		    if (trailTex[i]) gl.deleteTexture(trailTex[i]);
		    if (trailFbo[i]) gl.deleteFramebuffer(trailFbo[i]);
		  }

		  trailTex = [nextA.tex, nextB.tex];
		  trailFbo = [nextA.fbo, nextB.fbo];
		  trailPing = 0;
		  return true;
		}

		function computeSimSize(width: number, height: number, dpr: number): [number, number] {
		  const safeDpr = Math.min(2, Math.max(1, dpr || 1));
		  const physW = Math.max(1, width * safeDpr);
		  const physH = Math.max(1, height * safeDpr);
		  const scaleCap = Math.min(
		    1,
		    MAX_SIM_WIDTH / physW,
		    MAX_SIM_HEIGHT / physH,
		  );
		  return [
		    Math.max(128, Math.round(physW * scaleCap)),
		    Math.max(128, Math.round(physH * scaleCap)),
		  ];
		}

		function ensureWebGl(width: number, height: number, dpr: number, time: number): boolean {
		  if (glFailed || typeof OffscreenCanvas !== 'function') return false;

		  currentDpr = Math.min(2, Math.max(1, dpr || 1));
		  const [targetW, targetH] = computeSimSize(width, height, currentDpr);

		  if (gl && glCanvas && displayProgram && displayLocs) {
		    if (gl.isContextLost()) {
		      releaseWebGl(false);
		      glRetries++;
		      if (glRetries > 4) {
		        glFailed = true;
		      } else {
		        glRetryAfter = performance.now() + 500 * glRetries;
		      }
		      return false;
		    }
		    if (targetW !== simW || targetH !== simH) {
		      const resizeKey = `${targetW}x${targetH}`;
		      if (resizeKey !== failedResizeKey) {
		        if (resizeTrailTargets(simW, simH, targetW, targetH)) {
		          pendingPosOffsetX += 0.5 * (targetW - simW);
		          pendingPosOffsetY += 0.5 * (targetH - simH);
		          simW = targetW;
		          simH = targetH;
		          glCanvas.width = targetW;
		          glCanvas.height = targetH;
		          failedResizeKey = '';
		        } else {
		          failedResizeKey = resizeKey;
		        }
		      }
		    }
		    return true;
		  }

		  if (glRetryAfter > 0 && performance.now() < glRetryAfter) return false;

		  let context: WebGL2RenderingContext | null = null;
		  try {
		    simW = targetW;
		    simH = targetH;
		    glCanvas = new OffscreenCanvas(simW, simH);
		    const attrs: WebGLContextAttributes = {
		      alpha: true,
		      antialias: false,
		      depth: false,
		      stencil: false,
		      premultipliedAlpha: true,
		      preserveDrawingBuffer: false,
		      powerPreference: 'default',
		    };
		    context = glCanvas.getContext('webgl2', attrs) as WebGL2RenderingContext | null;
		    if (!context || context.isContextLost()) {
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }

		    context.getExtension('EXT_float_blend');
		    const hasFloatRender = Boolean(
		      context.getExtension('EXT_color_buffer_half_float')
		      || context.getExtension('EXT_color_buffer_float'),
		    );

		    let targetA = hasFloatRender ? createTrailTarget(context, simW, simH, true) : null;
		    let targetB = targetA ? createTrailTarget(context, simW, simH, true) : null;
		    if (targetA && targetB) {
		      useHalfFloat = true;
		    } else {
		      if (targetA) {
		        context.deleteFramebuffer(targetA.fbo);
		        context.deleteTexture(targetA.tex);
		      }
		      if (targetB) {
		        context.deleteFramebuffer(targetB.fbo);
		        context.deleteTexture(targetB.tex);
		      }
		      useHalfFloat = false;
		      targetA = createTrailTarget(context, simW, simH, false);
		      targetB = createTrailTarget(context, simW, simH, false);
		    }

		    if (!targetA || !targetB) {
		      if (targetA) {
		        context.deleteFramebuffer(targetA.fbo);
		        context.deleteTexture(targetA.tex);
		      }
		      if (targetB) {
		        context.deleteFramebuffer(targetB.fbo);
		        context.deleteTexture(targetB.tex);
		      }
		      context.getExtension('WEBGL_lose_context')?.loseContext();
		      glFailed = true;
		      glCanvas = null;
		      return false;
		    }

		    const progUpdate = linkProgram(context, UPDATE_VS, DUMMY_FS, ['vPos', 'vAngle']);
		    const progDeposit = linkProgram(context, DEPOSIT_VS, DEPOSIT_FS);
		    const progDiffuse = linkProgram(context, QUAD_VS, DIFFUSE_FS);
		    const progBlit = linkProgram(context, QUAD_VS, BLIT_FS);
		    const progDisplay = linkProgram(context, QUAD_VS, DISPLAY_FS);
		    const progAgentDraw = linkProgram(context, DEPOSIT_VS, AGENT_DRAW_FS);

		    if (!progUpdate || !progDeposit || !progDiffuse || !progBlit || !progDisplay || !progAgentDraw) {
		      gl = context;
		      updateProgram = progUpdate;
		      depositProgram = progDeposit;
		      diffuseProgram = progDiffuse;
		      blitProgram = progBlit;
		      displayProgram = progDisplay;
		      agentDrawProgram = progAgentDraw;
		      trailTex = [targetA.tex, targetB.tex];
		      trailFbo = [targetA.fbo, targetB.fbo];
		      releaseWebGl(true);
		      glFailed = true;
		      return false;
		    }

		    const qBuf = context.createBuffer();
		    const qVao = context.createVertexArray();
		    const tf = context.createTransformFeedback();
		    const aBuf0 = context.createBuffer();
		    const aBuf1 = context.createBuffer();

		    if (!qBuf || !qVao || !tf || !aBuf0 || !aBuf1) {
		      gl = context;
		      updateProgram = progUpdate;
		      depositProgram = progDeposit;
		      diffuseProgram = progDiffuse;
		      blitProgram = progBlit;
		      displayProgram = progDisplay;
		      agentDrawProgram = progAgentDraw;
		      quadBuf = qBuf;
		      quadVao = qVao;
		      transformFeedback = tf;
		      agentBuffers = [aBuf0, aBuf1];
		      trailTex = [targetA.tex, targetB.tex];
		      trailFbo = [targetA.fbo, targetB.fbo];
		      releaseWebGl(true);
		      glFailed = true;
		      return false;
		    }

		    context.bindVertexArray(qVao);
		    context.bindBuffer(context.ARRAY_BUFFER, qBuf);
		    context.bufferData(
		      context.ARRAY_BUFFER,
		      new Float32Array([-1, -1, 1, -1, -1, 1, -1, 1, 1, -1, 1, 1]),
		      context.STATIC_DRAW,
		    );
		    context.enableVertexAttribArray(0);
		    context.vertexAttribPointer(0, 2, context.FLOAT, false, 0, 0);
		    context.bindVertexArray(null);

		    const restoredAgents = pendingSavedState ? buildAgentsFromSavedState(pendingSavedState, simW, simH) : null;
		    const didRestore = restoredAgents !== null;
		    const initialAgents = restoredAgents ?? buildInitialAgents(simW, simH, time);
		    pendingSavedState = null;
		    context.bindBuffer(context.ARRAY_BUFFER, aBuf0);
		    context.bufferData(context.ARRAY_BUFFER, initialAgents, context.DYNAMIC_COPY);
		    context.bindBuffer(context.ARRAY_BUFFER, aBuf1);
		    context.bufferData(context.ARRAY_BUFFER, initialAgents.byteLength, context.DYNAMIC_COPY);
		    context.bindBuffer(context.ARRAY_BUFFER, null);

		    const aVao0 = setupAgentVao(context, aBuf0);
		    const aVao1 = setupAgentVao(context, aBuf1);
		    if (!aVao0 || !aVao1) {
		      gl = context;
		      updateProgram = progUpdate;
		      depositProgram = progDeposit;
		      diffuseProgram = progDiffuse;
		      blitProgram = progBlit;
		      displayProgram = progDisplay;
		      agentDrawProgram = progAgentDraw;
		      quadBuf = qBuf;
		      quadVao = qVao;
		      transformFeedback = tf;
		      agentBuffers = [aBuf0, aBuf1];
		      agentVaos = [aVao0, aVao1];
		      trailTex = [targetA.tex, targetB.tex];
		      trailFbo = [targetA.fbo, targetB.fbo];
		      releaseWebGl(true);
		      glFailed = true;
		      return false;
		    }

		    gl = context;
		    updateProgram = progUpdate;
		    depositProgram = progDeposit;
		    diffuseProgram = progDiffuse;
		    blitProgram = progBlit;
		    displayProgram = progDisplay;
		    agentDrawProgram = progAgentDraw;
		    quadBuf = qBuf;
		    quadVao = qVao;
		    transformFeedback = tf;
		    agentBuffers = [aBuf0, aBuf1];
		    agentVaos = [aVao0, aVao1];
		    trailTex = [targetA.tex, targetB.tex];
		    trailFbo = [targetA.fbo, targetB.fbo];
		    agentPing = 0;
		    trailPing = 0;

		    updateLocs = {
		      trailMap: context.getUniformLocation(progUpdate, 'uTrailMap'),
		      simSize: context.getUniformLocation(progUpdate, 'uSimSize'),
		      posOffset: context.getUniformLocation(progUpdate, 'uPosOffset'),
		      dpr: context.getUniformLocation(progUpdate, 'uDpr'),
		      dt: context.getUniformLocation(progUpdate, 'uDt'),
		      time: context.getUniformLocation(progUpdate, 'uTime'),
		      foodPos: context.getUniformLocation(progUpdate, 'uFoodPos'),
		      foodStrength: context.getUniformLocation(progUpdate, 'uFoodStrength'),
		    };
		    depositLocs = {
		      simSize: context.getUniformLocation(progDeposit, 'uSimSize'),
		      posOffset: context.getUniformLocation(progDeposit, 'uPosOffset'),
		      depositAmount: context.getUniformLocation(progDeposit, 'uDepositAmount'),
		    };
		    diffuseLocs = {
		      trailMap: context.getUniformLocation(progDiffuse, 'uTrailMap'),
		      simSize: context.getUniformLocation(progDiffuse, 'uSimSize'),
		      dt: context.getUniformLocation(progDiffuse, 'uDt'),
		      diffuseRate: context.getUniformLocation(progDiffuse, 'uDiffuseRate'),
		      decayRate: context.getUniformLocation(progDiffuse, 'uDecayRate'),
		      ditherDecay: context.getUniformLocation(progDiffuse, 'uDitherDecay'),
		      time: context.getUniformLocation(progDiffuse, 'uTime'),
		    };
		    blitLocs = {
		      source: context.getUniformLocation(progBlit, 'uSource'),
		      oldSize: context.getUniformLocation(progBlit, 'uOldSize'),
		      newSize: context.getUniformLocation(progBlit, 'uNewSize'),
		    };
		    displayLocs = {
		      trailMap: context.getUniformLocation(progDisplay, 'uTrailMap'),
		      simSize: context.getUniformLocation(progDisplay, 'uSimSize'),
		      dpr: context.getUniformLocation(progDisplay, 'uDpr'),
		      isDark: context.getUniformLocation(progDisplay, 'uIsDark'),
		      foodPos: context.getUniformLocation(progDisplay, 'uFoodPos'),
		      foodEnergy: context.getUniformLocation(progDisplay, 'uFoodEnergy'),
		      time: context.getUniformLocation(progDisplay, 'uTime'),
		    };
		    agentDrawLocs = {
		      simSize: context.getUniformLocation(progAgentDraw, 'uSimSize'),
		      posOffset: context.getUniformLocation(progAgentDraw, 'uPosOffset'),
		      isDark: context.getUniformLocation(progAgentDraw, 'uIsDark'),
		      agentAlpha: context.getUniformLocation(progAgentDraw, 'uAgentAlpha'),
		    };

		    // Pre-warm briefly: on reload restore, rebuild trails along the restored veins immediately;
		    // on fresh start, sprout initial emerging tendrils from the starting point.
		    const warmSteps = didRestore ? RESTORE_PREWARM_STEPS : PREWARM_STEPS;
		    const warmDt = 0.025;
		    for (let s = 0; s < warmSteps; s++) {
		      stepSimulation(warmDt, time + s * warmDt);
		    }

		    glRetryAfter = 0;
		    stableFrames = 0;
		    hasRenderedFrame = false;
		    return true;
		  } catch {
		    context?.getExtension('WEBGL_lose_context')?.loseContext();
		    glFailed = true;
		    glCanvas = null;
		    gl = null;
		    return false;
		  }
		}

		function renderFallback2D(
		  ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
		  width: number,
		  height: number,
		  time: number,
		  isDark: boolean,
		): void {
		  ctx.save();
		  ctx.strokeStyle = isDark ? '#00ff50' : '#058c42';
		  ctx.lineCap = 'round';
		  const [fx, fy] = currentFood(time, width / Math.max(1, height));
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

		let simTime = 0;

		export function setup(api: QuartermasterCanvasSetupApi<SavedSlimeState>): void {
		  simTime = api.time;
		  pendingSavedState = isValidSavedState(api.savedState) ? api.savedState : null;
		  cachedSavedState = pendingSavedState;
		  lastReadbackAt = -Infinity;
		  frameAccum = 0;
		  hasRenderedFrame = false;
		  lastModeKey = '';
		  ensureWebGl(api.width, api.height, api.dpr, api.time);
		}

		export function resize(api: QuartermasterCanvasResizeApi): void {
		  hasRenderedFrame = false;
		  ensureWebGl(api.width, api.height, api.dpr, api.time);
		}

		export function saveState(): SavedSlimeState | undefined {
		  const now = performance.now();
		  if (!cachedSavedState || (now - lastReadbackAt) >= STATE_READBACK_INTERVAL_MS) {
		    captureAgentStateSnapshot();
		  }
		  return cachedSavedState ?? undefined;
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  const { ctx, width, height, dpr, dt, theme, params } = frame;
		  const speed = Number(params.speed ?? 1);
		  const showAgents = params.showAgents !== false;
		  const agentBrightness = Number(params.agentBrightness ?? 1);
		  const isDark = theme.baseMode === 'dark';
		  const modeKey = `${isDark ? 'd' : 'l'}|${width}x${height}@${dpr}`;
		  const forceDraw = !hasRenderedFrame || dt <= 0 || modeKey !== lastModeKey;

		  let stepDt = 0;
		  if (dt > 0) {
		    frameAccum += dt;
		    if (!forceDraw && frameAccum < TARGET_FRAME_INTERVAL - 0.002) {
		      // Skip GPU work on intermediate ticks (e.g. 120Hz -> 30Hz); 2D canvas keeps last frame.
		      return;
		    }
		    const consumed = Math.min(0.05, frameAccum);
		    simTime += consumed * speed;
		    stepDt = consumed * SIM_TIME_SCALE * speed;
		    frameAccum = Math.max(0, Math.min(frameAccum - TARGET_FRAME_INTERVAL, TARGET_FRAME_INTERVAL * 0.5));
		  }

		  lastModeKey = modeKey;
		  ctx.clearRect(0, 0, width, height);

		  if (ensureWebGl(width, height, dpr, simTime) && gl && glCanvas && displayProgram && displayLocs && quadVao) {
		    if (stepDt > 0) {
		      stepSimulation(stepDt, simTime);
		    }

		    const currentTex = trailTex[trailPing];
		    if (currentTex) {
		      const [foodX, foodY, foodEnergy] = currentFood(simTime, simW / Math.max(1, simH));
		      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
		      gl.viewport(0, 0, simW, simH);
		      gl.clearColor(0, 0, 0, 0);
		      gl.clear(gl.COLOR_BUFFER_BIT);
		      gl.useProgram(displayProgram);
		      gl.activeTexture(gl.TEXTURE0);
		      gl.bindTexture(gl.TEXTURE_2D, currentTex);
		      gl.uniform1i(displayLocs.trailMap, 0);
		      gl.uniform2f(displayLocs.simSize, simW, simH);
		      gl.uniform1f(displayLocs.dpr, currentDpr);
		      gl.uniform1f(displayLocs.isDark, isDark ? 1.0 : 0.0);
		      gl.uniform2f(displayLocs.foodPos, foodX, foodY);
		      gl.uniform1f(displayLocs.foodEnergy, foodEnergy);
		      gl.uniform1f(displayLocs.time, simTime);

		      gl.bindVertexArray(quadVao);
		      gl.drawArrays(gl.TRIANGLES, 0, 6);
		      gl.bindVertexArray(null);
		      gl.bindTexture(gl.TEXTURE_2D, null);

		      // Pass 5: Crisp 1-physical-pixel live agent points give Retina-sharp microscopic detail.
		      const currentAgentVao = agentVaos[agentPing];
		      if (showAgents && agentDrawProgram && agentDrawLocs && currentAgentVao) {
		        gl.enable(gl.BLEND);
		        gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
		        gl.useProgram(agentDrawProgram);
		        gl.uniform2f(agentDrawLocs.simSize, simW, simH);
		        gl.uniform2f(agentDrawLocs.posOffset, pendingPosOffsetX, pendingPosOffsetY);
		        gl.uniform1f(agentDrawLocs.isDark, isDark ? 1.0 : 0.0);
		        gl.uniform1f(agentDrawLocs.agentAlpha, Math.min(1, (isDark ? 0.34 : 0.22) * agentBrightness));
		        gl.bindVertexArray(currentAgentVao);
		        gl.drawArrays(gl.POINTS, 0, AGENT_COUNT);
		        gl.bindVertexArray(null);
		        gl.disable(gl.BLEND);
		      }

		      const isExactPixelMatch = simW === Math.floor(width * Math.min(2, Math.max(1, dpr || 1)))
		        && simH === Math.floor(height * Math.min(2, Math.max(1, dpr || 1)));
		      ctx.imageSmoothingEnabled = !isExactPixelMatch;
		      ctx.drawImage(glCanvas, 0, 0, width, height);
		      hasRenderedFrame = true;
		      if (glRetries > 0) {
		        stableFrames++;
		        if (stableFrames >= 120) {
		          glRetries = 0;
		          stableFrames = 0;
		        }
		      }
		      return;
		    }
		  }

		  renderFallback2D(ctx, width, height, simTime, isDark);
		  hasRenderedFrame = true;
		}

		export function cleanup(): void {
		  simTime = 0;
		  releaseWebGl(true);
		  glFailed = false;
		  glRetries = 0;
		  glRetryAfter = 0;
		  frameAccum = 0;
		  hasRenderedFrame = false;
		  lastModeKey = '';
		  pendingSavedState = null;
		  cachedSavedState = null;
		  lastReadbackAt = -Infinity;
		  cachedFoodDuration = 0;
		  cachedFoodSlot = 1;
		  cachedFoodStart = 0;
		  cachedFoodTravel = 0;
		  cachedFoodAspect = 0;
		}
		""";
}
