const THREE_BUNDLE_URL = new URL("./vendor/three.iife.min.js", import.meta.url).href;

let cachedThreeBundlePromise: Promise<string> | null = null;
let customThreeLoader: (() => Promise<string>) | null = null;

export function setThreeBundleLoaderForTest(loader: (() => Promise<string>) | null): void {
	customThreeLoader = loader;
	cachedThreeBundlePromise = null;
}

export function loadThreeBundleSource(): Promise<string> {
	if (!cachedThreeBundlePromise) {
		const loader =
			customThreeLoader ??
			(async () => {
				const response = await fetch(THREE_BUNDLE_URL);
				if (!response.ok) {
					throw new Error(`Failed to load Three.js runtime (${response.status}).`);
				}
				return await response.text();
			});
		cachedThreeBundlePromise = loader().catch((error) => {
			cachedThreeBundlePromise = null;
			throw error;
		});
	}
	return cachedThreeBundlePromise;
}
