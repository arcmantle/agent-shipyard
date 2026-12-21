// Canvas Animation Script (TypeScript)
// Real J2000 Milky Way and famous night-sky constellations in conformal stereographic
// projection, rendered in native WebGPU with instanced nebulae, anti-aliased lines,
// SDF stars with diffraction spikes, and a composited label overlay.

export const contextType: CanvasContextType = 'webgpu';

export const parameters: CanvasParameters = {
  rotationSpeed: { type: 'number', label: 'Sky Rotation Speed', default: 1, min: 0, max: 3, step: 0.1 },
  showLines: { type: 'boolean', label: 'Show Constellation Lines', default: true },
  showLabels: { type: 'boolean', label: 'Show Constellation Labels', default: true },
  mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true },
};

type Vec3 = [number, number, number];
// [raHours, decDeg, visualMag, spectralTint (0=blue, 1=white, 2=gold, 3=amber), optionalStarName]
type RawStar = readonly [number, number, number, number, string?];

interface RawConstellation {
  readonly name: string;
  readonly stars: readonly RawStar[];
  readonly lines: readonly (readonly [number, number])[];
}

interface CompiledStar {
  readonly vec: Vec3;
  readonly mag: number;
  readonly tint: number;
  readonly radius: number;
  readonly phase: number;
  readonly speed: number;
  readonly name?: string;
}

interface CompiledConstellation {
  readonly name: string;
  readonly stars: readonly CompiledStar[];
  readonly lines: readonly (readonly [number, number])[];
  readonly center: Vec3;
  highlight: number;
}

interface FieldStar {
  readonly vec: Vec3;
  readonly size: number;
  readonly alpha: number;
  readonly phase: number;
  readonly speed: number;
  readonly tint: number;
}

interface NebulaPatch {
  readonly vec: Vec3;
  readonly radiusFactor: number;
  readonly alpha: number;
  readonly accentMix: boolean;
}

const DEG = Math.PI / 180;

function eqToVec(raHours: number, decDeg: number): Vec3 {
  const ra = raHours * 15 * DEG;
  const dec = decDeg * DEG;
  const cd = Math.cos(dec);
  return [cd * Math.cos(ra), cd * Math.sin(ra), Math.sin(dec)];
}

function dot(a: Vec3, b: Vec3): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

function cross(a: Vec3, b: Vec3): Vec3 {
  return [
    a[1] * b[2] - a[2] * b[1],
    a[2] * b[0] - a[0] * b[2],
    a[0] * b[1] - a[1] * b[0],
  ];
}

function normalize(v: Vec3): Vec3 {
  const len = Math.hypot(v[0], v[1], v[2]) || 1;
  return [v[0] / len, v[1] / len, v[2] / len];
}

// J2000 Galactic coordinate basis: North Galactic Pole & Galactic Center (Sagittarius)
const NGP: Vec3 = eqToVec(192.85948 / 15, 27.12825);
const GAL_U0: Vec3 = eqToVec(266.405 / 15, -28.936);
const GAL_U90: Vec3 = normalize(cross(NGP, GAL_U0));
const CELESTIAL_NORTH: Vec3 = [0, 0, 1];

function galToVec(lDeg: number, bDeg: number): Vec3 {
  const l = lDeg * DEG;
  const b = bDeg * DEG;
  const cl = Math.cos(l);
  const sl = Math.sin(l);
  const cb = Math.cos(b);
  const sb = Math.sin(b);
  return [
    cb * (cl * GAL_U0[0] + sl * GAL_U90[0]) + sb * NGP[0],
    cb * (cl * GAL_U0[1] + sl * GAL_U90[1]) + sb * NGP[1],
    cb * (cl * GAL_U0[2] + sl * GAL_U90[2]) + sb * NGP[2],
  ];
}

const RAW_CONSTELLATIONS: readonly RawConstellation[] = [
  // --- Famous Milky Way Galactic Band Constellations ---
  {
    name: 'ORION',
    stars: [
      [5.919, 7.407, 0.42, 3, 'Betelgeuse'],
      [5.242, -8.202, 0.13, 0, 'Rigel'],
      [5.419, 6.35, 1.64, 0, 'Bellatrix'],
      [5.533, -0.299, 2.23, 0, 'Mintaka'],
      [5.604, -1.202, 1.69, 0, 'Alnilam'],
      [5.679, -1.943, 1.77, 0, 'Alnitak'],
      [5.796, -9.67, 2.09, 0, 'Saiph'],
      [5.586, 9.934, 3.33, 0, 'Meissa'],
      [5.591, -5.91, 2.77, 0],
      [4.831, 6.961, 3.19, 1],
      [4.853, 5.605, 3.69, 0],
      [4.843, 8.9, 4.35, 1],
      [4.904, 2.441, 3.72, 0],
      [6.199, 14.209, 4.48, 0],
      [5.906, 20.276, 4.41, 2],
    ],
    lines: [
      [7, 0], [7, 2], [0, 2], [0, 5], [2, 3], [3, 4], [4, 5],
      [5, 6], [3, 1], [6, 1], [4, 8], [2, 9], [11, 9], [9, 10],
      [10, 12], [0, 13], [13, 14],
    ],
  },
  {
    name: 'CASSIOPEIA',
    stars: [
      [0.153, 59.15, 2.28, 1, 'Caph'],
      [0.675, 56.537, 2.24, 2, 'Schedar'],
      [0.945, 60.717, 2.15, 0, 'Navi'],
      [1.43, 60.235, 2.68, 1, 'Ruchbah'],
      [1.907, 63.67, 3.37, 0, 'Segin'],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4]],
  },
  {
    name: 'CYGNUS',
    stars: [
      [20.69, 45.28, 1.25, 1, 'Deneb'],
      [20.37, 40.257, 2.23, 2, 'Sadr'],
      [19.512, 27.96, 3.05, 2, 'Albireo'],
      [20.77, 33.97, 2.48, 2, 'Gienah'],
      [21.216, 30.227, 3.21, 2],
      [19.75, 45.131, 2.87, 0],
      [19.495, 51.729, 3.76, 1],
      [19.285, 53.368, 3.79, 2],
    ],
    lines: [[0, 1], [1, 2], [1, 3], [3, 4], [1, 5], [5, 6], [6, 7]],
  },
  {
    name: 'SCORPIUS',
    stars: [
      [16.091, -19.805, 2.56, 0, 'Graffias'],
      [16.006, -22.622, 2.29, 0, 'Dschubba'],
      [15.981, -26.114, 2.89, 0],
      [16.353, -25.593, 2.9, 0],
      [16.49, -26.432, 0.96, 3, 'Antares'],
      [16.598, -28.216, 2.82, 0],
      [16.836, -34.293, 2.29, 2],
      [16.865, -38.047, 3.0, 0],
      [16.909, -42.362, 3.62, 3],
      [17.203, -43.239, 3.33, 1],
      [17.622, -42.998, 1.86, 1, 'Sargas'],
      [17.793, -40.127, 2.99, 1],
      [17.708, -39.03, 2.39, 0],
      [17.56, -37.104, 1.62, 0, 'Shaula'],
      [17.513, -37.296, 2.7, 0, 'Lesath'],
    ],
    lines: [
      [0, 1], [1, 2], [1, 3], [3, 4], [4, 5], [5, 6], [6, 7],
      [7, 8], [8, 9], [9, 10], [10, 11], [11, 12], [12, 13], [13, 14],
    ],
  },
  {
    name: 'SAGITTARIUS',
    stars: [
      [18.35, -29.828, 2.72, 3, 'Kaus Media'],
      [18.403, -34.385, 1.79, 0, 'Kaus Australis'],
      [18.097, -30.424, 2.98, 2, 'Alnasl'],
      [18.466, -25.422, 2.82, 2, 'Kaus Borealis'],
      [18.761, -26.991, 3.17, 0],
      [19.043, -29.88, 2.6, 1, 'Ascella'],
      [19.115, -27.67, 3.32, 2],
      [18.921, -26.297, 2.05, 0, 'Nunki'],
    ],
    lines: [
      [2, 0], [2, 1], [0, 1], [0, 3], [3, 4], [0, 4],
      [4, 5], [1, 5], [4, 7], [7, 6], [6, 5],
    ],
  },
  {
    name: 'CRUX',
    stars: [
      [12.443, -63.099, 0.77, 0, 'Acrux'],
      [12.519, -57.113, 1.64, 3, 'Gacrux'],
      [12.795, -59.689, 1.25, 0, 'Mimosa'],
      [12.252, -58.749, 2.79, 0],
    ],
    lines: [[0, 1], [2, 3]],
  },
  {
    name: 'CENTAURUS',
    stars: [
      [14.66, -60.834, -0.01, 2, 'Alpha Centauri'],
      [14.064, -60.373, 0.61, 0, 'Hadar'],
      [13.665, -53.466, 2.29, 0],
      [13.926, -47.288, 2.55, 0],
      [14.592, -42.158, 2.33, 0],
      [14.111, -36.37, 2.06, 2, 'Menkent'],
      [13.343, -36.712, 2.75, 1],
      [12.692, -48.96, 2.2, 1],
      [12.139, -50.722, 2.58, 0],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [5, 6], [6, 7], [7, 2], [7, 8]],
  },
  {
    name: 'AQUILA',
    stars: [
      [19.846, 8.868, 0.76, 1, 'Altair'],
      [19.771, 10.613, 2.72, 3, 'Tarazed'],
      [19.922, 6.407, 3.71, 2],
      [19.09, 13.863, 2.99, 1],
      [19.425, 3.115, 3.36, 1],
      [19.104, -4.883, 3.43, 0],
      [20.188, -0.821, 3.24, 0],
      [19.874, 1.006, 3.87, 2],
    ],
    lines: [[1, 0], [0, 2], [1, 3], [3, 4], [4, 5], [4, 7], [7, 2], [7, 6]],
  },
  {
    name: 'LYRA',
    stars: [
      [18.616, 38.784, 0.03, 0, 'Vega'],
      [18.739, 39.67, 4.67, 1],
      [18.746, 37.605, 4.34, 1],
      [18.908, 36.899, 4.22, 3],
      [18.982, 32.69, 3.25, 0, 'Sulafat'],
      [18.835, 33.363, 3.52, 0, 'Sheliak'],
    ],
    lines: [[0, 1], [1, 2], [2, 0], [2, 3], [3, 4], [4, 5], [5, 2]],
  },
  {
    name: 'PERSEUS',
    stars: [
      [3.405, 49.861, 1.79, 2, 'Mirfak'],
      [3.08, 53.506, 2.91, 2],
      [2.845, 55.895, 3.77, 3],
      [3.715, 47.788, 3.01, 0],
      [3.964, 40.01, 2.9, 0],
      [3.902, 31.884, 2.84, 0],
      [3.136, 40.956, 2.09, 0, 'Algol'],
      [3.086, 38.84, 3.32, 3],
      [3.151, 49.613, 4.05, 2],
    ],
    lines: [[2, 1], [1, 0], [0, 3], [3, 4], [4, 5], [0, 8], [8, 6], [6, 7]],
  },
  {
    name: 'AURIGA',
    stars: [
      [5.278, 45.998, 0.08, 2, 'Capella'],
      [5.992, 44.947, 1.9, 1, 'Menkalinan'],
      [5.995, 37.213, 2.65, 1],
      [5.438, 28.607, 1.65, 0, 'Elnath'],
      [4.95, 33.166, 2.69, 3],
      [5.033, 43.823, 3.03, 1],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [5, 0]],
  },
  {
    name: 'TAURUS',
    stars: [
      [4.599, 16.509, 0.87, 3, 'Aldebaran'],
      [4.478, 15.871, 3.4, 1],
      [4.33, 15.628, 3.65, 2],
      [4.382, 17.543, 3.77, 2],
      [4.477, 19.18, 3.53, 2],
      [5.438, 28.607, 1.65, 0],
      [5.627, 21.143, 2.97, 0],
      [3.791, 24.105, 2.85, 0, 'Pleiades'],
      [4.011, 12.49, 3.41, 0],
    ],
    lines: [[6, 0], [0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [2, 8], [4, 7]],
  },
  {
    name: 'GEMINI',
    stars: [
      [7.577, 31.888, 1.58, 1, 'Castor'],
      [7.755, 28.026, 1.16, 2, 'Pollux'],
      [7.185, 30.245, 4.41, 3],
      [6.732, 25.131, 3.06, 2],
      [6.383, 22.514, 2.87, 3],
      [6.248, 22.507, 3.31, 3],
      [7.335, 21.982, 3.5, 1],
      [7.068, 20.57, 4.01, 2],
      [6.629, 16.399, 1.93, 1, 'Alhena'],
      [6.754, 12.896, 3.35, 1],
    ],
    lines: [[0, 1], [0, 2], [2, 3], [3, 4], [4, 5], [1, 6], [6, 7], [7, 8], [6, 9], [2, 6]],
  },
  {
    name: 'CANIS MAJOR',
    stars: [
      [6.752, -16.716, -1.46, 0, 'Sirius'],
      [6.378, -17.956, 1.98, 0, 'Mirzam'],
      [7.063, -15.633, 4.11, 0],
      [7.14, -26.393, 1.83, 2, 'Wezen'],
      [6.977, -28.972, 1.5, 0, 'Adhara'],
      [7.402, -29.303, 2.45, 0, 'Aludra'],
      [7.05, -23.833, 3.02, 0],
    ],
    lines: [[1, 0], [0, 2], [0, 6], [6, 3], [3, 4], [3, 5]],
  },
  {
    name: 'CANIS MINOR',
    stars: [
      [7.655, 5.225, 0.4, 1, 'Procyon'],
      [7.452, 8.289, 2.89, 0, 'Gomeisa'],
    ],
    lines: [[0, 1]],
  },
  {
    name: 'CARINA',
    stars: [
      [6.399, -52.696, -0.72, 1, 'Canopus'],
      [8.375, -59.509, 1.86, 3, 'Avior'],
      [9.285, -59.275, 2.21, 1],
      [9.22, -69.717, 1.67, 1, 'Miaplacidus'],
      [10.716, -64.394, 2.74, 0],
      [10.229, -70.038, 3.29, 0],
      [9.785, -65.072, 2.92, 1],
    ],
    lines: [[0, 1], [1, 2], [2, 6], [6, 3], [3, 5], [5, 4], [4, 2]],
  },
  {
    name: 'VELA',
    stars: [
      [8.159, -47.337, 1.75, 0, 'Regor'],
      [8.745, -54.709, 1.93, 1],
      [9.368, -55.011, 2.47, 0],
      [10.78, -49.42, 2.69, 2],
      [9.511, -40.467, 3.6, 1],
      [9.133, -43.433, 2.23, 3, 'Suhail'],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [5, 0]],
  },
  {
    name: 'PUPPIS',
    stars: [
      [8.06, -40.003, 2.21, 0, 'Naos'],
      [7.286, -37.097, 2.71, 3],
      [8.126, -24.304, 2.83, 1],
      [7.823, -24.86, 3.34, 2],
      [6.832, -50.615, 2.94, 2],
      [6.629, -43.196, 3.17, 0],
    ],
    lines: [[2, 3], [3, 1], [1, 0], [0, 2], [1, 5], [5, 4]],
  },
  {
    name: 'CEPHEUS',
    stars: [
      [21.31, 62.586, 2.45, 1, 'Alderamin'],
      [21.478, 70.561, 3.23, 0, 'Alfirk'],
      [23.656, 77.632, 3.21, 2, 'Errai'],
      [22.828, 66.2, 3.5, 2],
      [22.181, 58.201, 3.39, 3],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 0], [1, 3]],
  },
  {
    name: 'OPHIUCHUS',
    stars: [
      [17.582, 12.56, 2.08, 1, 'Rasalhague'],
      [17.725, 4.567, 2.76, 2],
      [16.961, 9.375, 3.19, 2],
      [16.239, -3.694, 2.73, 3],
      [16.619, -10.567, 2.54, 0],
      [17.173, -15.725, 2.43, 1, 'Sabik'],
      [17.984, -9.774, 3.32, 2],
    ],
    lines: [[0, 1], [0, 2], [2, 3], [3, 4], [4, 5], [5, 6], [6, 1]],
  },
  {
    name: 'DELPHINUS',
    stars: [
      [20.66, 15.912, 3.77, 0],
      [20.626, 14.595, 3.64, 1],
      [20.778, 16.124, 3.87, 2],
      [20.724, 15.075, 4.43, 1],
      [20.554, 11.303, 4.03, 0],
    ],
    lines: [[0, 1], [1, 3], [3, 2], [2, 0], [1, 4]],
  },
  // --- Iconic Flanking & Circumpolar Constellations ---
  {
    name: 'URSA MAJOR',
    stars: [
      [11.062, 61.751, 1.79, 2, 'Dubhe'],
      [11.031, 56.382, 2.34, 1, 'Merak'],
      [11.897, 53.695, 2.41, 1, 'Phecda'],
      [12.257, 57.033, 3.32, 1, 'Megrez'],
      [12.9, 55.96, 1.76, 1, 'Alioth'],
      [13.399, 54.925, 2.23, 1, 'Mizar'],
      [13.792, 49.313, 1.85, 0, 'Alkaid'],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 0], [3, 4], [4, 5], [5, 6]],
  },
  {
    name: 'URSA MINOR',
    stars: [
      [2.53, 89.264, 1.97, 2, 'Polaris'],
      [17.537, 86.586, 4.35, 1],
      [16.766, 82.037, 4.21, 2],
      [15.734, 77.794, 4.29, 1],
      [14.845, 74.156, 2.07, 3, 'Kochab'],
      [15.345, 71.834, 3.0, 1, 'Pherkad'],
      [16.292, 75.755, 4.95, 1],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [5, 6], [6, 3]],
  },
  {
    name: 'DRACO',
    stars: [
      [17.943, 51.489, 2.24, 3, 'Eltanin'],
      [17.507, 52.301, 2.79, 2, 'Rastaban'],
      [17.537, 55.184, 4.13, 1],
      [17.892, 56.873, 3.73, 2],
      [17.146, 65.715, 3.17, 0],
      [16.4, 61.514, 2.73, 2],
      [15.415, 58.966, 3.29, 2],
      [14.073, 64.376, 3.67, 1, 'Thuban'],
      [12.558, 69.788, 3.85, 0],
      [11.523, 69.331, 3.82, 3],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 0], [3, 4], [4, 5], [5, 6], [6, 7], [7, 8], [8, 9]],
  },
  {
    name: 'LEO',
    stars: [
      [10.139, 11.967, 1.36, 0, 'Regulus'],
      [10.122, 16.763, 3.48, 1],
      [10.333, 19.842, 2.01, 2, 'Algieba'],
      [10.278, 23.417, 3.43, 1],
      [9.879, 26.007, 3.88, 2],
      [9.764, 23.774, 2.97, 2],
      [11.235, 20.524, 2.56, 1, 'Zosma'],
      [11.237, 15.43, 3.32, 1],
      [11.818, 14.572, 2.14, 1, 'Denebola'],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [2, 6], [6, 8], [8, 7], [7, 0], [6, 7]],
  },
  {
    name: 'PEGASUS',
    stars: [
      [23.079, 15.205, 2.49, 0, 'Markab'],
      [23.063, 28.083, 2.44, 3, 'Scheat'],
      [0.221, 15.184, 2.83, 0, 'Algenib'],
      [0.14, 29.091, 2.07, 0, 'Alpheratz'],
      [21.736, 9.875, 2.38, 3, 'Enif'],
      [22.691, 10.831, 3.41, 0],
      [22.717, 30.221, 2.93, 2],
    ],
    lines: [[0, 1], [1, 3], [3, 2], [2, 0], [0, 5], [5, 4], [1, 6]],
  },
  {
    name: 'ANDROMEDA',
    stars: [
      [0.14, 29.091, 2.07, 0, 'Alpheratz'],
      [0.655, 30.861, 3.27, 3],
      [1.162, 35.621, 2.07, 3, 'Mirach'],
      [2.065, 42.33, 2.1, 2, 'Almach'],
      [0.946, 38.499, 3.86, 1],
      [0.615, 33.719, 4.34, 0],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [2, 4], [0, 5], [5, 4]],
  },
  {
    name: 'BOOTES',
    stars: [
      [14.261, 19.182, -0.05, 3, 'Arcturus'],
      [13.911, 18.398, 2.68, 2],
      [14.75, 27.074, 2.35, 2, 'Izar'],
      [15.258, 33.315, 3.46, 2],
      [15.032, 40.391, 3.49, 2],
      [14.535, 38.308, 3.04, 1],
      [14.531, 30.371, 3.57, 3],
    ],
    lines: [[0, 1], [0, 2], [2, 3], [3, 4], [4, 5], [5, 6], [6, 0]],
  },
  {
    name: 'CORONA BOREALIS',
    stars: [
      [15.549, 31.359, 4.14, 0],
      [15.464, 29.106, 3.66, 1],
      [15.578, 26.715, 2.22, 1, 'Alphecca'],
      [15.712, 26.296, 3.81, 1],
      [15.826, 26.068, 4.59, 2],
      [15.96, 26.878, 4.14, 3],
      [16.025, 29.851, 4.98, 1],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [5, 6]],
  },
  {
    name: 'HERCULES',
    stars: [
      [16.715, 38.922, 3.48, 2],
      [17.251, 36.809, 3.16, 3],
      [17.005, 30.926, 3.92, 1],
      [16.688, 31.603, 2.81, 2],
      [16.504, 21.49, 2.78, 2, 'Kornephoros'],
      [17.244, 14.39, 3.06, 3, 'Rasalgethi'],
      [17.25, 24.839, 3.12, 1],
      [16.329, 46.313, 3.91, 0],
      [17.658, 46.006, 3.82, 0],
    ],
    lines: [[0, 1], [1, 2], [2, 3], [3, 0], [3, 4], [2, 6], [6, 5], [0, 7], [1, 8]],
  },
  {
    name: 'VIRGO',
    stars: [
      [13.42, -11.161, 0.98, 0, 'Spica'],
      [12.694, -1.449, 2.74, 1, 'Porrima'],
      [11.845, 1.765, 3.59, 2],
      [12.927, 3.397, 3.39, 3],
      [13.036, 10.959, 2.85, 2, 'Vindemiatrix'],
      [13.578, -0.596, 3.38, 1],
      [14.267, -6.001, 4.07, 1],
    ],
    lines: [[2, 1], [1, 0], [0, 5], [5, 3], [3, 1], [3, 4], [5, 6]],
  },
  {
    name: 'ARIES',
    stars: [
      [2.12, 23.462, 2.01, 3, 'Hamal'],
      [1.911, 20.808, 2.64, 1, 'Sheratan'],
      [1.892, 19.295, 3.88, 1],
      [2.833, 27.26, 3.61, 0],
    ],
    lines: [[3, 0], [0, 1], [1, 2]],
  },
  {
    name: 'LIBRA',
    stars: [
      [15.283, -9.383, 2.61, 0, 'Zubeneschamali'],
      [14.848, -16.042, 2.75, 1, 'Zubenelgenubi'],
      [15.068, -25.282, 3.25, 3],
      [15.592, -14.79, 3.91, 2],
    ],
    lines: [[0, 1], [1, 2], [0, 3], [3, 1]],
  },
  {
    name: 'AQUARIUS',
    stars: [
      [22.096, -0.32, 2.95, 2, 'Sadalmelik'],
      [21.526, -5.571, 2.9, 2, 'Sadalsuud'],
      [22.361, -1.387, 3.86, 1],
      [22.281, -7.783, 4.17, 2],
      [22.911, -15.821, 3.27, 1, 'Skat'],
      [20.795, -9.496, 3.78, 1],
    ],
    lines: [[5, 1], [1, 0], [0, 2], [0, 3], [3, 4]],
  },
  {
    name: 'CAPRICORNUS',
    stars: [
      [21.784, -16.127, 2.85, 1, 'Deneb Algedi'],
      [21.668, -16.662, 3.69, 1],
      [20.35, -14.781, 3.05, 2, 'Dabih'],
      [20.301, -12.545, 3.58, 2],
      [20.768, -25.271, 4.13, 1],
      [20.863, -26.919, 4.12, 3],
      [21.444, -22.411, 3.77, 2],
    ],
    lines: [[3, 2], [2, 4], [4, 5], [5, 6], [6, 1], [1, 0], [0, 2]],
  },
  {
    name: 'PISCIS AUSTRINUS',
    stars: [
      [22.961, -29.622, 1.16, 1, 'Fomalhaut'],
      [22.679, -27.044, 4.18, 0],
      [22.932, -32.54, 4.2, 2],
      [22.525, -32.346, 4.29, 1],
      [21.749, -33.026, 4.35, 1],
    ],
    lines: [[0, 1], [1, 4], [4, 3], [3, 2], [2, 0]],
  },
];

const DARK_STAR_RGB: readonly CanvasRgb[] = [
  [0.80, 0.89, 1.00], // blue
  [0.97, 0.98, 0.99], // white
  [1.00, 0.94, 0.80], // gold
  [1.00, 0.79, 0.63], // amber
];
const LIGHT_STAR_RGB: readonly CanvasRgb[] = [
  [0.11, 0.31, 0.85], // blue
  [0.06, 0.09, 0.16], // slate
  [0.52, 0.30, 0.05], // gold
  [0.60, 0.20, 0.07], // amber
];
const DARK_STAR_COLORS = ['#cbe2ff', '#f8fafc', '#fff0cc', '#ffcaa0'] as const;
const LIGHT_STAR_COLORS = ['#1d4ed8', '#0f172a', '#854d0e', '#9a3412'] as const;

const TAU = Math.PI * 2;
const POINTER_LINK_DIST = 165;
const POINTER_LINK_DIST_SQ = POINTER_LINK_DIST * POINTER_LINK_DIST;
const HOVER_STAR_DIST = 75;
const HOVER_STAR_DIST_SQ = HOVER_STAR_DIST * HOVER_STAR_DIST;
const MAX_NEBULAE = 64;
const MAX_LINES = 1024;
const MAX_STARS = 1200;

const NEBULA_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport
};

struct NebulaInst {
  geom: vec4<f32>,  // xy = pos (CSS px), z = radius (CSS px), w = unused
  color: vec4<f32>, // rgb, a
};

struct NebulaOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) uv: vec2<f32>,
  @location(1) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> nebulae: array<NebulaInst>;

@vertex
fn vs_nebula(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> NebulaOut {
  let n = nebulae[iid];
  var corners = array<vec2<f32>, 6>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(-1.0, 1.0),
    vec2<f32>(1.0, -1.0),
    vec2<f32>(1.0, 1.0),
  );
  let c = corners[vid];
  let worldPos = n.geom.xy + c * n.geom.z;
  let view = v.viewInfo.xy;
  let ndcX = (worldPos.x / view.x) * 2.0 - 1.0;
  let ndcY = 1.0 - (worldPos.y / view.y) * 2.0;

  var out: NebulaOut;
  out.pos = vec4<f32>(ndcX, ndcY, 0.0, 1.0);
  out.uv = c;
  out.color = n.color;
  return out;
}

@fragment
fn fs_nebula(in: NebulaOut) -> @location(0) vec4<f32> {
  let r2 = dot(in.uv, in.uv);
  if (r2 >= 1.0) {
    discard;
  }
  let falloff = pow(1.0 - r2, 2.2);
  let a = in.color.a * falloff;
  return vec4<f32>(in.color.rgb * a, a);
}
`;

const LINE_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport
};

struct LineInst {
  pts: vec4<f32>,   // xy = p0, zw = p1 (CSS px)
  color: vec4<f32>, // rgb, a
  style: vec4<f32>, // x = halfWidthPx
};

struct LineOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) perpPx: f32,
  @location(1) halfW: f32,
  @location(2) color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> lines: array<LineInst>;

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

  let halfW = seg.style.x;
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
  out.perpPx = c.y * pad;
  out.halfW = halfW;
  out.color = seg.color;
  return out;
}

@fragment
fn fs_line(in: LineOut) -> @location(0) vec4<f32> {
  let aa = 1.0 - smoothstep(max(0.0, in.halfW - 0.35), in.halfW + 0.85, abs(in.perpPx));
  let a = in.color.a * aa;
  if (a < 0.002) {
    discard;
  }
  return vec4<f32>(in.color.rgb * a, a);
}
`;

const STAR_WGSL = `
struct ViewUniforms {
  viewInfo: vec4<f32>, // xy = css viewport, z = isDark
};

struct StarInst {
  geom: vec4<f32>,  // xy = pos (CSS px), z = coreRadius (CSS px), w = spikeLen (CSS px)
  color: vec4<f32>, // rgb = core color, a = core alpha
  halo: vec4<f32>,  // rgb = halo color, a = halo alpha (haloRadius = coreRadius * 4.2)
};

struct StarOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) offsetPx: vec2<f32>,
  @location(1) geomInfo: vec2<f32>, // x = coreRadius, y = spikeLen
  @location(2) color: vec4<f32>,
  @location(3) halo: vec4<f32>,
};

@group(0) @binding(0) var<uniform> v: ViewUniforms;
@group(0) @binding(1) var<storage, read> stars: array<StarInst>;

@vertex
fn vs_star(
  @builtin(vertex_index) vid: u32,
  @builtin(instance_index) iid: u32,
) -> StarOut {
  let s = stars[iid];
  let r = s.geom.z;
  let spikeLen = s.geom.w;
  let haloExt = select(r + 1.5, r * 4.8 + 1.5, s.halo.a > 0.005);
  let extent = max(haloExt, spikeLen + 1.5);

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
  out.geomInfo = vec2<f32>(r, spikeLen);
  out.color = s.color;
  out.halo = s.halo;
  return out;
}

@fragment
fn fs_star(in: StarOut) -> @location(0) vec4<f32> {
  let r = in.geomInfo.x;
  let spikeLen = in.geomInfo.y;
  let d = length(in.offsetPx);

  let coreMask = 1.0 - smoothstep(max(0.0, r - 0.5), r + 0.65, d);
  let coreA = coreMask * in.color.a;

  var haloA: f32 = 0.0;
  if (in.halo.a > 0.005) {
    let hr = r * 4.2;
    let rn = clamp(d / max(0.5, hr), 0.0, 1.0);
    haloA = pow(1.0 - rn, 2.4) * in.halo.a;
  }

  var spikeA: f32 = 0.0;
  if (spikeLen > 0.5) {
    let ax = abs(in.offsetPx.x);
    let ay = abs(in.offsetPx.y);
    let hSpike = (1.0 - smoothstep(0.0, 1.15, ay)) * max(0.0, 1.0 - ax / spikeLen);
    let vSpike = (1.0 - smoothstep(0.0, 1.15, ax)) * max(0.0, 1.0 - ay / spikeLen);
    let spikeBase = select(0.22, 0.36, v.viewInfo.z > 0.5);
    spikeA = max(hSpike, vSpike) * spikeBase * in.color.a;
  }

  let totalA = clamp(coreA + haloA * (1.0 - coreA) + spikeA * (1.0 - coreA), 0.0, 1.0);
  if (totalA < 0.002) {
    discard;
  }
  let haloWeight = clamp(haloA / max(0.001, totalA), 0.0, 1.0);
  let col = mix(in.color.rgb, in.halo.rgb, haloWeight * (1.0 - coreMask));
  return vec4<f32>(col * totalA, totalA);
}
`;

const LABEL_WGSL = `
struct LabelOut {
  @builtin(position) pos: vec4<f32>,
  @location(0) uv: vec2<f32>,
};

@group(0) @binding(0) var labelSamp: sampler;
@group(0) @binding(1) var labelTex: texture_2d<f32>;

@vertex
fn vs_label(@builtin(vertex_index) idx: u32) -> LabelOut {
  var pos = array<vec2<f32>, 3>(
    vec2<f32>(-1.0, -1.0),
    vec2<f32>(3.0, -1.0),
    vec2<f32>(-1.0, 3.0),
  );
  var uv = array<vec2<f32>, 3>(
    vec2<f32>(0.0, 1.0),
    vec2<f32>(2.0, 1.0),
    vec2<f32>(0.0, -1.0),
  );
  var out: LabelOut;
  out.pos = vec4<f32>(pos[idx], 0.0, 1.0);
  out.uv = uv[idx];
  return out;
}

@fragment
fn fs_label(in: LabelOut) -> @location(0) vec4<f32> {
  return textureSample(labelTex, labelSamp, in.uv);
}
`;

interface ProjectedStar {
  x: number;
  y: number;
  z: number;
  fade: number;
  inView: boolean;
}

interface PointerLink {
  x: number;
  y: number;
  dist: number;
  fade: number;
}

class SkyCamera {
  constructor() {
    this.fx = 1; this.fy = 0; this.fz = 0;
    this.rx = 0; this.ry = 1; this.rz = 0;
    this.ux = 0; this.uy = 0; this.uz = 1;
    this.halfW = 0;
    this.halfH = 0;
    this.width = 0;
    this.height = 0;
    this.focal = 0;
    this.margin = 96;
  }

  protected fx: number;
  protected fy: number;
  protected fz: number;
  protected rx: number;
  protected ry: number;
  protected rz: number;
  protected ux: number;
  protected uy: number;
  protected uz: number;
  protected halfW: number;
  protected halfH: number;
  protected width: number;
  protected height: number;
  protected focal: number;
  protected margin: number;

  public configure(width: number, height: number, simTime: number, panX: number, panY: number): void {
    this.width = width;
    this.height = height;
    this.halfW = width * 0.5;
    this.halfH = height * 0.5;
    this.focal = Math.min(width, height) * 0.86;

    // Smoothly sweep along the Milky Way plane starting at Winter Milky Way
    const camL = (182 + simTime * 1.35) % 360;
    const camB = 3 + 11 * Math.sin((camL - 150) * DEG);
    const baseF = galToVec(camL, camB);
    const baseR = normalize(cross(baseF, CELESTIAL_NORTH));
    const baseU = normalize(cross(baseR, baseF));

    const F = normalize([
      baseF[0] + baseR[0] * panX - baseU[0] * panY,
      baseF[1] + baseR[1] * panX - baseU[1] * panY,
      baseF[2] + baseR[2] * panX - baseU[2] * panY,
    ]);
    const R = normalize(cross(F, CELESTIAL_NORTH));
    const U = normalize(cross(R, F));

    this.fx = F[0]; this.fy = F[1]; this.fz = F[2];
    this.rx = R[0]; this.ry = R[1]; this.rz = R[2];
    this.ux = U[0]; this.uy = U[1]; this.uz = U[2];
  }

  public projectInto(v: Vec3, out: ProjectedStar): void {
    const z = v[0] * this.fx + v[1] * this.fy + v[2] * this.fz;
    out.z = z;
    if (z <= 0.02) {
      out.x = 0;
      out.y = 0;
      out.fade = 0;
      out.inView = false;
      return;
    }
    const s = this.focal / (1 + z);
    const x = this.halfW + (v[0] * this.rx + v[1] * this.ry + v[2] * this.rz) * s;
    const y = this.halfH - (v[0] * this.ux + v[1] * this.uy + v[2] * this.uz) * s;
    out.x = x;
    out.y = y;
    out.fade = Math.min(1, Math.max(0, (z - 0.04) / 0.24));
    out.inView = x >= -this.margin && x <= this.width + this.margin
      && y >= -this.margin && y <= this.height + this.margin;
  }
}

class MilkyWayAnimation extends CanvasKit.WebGPUAnimation {
  constructor() {
    super({ maxGpuWidth: 2560, maxGpuHeight: 1600, targetFps: 60 });
    this.constellations = [];
    this.fieldStars = [];
    this.nebulaPatches = [];
    this.projectedAll = [];
    this.projectedCenters = [];
    this.scratchProj = { x: 0, y: 0, z: 0, fade: 0, inView: false };
    this.camera = new SkyCamera();
    this.pointerLinks = [];
    this.panX = 0;
    this.panY = 0;
    this.initialized = false;

    this.viewData = new Float32Array(4);
    this.nebulaData = new Float32Array(MAX_NEBULAE * 8);
    this.lineData = new Float32Array(MAX_LINES * 12);
    this.starData = new Float32Array(MAX_STARS * 12);
    this.nebulaCount = 0;
    this.lineCount = 0;
    this.starCount = 0;

    this.nebulaAddPipeline = null;
    this.nebulaAlphaPipeline = null;
    this.linePipeline = null;
    this.starPipeline = null;
    this.labelPipeline = null;

    this.viewBuf = null;
    this.nebulaBuf = null;
    this.lineBuf = null;
    this.starBuf = null;
    this.labelCanvas = null;
    this.labelCtx = null;
    this.labelTex = null;
    this.labelSampler = null;

    this.nebulaBG = null;
    this.lineBG = null;
    this.starBG = null;
    this.labelBG = null;
  }

  protected constellations: CompiledConstellation[];
  protected fieldStars: FieldStar[];
  protected nebulaPatches: NebulaPatch[];
  protected projectedAll: ProjectedStar[][];
  protected projectedCenters: ProjectedStar[];
  protected scratchProj: ProjectedStar;
  protected camera: SkyCamera;
  protected pointerLinks: PointerLink[];
  protected panX: number;
  protected panY: number;
  protected initialized: boolean;

  protected viewData: Float32Array;
  protected nebulaData: Float32Array;
  protected lineData: Float32Array;
  protected starData: Float32Array;
  protected nebulaCount: number;
  protected lineCount: number;
  protected starCount: number;

  protected nebulaAddPipeline: any;
  protected nebulaAlphaPipeline: any;
  protected linePipeline: any;
  protected starPipeline: any;
  protected labelPipeline: any;

  protected viewBuf: any;
  protected nebulaBuf: any;
  protected lineBuf: any;
  protected starBuf: any;
  protected labelCanvas: OffscreenCanvas | null;
  protected labelCtx: OffscreenCanvasRenderingContext2D | null;
  protected labelTex: any;
  protected labelSampler: any;

  protected nebulaBG: any;
  protected lineBG: any;
  protected starBG: any;
  protected labelBG: any;

  protected override onGpuInit(width: number, height: number): void {
    const alphaBlend = CanvasKit.GPUBlend.premultiplied;
    const addBlend = CanvasKit.GPUBlend.additive;

    this.nebulaAddPipeline = this.createRenderPipeline({
      code: NEBULA_WGSL,
      vertexEntryPoint: 'vs_nebula',
      fragmentEntryPoint: 'fs_nebula',
      blend: addBlend,
    });
    this.nebulaAlphaPipeline = this.createRenderPipeline({
      code: NEBULA_WGSL,
      vertexEntryPoint: 'vs_nebula',
      fragmentEntryPoint: 'fs_nebula',
      blend: alphaBlend,
    });
    this.linePipeline = this.createRenderPipeline({
      code: LINE_WGSL,
      vertexEntryPoint: 'vs_line',
      fragmentEntryPoint: 'fs_line',
      blend: alphaBlend,
    });
    this.starPipeline = this.createRenderPipeline({
      code: STAR_WGSL,
      vertexEntryPoint: 'vs_star',
      fragmentEntryPoint: 'fs_star',
      blend: alphaBlend,
    });
    this.labelPipeline = this.createRenderPipeline({
      code: LABEL_WGSL,
      vertexEntryPoint: 'vs_label',
      fragmentEntryPoint: 'fs_label',
      blend: alphaBlend,
    });

    this.viewBuf = this.createUniformBuffer(this.viewData.byteLength);
    this.nebulaBuf = this.createStorageBuffer(this.nebulaData.byteLength);
    this.lineBuf = this.createStorageBuffer(this.lineData.byteLength);
    this.starBuf = this.createStorageBuffer(this.starData.byteLength);

    this.nebulaBG = this.createBindGroup(this.nebulaAddPipeline, [this.viewBuf, this.nebulaBuf]);
    this.lineBG = this.createBindGroup(this.linePipeline, [this.viewBuf, this.lineBuf]);
    this.starBG = this.createBindGroup(this.starPipeline, [this.viewBuf, this.starBuf]);

    this.labelSampler = this.gpuDevice.createSampler({ magFilter: 'linear', minFilter: 'linear' });
    this.recreateLabelSurface(width, height);
  }

  protected override onGpuResize(_oldW: number, _oldH: number, newW: number, newH: number): void {
    this.recreateLabelSurface(newW, newH);
  }

  protected override onGpuRelease(): void {
    this.viewBuf?.destroy();
    this.nebulaBuf?.destroy();
    this.lineBuf?.destroy();
    this.starBuf?.destroy();
    this.labelTex?.destroy();

    this.nebulaAddPipeline = null;
    this.nebulaAlphaPipeline = null;
    this.linePipeline = null;
    this.starPipeline = null;
    this.labelPipeline = null;
    this.viewBuf = null;
    this.nebulaBuf = null;
    this.lineBuf = null;
    this.starBuf = null;
    this.labelCanvas = null;
    this.labelCtx = null;
    this.labelTex = null;
    this.labelSampler = null;
    this.nebulaBG = null;
    this.lineBG = null;
    this.starBG = null;
    this.labelBG = null;
  }

  public override setup(api: CanvasSetupApi): void {
    super.setup(api);
    this.initCatalog();
    this.ensureWebGpu(api.canvas, api.gpu, api.width, api.height, api.dpr);
  }

  public override render(frame: CanvasFrame): void {
    this.initCatalog();
    const { canvas, ctx, gpu, width, height, dpr, time, dt, theme, pointer, params } = frame;
    const stepDt = this.consumeFrameStep(dt, !this.hasRenderedFrame);
    if (stepDt === null) return;

    const rotationSpeed = Number(params.rotationSpeed ?? 1);
    const showLines = params.showLines !== false;
    const showLabels = params.showLabels !== false;
    const mouseEnabled = params.mouseInteraction !== false;
    const ptrActive = mouseEnabled && pointer.active;
    const safeDt = stepDt > 0 ? Math.min(0.05, stepDt) : 0;
    this.simTime += safeDt * rotationSpeed;

    const isDark = theme.baseMode === 'dark';
    const accentStr = theme.accent || '#d6ad4f';
    const accentRgb = CanvasKit.parseCssColor(accentStr, [0.84, 0.68, 0.31]);
    const starRgbPalette = isDark ? DARK_STAR_RGB : LIGHT_STAR_RGB;
    const minDim = Math.min(width, height);

    const targetPanX = ptrActive ? ((pointer.x / Math.max(1, width)) - 0.5) * 0.065 : 0;
    const targetPanY = ptrActive ? ((pointer.y / Math.max(1, height)) - 0.5) * 0.05 : 0;
    const ease = Math.min(1, safeDt * 3.2);
    this.panX += (targetPanX - this.panX) * ease;
    this.panY += (targetPanY - this.panY) * ease;

    this.camera.configure(width, height, this.simTime, this.panX, this.panY);

    const { hoveredIdx, closestNamedStar } = this.projectConstellations(ptrActive, pointer.x, pointer.y);
    this.updateHighlights(hoveredIdx, safeDt);

    this.packNebulae(minDim, isDark, accentRgb);
    this.packLines(showLines, ptrActive, pointer.x, pointer.y, isDark, accentRgb);
    this.packStars(time, isDark, accentRgb, starRgbPalette);

    if (this.ensureWebGpu(canvas, gpu, width, height, dpr) && this.gpuDevice) {
      const hasLabels = this.drawLabelsToOverlay(
        width,
        height,
        isDark,
        accentStr,
        showLabels,
        closestNamedStar,
      );
      this.renderWebGpu(width, height, isDark, hasLabels);
      this.hasRenderedFrame = true;
      return;
    }

    if (ctx) {
      this.renderFallback2D(ctx, width, height, isDark, accentStr, showLabels, closestNamedStar);
    }
    this.hasRenderedFrame = true;
  }

  public override cleanup(): void {
    super.cleanup();
    this.panX = 0;
    this.panY = 0;
  }

  protected initCatalog(): void {
    if (this.initialized) return;
    this.initialized = true;

    const rand = CanvasKit.createRng(19970815);

    this.constellations = RAW_CONSTELLATIONS.map((raw) => {
      let cx = 0;
      let cy = 0;
      let cz = 0;
      const compiledStars: CompiledStar[] = raw.stars.map((s) => {
        const vec = eqToVec(s[0], s[1]);
        cx += vec[0];
        cy += vec[1];
        cz += vec[2];
        const mag = s[2];
        const radius = Math.max(1.15, Math.min(3.8, 3.05 - mag * 0.42));
        return {
          vec,
          mag,
          tint: s[3],
          radius,
          phase: rand() * TAU,
          speed: 0.7 + rand() * 1.4,
          name: s[4],
        };
      });
      return {
        name: raw.name,
        stars: compiledStars,
        lines: raw.lines,
        center: normalize([cx, cy, cz]),
        highlight: 0,
      };
    });

    this.projectedAll = this.constellations.map((con) =>
      con.stars.map(() => ({ x: 0, y: 0, z: 0, fade: 0, inView: false })),
    );
    this.projectedCenters = this.constellations.map(() => ({
      x: 0, y: 0, z: 0, fade: 0, inView: false,
    }));

    this.fieldStars = [];
    for (let i = 0; i < 340; i++) {
      const rawL = rand() * 360;
      const lDeg = rand() < 0.35 ? (rawL * 0.35 - 63 + 360) % 360 : rawL;
      const gauss = (rand() + rand() + rand() - 1.5) * 10.5;
      const bDeg = Math.max(-26, Math.min(26, gauss));
      this.fieldStars.push({
        vec: galToVec(lDeg, bDeg),
        size: 0.55 + rand() * 0.85,
        alpha: 0.16 + rand() * 0.38,
        phase: rand() * TAU,
        speed: 0.5 + rand() * 1.6,
        tint: rand() < 0.25 ? 0 : rand() < 0.85 ? 1 : 2,
      });
    }
    for (let i = 0; i < 120; i++) {
      const u = rand() * 2 - 1;
      const phi = rand() * TAU;
      const s = Math.sqrt(1 - u * u);
      this.fieldStars.push({
        vec: [s * Math.cos(phi), s * Math.sin(phi), u],
        size: 0.5 + rand() * 0.75,
        alpha: 0.14 + rand() * 0.28,
        phase: rand() * TAU,
        speed: 0.4 + rand() * 1.2,
        tint: 1,
      });
    }

    this.nebulaPatches = [];
    for (let i = 0; i < 36; i++) {
      const lDeg = i * 10 + (rand() - 0.5) * 6;
      const bDeg = (rand() - 0.5) * 8.5;
      const coreBoost = 0.55 + 0.45 * Math.cos(lDeg * DEG);
      this.nebulaPatches.push({
        vec: galToVec(lDeg, bDeg),
        radiusFactor: 0.14 + rand() * 0.11 + coreBoost * 0.05,
        alpha: 0.028 + coreBoost * 0.036,
        accentMix: i % 3 === 0,
      });
    }
  }

  protected recreateLabelSurface(w: number, h: number): void {
    this.labelTex?.destroy();
    this.labelTex = null;
    this.labelBG = null;
    if (typeof OffscreenCanvas !== 'function' || !this.gpuDevice || !this.labelPipeline) return;

    this.labelCanvas = new OffscreenCanvas(w, h);
    this.labelCtx = this.labelCanvas.getContext('2d');
    this.labelTex = this.gpuDevice.createTexture({
      size: [w, h, 1],
      format: 'rgba8unorm',
      usage: CanvasKit.GPUUsage.TEX_COPY_DST
        | CanvasKit.GPUUsage.TEX_BINDING
        | CanvasKit.GPUUsage.TEX_RENDER_ATTACHMENT,
    });
    this.labelBG = this.createBindGroup(this.labelPipeline, [this.labelSampler, this.labelTex.createView()]);
  }

  protected packNebulae(minDim: number, isDark: boolean, accentRgb: CanvasRgb): void {
    const baseDust: CanvasRgb = isDark ? [0.49, 0.59, 0.79] : [0.39, 0.45, 0.55];
    const modeScale = isDark ? 1.0 : 0.68;
    const p = this.scratchProj;
    const out = this.nebulaData;
    let count = 0;

    for (let i = 0; i < this.nebulaPatches.length && count < MAX_NEBULAE; i++) {
      const patch = this.nebulaPatches[i];
      this.camera.projectInto(patch.vec, p);
      if (!p.inView) continue;
      const col = patch.accentMix ? accentRgb : baseDust;
      const base = count * 8;
      out[base] = p.x;
      out[base + 1] = p.y;
      out[base + 2] = minDim * patch.radiusFactor;
      out[base + 3] = 0;
      out[base + 4] = col[0];
      out[base + 5] = col[1];
      out[base + 6] = col[2];
      out[base + 7] = patch.alpha * p.fade * modeScale;
      count++;
    }
    this.nebulaCount = count;
  }

  protected packLines(
    showLines: boolean,
    ptrActive: boolean,
    ptrX: number,
    ptrY: number,
    isDark: boolean,
    accentRgb: CanvasRgb,
  ): void {
    const out = this.lineData;
    let count = 0;

    if (ptrActive && this.pointerLinks.length > 0) {
      this.pointerLinks.sort((a, b) => a.dist - b.dist);
      const limit = Math.min(4, this.pointerLinks.length);
      for (let i = 0; i < limit && count < MAX_LINES; i++) {
        const link = this.pointerLinks[i];
        const base = count * 12;
        out[base] = ptrX;
        out[base + 1] = ptrY;
        out[base + 2] = link.x;
        out[base + 3] = link.y;
        out[base + 4] = accentRgb[0];
        out[base + 5] = accentRgb[1];
        out[base + 6] = accentRgb[2];
        out[base + 7] = (1 - link.dist / POINTER_LINK_DIST) * 0.36 * link.fade;
        out[base + 8] = 0.5;
        out[base + 9] = 0;
        out[base + 10] = 0;
        out[base + 11] = 0;
        count++;
      }
    }

    if (showLines) {
      const baseRgb: CanvasRgb = isDark ? [0.58, 0.64, 0.72] : [0.28, 0.33, 0.41];
      const maxBaseAlpha = isDark ? 0.24 : 0.22;
      const hiAlphaScale = isDark ? 0.72 : 0.62;

      for (let c = 0; c < this.constellations.length; c++) {
        const con = this.constellations[c];
        const pStars = this.projectedAll[c];
        const hi = con.highlight;

        for (let l = 0; l < con.lines.length; l++) {
          const pair = con.lines[l];
          const a = pStars[pair[0]];
          const b = pStars[pair[1]];
          if (!a || !b || a.z <= 0.04 || b.z <= 0.04) continue;
          if (!a.inView && !b.inView) continue;
          const lineFade = Math.min(a.fade, b.fade);
          if (lineFade <= 0.01) continue;

          if (count < MAX_LINES) {
            const base = count * 12;
            out[base] = a.x;
            out[base + 1] = a.y;
            out[base + 2] = b.x;
            out[base + 3] = b.y;
            out[base + 4] = baseRgb[0];
            out[base + 5] = baseRgb[1];
            out[base + 6] = baseRgb[2];
            out[base + 7] = lineFade * (1 - hi * 0.5) * maxBaseAlpha;
            out[base + 8] = 0.5;
            out[base + 9] = 0;
            out[base + 10] = 0;
            out[base + 11] = 0;
            count++;
          }

          if (hi > 0.01 && count < MAX_LINES) {
            const base = count * 12;
            out[base] = a.x;
            out[base + 1] = a.y;
            out[base + 2] = b.x;
            out[base + 3] = b.y;
            out[base + 4] = accentRgb[0];
            out[base + 5] = accentRgb[1];
            out[base + 6] = accentRgb[2];
            out[base + 7] = lineFade * hi * hiAlphaScale;
            out[base + 8] = 0.75;
            out[base + 9] = 0;
            out[base + 10] = 0;
            out[base + 11] = 0;
            count++;
          }
        }
      }
    }

    this.lineCount = count;
  }

  protected packStars(
    time: number,
    isDark: boolean,
    accentRgb: CanvasRgb,
    starRgbPalette: readonly CanvasRgb[],
  ): void {
    const out = this.starData;
    const p = this.scratchProj;
    const fieldModeScale = isDark ? 1 : 0.75;
    let count = 0;

    // 1. Background Milky Way field stars
    for (let i = 0; i < this.fieldStars.length && count < MAX_STARS; i++) {
      const star = this.fieldStars[i];
      this.camera.projectInto(star.vec, p);
      if (!p.inView) continue;
      const twinkle = 0.72 + 0.28 * Math.sin(time * star.speed + star.phase);
      const col = starRgbPalette[star.tint];
      const base = count * 12;
      out[base] = p.x;
      out[base + 1] = p.y;
      out[base + 2] = star.size;
      out[base + 3] = 0;
      out[base + 4] = col[0];
      out[base + 5] = col[1];
      out[base + 6] = col[2];
      out[base + 7] = star.alpha * p.fade * twinkle * fieldModeScale;
      out[base + 8] = 0;
      out[base + 9] = 0;
      out[base + 10] = 0;
      out[base + 11] = 0;
      count++;
    }

    // 2. Named constellation stars with halos and 4-point diffraction spikes
    const coreScale = isDark ? 0.92 : 0.82;
    const haloBase = isDark ? 0.34 : 0.20;
    for (let c = 0; c < this.constellations.length; c++) {
      const con = this.constellations[c];
      const pStars = this.projectedAll[c];
      const hi = con.highlight;

      for (let s = 0; s < con.stars.length && count < MAX_STARS; s++) {
        const star = con.stars[s];
        const ps = pStars[s];
        if (!ps.inView) continue;

        const twinkle = 0.86 + 0.14 * Math.sin(time * star.speed + star.phase);
        const r = star.radius * (1 + hi * 0.22);
        const col = starRgbPalette[star.tint];
        const hasHalo = star.mag < 2.2 || hi > 0.15;
        const haloCol = hi > 0.35 ? accentRgb : col;
        const haloAlpha = hasHalo ? ps.fade * twinkle * (haloBase + hi * 0.22) : 0;
        const spikeLen = star.mag < 1.3 && ps.fade > 0.35 ? r * 3.1 : 0;

        const base = count * 12;
        out[base] = ps.x;
        out[base + 1] = ps.y;
        out[base + 2] = r;
        out[base + 3] = spikeLen;
        out[base + 4] = col[0];
        out[base + 5] = col[1];
        out[base + 6] = col[2];
        out[base + 7] = ps.fade * twinkle * coreScale;
        out[base + 8] = haloCol[0];
        out[base + 9] = haloCol[1];
        out[base + 10] = haloCol[2];
        out[base + 11] = haloAlpha;
        count++;
      }
    }

    this.starCount = count;
  }

  protected drawLabelsToOverlay(
    width: number,
    height: number,
    isDark: boolean,
    accentStr: string,
    showLabels: boolean,
    closestNamedStar: { name: string; x: number; y: number; dist: number; fade: number } | null,
  ): boolean {
    if (!showLabels && !closestNamedStar) return false;
    if (!this.labelCtx || !this.labelCanvas || !this.labelTex) return false;

    const lctx = this.labelCtx;
    const sx = this.gpuW / Math.max(1, width);
    const sy = this.gpuH / Math.max(1, height);
    lctx.setTransform(1, 0, 0, 1, 0, 0);
    lctx.clearRect(0, 0, this.gpuW, this.gpuH);
    lctx.setTransform(sx, 0, 0, sy, 0, 0);

    let drewAny = false;
    if (showLabels) {
      lctx.textAlign = 'center';
      lctx.textBaseline = 'middle';
      for (let c = 0; c < this.constellations.length; c++) {
        const con = this.constellations[c];
        const pc = this.projectedCenters[c];
        if (!pc.inView || pc.fade <= 0.28) continue;

        const pStars = this.projectedAll[c];
        const hi = con.highlight;
        let labelY = pc.y + 16;
        for (let s = 0; s < pStars.length; s++) {
          const ps = pStars[s];
          if (ps.inView && Math.abs(ps.x - pc.x) < 42 && Math.abs(ps.y - labelY) < 14) {
            labelY = Math.max(labelY, ps.y + 15);
          }
        }
        lctx.font = hi > 0.2
          ? '600 10.5px ui-sans-serif, system-ui, -apple-system, sans-serif'
          : '500 9.5px ui-sans-serif, system-ui, -apple-system, sans-serif';
        lctx.fillStyle = hi > 0.2
          ? accentStr
          : (isDark ? 'rgba(203,213,225,1)' : 'rgba(51,65,85,1)');
        lctx.globalAlpha = pc.fade * ((isDark ? 0.25 : 0.28) + hi * 0.62);
        lctx.fillText(con.name, pc.x, labelY);
        drewAny = true;
      }
    }

    if (closestNamedStar) {
      const starAlpha = Math.min(1, (1 - closestNamedStar.dist / HOVER_STAR_DIST) * 1.4) * closestNamedStar.fade;
      if (starAlpha > 0.05) {
        lctx.font = '500 10px ui-sans-serif, system-ui, -apple-system, sans-serif';
        lctx.textAlign = 'left';
        lctx.textBaseline = 'middle';
        lctx.fillStyle = isDark ? '#f8fafc' : '#0f172a';
        lctx.globalAlpha = starAlpha * 0.85;
        lctx.fillText(closestNamedStar.name, closestNamedStar.x + 10, closestNamedStar.y - 8);
        drewAny = true;
      }
    }

    lctx.globalAlpha = 1;
    if (drewAny) {
      this.gpuDevice.queue.copyExternalImageToTexture(
        { source: this.labelCanvas },
        { texture: this.labelTex, premultipliedAlpha: true },
        [this.gpuW, this.gpuH],
      );
    }
    return drewAny;
  }

  protected renderWebGpu(width: number, height: number, isDark: boolean, hasLabels: boolean): void {
    this.viewData[0] = Math.max(1, width);
    this.viewData[1] = Math.max(1, height);
    this.viewData[2] = isDark ? 1.0 : 0.0;
    this.viewData[3] = 0;
    this.gpuDevice.queue.writeBuffer(this.viewBuf, 0, this.viewData);

    if (this.nebulaCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.nebulaBuf, 0, this.nebulaData, 0, this.nebulaCount * 8);
    }
    if (this.lineCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.lineBuf, 0, this.lineData, 0, this.lineCount * 12);
    }
    if (this.starCount > 0) {
      this.gpuDevice.queue.writeBuffer(this.starBuf, 0, this.starData, 0, this.starCount * 12);
    }

    const encoder = this.gpuDevice.createCommandEncoder();
    const pass = this.beginRenderPass(encoder, [0, 0, 0, 0]);
    if (!pass) return;

    if (this.nebulaCount > 0) {
      pass.setPipeline(isDark ? this.nebulaAddPipeline : this.nebulaAlphaPipeline);
      pass.setBindGroup(0, this.nebulaBG);
      pass.draw(6, this.nebulaCount);
    }
    if (this.lineCount > 0) {
      pass.setPipeline(this.linePipeline);
      pass.setBindGroup(0, this.lineBG);
      pass.draw(6, this.lineCount);
    }
    if (this.starCount > 0) {
      pass.setPipeline(this.starPipeline);
      pass.setBindGroup(0, this.starBG);
      pass.draw(6, this.starCount);
    }
    if (hasLabels && this.labelPipeline && this.labelBG) {
      pass.setPipeline(this.labelPipeline);
      pass.setBindGroup(0, this.labelBG);
      pass.draw(3);
    }

    pass.end();
    this.gpuDevice.queue.submit([encoder.finish()]);
  }

  protected projectConstellations(
    ptrActive: boolean,
    ptrX: number,
    ptrY: number,
  ): {
    hoveredIdx: number;
    closestNamedStar: { name: string; x: number; y: number; dist: number; fade: number } | null;
  } {
    this.pointerLinks.length = 0;
    let hoveredIdx = -1;
    let hoveredDistSq = 185 * 185;
    let closestNamedStar: { name: string; x: number; y: number; dist: number; fade: number } | null = null;
    let closestNamedDistSq = HOVER_STAR_DIST_SQ;

    for (let c = 0; c < this.constellations.length; c++) {
      const con = this.constellations[c];
      const pStars = this.projectedAll[c];
      let minDistSq = Infinity;

      for (let s = 0; s < con.stars.length; s++) {
        const ps = pStars[s];
        this.camera.projectInto(con.stars[s].vec, ps);
        if (ptrActive && ps.inView && ps.fade > 0.15) {
          const dx = ps.x - ptrX;
          const dy = ps.y - ptrY;
          const dSq = dx * dx + dy * dy;
          if (dSq < minDistSq) minDistSq = dSq;
          if (dSq < POINTER_LINK_DIST_SQ) {
            this.pointerLinks.push({ x: ps.x, y: ps.y, dist: Math.sqrt(dSq), fade: ps.fade });
          }
          const starName = con.stars[s].name;
          if (starName && dSq < closestNamedDistSq) {
            closestNamedDistSq = dSq;
            closestNamedStar = { name: starName, x: ps.x, y: ps.y, dist: Math.sqrt(dSq), fade: ps.fade };
          }
        }
      }

      const pc = this.projectedCenters[c];
      this.camera.projectInto(con.center, pc);
      if (ptrActive && pc.inView && pc.fade > 0.15) {
        const cdx = pc.x - ptrX;
        const cdy = pc.y - ptrY;
        const cdSq = cdx * cdx + cdy * cdy;
        if (cdSq < minDistSq) minDistSq = cdSq;
      }

      if (minDistSq < hoveredDistSq) {
        hoveredDistSq = minDistSq;
        hoveredIdx = c;
      }
    }

    return { hoveredIdx, closestNamedStar };
  }

  protected updateHighlights(hoveredIdx: number, dt: number): void {
    const hiStep = Math.min(1, dt * 6);
    for (let c = 0; c < this.constellations.length; c++) {
      const target = c === hoveredIdx ? 1 : 0;
      const con = this.constellations[c];
      con.highlight += (target - con.highlight) * hiStep;
      if (con.highlight < 0.005) con.highlight = 0;
    }
  }

  protected renderFallback2D(
    ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D,
    width: number,
    height: number,
    isDark: boolean,
    accent: string,
    showLabels: boolean,
    closestNamedStar: { name: string; x: number; y: number; dist: number; fade: number } | null,
  ): void {
    ctx.clearRect(0, 0, width, height);
    const starPalette = isDark ? DARK_STAR_COLORS : LIGHT_STAR_COLORS;
    ctx.strokeStyle = isDark ? 'rgba(148,163,184,0.22)' : 'rgba(71,85,105,0.20)';
    ctx.lineWidth = 1;
    ctx.beginPath();
    for (let i = 0; i < this.lineCount; i++) {
      const base = i * 12;
      ctx.moveTo(this.lineData[base], this.lineData[base + 1]);
      ctx.lineTo(this.lineData[base + 2], this.lineData[base + 3]);
    }
    ctx.stroke();

    ctx.fillStyle = starPalette[1];
    ctx.beginPath();
    for (let i = 0; i < this.starCount; i++) {
      const base = i * 12;
      const x = this.starData[base];
      const y = this.starData[base + 1];
      const r = this.starData[base + 2];
      ctx.moveTo(x + r, y);
      ctx.arc(x, y, r, 0, TAU);
    }
    ctx.fill();
    void accent;
    void showLabels;
    void closestNamedStar;
  }
}

const animation = new MilkyWayAnimation();

export function setup(api: CanvasSetupApi): void {
  animation.setup(api);
}

export function resize(api: CanvasResizeApi): void {
  animation.resize(api);
}

export function onParamsChange(api: CanvasParamsChangeApi): void {
  animation.onParamsChange(api);
}

export function render(frame: CanvasFrame): void {
  animation.render(frame);
}

export function cleanup(): void {
  animation.cleanup();
}
