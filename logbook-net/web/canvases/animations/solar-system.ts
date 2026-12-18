// Quartermaster Canvas Animation Script (TypeScript)
// Top-down heliocentric Solar System with elliptical Keplerian orbits,
// major moons, Saturn's rings, Asteroid & Kuiper belts, and interactive planet inspection.

export const parameters: QuartermasterCanvasParameters = {
  orbitSpeed: { type: 'number', label: 'Orbit Speed', default: 1, min: 0, max: 3, step: 0.1 },
  spinSpeed: { type: 'number', label: 'Planet Spin Speed', default: 1, min: 0, max: 4, step: 0.1 },
  cameraMode: {
    type: 'select',
    label: 'Camera Mode',
    default: 'overview',
    options: [
      { value: 'overview', label: 'Full Solar System' },
      { value: 'tour', label: 'Planet Zoom Tour' },
    ],
  },
  tourTransitionSeconds: { type: 'number', label: 'Zoom Duration (s)', default: 5.5, min: 2, max: 12, step: 0.5 },
  tourDwellSeconds: { type: 'number', label: 'Tour Dwell (s)', default: 7, min: 2, max: 20, step: 1 },
  showOrbits: { type: 'boolean', label: 'Show Orbit Lines', default: true },
  showBelts: { type: 'boolean', label: 'Show Asteroid & Kuiper Belts', default: true },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
  mouseParallax: { type: 'boolean', label: 'Mouse Parallax', default: true },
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

interface SavedSolarSystemState {
  simTime: number;
  tourStopIdx: number;
  tourStopElapsed: number;
  camX: number;
  camY: number;
  camZoom: number;
}

interface CameraStop {
  readonly x: number;
  readonly y: number;
  readonly zoom: number;
  readonly planetIdx: number;
}

interface ScreenMoonLabel {
  readonly name: string;
  readonly x: number;
  readonly y: number;
  readonly alignRight: boolean;
  readonly alpha: number;
}

interface ScreenPlanetLabel {
  readonly name: string;
  readonly x: number;
  readonly y: number;
  readonly hi: number;
}

let bgStars: BgStar[] = [];
let asteroidBelt: BeltBody[] = [];
let kuiperBelt: BeltBody[] = [];
let hoverLevels: number[] = [];
let panX = 0;
let panY = 0;
let camX = 0;
let camY = 0;
let camZoom = 1;
let tourStopIdx = 0;
let tourStopElapsed = 0;
let lastCameraMode = 'overview';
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

export function setup(api: QuartermasterCanvasSetupApi<SavedSolarSystemState>): void {
  simTime = api.time;
  tourStopIdx = 0;
  tourStopElapsed = 0;
  camX = 0;
  camY = 0;
  camZoom = 1;
  lastCameraMode = String(api.params.cameraMode ?? 'overview');
  const saved = api.savedState;
  if (saved && typeof saved === 'object') {
    if (typeof saved.simTime === 'number' && Number.isFinite(saved.simTime)) simTime = saved.simTime;
    if (typeof saved.tourStopIdx === 'number' && Number.isFinite(saved.tourStopIdx) && saved.tourStopIdx >= 0) tourStopIdx = Math.floor(saved.tourStopIdx);
    if (typeof saved.tourStopElapsed === 'number' && Number.isFinite(saved.tourStopElapsed) && saved.tourStopElapsed >= 0) tourStopElapsed = saved.tourStopElapsed;
    if (typeof saved.camX === 'number' && Number.isFinite(saved.camX)) camX = saved.camX;
    if (typeof saved.camY === 'number' && Number.isFinite(saved.camY)) camY = saved.camY;
    if (typeof saved.camZoom === 'number' && Number.isFinite(saved.camZoom) && saved.camZoom >= 0.5) camZoom = saved.camZoom;
  }
  initSystem();
}

export function saveState(): SavedSolarSystemState {
  return {
    simTime,
    tourStopIdx,
    tourStopElapsed,
    camX,
    camY,
    camZoom,
  };
}

function smootherstep(t: number): number {
  const c = Math.max(0, Math.min(1, t));
  return c * c * c * (c * (c * 6 - 15) + 10);
}

function wrapCoord(value: number, span: number): number {
  if (span <= 0) return 0;
  return ((value % span) + span) % span;
}

function planetZoomFor(planet: ComputedPlanet, R: number, minDim: number): number {
  const outermostMoon = planet.spec.moons.length > 0
    ? Math.max(planet.r + 3.5, planet.spec.moons[planet.spec.moons.length - 1].orbitFactor * R)
    : 0;
  const outerRing = planet.spec.rings ? planet.spec.rings.outer * R : 0;
  const featureRadius = Math.max(planet.r * 2.5, outerRing * 1.35, outermostMoon * 1.25);
  const rawZoom = (minDim * 0.27) / Math.max(10, featureRadius);
  return Math.max(2.6, Math.min(11.5, rawZoom));
}

function resolveTourStop(
  stopIdx: number,
  computed: readonly ComputedPlanet[],
  R: number,
  minDim: number,
): CameraStop {
  if (stopIdx % 2 === 1) {
    return { x: 0, y: 0, zoom: 1, planetIdx: -1 };
  }
  const planetIdx = Math.floor(stopIdx / 2) % computed.length;
  const planet = computed[planetIdx];
  return {
    x: planet.x,
    y: planet.y,
    zoom: planetZoomFor(planet, R, minDim),
    planetIdx,
  };
}

type ThreeGroup = InstanceType<typeof THREE.Group>;
type ThreeMesh = InstanceType<typeof THREE.Mesh>;
type ThreeCanvasTexture = InstanceType<typeof THREE.CanvasTexture>;
type ThreeWebGLRenderer = InstanceType<typeof THREE.WebGLRenderer>;
type ThreeScene = InstanceType<typeof THREE.Scene>;
type ThreeOrthographicCamera = InstanceType<typeof THREE.OrthographicCamera>;
type ThreePointLight = InstanceType<typeof THREE.PointLight>;
type ThreeAmbientLight = InstanceType<typeof THREE.AmbientLight>;

interface ThreePlanetNode {
  readonly root: ThreeGroup;
  readonly tiltGroup: ThreeGroup;
  readonly body: ThreeMesh;
  readonly clouds?: ThreeMesh;
  readonly ring?: ThreeMesh;
  readonly moons: ThreeMesh[];
  readonly spinRate: number;
}

interface ThreeSolarStage {
  readonly canvas: OffscreenCanvas;
  readonly renderer: ThreeWebGLRenderer;
  readonly scene: ThreeScene;
  readonly camera: ThreeOrthographicCamera;
  readonly sunMesh: ThreeMesh;
  readonly sunLight: ThreePointLight;
  readonly ambientLight: ThreeAmbientLight;
  readonly planets: ThreePlanetNode[];
  readonly disposables: { dispose: () => void }[];
  width: number;
  height: number;
}

const PLANET_SPIN_RATES: readonly number[] = [
  0.22, // Mercury (slow)
  -0.14, // Venus (retrograde)
  0.65, // Earth
  0.60, // Mars
  1.15, // Jupiter (fast)
  1.02, // Saturn
  -0.72, // Uranus (retrograde)
  0.78, // Neptune
];

const PLANET_TILT_X: readonly number[] = [
  0.34,
  0.38,
  0.48,
  0.46,
  0.36,
  0.54,
  0.62,
  0.46,
];

let threeStage: ThreeSolarStage | null = null;
let threeUnavailable = false;
let spinTime = 0;

// Fast deterministic 3D value noise & fBM evaluated on unit sphere (nx, ny, nz)
// so equirectangular textures have zero polar pinching and zero longitude seam.
function hash3(ix: number, iy: number, iz: number, seed: number): number {
  let n = Math.imul(ix, 374761393) + Math.imul(iy, 668265263) + Math.imul(iz, 2147483647) + Math.imul(seed, 1274126177);
  n = (n ^ (n >>> 13)) >>> 0;
  n = Math.imul(n, 1274126177) >>> 0;
  return ((n ^ (n >>> 16)) >>> 0) / 4294967296;
}

function noise3(x: number, y: number, z: number, seed: number): number {
  const ix = Math.floor(x);
  const iy = Math.floor(y);
  const iz = Math.floor(z);
  const fx = x - ix;
  const fy = y - iy;
  const fz = z - iz;
  const ux = fx * fx * (3 - 2 * fx);
  const uy = fy * fy * (3 - 2 * fy);
  const uz = fz * fz * (3 - 2 * fz);

  const c000 = hash3(ix, iy, iz, seed);
  const c100 = hash3(ix + 1, iy, iz, seed);
  const c010 = hash3(ix, iy + 1, iz, seed);
  const c110 = hash3(ix + 1, iy + 1, iz, seed);
  const c001 = hash3(ix, iy, iz + 1, seed);
  const c101 = hash3(ix + 1, iy, iz + 1, seed);
  const c011 = hash3(ix, iy + 1, iz + 1, seed);
  const c111 = hash3(ix + 1, iy + 1, iz + 1, seed);

  const x00 = c000 + (c100 - c000) * ux;
  const x10 = c010 + (c110 - c010) * ux;
  const x01 = c001 + (c101 - c001) * ux;
  const x11 = c011 + (c111 - c011) * ux;

  const y0 = x00 + (x10 - x00) * uy;
  const y1 = x01 + (x11 - x01) * uy;
  return y0 + (y1 - y0) * uz;
}

function fbm3(x: number, y: number, z: number, seed: number, octaves: number): number {
  let sum = 0;
  let amp = 0.5;
  let freq = 1;
  let norm = 0;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise3(x * freq, y * freq, z * freq, seed + i * 31);
    norm += amp;
    amp *= 0.5;
    freq *= 2.04;
  }
  return sum / norm;
}

function lerpChannel(a: number, b: number, t: number): number {
  const c = Math.max(0, Math.min(1, t));
  return a + (b - a) * c;
}

function mixRgb(
  a: readonly [number, number, number],
  b: readonly [number, number, number],
  t: number,
): [number, number, number] {
  return [
    lerpChannel(a[0], b[0], t),
    lerpChannel(a[1], b[1], t),
    lerpChannel(a[2], b[2], t),
  ];
}

interface ProceduralSurfaceMaps {
  readonly map: ThreeCanvasTexture;
  readonly bumpMap?: ThreeCanvasTexture;
  readonly roughnessMap?: ThreeCanvasTexture;
}

interface CraterCenter {
  readonly x: number;
  readonly y: number;
  readonly z: number;
  readonly radius: number;
  readonly depth: number;
}

function generateSphereCraters(count: number, seed: number): CraterCenter[] {
  const rand = createRng(seed);
  const craters: CraterCenter[] = [];
  for (let i = 0; i < count; i++) {
    const u = rand() * 2 - 1;
    const phi = rand() * TAU;
    const s = Math.sqrt(Math.max(0, 1 - u * u));
    craters.push({
      x: s * Math.cos(phi),
      y: u,
      z: s * Math.sin(phi),
      radius: 0.06 + Math.pow(rand(), 2.2) * 0.24,
      depth: 0.35 + rand() * 0.65,
    });
  }
  return craters;
}

function createProceduralSurfaceMaps(name: string, seed: number): ProceduralSurfaceMaps {
  const texW = 384;
  const texH = 192;
  const colorCanvas = new OffscreenCanvas(texW, texH);
  const colorCtx = colorCanvas.getContext('2d');
  const needsBump = name === 'MERCURY' || name === 'EARTH' || name === 'MARS';
  const needsRoughness = name === 'EARTH';
  const bumpCanvas = needsBump ? new OffscreenCanvas(texW, texH) : null;
  const bumpCtx = bumpCanvas?.getContext('2d') ?? null;
  const roughCanvas = needsRoughness ? new OffscreenCanvas(texW, texH) : null;
  const roughCtx = roughCanvas?.getContext('2d') ?? null;

  const craters = name === 'MERCURY'
    ? generateSphereCraters(44, seed + 7)
    : name === 'MARS'
      ? generateSphereCraters(22, seed + 13)
      : [];

  if (colorCtx) {
    const colorImg = colorCtx.createImageData(texW, texH);
    const colorData = colorImg.data;
    const bumpImg = bumpCtx ? bumpCtx.createImageData(texW, texH) : null;
    const bumpData = bumpImg?.data ?? null;
    const roughImg = roughCtx ? roughCtx.createImageData(texW, texH) : null;
    const roughData = roughImg?.data ?? null;

    for (let py = 0; py < texH; py++) {
      const v = (py + 0.5) / texH;
      const theta = v * Math.PI;
      const sinT = Math.sin(theta);
      const ny = Math.cos(theta);
      const absLat = Math.abs(ny);

      for (let px = 0; px < texW; px++) {
        const u = (px + 0.5) / texW;
        const phi = u * TAU;
        const nx = sinT * Math.cos(phi);
        const nz = sinT * Math.sin(phi);
        const idx = (py * texW + px) * 4;

        let r = 160;
        let g = 160;
        let b = 160;
        let bumpVal = 128;
        let roughVal = 220;

        if (name === 'SUN') {
          const w1 = fbm3(nx * 3.2, ny * 3.2, nz * 3.2, seed, 4);
          const w2 = fbm3(nx * 6.5 + w1 * 1.4, ny * 6.5 - w1 * 1.2, nz * 6.5 + w1 * 1.1, seed + 19, 4);
          const spots = fbm3(nx * 2.1, ny * 2.1, nz * 2.1, seed + 71, 3);
          const hot = Math.max(0, Math.min(1, w2 * 1.25 - 0.12 - (spots < 0.34 ? (0.34 - spots) * 1.5 : 0)));
          const c = hot < 0.5
            ? mixRgb([214, 92, 18], [251, 178, 56], hot * 2)
            : mixRgb([251, 178, 56], [255, 252, 224], (hot - 0.5) * 2);
          r = c[0];
          g = c[1];
          b = c[2];
        } else if (name === 'MERCURY') {
          const base = fbm3(nx * 3.6, ny * 3.6, nz * 3.6, seed, 5);
          let craterH = 0;
          for (let k = 0; k < craters.length; k++) {
            const cr = craters[k];
            const d = Math.hypot(nx - cr.x, ny - cr.y, nz - cr.z) / cr.radius;
            if (d < 1.35) {
              if (d < 0.82) {
                craterH -= (1 - (d / 0.82) * (d / 0.82)) * 0.42 * cr.depth;
              } else {
                const rim = Math.sin(((d - 0.82) / 0.53) * Math.PI);
                craterH += rim * 0.18 * cr.depth;
              }
            }
          }
          const h = Math.max(0, Math.min(1, base + craterH));
          const c = h < 0.52
            ? mixRgb([86, 80, 74], [156, 148, 138], h / 0.52)
            : mixRgb([156, 148, 138], [218, 212, 202], (h - 0.52) / 0.48);
          r = c[0];
          g = c[1];
          b = c[2];
          bumpVal = Math.round(h * 255);
        } else if (name === 'VENUS') {
          const swirl = fbm3(nx * 2.4, ny * 2.4, nz * 2.4, seed, 4);
          const band = fbm3(nx * 2.8 + swirl * 1.1, ny * 5.2 + swirl * 0.5, nz * 2.8 - swirl * 1.1, seed + 41, 4);
          const chevron = Math.sin(ny * 8.5 + swirl * 3.2) * 0.12;
          const t = Math.max(0, Math.min(1, band + chevron));
          const c = t < 0.5
            ? mixRgb([164, 118, 52], [224, 186, 112], t * 2)
            : mixRgb([224, 186, 112], [252, 236, 194], (t - 0.5) * 2);
          r = c[0];
          g = c[1];
          b = c[2];
        } else if (name === 'EARTH') {
          const cont = fbm3(nx * 2.35, ny * 2.35, nz * 2.35, seed, 5);
          const detail = fbm3(nx * 7.2, ny * 7.2, nz * 7.2, seed + 53, 4);
          const moisture = fbm3(nx * 3.4 + 2.1, ny * 3.4, nz * 3.4 - 1.7, seed + 89, 3);
          const iceEdge = 0.80 - detail * 0.10;
          if (absLat > iceEdge) {
            const ice = mixRgb([216, 230, 245], [248, 252, 255], Math.min(1, (absLat - iceEdge) * 8));
            r = ice[0];
            g = ice[1];
            b = ice[2];
            bumpVal = 152;
            roughVal = 200;
          } else if (cont < 0.505) {
            // Deep ocean to turquoise continental shelf
            const shelf = Math.max(0, (cont - 0.34) / 0.165);
            const ocean = mixRgb([14, 44, 108], [32, 108, 178], Math.pow(shelf, 1.5));
            r = ocean[0];
            g = ocean[1];
            b = ocean[2];
            bumpVal = 92;
            roughVal = 72; // Glossy ocean specular
          } else {
            const elev = Math.min(1, (cont - 0.505) / 0.32 + (detail - 0.5) * 0.25);
            const dry = Math.max(0, Math.min(1, (1 - absLat * 1.35) * (1 - moisture * 1.25)));
            const lush = mixRgb([36, 98, 54], [74, 134, 68], detail);
            const desert = mixRgb([176, 148, 96], [208, 182, 126], detail);
            let land = mixRgb(lush, desert, dry * 0.88);
            if (elev > 0.58) {
              const rock = mixRgb([118, 112, 104], [238, 242, 248], Math.min(1, (elev - 0.58) / 0.34));
              land = mixRgb(land, rock, Math.min(1, (elev - 0.58) / 0.25));
            }
            r = land[0];
            g = land[1];
            b = land[2];
            bumpVal = Math.round(135 + Math.max(0, Math.min(1, elev)) * 120);
            roughVal = 228;
          }
        } else if (name === 'MARS') {
          const terrain = fbm3(nx * 2.9, ny * 2.9, nz * 2.9, seed, 5);
          const dust = fbm3(nx * 6.4, ny * 6.4, nz * 6.4, seed + 37, 4);
          let craterH = 0;
          for (let k = 0; k < craters.length; k++) {
            const cr = craters[k];
            const d = Math.hypot(nx - cr.x, ny - cr.y, nz - cr.z) / cr.radius;
            if (d < 1.3) {
              craterH += d < 0.8 ? -(1 - (d / 0.8) * (d / 0.8)) * 0.32 * cr.depth : 0.1 * cr.depth;
            }
          }
          const h = Math.max(0, Math.min(1, terrain + (dust - 0.5) * 0.22 + craterH));
          if (absLat > 0.87 - dust * 0.06) {
            r = 242;
            g = 238;
            b = 232;
            bumpVal = 165;
          } else {
            const c = h < 0.45
              ? mixRgb([106, 44, 28], [182, 84, 48], h / 0.45)
              : mixRgb([182, 84, 48], [234, 152, 102], (h - 0.45) / 0.55);
            r = c[0];
            g = c[1];
            b = c[2];
            bumpVal = Math.round(h * 255);
          }
        } else if (name === 'JUPITER') {
          const turb = fbm3(nx * 3.8, ny * 5.6, nz * 3.8, seed, 4) - 0.5;
          const fine = fbm3(nx * 8.0 + turb * 1.4, ny * 12.0, nz * 8.0 - turb * 1.4, seed + 61, 3) - 0.5;
          const latWarp = ny + turb * 0.11 + fine * 0.04;
          const bandWave = Math.sin(latWarp * 22.0) * 0.5 + 0.5;
          const subBand = Math.sin(latWarp * 46.0 + turb * 3.5) * 0.5 + 0.5;
          const belt = bandWave * 0.72 + subBand * 0.28;
          let c = belt < 0.45
            ? mixRgb([148, 86, 52], [216, 162, 112], belt / 0.45)
            : mixRgb([216, 162, 112], [248, 232, 206], (belt - 0.45) / 0.55);
          // Great Red Spot positioned at southern tropical latitude
          const dSpot = Math.hypot((nx - 0.68) * 1.2, (ny + 0.34) * 2.5, (nz - 0.62) * 1.2);
          if (dSpot < 0.30) {
            const spotT = 1 - dSpot / 0.30;
            c = mixRgb(c, [196, 78, 44], Math.pow(spotT, 0.7) * 0.85);
          }
          // Subtle darker polar hoods
          if (absLat > 0.72) {
            c = mixRgb(c, [122, 104, 92], Math.min(1, (absLat - 0.72) * 2.5));
          }
          r = c[0];
          g = c[1];
          b = c[2];
        } else if (name === 'SATURN') {
          const turb = fbm3(nx * 2.6, ny * 4.4, nz * 2.6, seed, 3) - 0.5;
          const latWarp = ny + turb * 0.06;
          const band = Math.sin(latWarp * 18.0) * 0.5 + 0.5;
          const fine = Math.sin(latWarp * 36.0) * 0.25 + 0.5;
          const t = band * 0.7 + fine * 0.3;
          let c = t < 0.5
            ? mixRgb([172, 142, 88], [224, 198, 138], t * 2)
            : mixRgb([224, 198, 138], [248, 236, 198], (t - 0.5) * 2);
          if (absLat > 0.76) {
            c = mixRgb(c, [138, 136, 118], Math.min(1, (absLat - 0.76) * 2.8));
          }
          r = c[0];
          g = c[1];
          b = c[2];
        } else if (name === 'URANUS') {
          const haze = fbm3(nx * 2.5, ny * 3.5, nz * 2.5, seed, 3);
          const band = Math.sin(ny * 9.0 + haze * 0.8) * 0.14 + 0.55;
          const c = mixRgb([72, 186, 206], [198, 244, 248], Math.max(0, Math.min(1, band + absLat * 0.22)));
          r = c[0];
          g = c[1];
          b = c[2];
        } else if (name === 'NEPTUNE') {
          const turb = fbm3(nx * 3.2, ny * 4.8, nz * 3.2, seed, 4) - 0.5;
          const band = Math.sin((ny + turb * 0.08) * 14.0) * 0.5 + 0.5;
          let c = mixRgb([28, 62, 178], [76, 136, 246], band);
          // High-altitude methane cirrus streaks
          const cirrus = fbm3(nx * 7.5, ny * 16.0, nz * 7.5, seed + 29, 3);
          if (cirrus > 0.67) {
            c = mixRgb(c, [214, 236, 255], Math.min(0.65, (cirrus - 0.67) * 3.2));
          }
          const dSpot = Math.hypot((nx + 0.55) * 1.4, (ny - 0.26) * 2.4, (nz - 0.76) * 1.4);
          if (dSpot < 0.26) {
            c = mixRgb(c, [16, 30, 96], (1 - dSpot / 0.26) * 0.75);
          }
          r = c[0];
          g = c[1];
          b = c[2];
        }

        colorData[idx] = Math.round(r);
        colorData[idx + 1] = Math.round(g);
        colorData[idx + 2] = Math.round(b);
        colorData[idx + 3] = 255;

        if (bumpData) {
          bumpData[idx] = bumpVal;
          bumpData[idx + 1] = bumpVal;
          bumpData[idx + 2] = bumpVal;
          bumpData[idx + 3] = 255;
        }
        if (roughData) {
          roughData[idx] = roughVal;
          roughData[idx + 1] = roughVal;
          roughData[idx + 2] = roughVal;
          roughData[idx + 3] = 255;
        }
      }
    }

    colorCtx.putImageData(colorImg, 0, 0);
    if (bumpCtx && bumpImg) bumpCtx.putImageData(bumpImg, 0, 0);
    if (roughCtx && roughImg) roughCtx.putImageData(roughImg, 0, 0);
  }

  const map = new THREE.CanvasTexture(colorCanvas as unknown as HTMLCanvasElement);
  map.wrapS = THREE.RepeatWrapping;
  map.wrapT = THREE.ClampToEdgeWrapping;
  map.colorSpace = THREE.SRGBColorSpace;
  map.needsUpdate = true;

  let bumpMap: ThreeCanvasTexture | undefined;
  if (bumpCanvas) {
    bumpMap = new THREE.CanvasTexture(bumpCanvas as unknown as HTMLCanvasElement);
    bumpMap.wrapS = THREE.RepeatWrapping;
    bumpMap.wrapT = THREE.ClampToEdgeWrapping;
    bumpMap.needsUpdate = true;
  }

  let roughnessMap: ThreeCanvasTexture | undefined;
  if (roughCanvas) {
    roughnessMap = new THREE.CanvasTexture(roughCanvas as unknown as HTMLCanvasElement);
    roughnessMap.wrapS = THREE.RepeatWrapping;
    roughnessMap.wrapT = THREE.ClampToEdgeWrapping;
    roughnessMap.needsUpdate = true;
  }

  return { map, bumpMap, roughnessMap };
}

function createEarthCloudTexture(): ThreeCanvasTexture {
  const texW = 384;
  const texH = 192;
  const off = new OffscreenCanvas(texW, texH);
  const c = off.getContext('2d');
  if (c) {
    const img = c.createImageData(texW, texH);
    const data = img.data;
    for (let py = 0; py < texH; py++) {
      const theta = ((py + 0.5) / texH) * Math.PI;
      const sinT = Math.sin(theta);
      const ny = Math.cos(theta);
      for (let px = 0; px < texW; px++) {
        const phi = ((px + 0.5) / texW) * TAU;
        const nx = sinT * Math.cos(phi);
        const nz = sinT * Math.sin(phi);
        const swirl = fbm3(nx * 2.2, ny * 2.2, nz * 2.2, 90210, 3);
        const n = fbm3(nx * 4.4 + swirl * 1.1, ny * 5.2, nz * 4.4 - swirl * 1.1, 90241, 4);
        const alpha = n > 0.52 ? Math.min(1, (n - 0.52) * 3.1) : 0;
        const idx = (py * texW + px) * 4;
        data[idx] = 255;
        data[idx + 1] = 255;
        data[idx + 2] = 255;
        data[idx + 3] = Math.round(alpha * 225);
      }
    }
    c.putImageData(img, 0, 0);
  }
  const texture = new THREE.CanvasTexture(off as unknown as HTMLCanvasElement);
  texture.wrapS = THREE.RepeatWrapping;
  texture.wrapT = THREE.ClampToEdgeWrapping;
  texture.colorSpace = THREE.SRGBColorSpace;
  texture.needsUpdate = true;
  return texture;
}

function createAtmosphereMaterial(hexColor: number, intensity: number): InstanceType<typeof THREE.ShaderMaterial> {
  return new THREE.ShaderMaterial({
    uniforms: {
      uColor: { value: new THREE.Color(hexColor) },
      uIntensity: { value: intensity },
    },
    vertexShader: `
      varying vec3 vNormal;
      void main() {
        vNormal = normalize(normalMatrix * normal);
        gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
      }
    `,
    fragmentShader: `
      uniform vec3 uColor;
      uniform float uIntensity;
      varying vec3 vNormal;
      void main() {
        float rim = pow(1.0 - max(0.0, vNormal.z), 3.0);
        gl_FragColor = vec4(uColor, rim * uIntensity);
      }
    `,
    transparent: true,
    blending: THREE.AdditiveBlending,
    depthWrite: false,
  });
}

function createRingTexture(colorHex: string, hasCassini: boolean): ThreeCanvasTexture {
  const size = 256;
  const off = new OffscreenCanvas(size, 1);
  const c = off.getContext('2d');
  if (c) {
    const grad = c.createLinearGradient(0, 0, size, 0);
    if (hasCassini) {
      grad.addColorStop(0, 'rgba(0,0,0,0)');
      grad.addColorStop(0.08, colorHex);
      grad.addColorStop(0.56, colorHex);
      grad.addColorStop(0.61, 'rgba(0,0,0,0.06)');
      grad.addColorStop(0.67, 'rgba(0,0,0,0.06)');
      grad.addColorStop(0.72, colorHex);
      grad.addColorStop(0.95, colorHex);
      grad.addColorStop(1, 'rgba(0,0,0,0)');
    } else {
      grad.addColorStop(0, 'rgba(0,0,0,0)');
      grad.addColorStop(0.2, colorHex);
      grad.addColorStop(0.8, colorHex);
      grad.addColorStop(1, 'rgba(0,0,0,0)');
    }
    c.fillStyle = grad;
    c.fillRect(0, 0, size, 1);
  }
  const texture = new THREE.CanvasTexture(off as unknown as HTMLCanvasElement);
  texture.colorSpace = THREE.SRGBColorSpace;
  texture.needsUpdate = true;
  return texture;
}

function ensureThreeStage(width: number, height: number, dpr: number): ThreeSolarStage | null {
  if (threeUnavailable || typeof THREE === 'undefined' || typeof OffscreenCanvas === 'undefined') {
    return null;
  }

  const targetW = Math.max(1, Math.round(width * dpr));
  const targetH = Math.max(1, Math.round(height * dpr));

  if (!threeStage) {
    try {
      const canvas = new OffscreenCanvas(targetW, targetH);
      const renderer = new THREE.WebGLRenderer({
        canvas,
        alpha: true,
        antialias: true,
        powerPreference: 'high-performance',
      });
      renderer.setSize(targetW, targetH, false);
      renderer.setClearColor(0x000000, 0);
      renderer.outputColorSpace = THREE.SRGBColorSpace;

      const scene = new THREE.Scene();
      const camera = new THREE.OrthographicCamera(-width / 2, width / 2, height / 2, -height / 2, 1, 4000);
      camera.position.set(0, 0, 1200);
      camera.lookAt(0, 0, 0);

      const sunLight = new THREE.PointLight(0xfff5db, 3.2, 0, 0);
      sunLight.position.set(0, 0, 40);
      scene.add(sunLight);

      const ambientLight = new THREE.AmbientLight(0x8aa4c8, 0.36);
      scene.add(ambientLight);

      const disposables: { dispose: () => void }[] = [];
      const sphereGeo = new THREE.SphereGeometry(1, 64, 48);
      const moonGeo = new THREE.SphereGeometry(1, 24, 18);
      disposables.push(sphereGeo, moonGeo);

      const sunMaps = createProceduralSurfaceMaps('SUN', 1001);
      const sunMat = new THREE.MeshBasicMaterial({ map: sunMaps.map });
      const sunMesh = new THREE.Mesh(sphereGeo, sunMat);
      sunMesh.rotation.x = Math.PI * 0.5;
      scene.add(sunMesh);
      disposables.push(sunMaps.map, sunMat);

      const ATMOSPHERE_SPECS: Record<string, { color: number; intensity: number }> = {
        VENUS: { color: 0xffe4a8, intensity: 0.42 },
        EARTH: { color: 0x60b9ff, intensity: 0.62 },
        MARS: { color: 0xf49468, intensity: 0.24 },
        URANUS: { color: 0x8ce8f5, intensity: 0.36 },
        NEPTUNE: { color: 0x5c8dff, intensity: 0.46 },
      };

      const planets: ThreePlanetNode[] = [];
      for (let i = 0; i < PLANETS.length; i++) {
        const spec = PLANETS[i];
        const root = new THREE.Group();
        const tiltGroup = new THREE.Group();
        tiltGroup.rotation.x = PLANET_TILT_X[i] ?? 0.42;
        tiltGroup.rotation.z = spec.perihelionAngle * 0.35;
        root.add(tiltGroup);

        const maps = createProceduralSurfaceMaps(spec.name, 2000 + i * 97);
        const mat = new THREE.MeshStandardMaterial({
          map: maps.map,
          ...(maps.bumpMap ? { bumpMap: maps.bumpMap, bumpScale: spec.name === 'MERCURY' ? 0.045 : 0.03 } : {}),
          ...(maps.roughnessMap ? { roughnessMap: maps.roughnessMap, roughness: 1.0 } : { roughness: 0.86 }),
          metalness: spec.name === 'EARTH' ? 0.08 : 0.03,
        });
        const body = new THREE.Mesh(sphereGeo, mat);
        tiltGroup.add(body);
        disposables.push(maps.map, mat);
        if (maps.bumpMap) disposables.push(maps.bumpMap);
        if (maps.roughnessMap) disposables.push(maps.roughnessMap);

        let clouds: ThreeMesh | undefined;
        if (spec.name === 'EARTH') {
          const cloudTex = createEarthCloudTexture();
          const cloudMat = new THREE.MeshStandardMaterial({
            map: cloudTex,
            transparent: true,
            opacity: 0.68,
            roughness: 0.95,
            depthWrite: false,
          });
          clouds = new THREE.Mesh(sphereGeo, cloudMat);
          clouds.scale.setScalar(1.028);
          tiltGroup.add(clouds);
          disposables.push(cloudTex, cloudMat);
        }

        const atmo = ATMOSPHERE_SPECS[spec.name];
        if (atmo) {
          const atmoMat = createAtmosphereMaterial(atmo.color, atmo.intensity);
          const atmoMesh = new THREE.Mesh(sphereGeo, atmoMat);
          atmoMesh.scale.setScalar(1.06);
          root.add(atmoMesh);
          disposables.push(atmoMat);
        }

        let ring: ThreeMesh | undefined;
        if (spec.rings) {
          const innerRatio = spec.rings.inner / spec.radiusFactor;
          const outerRatio = spec.rings.outer / spec.radiusFactor;
          const ringGeo = new THREE.RingGeometry(innerRatio, outerRatio, 64);
          // Remap ring UVs radially from inner -> outer so 1D radial texture maps cleanly
          const pos = ringGeo.attributes.position;
          const uv = ringGeo.attributes.uv;
          for (let v = 0; v < pos.count; v++) {
            const vx = pos.getX(v);
            const vy = pos.getY(v);
            const dist = Math.hypot(vx, vy);
            const u = (dist - innerRatio) / Math.max(0.001, outerRatio - innerRatio);
            uv.setXY(v, u, 0.5);
          }
          const ringTex = createRingTexture(spec.rings.darkColor, Boolean(spec.rings.cassini));
          const ringMat = new THREE.MeshStandardMaterial({
            map: ringTex,
            transparent: true,
            opacity: spec.rings.alpha,
            side: THREE.DoubleSide,
            roughness: 0.9,
            depthWrite: false,
          });
          ring = new THREE.Mesh(ringGeo, ringMat);
          ring.rotation.x = Math.PI * 0.5;
          tiltGroup.add(ring);
          disposables.push(ringGeo, ringTex, ringMat);
        }

        const moons: ThreeMesh[] = [];
        for (let m = 0; m < spec.moons.length; m++) {
          const moon = spec.moons[m];
          const moonMat = new THREE.MeshStandardMaterial({
            color: moon.darkColor,
            roughness: 0.9,
            metalness: 0.02,
          });
          const moonMesh = new THREE.Mesh(moonGeo, moonMat);
          scene.add(moonMesh);
          moons.push(moonMesh);
          disposables.push(moonMat);
        }

        scene.add(root);
        planets.push({
          root,
          tiltGroup,
          body,
          clouds,
          ring,
          moons,
          spinRate: PLANET_SPIN_RATES[i] ?? 0.6,
        });
      }

      threeStage = {
        canvas,
        renderer,
        scene,
        camera,
        sunMesh,
        sunLight,
        ambientLight,
        planets,
        disposables,
        width: targetW,
        height: targetH,
      };
    } catch {
      threeUnavailable = true;
      return null;
    }
  } else if (threeStage.width !== targetW || threeStage.height !== targetH) {
    threeStage.width = targetW;
    threeStage.height = targetH;
    threeStage.renderer.setSize(targetW, targetH, false);
  }

  return threeStage;
}

export function cleanup(): void {
  if (!threeStage) return;
  for (const item of threeStage.disposables) {
    item.dispose();
  }
  threeStage.renderer.dispose();
  threeStage = null;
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
  viewMinX: number,
  viewMaxX: number,
  viewMinY: number,
  viewMaxY: number,
  pointScale: number,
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
    if (x < viewMinX || x > viewMaxX || y < viewMinY || y > viewMaxY) continue;
    ctx.globalAlpha = b.alpha * (isDark ? 1 : 0.78);
    ctx.fillStyle = isDark ? (b.warm ? darkWarm : darkCool) : (b.warm ? lightWarm : lightCool);
    ctx.beginPath();
    ctx.arc(x, y, b.size * pointScale, 0, TAU);
    ctx.fill();
  }
  ctx.globalAlpha = 1;
}

export function render(frame: QuartermasterCanvasFrame): void {
  initSystem();
  const { ctx, width, height, time, dt, theme, pointer, params } = frame;
  ctx.clearRect(0, 0, width, height);

  const orbitSpeed = Number(params.orbitSpeed ?? 1);
  const spinSpeed = Number(params.spinSpeed ?? 1);
  const cameraMode = String(params.cameraMode ?? 'overview');
  const transitionSeconds = Math.max(2, Math.min(12, Number(params.tourTransitionSeconds ?? 5.5)));
  const dwellSeconds = Math.max(2, Math.min(20, Number(params.tourDwellSeconds ?? 7)));
  const showOrbits = params.showOrbits !== false;
  const showBelts = params.showBelts !== false;
  const mouseEnabled = params.mouseInteraction !== false;
  const parallaxEnabled = mouseEnabled && params.mouseParallax !== false;
  const ptrActive = mouseEnabled && pointer.active;
  simTime += dt * orbitSpeed;
  spinTime += dt * spinSpeed;

  if (cameraMode === 'tour' && lastCameraMode !== 'tour') {
    tourStopIdx = 0;
    tourStopElapsed = 0;
  }
  lastCameraMode = cameraMode;

  const isDark = theme.baseMode === 'dark';
  const accent = theme.accent || '#d6ad4f';
  const minDim = Math.min(width, height);
  const R = minDim * 0.435;

  // Gentle pointer parallax keeping the solar system centered and calm
  const targetPanX = parallaxEnabled && pointer.active ? ((pointer.x / Math.max(1, width)) - 0.5) * -26 : 0;
  const targetPanY = parallaxEnabled && pointer.active ? ((pointer.y / Math.max(1, height)) - 0.5) * -20 : 0;
  const panLerp = Math.min(1, dt * 3.5);
  panX += (targetPanX - panX) * panLerp;
  panY += (targetPanY - panY) * panLerp;

  const screenCenterX = width * 0.5 + panX;
  const screenCenterY = height * 0.5 + panY;

  // 1. Compute all planet positions in world space (Sun at origin 0, 0)
  const sunX = 0;
  const sunY = 0;
  const computed: ComputedPlanet[] = new Array(PLANETS.length);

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
  }

  // 2. Update camera target (Full Solar System overview or Planet Zoom Tour)
  let targetCamX = 0;
  let targetCamY = 0;
  let targetCamZoom = 1;
  let tourFocusedIdx = -1;

  if (cameraMode === 'tour') {
    const stopCount = PLANETS.length * 2;
    const transitionDuration = transitionSeconds;
    const stopDuration = dwellSeconds + transitionDuration;
    tourStopElapsed += dt;
    while (tourStopElapsed >= stopDuration) {
      tourStopElapsed -= stopDuration;
      tourStopIdx = (tourStopIdx + 1) % stopCount;
    }
    const stopIdx = tourStopIdx % stopCount;
    const prevIdx = (stopIdx - 1 + stopCount) % stopCount;

    const currStop = resolveTourStop(stopIdx, computed, R, minDim);
    if (tourStopElapsed < transitionDuration) {
      const prevStop = resolveTourStop(prevIdx, computed, R, minDim);
      const ease = smootherstep(tourStopElapsed / transitionDuration);
      targetCamX = prevStop.x + (currStop.x - prevStop.x) * ease;
      targetCamY = prevStop.y + (currStop.y - prevStop.y) * ease;
      const logZoom = Math.log(prevStop.zoom) + (Math.log(currStop.zoom) - Math.log(prevStop.zoom)) * ease;
      targetCamZoom = Math.exp(logZoom);
      tourFocusedIdx = ease > 0.55 ? currStop.planetIdx : prevStop.planetIdx;
    } else {
      targetCamX = currStop.x;
      targetCamY = currStop.y;
      targetCamZoom = currStop.zoom;
      tourFocusedIdx = currStop.planetIdx;
    }
  }

  const camLerp = 1 - Math.exp(-Math.min(0.1, dt) * 2.8);
  camX += (targetCamX - camX) * camLerp;
  camY += (targetCamY - camY) * camLerp;
  camZoom = Math.exp(Math.log(camZoom) + (Math.log(targetCamZoom) - Math.log(camZoom)) * camLerp);
  if (Math.abs(camZoom - 1) < 0.001 && targetCamZoom === 1) {
    camZoom = 1;
  }

  const worldToScreenX = (wx: number): number => screenCenterX + (wx - camX) * camZoom;
  const worldToScreenY = (wy: number): number => screenCenterY + (wy - camY) * camZoom;
  const worldPtrX = camX + (pointer.x - screenCenterX) / camZoom;
  const worldPtrY = camY + (pointer.y - screenCenterY) / camZoom;

  // 3. Detect hovered planet in world space and blend with tour focus
  let hoveredIdx = -1;
  let bestHoverDist = Infinity;
  if (ptrActive) {
    for (let i = 0; i < computed.length; i++) {
      const p = computed[i];
      const spec = p.spec;
      const moonReach = spec.moons.length > 0
        ? spec.moons[spec.moons.length - 1].orbitFactor * R + 18 / camZoom
        : p.r + 24 / camZoom;
      const hitRadius = Math.max(32 / camZoom, moonReach);
      const d = Math.hypot(worldPtrX - p.x, worldPtrY - p.y);
      if (d < hitRadius && d < bestHoverDist) {
        bestHoverDist = d;
        hoveredIdx = i;
      }
    }
  }

  const hiLerp = Math.min(1, dt * 7);
  for (let i = 0; i < PLANETS.length; i++) {
    const isHovered = i === hoveredIdx;
    const isTourFocused = i === tourFocusedIdx;
    const target = isHovered ? 1 : (isTourFocused ? 0.85 : 0);
    hoverLevels[i] += (target - hoverLevels[i]) * hiLerp;
    if (hoverLevels[i] < 0.005) hoverLevels[i] = 0;
  }

  // 4. Subtle deep-space background nebula wash (screen space, anchored to sun projection)
  const sunScreenX = worldToScreenX(0);
  const sunScreenY = worldToScreenY(0);
  const washR = Math.max(width, height) * 0.68;
  const wash = ctx.createRadialGradient(sunScreenX, sunScreenY, 0, sunScreenX, sunScreenY, washR);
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

  // 5. Twinkling deep-space background stars with subtle camera parallax
  const starPalette = isDark ? DARK_STAR_COLORS : LIGHT_STAR_COLORS;
  const starShiftX = panX * 0.18 - camX * 0.12;
  const starShiftY = panY * 0.18 - camY * 0.12;
  for (let i = 0; i < bgStars.length; i++) {
    const s = bgStars[i];
    const sx = wrapCoord(s.nx * width + starShiftX, width);
    const sy = wrapCoord(s.ny * height + starShiftY, height);
    const twinkle = 0.72 + 0.28 * Math.sin(time * s.speed + s.phase);
    ctx.globalAlpha = s.alpha * twinkle * (isDark ? 1 : 0.42);
    ctx.fillStyle = starPalette[s.tint];
    ctx.beginPath();
    ctx.arc(sx, sy, s.size, 0, TAU);
    ctx.fill();
  }
  ctx.globalAlpha = 1;

  // Enter world-space camera transform
  const strokeScale = 1 / Math.pow(camZoom, 0.72);
  const beltPointScale = 1 / Math.pow(camZoom, 0.45);
  const marginWorld = 24 / camZoom;
  const viewMinX = camX - screenCenterX / camZoom - marginWorld;
  const viewMaxX = camX + (width - screenCenterX) / camZoom + marginWorld;
  const viewMinY = camY - screenCenterY / camZoom - marginWorld;
  const viewMaxY = camY + (height - screenCenterY) / camZoom + marginWorld;

  const moonLabels: ScreenMoonLabel[] = [];
  const planetLabels: ScreenPlanetLabel[] = [];
  const stage = ensureThreeStage(width, height, frame.dpr);
  const useThreeBodies = stage !== null;

  ctx.save();
  ctx.translate(screenCenterX, screenCenterY);
  ctx.scale(camZoom, camZoom);
  ctx.translate(-camX, -camY);

  // 6. Asteroid Belt & Kuiper Belt
  if (showBelts) {
    drawBelt(ctx, asteroidBelt, sunX, sunY, R, simTime, isDark, viewMinX, viewMaxX, viewMinY, viewMaxY, beltPointScale);
    drawBelt(ctx, kuiperBelt, sunX, sunY, R, simTime, isDark, viewMinX, viewMaxX, viewMinY, viewMaxY, beltPointScale);
  }

  // 7. Planet orbital paths and fading orbital wake trails
  for (let i = 0; i < computed.length; i++) {
    const p = computed[i];
    const hi = hoverLevels[i];

    // Full elliptical orbit hairline
    if (showOrbits) {
      ctx.save();
      ctx.beginPath();
      ctx.ellipse(p.cx, p.cy, p.rx, p.ry, p.spec.perihelionAngle, 0, TAU);
      ctx.strokeStyle = isDark ? 'rgba(148, 163, 184, 1)' : 'rgba(71, 85, 105, 1)';
      ctx.lineWidth = 1 * strokeScale;
      ctx.globalAlpha = (isDark ? 0.16 : 0.15) * (1 - hi * 0.45);
      ctx.stroke();

      if (hi > 0.01) {
        ctx.strokeStyle = accent;
        ctx.lineWidth = 1.5 * strokeScale;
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
      ctx.lineWidth = Math.max(0.8, (1 - frac) * (1.6 + hi * 1.1)) * strokeScale;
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

  // 8. Central Sun (2D heliosphere glow + corona; 3D photosphere overlaid via Three.js when available)
  const sunR = Math.max(10, R * 0.052);
  drawSun(ctx, sunX, sunY, sunR, time, isDark, accent);
  if (stage) {
    stage.sunMesh.scale.setScalar(sunR);
    stage.sunMesh.rotation.y = spinTime * 0.14;
    stage.ambientLight.intensity = isDark ? 0.34 : 0.92;
  }

  // 9. Planets, ring systems, and moons (labels queued for crisp screen-space pass)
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
      ctx.lineWidth = 0.75 * strokeScale;
      ctx.globalAlpha = (isDark ? 0.17 : 0.18) + hi * 0.36;
      ctx.beginPath();
      ctx.arc(p.x, p.y, mr, 0, TAU);
      ctx.stroke();
    }
    ctx.globalAlpha = 1;

    if (useThreeBodies && stage) {
      const node = stage.planets[i];
      node.root.position.set(p.x, -p.y, 0);
      node.root.scale.setScalar(r);
      node.body.rotation.y = spinTime * node.spinRate;
      if (node.clouds) {
        node.clouds.rotation.y = spinTime * (node.spinRate * 1.24);
      }
    } else {
      // 2D fallback: Planetary ring system (Saturn & Uranus)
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

          ctx.strokeStyle = ringColor;
          ctx.lineWidth = innerBandW;
          ctx.globalAlpha = spec.rings.alpha * (isDark ? 0.78 : 0.65);
          ctx.beginPath();
          ctx.arc(p.x, p.y, innerR + innerBandW * 0.5, 0, TAU);
          ctx.stroke();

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

        const awayAngle = Math.atan2(-sunDirY, -sunDirX);
        const halfShadow = Math.min(0.45, Math.asin(Math.min(0.95, r / Math.max(r + 1, outerR))));
        ctx.strokeStyle = isDark ? 'rgba(6, 10, 20, 0.72)' : 'rgba(15, 23, 42, 0.22)';
        ctx.lineWidth = ringWidth + 1;
        ctx.globalAlpha = 1;
        ctx.beginPath();
        ctx.arc(p.x, p.y, ringMid, awayAngle - halfShadow, awayAngle + halfShadow);
        ctx.stroke();
      }

      // 2D fallback: Planet body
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

      ctx.strokeStyle = litColor;
      ctx.lineWidth = 0.7 * strokeScale;
      ctx.globalAlpha = isDark ? 0.48 : 0.35;
      const sunAngle = Math.atan2(sunDirY, sunDirX);
      ctx.beginPath();
      ctx.arc(p.x, p.y, r, sunAngle - 1.05, sunAngle + 1.05);
      ctx.stroke();
      ctx.globalAlpha = 1;
    }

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
      ctx.lineWidth = 0.85 * strokeScale;
      ctx.globalAlpha = (isDark ? 0.34 : 0.28) + hi * 0.3;
      ctx.beginPath();
      ctx.arc(p.x, p.y, mr, mAngle, mAngle - dir * 0.55, dir > 0);
      ctx.stroke();

      if (useThreeBodies && stage) {
        const moonMesh = stage.planets[i].moons[m];
        moonMesh.position.set(mx, -my, 0);
        moonMesh.scale.setScalar(mRadius);
        moonMesh.rotation.y = spinTime * 0.55;
      } else {
        ctx.fillStyle = mColor;
        ctx.globalAlpha = isDark ? 0.92 : 0.86;
        ctx.beginPath();
        ctx.arc(mx, my, mRadius, 0, TAU);
        ctx.fill();
      }

      // Moon name label appears smoothly when inspecting or zooming onto its parent planet
      if (hi > 0.12) {
        const smx = worldToScreenX(mx);
        const smy = worldToScreenY(my);
        const spx = worldToScreenX(p.x);
        const alignRight = smx < spx;
        const labelOffset = (alignRight ? -1 : 1) * (mRadius * camZoom + 6);
        const mlX = smx + labelOffset;
        let mlY = smy;
        for (let k = 0; k < placedMoonLabels.length; k++) {
          const prev = placedMoonLabels[k];
          if (Math.abs(mlX - prev.x) < 52 && Math.abs(mlY - prev.y) < 12) {
            mlY = mlY >= prev.y ? prev.y + 12 : prev.y - 12;
          }
        }
        placedMoonLabels.push({ x: mlX, y: mlY });
        moonLabels.push({
          name: moon.name,
          x: mlX,
          y: mlY,
          alignRight,
          alpha: hi * 0.85,
        });
      }
    }
    ctx.globalAlpha = 1;

    // Queue planet label positioned radially outside its rings and outermost moon orbit
    const outermostMoon = spec.moons.length > 0
      ? Math.max(r + 3.5, spec.moons[spec.moons.length - 1].orbitFactor * R)
      : 0;
    const outerRing = spec.rings ? spec.rings.outer * R * (1 + hi * 0.08) : 0;
    const labelClearanceScreen = Math.max(r, outerRing, outermostMoon) * camZoom + 14;
    const rawLx = worldToScreenX(p.x) - sunDirX * labelClearanceScreen;
    const rawLy = worldToScreenY(p.y) - sunDirY * labelClearanceScreen;
    if (rawLx >= -40 && rawLx <= width + 40 && rawLy >= -20 && rawLy <= height + 20) {
      const lx = Math.max(30, Math.min(width - 30, rawLx));
      const ly = Math.max(14, Math.min(height - 14, rawLy));
      planetLabels.push({
        name: spec.name,
        x: lx,
        y: ly,
        hi,
      });
    }
  }

  ctx.restore();

  // Composite spinning 3D Three.js planets, moons, rings, and Sun aligned 1:1 with top-down 2D world
  if (stage) {
    stage.camera.left = -screenCenterX / camZoom;
    stage.camera.right = (width - screenCenterX) / camZoom;
    stage.camera.top = screenCenterY / camZoom;
    stage.camera.bottom = -(height - screenCenterY) / camZoom;
    stage.camera.position.set(camX, -camY, 1200);
    stage.camera.lookAt(camX, -camY, 0);
    stage.camera.updateProjectionMatrix();
    stage.renderer.render(stage.scene, stage.camera);
    ctx.drawImage(stage.canvas, 0, 0, width, height);
  }

  // 10. Crisp screen-space moon & planet labels
  for (let i = 0; i < moonLabels.length; i++) {
    const ml = moonLabels[i];
    if (ml.x < -60 || ml.x > width + 60 || ml.y < -20 || ml.y > height + 20) continue;
    ctx.font = '500 9.5px ui-sans-serif, system-ui, -apple-system, sans-serif';
    ctx.textAlign = ml.alignRight ? 'right' : 'left';
    ctx.textBaseline = 'middle';
    ctx.fillStyle = isDark ? '#e2e8f0' : '#334155';
    ctx.globalAlpha = ml.alpha;
    ctx.fillText(ml.name, ml.x, ml.y);
  }

  for (let i = 0; i < planetLabels.length; i++) {
    const pl = planetLabels[i];
    ctx.font = pl.hi > 0.2
      ? '600 11px ui-sans-serif, system-ui, -apple-system, sans-serif'
      : '500 9px ui-sans-serif, system-ui, -apple-system, sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillStyle = pl.hi > 0.2
      ? accent
      : (isDark ? 'rgba(203, 213, 225, 1)' : 'rgba(51, 65, 85, 1)');
    ctx.globalAlpha = (isDark ? 0.28 : 0.34) + pl.hi * 0.62;
    ctx.fillText(pl.name, pl.x, pl.y);
  }
  ctx.globalAlpha = 1;
}
