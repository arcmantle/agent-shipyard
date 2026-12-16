namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string SolarSystemSlug = "solar-system";

	public const string SolarSystemSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Top-down heliocentric Solar System with elliptical Keplerian orbits,
		// major moons, Saturn's rings, Asteroid & Kuiper belts, and interactive planet inspection.

		export const parameters: QuartermasterCanvasParameters = {
		  orbitSpeed: { type: 'number', label: 'Orbit Speed', default: 1, min: 0, max: 3, step: 0.1 },
		  showOrbits: { type: 'boolean', label: 'Show Orbit Lines', default: true },
		  showBelts: { type: 'boolean', label: 'Show Asteroid & Kuiper Belts', default: true },
		  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
		};

		interface MoonSpec {
		  readonly name: string;
		  readonly orbitFactor: number; // orbit radius relative to system scale R
		  readonly radiusFactor: number;
		  readonly period: number; // seconds per revolution
		  readonly startAngle: number;
		  readonly retrograde?: boolean;
		  readonly darkColor: string;
		  readonly lightColor: string;
		}

		interface PlanetSpec {
		  readonly name: string;
		  readonly semiMajor: number; // semi-major axis relative to R
		  readonly eccentricity: number;
		  readonly perihelionAngle: number; // radians
		  readonly radiusFactor: number;
		  readonly period: number; // seconds per orbit
		  readonly startAngle: number; // initial mean anomaly (radians)
		  readonly darkLit: string;
		  readonly darkBase: string;
		  readonly darkShade: string;
		  readonly lightLit: string;
		  readonly lightBase: string;
		  readonly lightShade: string;
		  readonly trailDark: string;
		  readonly trailLight: string;
		  readonly haloColor?: string;
		  readonly rings?: {
		    readonly inner: number;
		    readonly outer: number;
		    readonly cassini?: number;
		    readonly darkColor: string;
		    readonly lightColor: string;
		    readonly alpha: number;
		  };
		  readonly bands?: readonly string[];
		  readonly moons: readonly MoonSpec[];
		}

		interface BeltBody {
		  readonly semiMajor: number;
		  readonly eccentricity: number;
		  readonly perihelion: number;
		  readonly startAngle: number;
		  readonly angularSpeed: number;
		  readonly size: number;
		  readonly alpha: number;
		  readonly warm: boolean;
		}

		interface BgStar {
		  readonly nx: number;
		  readonly ny: number;
		  readonly size: number;
		  readonly alpha: number;
		  readonly phase: number;
		  readonly speed: number;
		  readonly tint: number;
		}

		interface ComputedPlanet {
		  readonly spec: PlanetSpec;
		  readonly x: number;
		  readonly y: number;
		  readonly r: number;
		  readonly meanAnomaly: number;
		  readonly trueAngle: number;
		  readonly cx: number;
		  readonly cy: number;
		  readonly rx: number;
		  readonly ry: number;
		  readonly cosP: number;
		  readonly sinP: number;
		}

		const TAU = Math.PI * 2;
		const DARK_STAR_COLORS = ['#cbe2ff', '#f8fafc', '#fff0cc'] as const;
		const LIGHT_STAR_COLORS = ['#1d4ed8', '#334155', '#92400e'] as const;

		const PLANETS: readonly PlanetSpec[] = [
		  {
		    name: 'MERCURY',
		    semiMajor: 0.120,
		    eccentricity: 0.08,
		    perihelionAngle: 0.45,
		    radiusFactor: 0.0068,
		    period: 18,
		    startAngle: 0.9,
		    darkLit: '#e2dcd3',
		    darkBase: '#a89f94',
		    darkShade: '#4a4540',
		    lightLit: '#a89f94',
		    lightBase: '#78716c',
		    lightShade: '#44403c',
		    trailDark: 'rgba(196, 188, 178, 0.34)',
		    trailLight: 'rgba(120, 113, 108, 0.28)',
		    moons: [],
		  },
		  {
		    name: 'VENUS',
		    semiMajor: 0.184,
		    eccentricity: 0.012,
		    perihelionAngle: 1.9,
		    radiusFactor: 0.0104,
		    period: 29,
		    startAngle: 3.7,
		    darkLit: '#fff1cc',
		    darkBase: '#e4be74',
		    darkShade: '#7a5928',
		    lightLit: '#eab65c',
		    lightBase: '#c68b2e',
		    lightShade: '#784c13',
		    trailDark: 'rgba(232, 195, 122, 0.34)',
		    trailLight: 'rgba(198, 139, 46, 0.26)',
		    haloColor: 'rgba(255, 224, 150, 0.22)',
		    moons: [],
		  },
		  {
		    name: 'EARTH',
		    semiMajor: 0.258,
		    eccentricity: 0.017,
		    perihelionAngle: 5.1,
		    radiusFactor: 0.0114,
		    period: 42,
		    startAngle: 5.45,
		    darkLit: '#93ddff',
		    darkBase: '#3b82f6',
		    darkShade: '#132a5e',
		    lightLit: '#60a5fa',
		    lightBase: '#2563eb',
		    lightShade: '#1e3a8a',
		    trailDark: 'rgba(96, 165, 250, 0.38)',
		    trailLight: 'rgba(37, 99, 235, 0.28)',
		    haloColor: 'rgba(96, 185, 255, 0.34)',
		    moons: [
		      {
		        name: 'Moon',
		        orbitFactor: 0.025,
		        radiusFactor: 0.0033,
		        period: 5.8,
		        startAngle: 1.2,
		        darkColor: '#e2e8f0',
		        lightColor: '#64748b',
		      },
		    ],
		  },
		  {
		    name: 'MARS',
		    semiMajor: 0.340,
		    eccentricity: 0.05,
		    perihelionAngle: 3.0,
		    radiusFactor: 0.0088,
		    period: 62,
		    startAngle: 2.15,
		    darkLit: '#fba784',
		    darkBase: '#d95d39',
		    darkShade: '#5d2115',
		    lightLit: '#e87a55',
		    lightBase: '#c24124',
		    lightShade: '#7c2412',
		    trailDark: 'rgba(226, 108, 72, 0.34)',
		    trailLight: 'rgba(194, 65, 36, 0.26)',
		    moons: [
		      {
		        name: 'Phobos',
		        orbitFactor: 0.0165,
		        radiusFactor: 0.0021,
		        period: 3.4,
		        startAngle: 0.5,
		        darkColor: '#d6ccc2',
		        lightColor: '#78716c',
		      },
		      {
		        name: 'Deimos',
		        orbitFactor: 0.025,
		        radiusFactor: 0.0018,
		        period: 6.2,
		        startAngle: 3.8,
		        darkColor: '#c4b8ad',
		        lightColor: '#78716c',
		      },
		    ],
		  },
		  {
		    name: 'JUPITER',
		    semiMajor: 0.545,
		    eccentricity: 0.035,
		    perihelionAngle: 0.25,
		    radiusFactor: 0.0225,
		    period: 120,
		    startAngle: 4.15,
		    darkLit: '#f7dec0',
		    darkBase: '#d49d6a',
		    darkShade: '#5c3c24',
		    lightLit: '#e0ad79',
		    lightBase: '#b87a44',
		    lightShade: '#693f1c',
		    trailDark: 'rgba(218, 165, 114, 0.30)',
		    trailLight: 'rgba(184, 122, 68, 0.24)',
		    bands: ['rgba(176, 98, 56, 0.38)', 'rgba(255, 238, 212, 0.32)', 'rgba(148, 86, 52, 0.34)'],
		    moons: [
		      {
		        name: 'Io',
		        orbitFactor: 0.032,
		        radiusFactor: 0.0029,
		        period: 4.2,
		        startAngle: 0.4,
		        darkColor: '#f6d56e',
		        lightColor: '#b45309',
		      },
		      {
		        name: 'Europa',
		        orbitFactor: 0.041,
		        radiusFactor: 0.0026,
		        period: 6.8,
		        startAngle: 2.3,
		        darkColor: '#dbeafe',
		        lightColor: '#475569',
		      },
		      {
		        name: 'Ganymede',
		        orbitFactor: 0.0505,
		        radiusFactor: 0.0036,
		        period: 10.6,
		        startAngle: 4.5,
		        darkColor: '#cbd5e1',
		        lightColor: '#64748b',
		      },
		      {
		        name: 'Callisto',
		        orbitFactor: 0.0605,
		        radiusFactor: 0.0032,
		        period: 16.2,
		        startAngle: 5.9,
		        darkColor: '#94a3b8',
		        lightColor: '#475569',
		      },
		    ],
		  },
		  {
		    name: 'SATURN',
		    semiMajor: 0.728,
		    eccentricity: 0.035,
		    perihelionAngle: 1.62,
		    radiusFactor: 0.0185,
		    period: 178,
		    startAngle: 0.72,
		    darkLit: '#fbf0ce',
		    darkBase: '#d8be82',
		    darkShade: '#62502c',
		    lightLit: '#dec27e',
		    lightBase: '#b69449',
		    lightShade: '#685121',
		    trailDark: 'rgba(222, 198, 138, 0.28)',
		    trailLight: 'rgba(182, 148, 73, 0.22)',
		    rings: {
		      inner: 0.0255,
		      outer: 0.0435,
		      cassini: 0.0365,
		      darkColor: '#e8d5a4',
		      lightColor: '#9c7c38',
		      alpha: 0.72,
		    },
		    moons: [
		      {
		        name: 'Enceladus',
		        orbitFactor: 0.0505,
		        radiusFactor: 0.0022,
		        period: 4.8,
		        startAngle: 1.6,
		        darkColor: '#f1f5f9',
		        lightColor: '#475569',
		      },
		      {
		        name: 'Tethys',
		        orbitFactor: 0.058,
		        radiusFactor: 0.0024,
		        period: 7.4,
		        startAngle: 3.4,
		        darkColor: '#e2e8f0',
		        lightColor: '#64748b',
		      },
		      {
		        name: 'Rhea',
		        orbitFactor: 0.066,
		        radiusFactor: 0.0028,
		        period: 11.2,
		        startAngle: 5.1,
		        darkColor: '#cbd5e1',
		        lightColor: '#64748b',
		      },
		      {
		        name: 'Titan',
		        orbitFactor: 0.0745,
		        radiusFactor: 0.0038,
		        period: 16.8,
		        startAngle: 0.3,
		        darkColor: '#f0b86e',
		        lightColor: '#b45309',
		      },
		    ],
		  },
		  {
		    name: 'URANUS',
		    semiMajor: 0.895,
		    eccentricity: 0.028,
		    perihelionAngle: 3.9,
		    radiusFactor: 0.0142,
		    period: 255,
		    startAngle: 2.85,
		    darkLit: '#cffafe',
		    darkBase: '#67d4e4',
		    darkShade: '#1c5c6b',
		    lightLit: '#67d4e4',
		    lightBase: '#0891b2',
		    lightShade: '#155e75',
		    trailDark: 'rgba(103, 212, 228, 0.28)',
		    trailLight: 'rgba(8, 145, 178, 0.22)',
		    haloColor: 'rgba(125, 224, 238, 0.22)',
		    rings: {
		      inner: 0.0205,
		      outer: 0.0235,
		      darkColor: '#bae6fd',
		      lightColor: '#0e7490',
		      alpha: 0.36,
		    },
		    moons: [
		      {
		        name: 'Ariel',
		        orbitFactor: 0.0295,
		        radiusFactor: 0.0022,
		        period: 6.0,
		        startAngle: 2.2,
		        darkColor: '#e0f2fe',
		        lightColor: '#475569',
		      },
		      {
		        name: 'Titania',
		        orbitFactor: 0.0375,
		        radiusFactor: 0.0027,
		        period: 10.4,
		        startAngle: 4.9,
		        darkColor: '#cbd5e1',
		        lightColor: '#64748b',
		      },
		      {
		        name: 'Oberon',
		        orbitFactor: 0.045,
		        radiusFactor: 0.0025,
		        period: 15.2,
		        startAngle: 0.8,
		        darkColor: '#94a3b8',
		        lightColor: '#475569',
		      },
		    ],
		  },
		  {
		    name: 'NEPTUNE',
		    semiMajor: 1.025,
		    eccentricity: 0.011,
		    perihelionAngle: 0.8,
		    radiusFactor: 0.0138,
		    period: 340,
		    startAngle: 5.05,
		    darkLit: '#f0d98a',
		    darkBase: '#3b66f5',
		    darkShade: '#14236b',
		    lightLit: '#60a5fa',
		    lightBase: '#1d4ed8',
		    lightShade: '#1e3a8a',
		    trailDark: 'rgba(96, 132, 250, 0.28)',
		    trailLight: 'rgba(29, 78, 216, 0.22)',
		    haloColor: 'rgba(79, 125, 255, 0.26)',
		    moons: [
		      {
		        name: 'Proteus',
		        orbitFactor: 0.025,
		        radiusFactor: 0.0020,
		        period: 5.4,
		        startAngle: 3.1,
		        darkColor: '#cbd5e1',
		        lightColor: '#475569',
		      },
		      {
		        name: 'Triton',
		        orbitFactor: 0.038,
		        radiusFactor: 0.0031,
		        period: 11.4,
		        startAngle: 1.1,
		        retrograde: true,
		        darkColor: '#e2d9f3',
		        lightColor: '#4f46e5',
		      },
		    ],
		  },
		];

		function createRng(seed: number): () => number {
		  let state = seed >>> 0;
		  return () => {
		    state = (state + 0x6d2b79f5) >>> 0;
		    let t = Math.imul(state ^ (state >>> 15), 1 | state);
		    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
		    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
		  };
		}

		// Solve Kepler's equation M = E - e * sin(E) via 3 Newton-Raphson iterations
		function solveEccentricAnomaly(meanAnomaly: number, e: number): number {
		  let E = meanAnomaly + e * Math.sin(meanAnomaly);
		  for (let i = 0; i < 3; i++) {
		    const f = E - e * Math.sin(E) - meanAnomaly;
		    const fp = 1 - e * Math.cos(E);
		    E -= f / fp;
		  }
		  return E;
		}

		// Point on a top-down counter-clockwise elliptical orbit (screen Y points downward)
		function orbitPoint(
		  sunX: number,
		  sunY: number,
		  a: number,
		  e: number,
		  cosP: number,
		  sinP: number,
		  eccentricAnomaly: number,
		): [number, number] {
		  const b = a * Math.sqrt(1 - e * e);
		  const lx = a * (Math.cos(eccentricAnomaly) - e);
		  const ly = -b * Math.sin(eccentricAnomaly);
		  return [
		    sunX + lx * cosP - ly * sinP,
		    sunY + lx * sinP + ly * cosP,
		  ];
		}

		let bgStars: BgStar[] = [];
		let asteroidBelt: BeltBody[] = [];
		let kuiperBelt: BeltBody[] = [];
		let hoverLevels: number[] = [];
		let panX = 0;
		let panY = 0;
		let initialized = false;

		function initSystem(): void {
		  if (initialized) return;
		  initialized = true;

		  const rand = createRng(20060824);
		  hoverLevels = PLANETS.map(() => 0);

		  bgStars = [];
		  for (let i = 0; i < 220; i++) {
		    bgStars.push({
		      nx: rand(),
		      ny: rand(),
		      size: 0.45 + rand() * 1.05,
		      alpha: 0.14 + rand() * 0.42,
		      phase: rand() * TAU,
		      speed: 0.45 + rand() * 1.4,
		      tint: rand() < 0.24 ? 0 : rand() < 0.84 ? 1 : 2,
		    });
		  }

		  // Main Asteroid Belt between Mars and Jupiter (includes bright dwarf Ceres)
		  asteroidBelt = [];
		  for (let i = 0; i < 220; i++) {
		    const isCeres = i === 0;
		    const semiMajor = isCeres ? 0.424 : 0.398 + rand() * 0.050;
		    const period = 76 + ((semiMajor - 0.398) / 0.050) * 26;
		    asteroidBelt.push({
		      semiMajor,
		      eccentricity: isCeres ? 0.04 : rand() * 0.06,
		      perihelion: rand() * TAU,
		      startAngle: rand() * TAU,
		      angularSpeed: TAU / period,
		      size: isCeres ? 1.8 : 0.55 + rand() * 0.85,
		      alpha: isCeres ? 0.65 : 0.14 + rand() * 0.24,
		      warm: rand() < 0.45,
		    });
		  }

		  // Outer Kuiper Belt beyond Neptune
		  kuiperBelt = [];
		  for (let i = 0; i < 160; i++) {
		    const semiMajor = 1.09 + rand() * 0.34;
		    const period = 390 + ((semiMajor - 1.09) / 0.34) * 180;
		    kuiperBelt.push({
		      semiMajor,
		      eccentricity: rand() * 0.07,
		      perihelion: rand() * TAU,
		      startAngle: rand() * TAU,
		      angularSpeed: TAU / period,
		      size: 0.55 + rand() * 0.9,
		      alpha: 0.10 + rand() * 0.20,
		      warm: false,
		    });
		  }
		}

		let simTime = 0;

		export function setup(api: QuartermasterCanvasSetupApi): void {
		  simTime = api.time;
		  initSystem();
		}

		function drawSun(
		  ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
		  sunX: number,
		  sunY: number,
		  sunR: number,
		  time: number,
		  isDark: boolean,
		  accent: string,
		): void {
		  const pulse = 1 + 0.03 * Math.sin(time * 1.4) + 0.015 * Math.sin(time * 3.1);

		  // Wide ambient heliosphere glow
		  const outerR = sunR * 5.2 * pulse;
		  const ambient = ctx.createRadialGradient(sunX, sunY, sunR * 0.4, sunX, sunY, outerR);
		  if (isDark) {
		    ambient.addColorStop(0, 'rgba(255, 220, 128, 0.36)');
		    ambient.addColorStop(0.28, 'rgba(255, 166, 62, 0.16)');
		    ambient.addColorStop(0.62, 'rgba(245, 130, 48, 0.045)');
		    ambient.addColorStop(1, 'rgba(245, 130, 48, 0)');
		  } else {
		    ambient.addColorStop(0, 'rgba(245, 158, 11, 0.28)');
		    ambient.addColorStop(0.32, 'rgba(217, 119, 6, 0.11)');
		    ambient.addColorStop(0.7, 'rgba(217, 119, 6, 0.025)');
		    ambient.addColorStop(1, 'rgba(217, 119, 6, 0)');
		  }
		  ctx.fillStyle = ambient;
		  ctx.beginPath();
		  ctx.arc(sunX, sunY, outerR, 0, TAU);
		  ctx.fill();

		  // Subtle rotating solar corona petals
		  ctx.save();
		  ctx.translate(sunX, sunY);
		  ctx.rotate(time * 0.055);
		  const rayCount = 12;
		  for (let i = 0; i < rayCount; i++) {
		    const angle = (i / rayCount) * TAU;
		    const length = sunR * (1.75 + 0.28 * Math.sin(time * 1.1 + i * 1.7));
		    const rayGrad = ctx.createRadialGradient(0, 0, sunR * 0.75, 0, 0, length);
		    rayGrad.addColorStop(0, isDark ? 'rgba(255, 236, 172, 0.24)' : 'rgba(217, 119, 6, 0.16)');
		    rayGrad.addColorStop(1, 'rgba(255, 200, 90, 0)');
		    ctx.fillStyle = rayGrad;
		    ctx.beginPath();
		    ctx.moveTo(0, 0);
		    ctx.arc(0, 0, length, angle - 0.11, angle + 0.11);
		    ctx.closePath();
		    ctx.fill();
		  }
		  ctx.restore();

		  // Crisp luminous photosphere with subtle limb darkening
		  const coreGrad = ctx.createRadialGradient(
		    sunX - sunR * 0.12,
		    sunY - sunR * 0.12,
		    sunR * 0.06,
		    sunX,
		    sunY,
		    sunR,
		  );
		  if (isDark) {
		    coreGrad.addColorStop(0, '#fffef4');
		    coreGrad.addColorStop(0.42, '#ffe894');
		    coreGrad.addColorStop(0.82, '#fba938');
		    coreGrad.addColorStop(1, '#e06c18');
		  } else {
		    coreGrad.addColorStop(0, '#fffbeb');
		    coreGrad.addColorStop(0.38, '#fcd34d');
		    coreGrad.addColorStop(0.82, '#f59e0b');
		    coreGrad.addColorStop(1, '#b45309');
		  }
		  ctx.fillStyle = coreGrad;
		  ctx.beginPath();
		  ctx.arc(sunX, sunY, sunR, 0, TAU);
		  ctx.fill();

		  // Faint inner ring echo tinted with active accent
		  ctx.strokeStyle = accent;
		  ctx.globalAlpha = isDark ? 0.12 : 0.09;
		  ctx.lineWidth = 1;
		  ctx.beginPath();
		  ctx.arc(sunX, sunY, sunR * 1.48, 0, TAU);
		  ctx.stroke();
		  ctx.globalAlpha = 1;
		}

		function drawBelt(
		  ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
		  bodies: readonly BeltBody[],
		  sunX: number,
		  sunY: number,
		  R: number,
		  time: number,
		  isDark: boolean,
		  margin: number,
		  width: number,
		  height: number,
		): void {
		  const darkCool = '#94a3b8';
		  const darkWarm = '#cbd5e1';
		  const lightCool = '#64748b';
		  const lightWarm = '#78716c';

		  for (let i = 0; i < bodies.length; i++) {
		    const b = bodies[i];
		    const M = b.startAngle + time * b.angularSpeed;
		    // First-order Kepler approximation is visually exact for low-eccentricity belt bodies
		    const E = M + b.eccentricity * Math.sin(M);
		    const a = b.semiMajor * R;
		    const cosP = Math.cos(b.perihelion);
		    const sinP = Math.sin(b.perihelion);
		    const [x, y] = orbitPoint(sunX, sunY, a, b.eccentricity, cosP, sinP, E);
		    if (x < -margin || x > width + margin || y < -margin || y > height + margin) continue;
		    ctx.globalAlpha = b.alpha * (isDark ? 1 : 0.78);
		    ctx.fillStyle = isDark ? (b.warm ? darkWarm : darkCool) : (b.warm ? lightWarm : lightCool);
		    ctx.beginPath();
		    ctx.arc(x, y, b.size, 0, TAU);
		    ctx.fill();
		  }
		  ctx.globalAlpha = 1;
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  initSystem();
		  const { ctx, width, height, time, dt, theme, pointer, params } = frame;
		  ctx.clearRect(0, 0, width, height);

		  const orbitSpeed = Number(params.orbitSpeed ?? 1);
		  const showOrbits = params.showOrbits !== false;
		  const showBelts = params.showBelts !== false;
		  const mouseEnabled = params.mouseInteraction !== false;
		  const ptrActive = mouseEnabled && pointer.active;
		  simTime += dt * orbitSpeed;

		  const isDark = theme.baseMode === 'dark';
		  const accent = theme.accent || '#d6ad4f';
		  const minDim = Math.min(width, height);
		  const R = minDim * 0.435;

		  // Gentle pointer parallax keeping the solar system centered and calm
		  const targetPanX = ptrActive ? ((pointer.x / Math.max(1, width)) - 0.5) * -26 : 0;
		  const targetPanY = ptrActive ? ((pointer.y / Math.max(1, height)) - 0.5) * -20 : 0;
		  const panLerp = Math.min(1, dt * 3.5);
		  panX += (targetPanX - panX) * panLerp;
		  panY += (targetPanY - panY) * panLerp;

		  const sunX = width * 0.5 + panX;
		  const sunY = height * 0.5 + panY;

		  // 1. Subtle deep-space background nebula wash
		  const washR = Math.max(width, height) * 0.68;
		  const wash = ctx.createRadialGradient(sunX, sunY, 0, sunX, sunY, washR);
		  if (isDark) {
		    wash.addColorStop(0, 'rgba(30, 41, 66, 0.24)');
		    wash.addColorStop(0.55, 'rgba(15, 23, 42, 0.08)');
		    wash.addColorStop(1, 'rgba(15, 23, 42, 0)');
		  } else {
		    wash.addColorStop(0, 'rgba(217, 119, 6, 0.045)');
		    wash.addColorStop(0.55, 'rgba(148, 163, 184, 0.04)');
		    wash.addColorStop(1, 'rgba(148, 163, 184, 0)');
		  }
		  ctx.fillStyle = wash;
		  ctx.fillRect(0, 0, width, height);

		  // 2. Twinkling deep-space background stars
		  const starPalette = isDark ? DARK_STAR_COLORS : LIGHT_STAR_COLORS;
		  for (let i = 0; i < bgStars.length; i++) {
		    const s = bgStars[i];
		    const sx = s.nx * width + panX * 0.18;
		    const sy = s.ny * height + panY * 0.18;
		    const twinkle = 0.72 + 0.28 * Math.sin(time * s.speed + s.phase);
		    ctx.globalAlpha = s.alpha * twinkle * (isDark ? 1 : 0.42);
		    ctx.fillStyle = starPalette[s.tint];
		    ctx.beginPath();
		    ctx.arc(sx, sy, s.size, 0, TAU);
		    ctx.fill();
		  }
		  ctx.globalAlpha = 1;

		  // 3. Compute all planet positions and detect hovered planet
		  const computed: ComputedPlanet[] = new Array(PLANETS.length);
		  let hoveredIdx = -1;
		  let bestHoverDist = Infinity;

		  for (let i = 0; i < PLANETS.length; i++) {
		    const spec = PLANETS[i];
		    const a = spec.semiMajor * R;
		    const e = spec.eccentricity;
		    const b = a * Math.sqrt(1 - e * e);
		    const cosP = Math.cos(spec.perihelionAngle);
		    const sinP = Math.sin(spec.perihelionAngle);
		    const M = spec.startAngle + (simTime / spec.period) * TAU;
		    const E = solveEccentricAnomaly(M, e);
		    const [x, y] = orbitPoint(sunX, sunY, a, e, cosP, sinP, E);
		    const r = Math.max(2.2, spec.radiusFactor * R);
		    const cx = sunX - a * e * cosP;
		    const cy = sunY - a * e * sinP;
		    const trueAngle = Math.atan2(y - sunY, x - sunX);

		    computed[i] = {
		      spec,
		      x,
		      y,
		      r,
		      meanAnomaly: M,
		      trueAngle,
		      cx,
		      cy,
		      rx: a,
		      ry: b,
		      cosP,
		      sinP,
		    };

		    if (ptrActive) {
		      const moonReach = spec.moons.length > 0
		        ? spec.moons[spec.moons.length - 1].orbitFactor * R + 18
		        : r + 24;
		      const hitRadius = Math.max(32, moonReach);
		      const d = Math.hypot(pointer.x - x, pointer.y - y);
		      if (d < hitRadius && d < bestHoverDist) {
		        bestHoverDist = d;
		        hoveredIdx = i;
		      }
		    }
		  }

		  const hiLerp = Math.min(1, dt * 7);
		  for (let i = 0; i < PLANETS.length; i++) {
		    const target = i === hoveredIdx ? 1 : 0;
		    hoverLevels[i] += (target - hoverLevels[i]) * hiLerp;
		    if (hoverLevels[i] < 0.005) hoverLevels[i] = 0;
		  }

		  // 4. Asteroid Belt & Kuiper Belt
		  if (showBelts) {
		    drawBelt(ctx, asteroidBelt, sunX, sunY, R, simTime, isDark, 16, width, height);
		    drawBelt(ctx, kuiperBelt, sunX, sunY, R, simTime, isDark, 16, width, height);
		  }

		  // 5. Planet orbital paths and fading orbital wake trails
		  for (let i = 0; i < computed.length; i++) {
		    const p = computed[i];
		    const hi = hoverLevels[i];

		    // Full elliptical orbit hairline
		    if (showOrbits) {
		      ctx.save();
		      ctx.beginPath();
		      ctx.ellipse(p.cx, p.cy, p.rx, p.ry, p.spec.perihelionAngle, 0, TAU);
		      ctx.strokeStyle = isDark ? 'rgba(148, 163, 184, 1)' : 'rgba(71, 85, 105, 1)';
		      ctx.lineWidth = 1;
		      ctx.globalAlpha = (isDark ? 0.16 : 0.15) * (1 - hi * 0.45);
		      ctx.stroke();

		      if (hi > 0.01) {
		        ctx.strokeStyle = accent;
		        ctx.lineWidth = 1.5;
		        ctx.globalAlpha = hi * (isDark ? 0.58 : 0.5);
		        ctx.stroke();
		      }
		      ctx.restore();
		    }

		    // Fading motion trail behind the planet along its ellipse
		    const trailSteps = 18;
		    const trailSpan = 0.62;
		    ctx.lineCap = 'round';
		    const trailColor = isDark ? p.spec.trailDark : p.spec.trailLight;
		    let prevX = p.x;
		    let prevY = p.y;
		    for (let s = 1; s <= trailSteps; s++) {
		      const frac = s / trailSteps;
		      const pastM = p.meanAnomaly - frac * trailSpan;
		      const pastE = solveEccentricAnomaly(pastM, p.spec.eccentricity);
		      const [tx, ty] = orbitPoint(sunX, sunY, p.rx, p.spec.eccentricity, p.cosP, p.sinP, pastE);
		      ctx.strokeStyle = hi > 0.25 ? accent : trailColor;
		      ctx.lineWidth = Math.max(0.8, (1 - frac) * (1.6 + hi * 1.1));
		      ctx.globalAlpha = (1 - frac) * (1 - frac) * ((isDark ? 0.85 : 0.72) + hi * 0.15);
		      ctx.beginPath();
		      ctx.moveTo(prevX, prevY);
		      ctx.lineTo(tx, ty);
		      ctx.stroke();
		      prevX = tx;
		      prevY = ty;
		    }
		    ctx.globalAlpha = 1;
		  }

		  // 6. Central Sun
		  const sunR = Math.max(10, R * 0.052);
		  drawSun(ctx, sunX, sunY, sunR, time, isDark, accent);

		  // 7. Planets, ring systems, moons, and labels
		  for (let i = 0; i < computed.length; i++) {
		    const p = computed[i];
		    const spec = p.spec;
		    const hi = hoverLevels[i];
		    const r = p.r * (1 + hi * 0.14);

		    // Direction vector pointing from planet toward the Sun for 3D sunlit shading
		    const dxSun = sunX - p.x;
		    const dySun = sunY - p.y;
		    const distSun = Math.hypot(dxSun, dySun) || 1;
		    const sunDirX = dxSun / distSun;
		    const sunDirY = dySun / distSun;

		    // Subtle planetary atmosphere / hover halo
		    if (spec.haloColor || hi > 0.05) {
		      const haloR = r * (2.6 + hi * 0.9);
		      const haloGrad = ctx.createRadialGradient(p.x, p.y, r * 0.5, p.x, p.y, haloR);
		      haloGrad.addColorStop(0, hi > 0.35 ? accent : (spec.haloColor ?? accent));
		      haloGrad.addColorStop(1, 'transparent');
		      ctx.globalAlpha = (spec.haloColor ? (isDark ? 0.55 : 0.32) : 0) + hi * 0.32;
		      ctx.fillStyle = haloGrad;
		      ctx.beginPath();
		      ctx.arc(p.x, p.y, haloR, 0, TAU);
		      ctx.fill();
		      ctx.globalAlpha = 1;
		    }

		    // Moon orbit rings around the planet
		    for (let m = 0; m < spec.moons.length; m++) {
		      const moon = spec.moons[m];
		      const mr = Math.max(r + 3.5, moon.orbitFactor * R);
		      ctx.strokeStyle = hi > 0.25
		        ? accent
		        : (isDark ? 'rgba(148, 163, 184, 1)' : 'rgba(71, 85, 105, 1)');
		      ctx.lineWidth = 0.75;
		      ctx.globalAlpha = (isDark ? 0.17 : 0.18) + hi * 0.36;
		      ctx.beginPath();
		      ctx.arc(p.x, p.y, mr, 0, TAU);
		      ctx.stroke();
		    }
		    ctx.globalAlpha = 1;

		    // Planetary ring system (Saturn & Uranus) viewed from above with anti-solar shadow
		    if (spec.rings) {
		      const innerR = spec.rings.inner * R * (1 + hi * 0.08);
		      const outerR = spec.rings.outer * R * (1 + hi * 0.08);
		      const ringMid = (innerR + outerR) * 0.5;
		      const ringWidth = Math.max(1.2, outerR - innerR);
		      const ringColor = isDark ? spec.rings.darkColor : spec.rings.lightColor;

		      if (spec.rings.cassini) {
		        const cassiniR = spec.rings.cassini * R * (1 + hi * 0.08);
		        const innerBandW = Math.max(1, cassiniR - innerR - 0.9);
		        const outerBandW = Math.max(0.9, outerR - cassiniR - 0.9);

		        // Bright inner B ring
		        ctx.strokeStyle = ringColor;
		        ctx.lineWidth = innerBandW;
		        ctx.globalAlpha = spec.rings.alpha * (isDark ? 0.78 : 0.65);
		        ctx.beginPath();
		        ctx.arc(p.x, p.y, innerR + innerBandW * 0.5, 0, TAU);
		        ctx.stroke();

		        // Outer A ring beyond Cassini Division
		        ctx.lineWidth = outerBandW;
		        ctx.globalAlpha = spec.rings.alpha * (isDark ? 0.52 : 0.45);
		        ctx.beginPath();
		        ctx.arc(p.x, p.y, cassiniR + 0.9 + outerBandW * 0.5, 0, TAU);
		        ctx.stroke();
		      } else {
		        ctx.strokeStyle = ringColor;
		        ctx.lineWidth = ringWidth;
		        ctx.globalAlpha = spec.rings.alpha * (isDark ? 0.75 : 0.65);
		        ctx.beginPath();
		        ctx.arc(p.x, p.y, ringMid, 0, TAU);
		        ctx.stroke();
		      }

		      // Subtle planet shadow cast across the anti-solar side of the rings
		      const awayAngle = Math.atan2(-sunDirY, -sunDirX);
		      const halfShadow = Math.min(0.45, Math.asin(Math.min(0.95, r / Math.max(r + 1, outerR))));
		      ctx.strokeStyle = isDark ? 'rgba(6, 10, 20, 0.72)' : 'rgba(15, 23, 42, 0.22)';
		      ctx.lineWidth = ringWidth + 1;
		      ctx.globalAlpha = 1;
		      ctx.beginPath();
		      ctx.arc(p.x, p.y, ringMid, awayAngle - halfShadow, awayAngle + halfShadow);
		      ctx.stroke();
		    }

		    // Planet body with dynamic Sun-facing spherical shading
		    const litColor = isDark ? spec.darkLit : spec.lightLit;
		    const baseColor = isDark ? spec.darkBase : spec.lightBase;
		    const shadeColor = isDark ? spec.darkShade : spec.lightShade;
		    const grad = ctx.createRadialGradient(
		      p.x + sunDirX * r * 0.42,
		      p.y + sunDirY * r * 0.42,
		      r * 0.08,
		      p.x - sunDirX * r * 0.15,
		      p.y - sunDirY * r * 0.15,
		      r * 1.15,
		    );
		    grad.addColorStop(0, litColor);
		    grad.addColorStop(0.55, baseColor);
		    grad.addColorStop(1, shadeColor);

		    ctx.fillStyle = grad;
		    ctx.beginPath();
		    ctx.arc(p.x, p.y, r, 0, TAU);
		    ctx.fill();

		    // Subtle cloud bands on Jupiter
		    if (spec.bands && r >= 5) {
		      ctx.save();
		      ctx.beginPath();
		      ctx.arc(p.x, p.y, r, 0, TAU);
		      ctx.clip();
		      ctx.translate(p.x, p.y);
		      ctx.rotate(spec.perihelionAngle + 0.45);
		      for (let b = 0; b < spec.bands.length; b++) {
		        const offset = (b - 1) * r * 0.48;
		        ctx.fillStyle = spec.bands[b];
		        ctx.fillRect(-r, offset - r * 0.14, r * 2, r * 0.24);
		      }
		      ctx.restore();
		    }

		    // Crisp backlit rim on sunlit side
		    ctx.strokeStyle = litColor;
		    ctx.lineWidth = 0.7;
		    ctx.globalAlpha = isDark ? 0.48 : 0.35;
		    const sunAngle = Math.atan2(sunDirY, sunDirX);
		    ctx.beginPath();
		    ctx.arc(p.x, p.y, r, sunAngle - 1.05, sunAngle + 1.05);
		    ctx.stroke();
		    ctx.globalAlpha = 1;

		    // Moons orbiting the planet
		    const placedMoonLabels: { x: number; y: number }[] = [];
		    for (let m = 0; m < spec.moons.length; m++) {
		      const moon = spec.moons[m];
		      const mr = Math.max(r + 3.5, moon.orbitFactor * R);
		      const dir = moon.retrograde ? 1 : -1; // -1 is counter-clockwise in canvas coordinates
		      const mAngle = moon.startAngle + dir * (simTime / moon.period) * TAU;
		      const mx = p.x + Math.cos(mAngle) * mr;
		      const my = p.y + Math.sin(mAngle) * mr;
		      const mRadius = Math.max(1.15, moon.radiusFactor * R) * (1 + hi * 0.22);
		      const mColor = isDark ? moon.darkColor : moon.lightColor;

		      // Tiny fading wake arc behind each moon
		      ctx.strokeStyle = hi > 0.3 ? accent : mColor;
		      ctx.lineWidth = 0.85;
		      ctx.globalAlpha = (isDark ? 0.34 : 0.28) + hi * 0.3;
		      ctx.beginPath();
		      ctx.arc(p.x, p.y, mr, mAngle, mAngle - dir * 0.55, dir > 0);
		      ctx.stroke();

		      // Moon dot
		      ctx.fillStyle = mColor;
		      ctx.globalAlpha = isDark ? 0.92 : 0.86;
		      ctx.beginPath();
		      ctx.arc(mx, my, mRadius, 0, TAU);
		      ctx.fill();

		      // Moon name label appears smoothly when inspecting its parent planet
		      if (hi > 0.12) {
		        const alignRight = mx < p.x;
		        const labelOffset = (alignRight ? -1 : 1) * (mRadius + 5);
		        const mlX = mx + labelOffset;
		        let mlY = my;
		        for (let k = 0; k < placedMoonLabels.length; k++) {
		          const prev = placedMoonLabels[k];
		          if (Math.abs(mlX - prev.x) < 46 && Math.abs(mlY - prev.y) < 11) {
		            mlY = mlY >= prev.y ? prev.y + 11 : prev.y - 11;
		          }
		        }
		        placedMoonLabels.push({ x: mlX, y: mlY });
		        ctx.font = '500 9px ui-sans-serif, system-ui, -apple-system, sans-serif';
		        ctx.textAlign = alignRight ? 'right' : 'left';
		        ctx.textBaseline = 'middle';
		        ctx.fillStyle = isDark ? '#e2e8f0' : '#334155';
		        ctx.globalAlpha = hi * 0.85;
		        ctx.fillText(moon.name, mlX, mlY);
		      }
		    }
		    ctx.globalAlpha = 1;

		    // Planet label positioned radially outside its rings and outermost moon orbit
		    const outermostMoon = spec.moons.length > 0
		      ? Math.max(r + 3.5, spec.moons[spec.moons.length - 1].orbitFactor * R)
		      : 0;
		    const outerRing = spec.rings ? spec.rings.outer * R * (1 + hi * 0.08) : 0;
		    const labelClearance = Math.max(r, outerRing, outermostMoon) + 13;
		    const lx = Math.max(30, Math.min(width - 30, p.x - sunDirX * labelClearance));
		    const ly = Math.max(14, Math.min(height - 14, p.y - sunDirY * labelClearance));
		    ctx.font = hi > 0.2
		      ? '600 10.5px ui-sans-serif, system-ui, -apple-system, sans-serif'
		      : '500 9px ui-sans-serif, system-ui, -apple-system, sans-serif';
		    ctx.textAlign = 'center';
		    ctx.textBaseline = 'middle';
		    ctx.fillStyle = hi > 0.2
		      ? accent
		      : (isDark ? 'rgba(203, 213, 225, 1)' : 'rgba(51, 65, 85, 1)');
		    ctx.globalAlpha = (isDark ? 0.28 : 0.34) + hi * 0.62;
		    ctx.fillText(spec.name, lx, ly);
		    ctx.globalAlpha = 1;
		  }
		}
		""";
}
