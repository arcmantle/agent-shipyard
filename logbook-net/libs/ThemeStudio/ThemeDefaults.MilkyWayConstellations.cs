namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string MilkyWayConstellationsSlug = "milky-way-constellations";

	public const string MilkyWayConstellationsSourceTs = """
		// Quartermaster Canvas Animation Script (TypeScript)
		// Real J2000 Milky Way and famous night-sky constellations in conformal stereographic projection.

		export const parameters: QuartermasterCanvasParameters = {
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

		function createRng(seed: number): () => number {
		  let state = seed >>> 0;
		  return () => {
		    state = (state + 0x6d2b79f5) >>> 0;
		    let t = Math.imul(state ^ (state >>> 15), 1 | state);
		    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
		    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
		  };
		}

		const DARK_STAR_COLORS = ['#cbe2ff', '#f8fafc', '#fff0cc', '#ffcaa0'] as const;
		const LIGHT_STAR_COLORS = ['#1d4ed8', '#0f172a', '#854d0e', '#9a3412'] as const;

		let constellations: CompiledConstellation[] = [];
		let fieldStars: FieldStar[] = [];
		let nebulaPatches: NebulaPatch[] = [];
		let panX = 0;
		let panY = 0;
		let initialized = false;

		function initCatalog(): void {
		  if (initialized) return;
		  initialized = true;

		  const rand = createRng(19970815);

		  constellations = RAW_CONSTELLATIONS.map((raw) => {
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
		        phase: rand() * Math.PI * 2,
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

		  // Deterministic Milky Way band starfield + deep-sky background stars
		  fieldStars = [];
		  for (let i = 0; i < 340; i++) {
		    // Concentrate denser dust toward the Galactic Center (l ~ 0 deg)
		    const rawL = rand() * 360;
		    const lDeg = rand() < 0.35 ? (rawL * 0.35 - 63 + 360) % 360 : rawL;
		    const gauss = (rand() + rand() + rand() - 1.5) * 10.5;
		    const bDeg = Math.max(-26, Math.min(26, gauss));
		    fieldStars.push({
		      vec: galToVec(lDeg, bDeg),
		      size: 0.55 + rand() * 0.85,
		      alpha: 0.16 + rand() * 0.38,
		      phase: rand() * Math.PI * 2,
		      speed: 0.5 + rand() * 1.6,
		      tint: rand() < 0.25 ? 0 : rand() < 0.85 ? 1 : 2,
		    });
		  }
		  for (let i = 0; i < 120; i++) {
		    const u = rand() * 2 - 1;
		    const phi = rand() * Math.PI * 2;
		    const s = Math.sqrt(1 - u * u);
		    fieldStars.push({
		      vec: [s * Math.cos(phi), s * Math.sin(phi), u],
		      size: 0.5 + rand() * 0.75,
		      alpha: 0.14 + rand() * 0.28,
		      phase: rand() * Math.PI * 2,
		      speed: 0.4 + rand() * 1.2,
		      tint: 1,
		    });
		  }

		  // Soft luminous star-cloud nebulae along the Milky Way galactic equator
		  nebulaPatches = [];
		  for (let i = 0; i < 36; i++) {
		    const lDeg = i * 10 + (rand() - 0.5) * 6;
		    const bDeg = (rand() - 0.5) * 8.5;
		    const coreBoost = 0.55 + 0.45 * Math.cos(lDeg * DEG);
		    nebulaPatches.push({
		      vec: galToVec(lDeg, bDeg),
		      radiusFactor: 0.14 + rand() * 0.11 + coreBoost * 0.05,
		      alpha: 0.028 + coreBoost * 0.036,
		      accentMix: i % 3 === 0,
		    });
		  }
		}

		let simTime = 0;

		export function setup(api: QuartermasterCanvasSetupApi): void {
		  simTime = api.time;
		  initCatalog();
		}

		interface ProjectedStar {
		  x: number;
		  y: number;
		  z: number;
		  fade: number;
		  inView: boolean;
		}

		export function render(frame: QuartermasterCanvasFrame): void {
		  initCatalog();
		  const { ctx, width, height, time, dt, theme, pointer, params } = frame;
		  ctx.clearRect(0, 0, width, height);

		  const rotationSpeed = Number(params.rotationSpeed ?? 1);
		  const showLines = params.showLines !== false;
		  const showLabels = params.showLabels !== false;
		  const mouseEnabled = params.mouseInteraction !== false;
		  const ptrActive = mouseEnabled && pointer.active;
		  simTime += dt * rotationSpeed;

		  const isDark = theme.baseMode === 'dark';
		  const accent = theme.accent || '#2e70e5';
		  const starPalette = isDark ? DARK_STAR_COLORS : LIGHT_STAR_COLORS;
		  const halfW = width * 0.5;
		  const halfH = height * 0.5;
		  const minDim = Math.min(width, height);
		  const focal = minDim * 0.86;
		  const margin = 96;

		  // Gentle pointer-driven parallax offset (radians)
		  const targetPanX = ptrActive ? ((pointer.x / Math.max(1, width)) - 0.5) * 0.065 : 0;
		  const targetPanY = ptrActive ? ((pointer.y / Math.max(1, height)) - 0.5) * 0.05 : 0;
		  const lerp = Math.min(1, dt * 3.2);
		  panX += (targetPanX - panX) * lerp;
		  panY += (targetPanY - panY) * lerp;

		  // Smoothly sweep along the Milky Way plane starting at Winter Milky Way (Orion, Taurus, Auriga, Sirius, Cassiopeia)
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

		  const project = (v: Vec3): ProjectedStar => {
		    const z = dot(v, F);
		    if (z <= 0.02) {
		      return { x: 0, y: 0, z, fade: 0, inView: false };
		    }
		    const s = focal / (1 + z);
		    const x = halfW + dot(v, R) * s;
		    const y = halfH - dot(v, U) * s;
		    const edgeFade = Math.min(1, Math.max(0, (z - 0.04) / 0.24));
		    const inView = x >= -margin && x <= width + margin && y >= -margin && y <= height + margin;
		    return { x, y, z, fade: edgeFade, inView };
		  };

		  // 1. Subtle Milky Way luminous dust band
		  ctx.save();
		  ctx.globalCompositeOperation = isDark ? 'lighter' : 'multiply';
		  for (let i = 0; i < nebulaPatches.length; i++) {
		    const patch = nebulaPatches[i];
		    const p = project(patch.vec);
		    if (!p.inView) continue;
		    const r = minDim * patch.radiusFactor;
		    const grad = ctx.createRadialGradient(p.x, p.y, 0, p.x, p.y, r);
		    const a = patch.alpha * p.fade * (isDark ? 1 : 0.72);
		    ctx.globalAlpha = a;
		    if (patch.accentMix) {
		      grad.addColorStop(0, accent);
		    } else {
		      grad.addColorStop(0, isDark ? '#7c96c9' : '#64748b');
		    }
		    grad.addColorStop(1, 'transparent');
		    ctx.fillStyle = grad;
		    ctx.beginPath();
		    ctx.arc(p.x, p.y, r, 0, Math.PI * 2);
		    ctx.fill();
		  }
		  ctx.restore();

		  // 2. Milky Way and deep-sky background field stars
		  for (let i = 0; i < fieldStars.length; i++) {
		    const star = fieldStars[i];
		    const p = project(star.vec);
		    if (!p.inView) continue;
		    const twinkle = 0.72 + 0.28 * Math.sin(time * star.speed + star.phase);
		    ctx.globalAlpha = star.alpha * p.fade * twinkle * (isDark ? 1 : 0.75);
		    ctx.fillStyle = starPalette[star.tint];
		    ctx.beginPath();
		    ctx.arc(p.x, p.y, star.size, 0, Math.PI * 2);
		    ctx.fill();
		  }
		  ctx.globalAlpha = 1;

		  // 3. Project all 36 constellations and find closest hovered constellation & star
		  const projectedAll: ProjectedStar[][] = new Array(constellations.length);
		  const projectedCenters: ProjectedStar[] = new Array(constellations.length);
		  let hoveredIdx = -1;
		  let hoveredDist = 185;
		  let closestNamedStar: { name: string; x: number; y: number; dist: number; fade: number } | null = null;
		  const pointerLinks: { x: number; y: number; dist: number; fade: number }[] = [];

		  for (let c = 0; c < constellations.length; c++) {
		    const con = constellations[c];
		    const pStars: ProjectedStar[] = new Array(con.stars.length);
		    let minDist = Infinity;

		    for (let s = 0; s < con.stars.length; s++) {
		      const ps = project(con.stars[s].vec);
		      pStars[s] = ps;
		      if (ptrActive && ps.inView && ps.fade > 0.15) {
		        const d = Math.hypot(ps.x - pointer.x, ps.y - pointer.y);
		        if (d < minDist) minDist = d;
		        if (d < 165) {
		          pointerLinks.push({ x: ps.x, y: ps.y, dist: d, fade: ps.fade });
		        }
		        const starName = con.stars[s].name;
		        if (starName && d < 75 && (!closestNamedStar || d < closestNamedStar.dist)) {
		          closestNamedStar = { name: starName, x: ps.x, y: ps.y, dist: d, fade: ps.fade };
		        }
		      }
		    }

		    const pc = project(con.center);
		    if (ptrActive && pc.inView && pc.fade > 0.15) {
		      const cd = Math.hypot(pc.x - pointer.x, pc.y - pointer.y);
		      if (cd < minDist) minDist = cd;
		    }

		    if (minDist < hoveredDist) {
		      hoveredDist = minDist;
		      hoveredIdx = c;
		    }

		    projectedAll[c] = pStars;
		    projectedCenters[c] = pc;
		  }

		  // Smooth highlight animation per constellation
		  const hiStep = Math.min(1, dt * 6);
		  for (let c = 0; c < constellations.length; c++) {
		    const target = c === hoveredIdx ? 1 : 0;
		    const con = constellations[c];
		    con.highlight += (target - con.highlight) * hiStep;
		    if (con.highlight < 0.005) con.highlight = 0;
		  }

		  // 4. Subtle pointer tether lines to up to 4 nearest visible constellation stars
		  if (ptrActive && pointerLinks.length > 0) {
		    pointerLinks.sort((a, b) => a.dist - b.dist);
		    const limit = Math.min(4, pointerLinks.length);
		    ctx.strokeStyle = accent;
		    ctx.lineWidth = 1;
		    for (let i = 0; i < limit; i++) {
		      const link = pointerLinks[i];
		      ctx.globalAlpha = (1 - link.dist / 165) * 0.36 * link.fade;
		      ctx.beginPath();
		      ctx.moveTo(pointer.x, pointer.y);
		      ctx.lineTo(link.x, link.y);
		      ctx.stroke();
		    }
		    ctx.globalAlpha = 1;
		  }

		  // 5. Render constellation stick figures, stars, and labels
		  ctx.textAlign = 'center';
		  ctx.textBaseline = 'middle';

		  for (let c = 0; c < constellations.length; c++) {
		    const con = constellations[c];
		    const pStars = projectedAll[c];
		    const hi = con.highlight;

		    // Constellation lines
		    if (showLines) for (let l = 0; l < con.lines.length; l++) {
		      const pair = con.lines[l];
		      const a = pStars[pair[0]];
		      const b = pStars[pair[1]];
		      if (!a || !b || a.z <= 0.04 || b.z <= 0.04) continue;
		      if (!a.inView && !b.inView) continue;
		      const lineFade = Math.min(a.fade, b.fade);
		      if (lineFade <= 0.01) continue;

		      // Base line
		      ctx.strokeStyle = isDark ? 'rgba(148,163,184,1)' : 'rgba(71,85,105,1)';
		      ctx.lineWidth = 1;
		      ctx.globalAlpha = lineFade * (isDark ? 0.24 : 0.22) * (1 - hi * 0.5);
		      ctx.beginPath();
		      ctx.moveTo(a.x, a.y);
		      ctx.lineTo(b.x, b.y);
		      ctx.stroke();

		      // Accent highlight overlay on hover
		      if (hi > 0.01) {
		        ctx.strokeStyle = accent;
		        ctx.lineWidth = 1.5;
		        ctx.globalAlpha = lineFade * hi * (isDark ? 0.72 : 0.62);
		        ctx.beginPath();
		        ctx.moveTo(a.x, a.y);
		        ctx.lineTo(b.x, b.y);
		        ctx.stroke();
		      }
		    }

		    // Constellation stars
		    for (let s = 0; s < con.stars.length; s++) {
		      const star = con.stars[s];
		      const ps = pStars[s];
		      if (!ps.inView) continue;

		      const twinkle = 0.86 + 0.14 * Math.sin(time * star.speed + star.phase);
		      const r = star.radius * (1 + hi * 0.22);
		      const color = starPalette[star.tint];

		      // Soft halo for bright or highlighted stars
		      if (star.mag < 2.2 || hi > 0.15) {
		        const haloR = r * (star.mag < 1.0 ? 4.8 : 3.4);
		        const grad = ctx.createRadialGradient(ps.x, ps.y, 0, ps.x, ps.y, haloR);
		        grad.addColorStop(0, hi > 0.35 ? accent : color);
		        grad.addColorStop(1, 'transparent');
		        ctx.globalAlpha = ps.fade * twinkle * ((isDark ? 0.34 : 0.2) + hi * 0.22);
		        ctx.fillStyle = grad;
		        ctx.beginPath();
		        ctx.arc(ps.x, ps.y, haloR, 0, Math.PI * 2);
		        ctx.fill();
		      }

		      // Subtle 4-point diffraction glint on 1st-magnitude icons
		      if (star.mag < 1.3 && ps.fade > 0.35) {
		        const spike = r * 3.1;
		        ctx.strokeStyle = color;
		        ctx.lineWidth = 0.85;
		        ctx.globalAlpha = ps.fade * twinkle * (isDark ? 0.38 : 0.22);
		        ctx.beginPath();
		        ctx.moveTo(ps.x - spike, ps.y);
		        ctx.lineTo(ps.x + spike, ps.y);
		        ctx.moveTo(ps.x, ps.y - spike);
		        ctx.lineTo(ps.x, ps.y + spike);
		        ctx.stroke();
		      }

		      // Crisp star core
		      ctx.fillStyle = color;
		      ctx.globalAlpha = ps.fade * twinkle * (isDark ? 0.92 : 0.82);
		      ctx.beginPath();
		      ctx.arc(ps.x, ps.y, r, 0, Math.PI * 2);
		      ctx.fill();
		    }

		    // Delicate constellation name label nudged clear of nearby stars
		    const pc = projectedCenters[c];
		    if (showLabels && pc.inView && pc.fade > 0.28) {
		      let labelY = pc.y + 16;
		      for (let s = 0; s < pStars.length; s++) {
		        const ps = pStars[s];
		        if (ps.inView && Math.abs(ps.x - pc.x) < 42 && Math.abs(ps.y - labelY) < 14) {
		          labelY = Math.max(labelY, ps.y + 15);
		        }
		      }
		      ctx.font = hi > 0.2
		        ? '600 10.5px ui-sans-serif, system-ui, -apple-system, sans-serif'
		        : '500 9.5px ui-sans-serif, system-ui, -apple-system, sans-serif';
		      ctx.fillStyle = hi > 0.2
		        ? accent
		        : (isDark ? 'rgba(203,213,225,1)' : 'rgba(51,65,85,1)');
		      ctx.globalAlpha = pc.fade * ((isDark ? 0.25 : 0.28) + hi * 0.62);
		      ctx.fillText(con.name, pc.x, labelY);
		    }
		  }

		  // 6. Highlighted famous star label on hover
		  if (closestNamedStar) {
		    const starAlpha = Math.min(1, (1 - closestNamedStar.dist / 75) * 1.4) * closestNamedStar.fade;
		    if (starAlpha > 0.05) {
		      ctx.font = '500 10px ui-sans-serif, system-ui, -apple-system, sans-serif';
		      ctx.textAlign = 'left';
		      ctx.textBaseline = 'middle';
		      ctx.fillStyle = isDark ? '#f8fafc' : '#0f172a';
		      ctx.globalAlpha = starAlpha * 0.85;
		      ctx.fillText(closestNamedStar.name, closestNamedStar.x + 10, closestNamedStar.y - 8);
		    }
		  }

		  ctx.globalAlpha = 1;
		}
		""";
}
