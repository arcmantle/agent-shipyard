const CACHE_NAME = "agent-logbook-shell-v1";
const PRECACHE_URLS = [
	"/",
	"/manifest.webmanifest",
	"/theme-bootstrap.js",
	"/icons/icon.svg",
	"/icons/icon-192.png",
	"/icons/icon-512.png"
];

const BYPASS_PREFIXES = [
	"/api/",
	"/events",
	"/site-config.json",
	"/.well-known/",
	"/health",
	"/@vite/",
	"/@fs/",
	"/src/",
	"/node_modules/"
];

function shouldBypass(pathname) {
	return BYPASS_PREFIXES.some((prefix) => pathname === prefix || pathname.startsWith(prefix));
}

self.addEventListener("install", (event) => {
	event.waitUntil(
		caches
			.open(CACHE_NAME)
			.then((cache) => cache.addAll(PRECACHE_URLS))
			.catch(() => undefined)
			.then(() => self.skipWaiting())
	);
});

self.addEventListener("activate", (event) => {
	event.waitUntil(
		caches
			.keys()
			.then((keys) => Promise.all(keys.filter((key) => key !== CACHE_NAME).map((key) => caches.delete(key))))
			.then(() => self.clients.claim())
	);
});

self.addEventListener("fetch", (event) => {
	const { request } = event;
	if (request.method !== "GET") {
		return;
	}

	const url = new URL(request.url);
	if (url.origin !== self.location.origin || shouldBypass(url.pathname)) {
		return;
	}

	if (url.pathname.startsWith("/assets/")) {
		event.respondWith(
			caches.open(CACHE_NAME).then(async (cache) => {
				const cached = await cache.match(request);
				if (cached) {
					return cached;
				}
				const response = await fetch(request);
				if (response.ok) {
					void cache.put(request, response.clone());
				}
				return response;
			})
		);
		return;
	}

	if (request.mode === "navigate") {
		event.respondWith(
			fetch(request)
				.then((response) => {
					if (response.ok && url.pathname === "/" && !url.search) {
						const copy = response.clone();
						void caches.open(CACHE_NAME).then((cache) => cache.put("/", copy));
					}
					return response;
				})
				.catch(async () => {
					const cached = await caches.match("/");
					if (cached) {
						return cached;
					}
					throw new Error("Network unavailable and no cached shell found.");
				})
		);
		return;
	}

	event.respondWith(
		fetch(request)
			.then((response) => {
				if (response.ok) {
					const copy = response.clone();
					void caches.open(CACHE_NAME).then((cache) => cache.put(request, copy));
				}
				return response;
			})
			.catch(() => caches.match(request))
	);
});
