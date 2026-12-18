import constellationMeshSource from "../animations/constellation-mesh.ts?raw";
import milkyWayConstellationsSource from "../animations/milky-way-constellations.ts?raw";
import slimeSimulationSource from "../animations/slime-simulation.ts?raw";
import solarSystemSource from "../animations/solar-system.ts?raw";
import topographicContoursSource from "../animations/topographic-contours.ts?raw";

export interface BuiltInCanvasItem {
	readonly slug: string;
	readonly name: string;
	readonly description: string;
	readonly sourceTs: string;
}

export const DEFAULT_CANVAS_SLUG = "constellation-mesh";

export const BUILT_IN_CANVASES: readonly BuiltInCanvasItem[] = [
	{
		slug: "constellation-mesh",
		name: "Constellation Mesh",
		description: "Interactive floating particle constellation that responds subtly to pointer motion.",
		sourceTs: constellationMeshSource.replace(/\r\n/g, "\n").trimEnd()
	},
	{
		slug: "milky-way-constellations",
		name: "Milky Way Constellations",
		description: "Real Milky Way and famous night-sky constellations with accurate star patterns, subtle galactic drift, and interactive pointer highlights.",
		sourceTs: milkyWayConstellationsSource.replace(/\r\n/g, "\n").trimEnd()
	},
	{
		slug: "topographic-contours",
		name: "Topographic Contours",
		description: "Living nautical elevation contour lines drifting smoothly over shaded terrain bands with subtle pointer swells.",
		sourceTs: topographicContoursSource.replace(/\r\n/g, "\n").trimEnd()
	},
	{
		slug: "slime-simulation",
		name: "Slime Simulation",
		description: "GPU-accelerated Physarum slime mold simulation weaving thin branching networks that continuously migrate toward a relocating food source.",
		sourceTs: slimeSimulationSource.replace(/\r\n/g, "\n").trimEnd()
	},
	{
		slug: "solar-system",
		name: "Solar System",
		description: "Top-down heliocentric Solar System with elliptical Keplerian planet orbits, orbiting moons, Saturn's rings, asteroid belts, and interactive planet inspection.",
		sourceTs: solarSystemSource.replace(/\r\n/g, "\n").trimEnd()
	}
];

export function findCanvasBySlug(slug: string | null | undefined): BuiltInCanvasItem {
	const normalized = slug?.trim().toLowerCase();
	return BUILT_IN_CANVASES.find((item) => item.slug === normalized)
		?? BUILT_IN_CANVASES.find((item) => item.slug === DEFAULT_CANVAS_SLUG)
		?? BUILT_IN_CANVASES[0]!;
}
